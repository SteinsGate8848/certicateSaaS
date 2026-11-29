using System.Text.Json;
using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Framework.Jobs.Services;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class ValidateRosterCommandValidator : AbstractValidator<ValidateRosterCommand>
{
    /// <summary>Validates the wire envelope and operator arity. Stored import and scene references are checked under the batch lock.</summary>
    public ValidateRosterCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.ImportId).NotEmpty();
        RuleFor(x => x.Request.ExpectedDataRevision).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Request.DateInputFormat).Must(f => f is "yyyy-MM-dd" or "MM/dd/yyyy" or "dd/MM/yyyy");
        RuleFor(x => x.Request.Mapping).Must(items => items is { Length: <= 200 } &&
            items.All(i => i is not null && !string.IsNullOrEmpty(i.FieldKey) && !string.IsNullOrEmpty(i.ColumnId)));
        RuleFor(x => x.Request.Filters).Must(items => items is { Length: <= 100 } && items.All(f =>
            f is not null && !string.IsNullOrEmpty(f.ColumnId) && (f.Op switch
            {
                "equals" or "notEquals" => f.Value is { Length: <= 8192 } && !f.Value.Contains('\0', StringComparison.Ordinal),
                "isEmpty" or "isNotEmpty" => f.Value is null,
                _ => false
            })));
    }
}

public sealed class CorrectRosterCommandValidator : AbstractValidator<CorrectRosterCommand>
{
    /// <summary>Rejects empty requests, duplicate target cells, duplicate warnings and unrepresentable cell values.</summary>
    public CorrectRosterCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.ImportId).NotEmpty();
        RuleFor(x => x.Request.ExpectedDataRevision).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Request.Changes).Must(items => items is { Length: <= 1000 } &&
            items.All(c => c is not null && !string.IsNullOrEmpty(c.RowId) && !string.IsNullOrEmpty(c.ColumnId) &&
                c.Value is { Length: <= 8192 } && !c.Value.Contains('\0', StringComparison.Ordinal)) &&
            items.Select(c => (c.RowId, c.ColumnId)).Distinct().Count() == items.Length);
        RuleFor(x => x.Request.AcknowledgedIssueIds).Must(ids => ids is { Length: <= 1000 } &&
            ids.All(id => id is { Length: > 0 and <= 128 }) && ids.Distinct().Count() == ids.Length);
        RuleFor(x => x.Request).Must(r => r.Changes is { Length: > 0 } || r.AcknowledgedIssueIds is { Length: > 0 });
    }
}

