using System.IO.Compression;
using System.Security.Claims;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Context;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed partial class DeliveryWorker(IServiceScopeFactory scopes, IMultiTenantStore<AppTenantInfo> tenants, ILogger<DeliveryWorker> logger)
{
    /// <summary>Restores the originating tenant and actor. A database session lock excludes duplicate workers and releases on disconnect.</summary>
    public async Task RunAsync(string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenants.GetAsync(tenantId).ConfigureAwait(false);
        if (tenant is null)
        {
            return;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool acquired = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(hashtextextended({jobId.ToString()}, 9811)) AS \"Value\"")
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            if (!acquired)
            {
                return;
            }
            try
            {
                var job = await db.RosterOperations.SingleOrDefaultAsync(o => o.Id == jobId && (o.Kind == "preview" || o.Kind == "export") &&
                    (o.Status == "queued" || o.Status == "running"), cancellationToken).ConfigureAwait(false);
                if (job is null)
                {
                    return;
                }
                var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, job.RequestedBy.ToString()),
                    new Claim(CustomClaims.Tenant, tenantId)], "CertificateJob");
                scope.ServiceProvider.GetRequiredService<ICurrentUserInitializer>().SetCurrentUser(new ClaimsPrincipal(identity));
                var files = scope.ServiceProvider.GetRequiredService<DeliveryFiles>();
                scope.ServiceProvider.GetRequiredService<DeliveryFilePolicy>().WorkerBatch = job.BatchId;
                if (job.Kind == "export")
                {
                    await using var claim = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                    var lockedBatch = await db.LockBatchAsync(job.BatchId, cancellationToken).ConfigureAwait(false);
                    var request = DeliverySnapshot.Read<ExportRequest>(job.RequestJson);
                    var order = await db.Orders.SingleAsync(o => o.Id == request.OrderId, cancellationToken).ConfigureAwait(false);
                    order.Record(job.Status == "queued" ? "exportStarted" : "exportResumed", "worker", job.Id);
                    job.Status = "running";
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    await claim.CommitAsync(cancellationToken).ConfigureAwait(false);
                    db.Entry(order).State = EntityState.Detached;
                    // A later publication reads the current batch under a fresh row lock.
                    db.Entry(lockedBatch).State = EntityState.Detached;
                }
                else
                {
                    job.Status = "running";
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                var batch = await db.Batches.AsNoTracking().SingleAsync(b => b.Id == job.BatchId, cancellationToken).ConfigureAwait(false);
                if (job.Kind == "preview")
                {
                    await PreviewAsync(db, batch, job, files, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ExportAsync(db, tenant, batch, job, files, cancellationToken).ConfigureAwait(false);
                }
                if (logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("Certificate {Kind} job {JobId} for batch {BatchId} finished {Status}", job.Kind, job.Id, job.BatchId, job.Status);
                }
            }
            finally
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({jobId.ToString()}, 9811))", CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Reconciles a single committed provider order in its tenant; a slow channel cannot block the periodic dispatcher.</summary>
    public async Task ReconcilePaymentAsync(string tenantId, Guid orderId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenants.GetAsync(tenantId).ConfigureAwait(false);
        if (tenant is null)
        {
            return;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId && o.CreemProductId != null &&
            (o.Status == "awaitingPayment" || o.Status == "refundPending"), cancellationToken).ConfigureAwait(false);
        if (order is not null)
        {
            await scope.ServiceProvider.GetRequiredService<CreemTestPayments>().SynchronizeAsync(db, order, tenantId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Publishes all watermarked samples atomically and updates B2 only while the validation is current.</summary>
    private static async Task PreviewAsync(CertificatesDbContext db, CertificateBatch batch, CertificateRosterOperation job, DeliveryFiles files, CancellationToken ct)
    {
        var request = DeliverySnapshot.Read<PreviewRequest>(job.RequestJson);
        var selected = DeliverySnapshot.Read<SampleRow[]>(job.RowGroupsJson!);
        var samples = job.OverridesJson is null ? [] : DeliverySnapshot.Read<List<PreviewSample>>(job.OverridesJson);
        job.TotalRows = selected.Length;
        try
        {
            var snapshot = await DeliverySnapshot.LoadAsync(db, batch, request.ValidationId, ct).ConfigureAwait(false);
            var images = await ImagesAsync(snapshot, files, ct).ConfigureAwait(false);
            foreach (var row in selected.Skip(samples.Count))
            {
                using var pdf = new MemoryStream(CertificatePdf.Render(snapshot.Scene, snapshot.Values(row.Number), images, true));
                Guid id = await files.SaveAsync(batch.Id, $"preview-r{row.Number}.pdf", pdf, _ => Task.CompletedTask, ct).ConfigureAwait(false);
                samples.Add(new("r" + row.Number, row.Reason, id));
                job.CompletedRows = samples.Count;
                job.OverridesJson = DeliveryCommands.Encode(samples);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsArtifactFailure(ex, ct))
        {
            job.ErrorCode = "PREVIEW_RENDER_FAILED";
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var current = await db.LockBatchAsync(batch.Id, ct).ConfigureAwait(false);
        if (current.ValidationId != request.ValidationId)
        {
            job.ErrorCode = "VALIDATION_STALE";
        }
        job.Status = job.ErrorCode is null ? "succeeded" : "failed";
        if (job.ErrorCode is null)
        {
            job.PublishedFileIds = samples.Select(s => s.WatermarkedPdfFileId).ToArray();
            job.ResultJson = DeliveryCommands.Encode(new { previewId = job.Id, validationId = request.ValidationId, samples });
            current.PreviewId = job.Id;
        }
        current.ActiveJobIds = current.ActiveJobIds.Where(id => id != job.Id).ToArray();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Resumes private row files, records each completed attempt, then builds a ZIP from every successful version of this order.</summary>
    private async Task ExportAsync(CertificatesDbContext db, AppTenantInfo tenant, CertificateBatch batch, CertificateRosterOperation job, DeliveryFiles files, CancellationToken ct)
    {
        var request = DeliverySnapshot.Read<ExportRequest>(job.RequestJson);
        var order = await db.Orders.SingleAsync(o => o.Id == request.OrderId && o.BatchId == batch.Id, ct).ConfigureAwait(false);
        var lines = await db.OrderLines.Where(l => l.OrderId == order.Id).OrderBy(l => l.Number).ToListAsync(ct).ConfigureAwait(false);
        var snapshot = await DeliverySnapshot.LoadAsync(db, batch, order.ValidationId, ct).ConfigureAwait(false);
        Dictionary<Guid, byte[]>? images = null;
        job.TotalRows = lines.Count;
        job.CompletedRows = lines.Count(l => l.PdfFileId.HasValue || l.LastAttemptId == job.Id || l.ErrorCode is not (null or "PDF_DELIVERY_FAILED"));
        foreach (var line in lines.Where(l => !l.PdfFileId.HasValue && l.LastAttemptId != job.Id &&
            l.ErrorCode is null or "PDF_DELIVERY_FAILED" && !order.SettledAmountMinor.HasValue))
        {
            try
            {
                // Each row owns its Files unit of work. A rejected save cannot poison later rows' EF change trackers.
                using var rowScope = scopes.CreateScope();
                CertificatesDbContext.ResolveDatabase(rowScope, tenant);
                var rowIdentity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, job.RequestedBy.ToString()),
                    new Claim(CustomClaims.Tenant, tenant.Id)], "CertificateJob");
                rowScope.ServiceProvider.GetRequiredService<ICurrentUserInitializer>().SetCurrentUser(new ClaimsPrincipal(rowIdentity));
                var rowFiles = rowScope.ServiceProvider.GetRequiredService<DeliveryFiles>();
                if (line.ReservedFileId is Guid existing && await rowFiles.ResumeAsync(batch.Id, existing, ct).ConfigureAwait(false))
                {
                    line.PdfFileId = existing;
                }
                else
                {
                    images ??= await ImagesAsync(snapshot, files, ct).ConfigureAwait(false);
                    using var pdf = new MemoryStream(CertificatePdf.Render(snapshot.Scene, snapshot.Values(line.Number), images, false));
                    line.PdfFileId = await rowFiles.SaveAsync(batch.Id, $"{order.Id:N}-r{line.Number}.pdf", pdf, id =>
                    {
                        line.ReservedFileId = id;
                        return db.SaveChangesAsync(ct);
                    }, ct).ConfigureAwait(false);
                }
                line.ErrorCode = null;
            }
            catch (Exception ex) when (IsArtifactFailure(ex, ct))
            {
                // Invalid frozen content needs a correction. Technical storage failures can resume against the same order.
                line.ErrorCode = ex is StudioException { Status: 422 } problem ? problem.Code : "PDF_DELIVERY_FAILED";
                LogRowFailure(logger, order.Id, line.Number, ex.GetType().Name);
            }
            line.LastAttemptId = job.Id;
            job.CompletedRows++;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        var success = lines.Where(l => l.PdfFileId.HasValue).ToList();
        Guid? zip = null;
        if (success.Count > 0)
        {
            try
            {
                zip = await ArchiveAsync(files, batch.Id, order.Id, success, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsArtifactFailure(ex, ct))
            {
                job.ErrorCode = "ZIP_FAILED";
                LogArchiveFailure(logger, order.Id, ex.GetType().Name);
            }
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var current = await db.LockBatchAsync(batch.Id, ct).ConfigureAwait(false);
        int failed = lines.Count - success.Count;
        job.PublishedFileIds = zip.HasValue ? [zip.Value] : [];
        int retryableFailed = lines.Count(l => l.ErrorCode == "PDF_DELIVERY_FAILED");
        if (failed > 0 && retryableFailed == 0 && job.ErrorCode is null)
        {
            job.ErrorCode = lines.FirstOrDefault(l => l.ErrorCode is not null)?.ErrorCode;
        }
        job.ResultJson = DeliveryCommands.Encode(new { orderId = order.Id, succeeded = success.Count, failed, retryableFailed, zipFileId = zip });
        job.Status = (failed, zip.HasValue, success.Count) switch { (0, true, _) => "succeeded", (_, _, > 0) => "partiallySucceeded", _ => "failed" };
        order.Record(job.Status, "export", job.Id);
        current.HasIssuedCertificates |= success.Count > 0;
        current.ActiveJobIds = current.ActiveJobIds.Where(id => id != job.Id).ToArray();
        if (!order.SettledAmountMinor.HasValue && (retryableFailed == 0 || order.Attempts >= DeliveryCommands.MaxAttempts || order.DeadlineUtc <= DateTime.UtcNow))
        {
            Settle(order, success.Count(l => l.Billable));
            if (order.Status == "settled")
            {
                await UnlockAsync(db, current, order.Id, ct).ConfigureAwait(false);
            }
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // Exception messages from signed HTTP requests may carry private storage capabilities.
    [LoggerMessage(Level = LogLevel.Warning, Message = "PDF delivery failed for order {OrderId} row {RowNumber} with {FailureType}")]
    private static partial void LogRowFailure(ILogger logger, Guid orderId, int rowNumber, string failureType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Archive delivery failed for order {OrderId} with {FailureType}")]
    private static partial void LogArchiveFailure(ILogger logger, Guid orderId, string failureType);

    /// <summary>Streams the published single files into a temporary private archive, then publishes it under the same batch.</summary>
    private static async Task<Guid> ArchiveAsync(DeliveryFiles files, Guid batch, Guid order, List<CertificateOrderLine> lines, CancellationToken ct)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        await using var archive = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, true))
        {
            foreach (var line in lines)
            {
                await using var entry = await zip.CreateEntry($"r{line.Number}.pdf", CompressionLevel.NoCompression).OpenAsync(ct).ConfigureAwait(false);
                await files.CopyAsync(line.PdfFileId!.Value, entry, ct).ConfigureAwait(false);
            }
        }
        return await files.SaveAsync(batch, $"certificates-{order:N}.zip", archive, _ => Task.CompletedTask, ct).ConfigureAwait(false);
    }

    /// <summary>Reads each immutable scene image once per job through its tenant-authorized private download.</summary>
    private static async Task<Dictionary<Guid, byte[]>> ImagesAsync(DeliverySnapshot snapshot, DeliveryFiles files, CancellationToken ct)
    {
        var images = new Dictionary<Guid, byte[]>();
        foreach (var element in snapshot.Scene.GetProperty("elements").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "image"))
        {
            Guid id = element.GetProperty("fileAssetId").GetGuid();
            if (!images.ContainsKey(id))
            {
                using var buffer = new MemoryStream();
                await files.CopyAsync(id, buffer, ct).ConfigureAwait(false);
                images.Add(id, buffer.ToArray());
            }
        }
        return images;
    }

    /// <summary>Limits retryable file failures to rendering and storage operations; infrastructure and cancellation may resume the durable job.</summary>
    private static bool IsArtifactFailure(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return false;
        }
        return ex switch
        {
            HttpRequestException or IOException or OperationCanceledException or FSH.Framework.Core.Exceptions.CustomException or StudioException => true,
            DbUpdateException update => update.Entries.Count > 0 && update.Entries.All(entry =>
                entry.Metadata.ClrType.Namespace?.StartsWith("FSH.Modules.Files.", StringComparison.Ordinal) == true),
            _ => ex.GetType().Namespace?.StartsWith("QuestPDF.Drawing.Exceptions", StringComparison.Ordinal) == true
        };
    }

    /// <summary>Finds another live order that still prevents replacing this batch's roster.</summary>
    internal static async Task UnlockAsync(CertificatesDbContext db, CertificateBatch batch, Guid closed, CancellationToken ct)
    {
        batch.LockedOrderId = await db.Orders.Where(o => o.BatchId == batch.Id && o.Id != closed && (o.Status == "awaitingPayment" || o.Status == "authorized" || o.Status == "refundPending"))
            .OrderByDescending(o => o.Id).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Captures only delivered units. A direct-charge provider must confirm an actual refund before the difference is released.</summary>
    private static void Settle(CertificateOrder order, int delivered)
    {
        order.SettledAmountMinor = delivered * order.UnitAmountMinor;
        order.Status = order.CreemProductId is not null && order.QuotedAmountMinor > order.SettledAmountMinor ? "refundPending" : "settled";
        order.Record(order.Status, "settlement", order.LatestJobId);
    }

    /// <summary>Closes an expired unpaid order or captures only delivered billable rows after the retry deadline.</summary>
    internal static async Task ExpireAsync(CertificatesDbContext db, Guid id, Guid batchId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var batch = await db.LockBatchAsync(batchId, ct).ConfigureAwait(false);
        var order = await db.Orders.SingleAsync(o => o.Id == id, ct).ConfigureAwait(false);
        if (order.DeadlineUtc > DateTime.UtcNow || order.Status is not ("awaitingPayment" or "authorized") ||
            (order.LatestJobId.HasValue && batch.ActiveJobIds.Contains(order.LatestJobId.Value)))
        {
            return;
        }
        if (order.Status == "awaitingPayment")
        {
            if (order.ProviderReceipt is not null || order.CreemProductId is not null)
            {
                return;
            }
            order.Status = "expired";
            order.Record("checkoutExpired", "localSandbox");
        }
        else
        {
            int delivered = await db.OrderLines.CountAsync(l => l.OrderId == id && l.Billable && l.PdfFileId != null, ct)
                .ConfigureAwait(false);
            Settle(order, delivered);
        }
        if (order.Status != "refundPending")
        {
            await UnlockAsync(db, batch, id, ct).ConfigureAwait(false);
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
