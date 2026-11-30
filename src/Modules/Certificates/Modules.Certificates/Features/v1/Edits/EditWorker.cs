using System.Text.Json;
using System.Security.Claims;
using FSH.Framework.Core.Context;
using FSH.Framework.Shared.Constants;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Edits;

public sealed partial class EditWorker(IServiceScopeFactory scopes, IMultiTenantStore<AppTenantInfo> tenants, IJobService queue, ILogger<EditWorker> logger)
{
    /// <summary>Logs stable diagnostic identifiers without persisting provider messages or private request URLs.</summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "Certificate edit {JobId} failed with {ErrorCode} for model {ModelId}")]
    private static partial void LogEditFailure(ILogger logger, Guid jobId, string errorCode, string modelId);

    /// <summary>Scans for queued jobs or expired leases and enqueues up to 100 jobs per kind and tenant, including unfinished roster validations.</summary>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>Completes after scheduling this recovery pass. Each execution must still claim the job.</returns>
    public async Task RecoverAsync(CancellationToken cancellationToken = default)
    {
        foreach (AppTenantInfo tenant in await tenants.GetAllAsync().ConfigureAwait(false))
        {
            // Resolve the DbContext only after restoring this tenant (including its database connection).
            using var scope = scopes.CreateScope();
            var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
            DateTime now = DateTime.UtcNow;
            List<Guid> pending;
            List<Guid> imports;
            List<Guid> validations;
            try
            {
                var deliveries = await db.RosterOperations.Where(o => (o.Kind == "preview" || o.Kind == "export") && (o.Status == "queued" || o.Status == "running"))
                    .OrderBy(o => o.Id).Take(100).Select(o => o.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (Guid delivery in deliveries)
                {
                    Delivery.DeliveryCommands.Enqueue(queue, logger, tenant.Id, delivery);
                }
                var checkouts = await db.Orders.AsNoTracking().Where(o => o.CreemProductId != null && (o.Status == "awaitingPayment" || o.Status == "refundPending")
                    && (o.NextProviderCheckUtc == null || o.NextProviderCheckUtc <= now)).OrderBy(o => o.NextProviderCheckUtc)
                    .Select(o => o.Id).Take(50).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (Guid checkout in checkouts)
                {
                    queue.Enqueue<Delivery.DeliveryWorker>(w => w.ReconcilePaymentAsync(tenant.Id, checkout, CancellationToken.None));
                }
                var receipts = await db.Orders.Where(o => o.Status == "awaitingPayment" && o.ProviderReceipt != null)
                    .Select(o => o.ProviderReceipt!).Take(100).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (string receipt in receipts)
                {
                    await scope.ServiceProvider.GetRequiredService<Delivery.SandboxCheckout>().ReconcileAsync(receipt, cancellationToken).ConfigureAwait(false);
                }
                var expired = await db.Orders.Where(o => (o.Status == "authorized" || o.Status == "awaitingPayment") && o.DeadlineUtc <= now)
                    .Select(o => new { o.Id, o.BatchId }).Take(100).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var order in expired)
                {
                    await Delivery.DeliveryWorker.ExpireAsync(db, order.Id, order.BatchId, cancellationToken).ConfigureAwait(false);
                    db.ChangeTracker.Clear();
                }
                validations = await db.RosterOperations.Where(o => o.Kind == "validate" && (o.Status == "queued" || o.Status == "running"))
                    .OrderBy(o => o.Id).Take(100).Select(o => o.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                imports = await db.Imports.Where(x => x.Status == "queued" || (x.Status == "running" && x.LeaseUntilUtc <= now))
                    .OrderBy(x => x.Id).Take(100).Select(x => x.JobId).ToListAsync(cancellationToken).ConfigureAwait(false);
                pending = await db.EditJobs.Where(x => x.Status == "queued" || (x.Status == "running" && x.LeaseUntilUtc <= now))
                    .OrderBy(x => x.CreatedUtc).Take(100).Select(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (System.Data.Common.DbException error)
            {
                logger.LogError(error, "Could not recover certificate jobs for tenant {TenantId}", tenant.Id);
                continue;
            }
            foreach (Guid validation in validations)
            {
                queue.Enqueue<Batches.RosterValidationWorker>(worker => worker.RunAsync(tenant.Id, validation, CancellationToken.None));
            }
            foreach (Guid import in imports)
            {
                queue.Enqueue<Batches.ImportWorker>(worker => worker.RunAsync(tenant.Id, import, CancellationToken.None));
            }
            foreach (Guid jobId in pending)
            {
                queue.Enqueue<EditWorker>(worker => worker.RunAsync(tenant.Id, jobId, CancellationToken.None));
            }
        }
    }

    /// <summary>Claims a queued or expired job in its tenant and records its terminal result or error.</summary>
    /// <param name="tenantId">Persisted tenant ID used to restore the database scope.</param>
    /// <param name="jobId">Edit job to claim with a five-minute lease.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>Completes after recording the outcome or finding no eligible job. The worker writes the job, never the draft.</returns>
    public async Task RunAsync(string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenants.GetAsync(tenantId).ConfigureAwait(false);
        if (tenant is null)
        {
            return;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        DateTime now = DateTime.UtcNow;
        Guid lease = Guid.NewGuid();
        int claimed = await db.EditJobs.Where(x => x.Id == jobId &&
                (x.Status == "queued" || (x.Status == "running" && x.LeaseUntilUtc <= now)))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "running").SetProperty(x => x.LeaseId, lease)
                .SetProperty(x => x.LeaseUntilUtc, now.AddMinutes(5)), cancellationToken).ConfigureAwait(false);
        if (claimed == 0)
        {
            return;
        }

        var job = await db.EditJobs.SingleOrDefaultAsync(x => x.Id == jobId && x.LeaseId == lease && x.Status == "running", cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return;
        }
        try
        {
            JsonElement result;
            if (job.PromptVersion == LayoutProposal.PromptVersion)
            {
                // Restore only the authenticated actor and tenant recorded at admission. Files checks permissions anew.
                var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, job.RequestedBy!.Value.ToString()),
                    new Claim(CustomClaims.Tenant, tenantId)], "CertificateJob");
                scope.ServiceProvider.GetRequiredService<ICurrentUserInitializer>().SetCurrentUser(new ClaimsPrincipal(identity));
                var generator = scope.ServiceProvider.GetRequiredService<TemplateGenerator>();
                var edit = JsonSerializer.Deserialize<ReviseRequest>(job.RequestJson)!;
                result = await generator.GenerateAsync(db, job, edit, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var editor = scope.ServiceProvider.GetRequiredService<CertificateTextEditor>();
                result = await BuildResultAsync(db, job, editor, cancellationToken).ConfigureAwait(false);
            }
            job.ResultJson = result.GetRawText();
            job.Status = result.TryGetProperty("warning", out var warning) && warning.ValueKind == JsonValueKind.String ? "partiallySucceeded" : "succeeded";
            if (result.TryGetProperty("candidateId", out var candidate))
            {
                job.CandidateId = candidate.GetGuid();
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or StudioException or KeyNotFoundException or InvalidOperationException or FormatException or FSH.Framework.Core.Exceptions.CustomException ||
            (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            string code = error is StudioException problem ? problem.Code : "AI_PROVIDER_FAILED";
            string message = code switch
            {
                "AI_OUTPUT_INVALID" => "The edit failed validation.",
                "AI_NOT_CONFIGURED" => "Check the text provider configuration and API credential.",
                "AI_PROVIDER_QUOTA_EXCEEDED" => "The provider account allowance has been exhausted.",
                "AI_PROVIDER_RATE_LIMITED" => "The provider is rate-limiting requests. Retry later.",
                _ => "The text provider could not complete this edit."
            };
            job.ErrorJson = JsonSerializer.Serialize(new JobError(code, message, code is "AI_PROVIDER_FAILED" or "AI_PROVIDER_RATE_LIMITED"));
            job.Status = "failed";
            LogEditFailure(logger, job.Id, code, job.ModelId);
        }

        // LeaseId is a concurrency token: a timed-out worker cannot overwrite its successor.
        job.RecordCompletion(DateTime.UtcNow);
        job.LeaseUntilUtc = null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Certificate edit {JobId} finished {JobStatus} using {ModelId} after {Attempts} text calls", job.Id, job.Status, job.ModelId, job.Attempts);
        }
    }

    /// <summary>Builds a review result from the saved inputs and resumes from a checkpointed provider reply when available.</summary>
    /// <param name="db">Tenant context used to persist attempts, provider metadata and reply checkpoints.</param>
    /// <param name="job">Claimed job containing the original request and base scene.</param>
    /// <param name="editor">Text provider used when a reply is needed.</param>
    /// <param name="ct">Cancels provider I/O and database writes.</param>
    /// <returns>A clarification or validated proposal for the worker to store. Up to two text calls are allowed per job.</returns>
    /// <exception cref="StudioException">Both permitted attempts have been consumed without producing a valid edit.</exception>
    private static async Task<JsonElement> BuildResultAsync(CertificatesDbContext db, CertificateEditJob job, CertificateTextEditor editor, CancellationToken ct)
    {
        var edit = JsonSerializer.Deserialize<ReviseRequest>(job.RequestJson)!;
        JsonElement scene = JsonSerializer.Deserialize<JsonElement>(job.BaseScene);
        string[] targets = EditProposal.ResolveTargets(scene, edit.TargetElementIds);
        if (edit.TargetElementIds.Length == 0 && targets.Length != 1)
        {
            return EditProposal.Clarify(targets);
        }

        // Persist a provider reply before merging so recovery can finish validation without another call.
        while (job.PendingReply is not null || job.Attempts < 2)
        {
            if (job.PendingReply is null)
            {
                job.Attempts++;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                ModelReply reply = await editor.GenerateAsync(job, edit, scene, targets, ct).ConfigureAwait(false);
                job.PendingReply = reply.Content;
                job.ActualModel = reply.Model;
                job.ProviderRequestId = reply.RequestId;
                job.RecordGenerationCall(job.Attempts == 1 ? "text1" : "text2", reply.Model, reply.RequestId, reply.Usage);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            try
            {
                var output = JsonSerializer.Deserialize<JsonElement>(job.PendingReply);
                return EditProposal.Merge(scene, job.BaseRevision, Guid.NewGuid(), targets, output);
            }
            catch (Exception error) when (error is JsonException or StudioException)
            {
                job.PendingReply = null;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        throw new StudioException(422, "AI_OUTPUT_INVALID");
    }
}
