using System.Text.Json;
using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class ListBatchesQueryValidator : AbstractValidator<ListBatchesQuery>
{
    /// <summary>Bounds the page and offset for the batch list.</summary>
    public ListBatchesQueryValidator()
    {
        RuleFor(x => x.PageNumber).InclusiveBetween(1, 1000000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class StartImportCommandValidator : AbstractValidator<StartImportCommand>
{
    /// <summary>Checks the required asset, baseline and replay key before reserving work.</summary>
    public StartImportCommandValidator()
    {
        RuleFor(x => x.Request.FileAssetId).NotEmpty();
        RuleFor(x => x.Request.ExpectedDataRevision).GreaterThanOrEqualTo(0);
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(128);
    }
}

public sealed class BatchQueries(CertificatesDbContext db) : IQueryHandler<ListBatchesQuery, PagedResponse<BatchDto>>,
    IQueryHandler<GetImportQuery, ImportDto>
{
    /// <summary>Counts and pages batches visible to the active tenant, newest first with stable ordering.</summary>
    public async ValueTask<PagedResponse<BatchDto>> Handle(ListBatchesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Count and materialize from the same tenant snapshot even when another request creates a batch.
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var batches = db.Batches.AsNoTracking();
        long count = await batches.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var page = await batches.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip((query.PageNumber - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        await snapshot.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new() { Items = page.Select(x => x.ToDetail()).ToList(), TotalCount = count, PageNumber = query.PageNumber,
            PageSize = query.PageSize, TotalPages = (int)Math.Ceiling((double)count / query.PageSize) };
    }

    /// <summary>Reads the batch's current import metadata and five original records without loading the full roster.</summary>
    public async ValueTask<ImportDto> Handle(GetImportQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var row = await (from batch in db.Batches
                         join import in db.Imports on batch.ImportId equals import.Id
                         where batch.Id == query.BatchId && import.Id == query.ImportId && import.BatchId == batch.Id
                         select new { import.Id, batch.DataRevision, import.RecordCount, import.ColumnsJson, import.SamplesJson, import.ConfirmedRulesJson, import.OverridesJson })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new StudioException(404, "IMPORT_NOT_FOUND");
        var samples = JsonSerializer.Deserialize<CsvSample[]>(row.SamplesJson!)!;
        var overrides = RosterReview.Overrides(row.OverridesJson);
        foreach (var sample in samples)
        {
            if (overrides.TryGetValue(sample.RowId, out var edits))
            {
                foreach (var (column, value) in edits)
                {
                    sample.Values[column] = value;
                }
            }
        }
        return new ImportDto(row.Id, row.DataRevision, row.RecordCount, JsonSerializer.Deserialize<CsvColumn[]>(row.ColumnsJson!)!, samples)
        {
            ConfirmedRules = row.ConfirmedRulesJson is null ? null : JsonSerializer.Deserialize<RosterRules>(row.ConfirmedRulesJson, RosterReview.Json)
        };
    }
}

public sealed class StartImportHandler(CertificatesDbContext db, ICurrentUser actor, IMediator mediator,
    IConfiguration config, IJobService queue, ILogger<StartImportHandler> logger) : ICommandHandler<StartImportCommand, JobRef>
{
    /// <summary>Reserves one import against a replaceable batch and a clean private asset. Identical tenant replays return the original job.</summary>
    /// <param name="command">Batch, file, expected data revision and tenant-scoped idempotency key.</param>
    /// <param name="cancellationToken">Cancels reads and reservation before commit.</param>
    /// <returns>The original accepted receipt, including when a caller retries after completion.</returns>
    public async ValueTask<JobRef> Handle(StartImportCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        string tenant = actor.GetTenant() ?? throw new StudioException(404, "BATCH_NOT_FOUND");
        var request = command.Request;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Serialize the replay key before locking the batch so concurrent clients receive one job.
        string key = tenant + ":" + command.IdempotencyKey;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 73194))", cancellationToken).ConfigureAwait(false);
        var replay = await db.Imports.Where(x => x.IdempotencyKey == command.IdempotencyKey)
            .Select(x => new { x.BatchId, x.FileAssetId, x.ExpectedDataRevision, x.JobId }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (replay is not null)
        {
            if (replay.BatchId != command.BatchId || replay.FileAssetId != request.FileAssetId || replay.ExpectedDataRevision != request.ExpectedDataRevision)
            {
                throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
            }
            return new JobRef(replay.JobId, "import", "queued", 1500);
        }

        var batch = await db.LockBatchAsync(command.BatchId, cancellationToken).ConfigureAwait(false);
        batch.RequireReplaceable(request.ExpectedDataRevision);
        if (batch.ActiveJobIds.Length > 0)
        {
            throw new StudioException(409, "IMPORT_IN_PROGRESS");
        }
        await RequireFileAsync(batch.Id, request.FileAssetId, cancellationToken).ConfigureAwait(false);
        var import = new CertificateImport { BatchId = batch.Id, FileAssetId = request.FileAssetId, RequestedBy = actor.GetUserId(),
            ExpectedDataRevision = request.ExpectedDataRevision, IdempotencyKey = command.IdempotencyKey };
        db.Imports.Add(import);
        batch.ActiveJobIds = [.. batch.ActiveJobIds, import.JobId];
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        // Recovery scans the durable reservation if enqueueing fails after commit.
        try
        {
            queue.Enqueue<ImportWorker>(worker => worker.RunAsync(tenant, import.JobId, CancellationToken.None));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "CSV import {JobId} persisted for scheduled recovery", import.JobId);
        }
        return new JobRef(import.JobId, "import", "queued", 1500);
    }

    /// <summary>Rejects unavailable, foreign, public, oversize or incorrectly typed assets before queueing an import.</summary>
    private async Task RequireFileAsync(Guid batchId, Guid fileId, CancellationToken ct)
    {
        FileAssetDto asset;
        try
        {
            asset = await mediator.Send(new GetFileMetadataQuery(fileId), ct).ConfigureAwait(false);
        }
        catch (NotFoundException)
        {
            throw new StudioException(422, "INVALID_CSV_ASSET", "fileAssetId");
        }
        long max = config.GetValue<long>("Files:Categories:certificate-csv:MaxBytes");
        if (asset.OwnerType != BatchFilePolicy.Owner || asset.OwnerId != batchId || asset.Category != BatchFilePolicy.Category ||
            asset.Status != FileAssetStatus.Available || asset.Visibility != Visibility.Private || asset.ScanStatus != 1 ||
            asset.SizeBytes <= 0 || asset.SizeBytes > max || asset.ContentType != "text/csv" ||
            !string.Equals(Path.GetExtension(asset.OriginalFileName), ".csv", StringComparison.OrdinalIgnoreCase))
        {
            throw new StudioException(422, "INVALID_CSV_ASSET", "fileAssetId");
        }
    }
}
