using System.Linq.Expressions;
using System.Text.Json;
using Finbuckle.MultiTenant.Abstractions;
using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Mediator;
using FSH.Modules.Certificates.Features.v1.Delivery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Operations;

public sealed class RetryCertificateOperationValidator : AbstractValidator<RetryCertificateOperation>
{
    /// <summary>Requires a source job and a bounded explanation before reserving a retry.</summary>
    public RetryCertificateOperationValidator()
    {
        RuleFor(x => x.JobId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Key).MaximumLength(128);
    }
}

public sealed class CertificateOperations(ICurrentUser actor, IMultiTenantStore<AppTenantInfo> tenants,
    IServiceScopeFactory scopes, IJobService queue, ILogger<CertificateOperations> logger) :
    IQueryHandler<SearchCertificateOperations, OperationsResult>, ICommandHandler<RetryCertificateOperation, JobRef>
{
    private sealed record RetryReceipt(Guid OperatorId, string Reason, string RequestKey, DateTime AtUtc, JobRef Job);

    // Exclude row-level validation details, operator reasons and the original roster from read-only search results.
    private static readonly Expression<Func<CertificateRosterOperation, CertificateRosterOperation>> JobSummary = job => new()
    {
        Id = job.Id, BatchId = job.BatchId, Kind = job.Kind, Status = job.Status, ErrorCode = job.ErrorCode,
        ResultJson = job.Kind == "export" ? job.ResultJson : null,
        RequestJson = job.Kind == "export" ? job.RequestJson : "{}"
    };

    /// <summary>Finds an exact job or order in tenant-scoped databases after checking the platform identity.</summary>
    public async ValueTask<OperationsResult> Handle(SearchCertificateOperations query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        RequirePlatform();
        if (query.JobId.HasValue == query.OrderId.HasValue || query.JobId == Guid.Empty || query.OrderId == Guid.Empty)
        {
            throw new StudioException(400, "OPS_EXACT_ID_REQUIRED");
        }
        foreach (var tenant in await tenants.GetAllAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = scopes.CreateScope();
            var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
            var items = await LookupAsync(db, tenant, query, cancellationToken).ConfigureAwait(false);
            if (items.Count > 0)
            {
                return new(items);
            }
        }
        return new([]);
    }

    /// <summary>Locks the source batch, checks eligibility again and records the actor, reason and child job atomically.</summary>
    public async ValueTask<JobRef> Handle(RetryCertificateOperation command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        RequirePlatform();
        Guid operatorId = actor.GetUserId();
        string reason = command.Reason.Trim();
        foreach (var tenant in await tenants.GetAllAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = scopes.CreateScope();
            var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
            var source = await db.RosterOperations.AsNoTracking().Where(j => j.Id == command.JobId)
                .Select(j => new { j.BatchId, j.Kind }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (source is null)
            {
                if (await db.EditJobs.AnyAsync(j => j.Id == command.JobId, cancellationToken).ConfigureAwait(false) ||
                    await db.Imports.AnyAsync(j => j.JobId == command.JobId, cancellationToken).ConfigureAwait(false))
                {
                    throw new StudioException(409, "INVALID_EXPORT_RETRY");
                }
                continue;
            }
            if (source.Kind != "export" || !tenant.IsActive)
            {
                throw new StudioException(409, "INVALID_EXPORT_RETRY");
            }

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var batch = await db.LockBatchAsync(source.BatchId, cancellationToken).ConfigureAwait(false);
            var job = await db.RosterOperations.SingleAsync(j => j.Id == command.JobId, cancellationToken).ConfigureAwait(false);
            string key = command.Key ?? string.Empty;
            if (job.ReceiptJson is not null)
            {
                var prior = DeliverySnapshot.Read<RetryReceipt>(job.ReceiptJson);
                if (prior.OperatorId != operatorId || prior.Reason != reason || prior.RequestKey != key)
                {
                    throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
                }
                return prior.Job;
            }
            Guid orderId = DeliverySnapshot.Read<ExportRequest>(job.RequestJson).OrderId;
            var order = await db.Orders.SingleAsync(x => x.Id == orderId && x.BatchId == batch.Id, cancellationToken).ConfigureAwait(false);
            if (!DeliveryCommands.CanRetryExport(order, job, DateTime.UtcNow))
            {
                throw new StudioException(409, "INVALID_EXPORT_RETRY");
            }
            // The child keeps the order owner's Files identity. Only the operator receipt carries the platform identity.
            DeliveryCommands.StartExport(db, batch, order, job.Id, "platformOperations");
            var child = new JobRef(order.LatestJobId!.Value, "export", "queued", 1000);
            job.ReceiptJson = DeliveryCommands.Encode(new RetryReceipt(operatorId, reason, key, DateTime.UtcNow, child));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Operator {OperatorId} retried certificate job {SourceJobId} as {JobId} on order {OrderId} in tenant {TenantId}",
                    operatorId, job.Id, child.JobId, order.Id, tenant.Id);
            }
            DeliveryCommands.Enqueue(queue, logger, tenant.Id, child.JobId);
            return child;
        }
        throw new StudioException(404, "JOB_NOT_FOUND");
    }

    /// <summary>Rejects tenant identities even if a role was previously assigned a platform permission.</summary>
    private void RequirePlatform()
    {
        if (actor.GetTenant() != MultitenancyConstants.Root.Id || actor.GetUserId() == Guid.Empty)
        {
            throw new StudioException(403, "OPS_PLATFORM_REQUIRED");
        }
    }

    /// <summary>Projects only operational fields. Order searches include prior export attempts and orders still awaiting payment.</summary>
    private static async Task<List<OperationsItem>> LookupAsync(CertificatesDbContext db, AppTenantInfo tenant,
        SearchCertificateOperations query, CancellationToken ct)
    {
        if (query.OrderId is Guid orderId)
        {
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId, ct).ConfigureAwait(false);
            if (order is null)
            {
                return [];
            }
            string filter = DeliveryCommands.Encode(new { orderId });
            var jobs = await db.RosterOperations.AsNoTracking().Where(j => j.BatchId == order.BatchId && j.Kind == "export" &&
                EF.Functions.JsonContains(j.RequestJson, filter)).OrderByDescending(j => j.Id).Select(JobSummary).ToListAsync(ct).ConfigureAwait(false);
            return jobs.Count == 0 ? [ExportItem(tenant, order, null)] : jobs.Select(j => ExportItem(tenant, order, j)).ToList();
        }

        var roster = await db.RosterOperations.AsNoTracking().Where(j => j.Id == query.JobId &&
            (j.Kind == "export" || j.Kind == "preview" || j.Kind == "validate")).Select(JobSummary).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (roster is not null)
        {
            if (roster.Kind != "export")
            {
                return [new(tenant.Id, roster.Id, roster.Kind, roster.Status, ErrorCode: roster.ErrorCode)];
            }
            Guid id = DeliverySnapshot.Read<ExportRequest>(roster.RequestJson).OrderId;
            var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == id && x.BatchId == roster.BatchId, ct).ConfigureAwait(false);
            return [ExportItem(tenant, order, roster)];
        }
        var import = await db.Imports.AsNoTracking().Where(j => j.JobId == query.JobId)
            .Select(j => new { j.JobId, j.Status, j.RecordCount, j.ErrorCode }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (import is not null)
        {
            return [new(tenant.Id, import.JobId, "import", import.Status, import.Status == "succeeded" ? import.RecordCount : null, ErrorCode: import.ErrorCode)];
        }
        var edit = await db.EditJobs.AsNoTracking().Where(j => j.Id == query.JobId)
            .Select(j => new { j.Id, j.Status, j.ErrorJson, j.Provider, j.ModelId, j.ActualModel, j.PromptVersion, j.TokenUsage })
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (edit is null)
        {
            return [];
        }
        string? error = edit.ErrorJson is null ? null : JsonSerializer.Deserialize<JobError>(edit.ErrorJson)?.Code;
        return [new(tenant.Id, edit.Id, "aiEdit", edit.Status, ErrorCode: error,
            Ai: CertificateAiDiagnostics.Read(edit.Provider, edit.ActualModel ?? edit.ModelId, edit.PromptVersion, edit.TokenUsage))];
    }

    /// <summary>Returns result counts for this attempt and gross, net and adjustment amounts for its original order.</summary>
    private static OperationsItem ExportItem(AppTenantInfo tenant, CertificateOrder order, CertificateRosterOperation? job)
    {
        int? succeeded = null;
        int? failed = null;
        if (job?.ResultJson is string result)
        {
            using var counts = JsonDocument.Parse(result);
            succeeded = counts.RootElement.GetProperty("succeeded").GetInt32();
            failed = counts.RootElement.GetProperty("failed").GetInt32();
        }
        return new(tenant.Id, job?.Id, job?.Kind ?? "order", job?.Status ?? order.Status, succeeded, failed,
            job?.ErrorCode ?? (failed > 0 ? "PDF_DELIVERY_FAILED" : null),
            tenant.IsActive && job is not null && DeliveryCommands.CanRetryExport(order, job, DateTime.UtcNow),
            order.Id, order.Status, order.Currency, order.QuotedAmountMinor, order.SettledAmountMinor, order.QuotedAmountMinor - order.SettledAmountMinor);
    }
}