public sealed class RosterWrites(CertificatesDbContext db, ICurrentUser actor, IJobService queue, ILogger<RosterWrites> logger)
    : ICommandHandler<ValidateRosterCommand, JobRef>, ICommandHandler<CorrectRosterCommand, CorrectionReceipt>
{
    /// <summary>Reserves one tenant-scoped validation of confirmed rules and returns the stable polling receipt after commit.</summary>
    public async ValueTask<JobRef> Handle(ValidateRosterCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        string tenant = actor.GetTenant() ?? throw new StudioException(404, "BATCH_NOT_FOUND");
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        string hash = RosterReview.Fingerprint(command);
        var replay = await FindReplayAsync(tenant, command.Key, hash, cancellationToken).ConfigureAwait(false);
        if (replay is not null)
        {
            return new(replay.Id, "validate", "queued", 1000);
        }

        var batch = await db.LockBatchAsync(command.BatchId, cancellationToken).ConfigureAwait(false);
        batch.RequireCurrentRoster(request.ImportId, request.ExpectedDataRevision);
        var input = await (from import in db.Imports
                           from version in db.TemplateVersions
                           where import.Id == request.ImportId && version.Id == batch.TemplateVersionId
                           select new { import.ColumnsJson, version.Scene }).SingleAsync(cancellationToken).ConfigureAwait(false);
        using var scene = JsonDocument.Parse(input.Scene);
        using var columns = JsonDocument.Parse(input.ColumnsJson!);
        var fields = scene.RootElement.GetProperty("fields").Deserialize<RosterField[]>(RosterReview.Json)!;
        var rules = RosterReview.Confirm(request, fields, columns.RootElement.GetArrayLength());
        var job = new CertificateRosterOperation { Kind = "validate", Key = command.Key, RequestHash = hash,
            BatchId = batch.Id, ImportId = request.ImportId, ExpectedRevision = request.ExpectedDataRevision,
            RequestedBy = actor.GetUserId(), RequestJson = JsonSerializer.Serialize(rules, RosterReview.Json) };
        db.RosterOperations.Add(job);
        batch.ActiveJobIds = [.. batch.ActiveJobIds, job.Id];
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            queue.Enqueue<RosterValidationWorker>(w => w.RunAsync(tenant, job.Id, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Roster validation {JobId} saved for scheduled recovery", job.Id);
        }
        return new(job.Id, "validate", "queued", 1000);
    }

    /// <summary>Applies all cell corrections and current warning confirmations atomically, retaining the original import and revision history.</summary>
    public async ValueTask<CorrectionReceipt> Handle(CorrectRosterCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        string tenant = actor.GetTenant() ?? throw new StudioException(404, "BATCH_NOT_FOUND");
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        string hash = RosterReview.Fingerprint(command);
        var replay = await FindReplayAsync(tenant, command.Key, hash, cancellationToken).ConfigureAwait(false);
        if (replay is not null)
        {
            return JsonSerializer.Deserialize<CorrectionReceipt>(replay.ResultJson!, RosterReview.Json)!;
        }

        var batch = await db.LockBatchAsync(command.BatchId, cancellationToken).ConfigureAwait(false);
        batch.RequireCurrentRoster(request.ImportId, request.ExpectedDataRevision);
        var import = await db.Imports.SingleAsync(i => i.Id == request.ImportId, cancellationToken).ConfigureAwait(false);
        using var columns = JsonDocument.Parse(import.ColumnsJson!);
        var overrides = RosterReview.Overrides(import.OverridesJson);
        var acknowledgements = import.AcknowledgedWarnings.ToHashSet(StringComparer.Ordinal);
        await ConfirmWarningsAsync(batch, request, acknowledgements, cancellationToken).ConfigureAwait(false);

        // Keep the original records immutable. Unknown targets fail the entire transaction, including acknowledgements.
        using var records = JsonDocument.Parse(import.RecordsJson!);
        bool changed = acknowledgements.Count != import.AcknowledgedWarnings.Length;
        foreach (var change in request.Changes)
        {
            int row = RosterReview.Index(change.RowId, 'r', import.RecordCount);
            int col = RosterReview.Index(change.ColumnId, 'c', columns.RootElement.GetArrayLength());
            string original = records.RootElement[row][col].GetString()!;
            overrides.TryGetValue(change.RowId, out var cells);
            string current = cells?.GetValueOrDefault(change.ColumnId) ?? original;
            if (current == change.Value)
            {
                continue;
            }
            changed = true;
            if (cells is null)
            {
                cells = [];
                overrides.Add(change.RowId, cells);
            }
            if (change.Value == original)
            {
                cells.Remove(change.ColumnId);
            }
            else
            {
                cells[change.ColumnId] = change.Value;
            }
        }
        if (changed)
        {
            import.OverridesJson = JsonSerializer.Serialize(overrides);
            import.AcknowledgedWarnings = [.. acknowledgements];
            batch.ReviseRoster();
        }
        var receipt = new CorrectionReceipt(import.Id, batch.DataRevision, batch.ValidationId is null);
        db.RosterOperations.Add(new CertificateRosterOperation { Kind = "correct", Status = "succeeded", Key = command.Key,
            BatchId = batch.Id, ImportId = import.Id, ExpectedRevision = request.ExpectedDataRevision, ResultRevision = batch.DataRevision,
            RequestedBy = actor.GetUserId(), RequestHash = hash, RequestJson = JsonSerializer.Serialize(request, RosterReview.Json),
            ResultJson = JsonSerializer.Serialize(receipt, RosterReview.Json) });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Saved {CellCount} roster corrections and {WarningCount} confirmations for batch {BatchId} at revision {Revision}",
                request.Changes.Length, request.AcknowledgedIssueIds.Length, batch.Id, batch.DataRevision);
        }
        return receipt;
    }

    /// <summary>Accepts only warnings issued by the currently published validation. Errors or contradictory edits reject the complete request.</summary>
    private async Task ConfirmWarningsAsync(CertificateBatch batch, CorrectRosterRequest request, HashSet<string> accepted, CancellationToken ct)
    {
        if (request.AcknowledgedIssueIds.Length == 0)
        {
            return;
        }
        var issuesJson = await db.RosterOperations.Where(o => o.Id == batch.ValidationId && o.ImportId == request.ImportId &&
                o.ResultRevision == batch.DataRevision && o.Status == "succeeded").Select(o => o.IssuesJson).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        var issues = issuesJson is null ? [] : JsonSerializer.Deserialize<RosterIssue[]>(issuesJson, RosterReview.Json)!;
        var warnings = issues.Where(i => i.Severity == "warning").ToDictionary(i => i.IssueId);
        foreach (string id in request.AcknowledgedIssueIds)
        {
            if (!warnings.TryGetValue(id, out var issue) || request.Changes.Any(c => c.RowId == issue.RowId && c.ColumnId == issue.ColumnId))
            {
                throw new StudioException(422, "INVALID_WARNING_ACKNOWLEDGEMENT", "acknowledgedIssueIds");
            }
            accepted.Add(id[(id.IndexOf('.', StringComparison.Ordinal) + 1)..]);
        }
    }

    /// <summary>Serializes a tenant replay key across replicas and compares its request fingerprint before returning a prior receipt.</summary>
    private async Task<CertificateRosterOperation?> FindReplayAsync(string tenant, string key, string hash, CancellationToken ct)
    {
        string reservation = tenant + ":" + key;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({reservation}, 73195))", ct).ConfigureAwait(false);
        var existing = await db.RosterOperations.Where(o => o.Key == key)
            .Select(o => new CertificateRosterOperation { Id = o.Id, RequestHash = o.RequestHash, ResultJson = o.ResultJson })
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (existing is not null && existing.RequestHash != hash)
        {
            throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
        }
        return existing;
    }
}
