using System.Text.Json;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class RosterValidationWorker(IServiceScopeFactory scopes, IMultiTenantStore<AppTenantInfo> tenants, ILogger<RosterValidationWorker> logger)
{
    /// <summary>Validates a queued roster in the original tenant. The batch lock makes publication atomic even after redelivery or worker restart.</summary>
    public async Task RunAsync(string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenants.GetAsync(tenantId).ConfigureAwait(false);
        if (tenant is null)
        {
            return;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        var pending = db.RosterOperations.Where(o => o.Id == jobId && o.Kind == "validate" && (o.Status == "queued" || o.Status == "running"));
        Guid? batchId = await pending.Select(o => (Guid?)o.BatchId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (!batchId.HasValue)
        {
            return;
        }
        await pending.Where(o => o.Status == "queued").ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "running"), cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var batch = await db.LockBatchAsync(batchId.Value, cancellationToken).ConfigureAwait(false);
        var job = await pending.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return;
        }
        try
        {
            if (batch.ImportId != job.ImportId || batch.DataRevision != job.ExpectedRevision)
            {
                throw new StudioException(409, "DATA_REVISION_CONFLICT");
            }
            var import = await db.Imports.SingleAsync(i => i.Id == job.ImportId, cancellationToken).ConfigureAwait(false);
            string sceneJson = await db.TemplateVersions.Where(v => v.Id == batch.TemplateVersionId).Select(v => v.Scene)
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            using var scene = JsonDocument.Parse(sceneJson);
            var rules = JsonSerializer.Deserialize<RosterRules>(job.RequestJson, RosterReview.Json)!;
            var previous = import.ConfirmedRulesJson is null ? null : JsonSerializer.Deserialize<RosterRules>(import.ConfirmedRulesJson, RosterReview.Json);
            bool newRules = previous is null || RosterReview.Fingerprint(previous) != RosterReview.Fingerprint(rules);
            var records = JsonSerializer.Deserialize<string[][]>(import.RecordsJson!)!;
            var columns = JsonSerializer.Deserialize<CsvColumn[]>(import.ColumnsJson!)!;
            var overrides = RosterReview.Overrides(import.OverridesJson);
            var originalRows = new Dictionary<int, string[]>();
            foreach (var rowId in overrides.Keys)
            {
                int index = RosterReview.Index(rowId, 'r', records.Length);
                originalRows.Add(index, (string[])records[index].Clone());
                RosterReview.ApplyOverrides(rowId, records[index], overrides);
            }
            var accepted = newRules ? [] : import.AcknowledgedWarnings.ToHashSet(StringComparer.Ordinal);
            var (rows, issues) = RosterReview.Evaluate(job.Id, records, import.SourceLines, columns, scene.RootElement, rules, accepted, cancellationToken, originalRows);
            var counts = new { total = rows.Count, ready = rows.Count(r => r.Status == "ready"), review = rows.Count(r => r.Status == "review"),
                blocked = rows.Count(r => r.Status == "blocked"), excluded = rows.Count(r => r.Status == "excluded") };

            // Publish only after the whole roster passes through validation; retired snapshots remain addressable by downstream orders.
            if (newRules)
            {
                batch.ReviseRoster();
                import.ConfirmedRulesJson = job.RequestJson;
                import.AcknowledgedWarnings = [];
            }
            batch.ValidationId = job.Id;
            batch.PreviewId = null;
            job.Status = "succeeded";
            job.ResultRevision = batch.DataRevision;
            job.ResultJson = JsonSerializer.Serialize(new { validationId = job.Id, dataRevision = batch.DataRevision, counts });
            job.RowGroupsJson = JsonSerializer.Serialize(rows, RosterReview.Json);
            job.IssuesJson = JsonSerializer.Serialize(issues, RosterReview.Json);
            job.OverridesJson = import.OverridesJson;
        }
        catch (Exception error) when (error is DllNotFoundException or TypeInitializationException or BadImageFormatException)
        {
            // Deployment errors are terminal for this attempt; users can resubmit after the layout engine is restored.
            job.Status = "failed";
            job.ErrorCode = "TEXT_LAYOUT_UNAVAILABLE";
        }
        catch (Exception error) when (error is StudioException or FormatException or JsonException)
        {
            job.Status = "failed";
            job.ErrorCode = error is StudioException problem ? problem.Code : "INVALID_ROSTER_FORMAT";
        }
        batch.ActiveJobIds = batch.ActiveJobIds.Where(id => id != jobId).ToArray();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (job.ErrorCode is not null)
        {
            logger.LogWarning("Roster validation {JobId} failed with {Code}", job.Id, job.ErrorCode);
        }
        else if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Validation {JobId} for batch {BatchId} finished {Status} at revision {Revision}", job.Id, batch.Id, job.Status, batch.DataRevision);
        }
    }
}
