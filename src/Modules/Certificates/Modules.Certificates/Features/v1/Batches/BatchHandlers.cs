using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class CreateBatchCommandValidator : AbstractValidator<CreateBatchCommand>
{
    /// <summary>Checks the submitted name, source version ID and client replay key before accessing tenant data.</summary>
    public CreateBatchCommandValidator()
    {
        RuleFor(x => x.Request.Name).NotEmpty().MaximumLength(160);
        RuleFor(x => x.Request.TemplateVersionId).NotEmpty();
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(128);
    }
}

public sealed class CreateBatchHandler(CertificatesDbContext db, ICurrentUser user, ILogger<CreateBatchHandler> logger)
    : ICommandHandler<CreateBatchCommand, BatchDto>
{
    /// <summary>Creates one preparation batch from a visible published version, or recovers the original creation receipt.</summary>
    /// <param name="command">Batch name, immutable template version ID and tenant-scoped replay key.</param>
    /// <param name="cancellationToken">Cancels database operations before commit.</param>
    /// <returns>The durable creation receipt for the selected version at data revision zero.</returns>
    /// <exception cref="StudioException">The source version is inaccessible or this key was used for a different request.</exception>
    public async ValueTask<BatchDto> Handle(CreateBatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        string tenantId = user.GetTenant() ?? throw new StudioException(404, "TEMPLATE_NOT_FOUND");

        // Only identical tenant/key reservations need to serialize across API processes.
        string reservation = tenantId + ":" + command.IdempotencyKey;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({reservation}, 73193))", cancellationToken).ConfigureAwait(false);
        var existing = await db.Batches.AsNoTracking()
            .SingleOrDefaultAsync(x => x.IdempotencyKey == command.IdempotencyKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.TemplateVersionId != request.TemplateVersionId || existing.Name != request.Name)
            {
                throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
            }
            return existing.CreationReceipt();
        }

        // Bind the exact published version, including older versions, using the current tenant's query filter.
        bool versionExists = await db.TemplateVersions.AnyAsync(x => x.Id == request.TemplateVersionId, cancellationToken).ConfigureAwait(false);
        if (!versionExists)
        {
            throw new StudioException(404, "TEMPLATE_NOT_FOUND");
        }

        var batch = new CertificateBatch
        {
            Name = request.Name,
            TemplateVersionId = request.TemplateVersionId,
            IdempotencyKey = command.IdempotencyKey
        };
        db.Batches.Add(batch);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        // Return the same PostgreSQL timestamp precision on creation, replay and refresh.
        await db.Entry(batch).ReloadAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Created certificate batch {BatchId} from template version {TemplateVersionId}", batch.Id, batch.TemplateVersionId);
        }
        return batch.CreationReceipt();
    }
}

public sealed class GetBatchHandler(CertificatesDbContext db) : IQueryHandler<GetBatchQuery, BatchDto>
{
    /// <summary>Reads persisted preparation progress for a batch in the current tenant.</summary>
    /// <param name="query">Batch ID from the preparation page URL.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The saved version binding and current batch state.</returns>
    /// <exception cref="StudioException">The batch is missing or belongs to another tenant.</exception>
    public async ValueTask<BatchDto> Handle(GetBatchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var batch = await db.Batches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == query.BatchId, cancellationToken).ConfigureAwait(false);
        return batch?.ToDetail() ?? throw new StudioException(404, "BATCH_NOT_FOUND");
    }
}
