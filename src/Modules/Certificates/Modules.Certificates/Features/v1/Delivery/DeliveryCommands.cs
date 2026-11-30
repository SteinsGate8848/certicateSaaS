using System.Text.Json;
using FSH.Framework.Core.Context;
using FSH.Framework.Jobs.Services;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1.Batches;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed class DeliveryCommands(CertificatesDbContext db, ICurrentUser actor, IConfiguration config, SandboxCheckout checkout, CreemTestPayments creem,
    IJobService queue, ILogger<DeliveryCommands> logger) : ICommandHandler<PreviewCommand, JobRef>, ICommandHandler<QuoteCommand, QuoteDto>,
    ICommandHandler<OrderCommand, OrderDto>, ICommandHandler<ExportCommand, JobRef>
{
    /// <summary>Freezes the requested samples under the current validation and returns their polling reference.</summary>
    public async ValueTask<JobRef> Handle(PreviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return await WriteAsync(command.BatchId, command.Key, "preview", command.Request, async (batch, op, ct) =>
        {
            RequireValidation(batch, command.Request.ValidationId);
            var snapshot = await DeliverySnapshot.LoadAsync(db, batch, command.Request.ValidationId, ct).ConfigureAwait(false);
            op.RowGroupsJson = Encode(snapshot.Samples(command.Request));
            batch.ActiveJobIds = [.. batch.ActiveJobIds, op.Id];
            return Reference(op.Id, "preview");
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Freezes ready rows, already delivered rows, price and expiry against the selected validation and preview.</summary>
    public async ValueTask<QuoteDto> Handle(QuoteCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return await WriteAsync(command.BatchId, command.Key, "quote", command.Request, async (batch, op, ct) =>
        {
            var input = command.Request;
            RequireValidation(batch, input.ValidationId);
            if (batch.PreviewId != input.PreviewId)
            {
                throw new StudioException(409, "PREVIEW_STALE");
            }
            string? previewInput = await db.RosterOperations.Where(o => o.Id == input.PreviewId && o.BatchId == batch.Id && o.Kind == "preview" && o.Status == "succeeded")
                .Select(o => o.RequestJson).SingleOrDefaultAsync(ct).ConfigureAwait(false);
            if (previewInput is null || DeliverySnapshot.Read<PreviewRequest>(previewInput).ValidationId != input.ValidationId)
            {
                throw new StudioException(409, "PREVIEW_STALE");
            }
            var snapshot = await DeliverySnapshot.LoadAsync(db, batch, input.ValidationId, ct).ConfigureAwait(false);
            var selected = snapshot.Select(input.Selection.RowIds, false);
            var delivered = await ChargedAsync(batch.Id, selected, ct).ConfigureAwait(false);
            int[] billable = selected.Except(delivered).ToArray();
            int unit = config.GetValue<int>("CertificateDelivery:UnitAmountMinor");
            string? productId = null;
            string? currency = config["CertificateDelivery:Currency"];
            if (config["CertificateDelivery:Provider"] == "CreemTest")
            {
                (productId, unit, currency) = await creem.PriceAsync(ct).ConfigureAwait(false);
            }
            if (unit < 1 || currency is not { Length: 3 })
            {
                throw new StudioException(503, "PRICING_UNAVAILABLE");
            }
            op.RowGroupsJson = Encode(new QuoteRows(selected, billable, productId));
            return new QuoteDto(op.Id, input.ValidationId, input.PreviewId, selected.Length, billable.Length, unit,
                checked(unit * billable.Length), currency, DateTime.UtcNow.AddMinutes(30));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Signs a valid quote once, reserves its rows under a batch lock and immediately starts a free export.</summary>
    public async ValueTask<OrderDto> Handle(OrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var result = await WriteAsync(command.BatchId, command.Key, "orderRequest", command.Request, async (batch, op, ct) =>
        {
            Guid quoteId = command.Request.QuoteId;
            var existing = await db.Orders.SingleOrDefaultAsync(o => o.QuoteId == quoteId && o.BatchId == batch.Id, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                return existing.Id;
            }
            var receipt = await db.RosterOperations.SingleOrDefaultAsync(o => o.BatchId == batch.Id && o.Id == quoteId && o.Kind == "quote", ct)
                .ConfigureAwait(false) ?? throw new StudioException(404, "QUOTE_NOT_FOUND");
            var quote = DeliverySnapshot.Read<QuoteDto>(receipt.ResultJson!);
            RequireValidation(batch, quote.ValidationId);
            if (quote.ExpiresAt <= DateTime.UtcNow || quote.PreviewId != batch.PreviewId)
            {
                throw new StudioException(409, "QUOTE_STALE");
            }
            var rows = DeliverySnapshot.Read<QuoteRows>(receipt.RowGroupsJson!);
            Guid? overlap = await (from line in db.OrderLines join active in db.Orders on line.OrderId equals active.Id
                where active.BatchId == batch.Id && (active.Status == "awaitingPayment" || active.Status == "authorized" || active.Status == "refundPending") && rows.Selected.Contains(line.Number)
                select (Guid?)active.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (overlap.HasValue)
            {
                throw new StudioException(409, "ORDER_ROWS_LOCKED", orderId: overlap);
            }
            var charged = await ChargedAsync(batch.Id, rows.Selected, ct).ConfigureAwait(false);
            if (!rows.Selected.Except(charged).ToHashSet().SetEquals(rows.Billable))
            {
                throw new StudioException(409, "QUOTE_STALE");
            }
            if (quote.TotalAmountMinor > 0 && rows.CreemProductId is null)
            {
                checkout.RequireEnabled();
            }
            var order = new CertificateOrder { BatchId = batch.Id, QuoteId = quoteId, ValidationId = quote.ValidationId,
                RequestedBy = op.RequestedBy, Currency = quote.Currency, QuotedAmountMinor = quote.TotalAmountMinor,
                CreemProductId = rows.CreemProductId, UnitAmountMinor = quote.UnitAmountMinor, DeadlineUtc = quote.ExpiresAt };
            order.Record("orderCreated", "api");
            db.Orders.Add(order);
            var billable = rows.Billable.ToHashSet();
            db.OrderLines.AddRange(rows.Selected.Select(n => new CertificateOrderLine { BatchId = batch.Id, OrderId = order.Id,
                Number = n, Billable = billable.Contains(n) }));
            batch.LockedOrderId = order.Id;
            batch.OrderId = order.Id;
            if (quote.TotalAmountMinor == 0)
            {
                Authorize(db, batch, order);
            }
            return order.Id;
        }, cancellationToken).ConfigureAwait(false);
        var order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == result, cancellationToken).ConfigureAwait(false);
        if (order.CreemProductId is not null && order.Status == "awaitingPayment")
        {
            order = await creem.SynchronizeAsync(db, order, actor.GetTenant()!, cancellationToken).ConfigureAwait(false);
        }
        return checkout.Describe(order, actor.GetTenant()!);
    }

    /// <summary>Returns the original export or schedules one retry of the latest eligible failed attempt on this order.</summary>
    public async ValueTask<JobRef> Handle(ExportCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return await WriteAsync(command.BatchId, command.Key, "exportRequest", command.Request, async (batch, _, ct) =>
        {
            var order = await db.Orders.SingleOrDefaultAsync(o => o.BatchId == batch.Id && o.Id == command.Request.OrderId, ct).ConfigureAwait(false)
                ?? throw new StudioException(404, "ORDER_NOT_FOUND");
            if (!order.LatestJobId.HasValue)
            {
                throw new StudioException(409, "ORDER_NOT_AUTHORIZED");
            }
            if (command.Request.RetryOfJobId is Guid prior)
            {
                var previous = await db.RosterOperations.SingleOrDefaultAsync(o => o.Id == prior && o.BatchId == batch.Id && o.Kind == "export", ct).ConfigureAwait(false);
                if (previous is null || DeliverySnapshot.Read<ExportRequest>(previous.RequestJson).OrderId != order.Id)
                {
                    throw new StudioException(409, "INVALID_EXPORT_RETRY");
                }
                if (order.LatestJobId == prior)
                {
                    if (!CanRetryExport(order, previous, DateTime.UtcNow))
                    {
                        throw new StudioException(409, "INVALID_EXPORT_RETRY");
                    }
                    StartExport(db, batch, order, prior);
                }
                else
                {
                    var latest = await db.RosterOperations.SingleAsync(o => o.Id == order.LatestJobId, ct).ConfigureAwait(false);
                    if (DeliverySnapshot.Read<ExportRequest>(latest.RequestJson).RetryOfJobId != prior)
                    {
                        throw new StudioException(409, "INVALID_EXPORT_RETRY");
                    }
                }
            }
            return Reference(order.LatestJobId.Value, "export");
        }, cancellationToken).ConfigureAwait(false);
    }

    internal const int MaxAttempts = 3;

    /// <summary>Checks the latest failed export against the retry window. A settled archive can be rebuilt from existing PDFs.</summary>
    internal static bool CanRetryExport(CertificateOrder order, CertificateRosterOperation job, DateTime now)
    {
        if (order.LatestJobId != job.Id || job.Kind != "export" || job.Status is not ("partiallySucceeded" or "failed"))
        {
            return false;
        }
        if (order.SettledAmountMinor.HasValue)
        {
            return job.ErrorCode == "ZIP_FAILED";
        }
        if (job.ErrorCode != "ZIP_FAILED" && job.ResultJson is string result)
        {
            // Historical exports recorded all artifact failures under the technical delivery code.
            using var summary = JsonDocument.Parse(result);
            if (summary.RootElement.TryGetProperty("retryableFailed", out var count) && count.GetInt32() == 0)
            {
                return false;
            }
        }
        return order.Status == "authorized" && order.Attempts < MaxAttempts && order.DeadlineUtc > now;
    }

    /// <summary>Records server authorization and the first outbox job together so a closed browser cannot lose delivery.</summary>
    internal static void Authorize(CertificatesDbContext db, CertificateBatch batch, CertificateOrder order, string source = "pricing")
    {
        order.Status = "authorized";
        order.Record(order.QuotedAmountMinor == 0 ? "freeOrderAuthorized" : "paymentConfirmed", source,
            reference: order.CreemTransactionId ?? order.PaymentEventId?.ToString());
        order.DeadlineUtc = DateTime.UtcNow.AddHours(24);
        StartExport(db, batch, order, null);
    }

    /// <summary>Creates a recoverable export pointing to the frozen order and advances batch recovery pointers.</summary>
    internal static void StartExport(CertificatesDbContext db, CertificateBatch batch, CertificateOrder order, Guid? previous, string source = "worker")
    {
        var job = new CertificateRosterOperation { BatchId = batch.Id, ImportId = batch.ImportId!.Value, RequestedBy = order.RequestedBy,
            Kind = "export", Key = Guid.NewGuid().ToString("N"), RequestHash = string.Empty, ExpectedRevision = batch.DataRevision,
            RequestJson = Encode(new ExportRequest(order.Id, previous)) };
        db.RosterOperations.Add(job);
        order.LatestJobId = job.Id;
        order.Attempts++;
        order.Record(previous.HasValue ? "exportRetryQueued" : "exportQueued", source, job.Id);
        batch.LatestExportJobId = job.Id;
        batch.LatestExportOrderId = order.Id;
        batch.ActiveJobIds = [.. batch.ActiveJobIds, job.Id];
    }

    /// <summary>Serializes tenant replay keys and batch writes; returns the stored receipt on identical retries.</summary>
    private async Task<T> WriteAsync<T>(Guid id, string key, string kind, object request,
        Func<CertificateBatch, CertificateRosterOperation, CancellationToken, Task<T>> apply, CancellationToken ct)
    {
        string tenant = actor.GetTenant() ?? throw new StudioException(404, "BATCH_NOT_FOUND");
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        string reservation = tenant + ":" + key;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({reservation}, 73195))", ct).ConfigureAwait(false);
        var batch = await db.LockBatchAsync(id, ct).ConfigureAwait(false);
        var prior = await db.RosterOperations.SingleOrDefaultAsync(o => o.Key == key, ct).ConfigureAwait(false);
        string hash = RosterReview.Fingerprint(new { id, kind, request });
        if (prior is not null)
        {
            if (prior.RequestHash != hash || prior.Kind != kind)
            {
                throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
            }
            return DeliverySnapshot.Read<T>(prior.ReceiptJson!);
        }
        var op = new CertificateRosterOperation { BatchId = id, ImportId = batch.ImportId ?? throw new StudioException(409, "VALIDATION_STALE"),
            Kind = kind, Key = key, RequestedBy = actor.GetUserId(), ExpectedRevision = batch.DataRevision, RequestHash = hash, RequestJson = Encode(request) };
        var result = await apply(batch, op, ct).ConfigureAwait(false);
        op.ReceiptJson = Encode(result);
        if (kind != "preview")
        {
            op.Status = "succeeded";
            op.ResultJson = op.ReceiptJson;
        }
        db.RosterOperations.Add(op);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        Guid? job = kind switch { "preview" => op.Id, "orderRequest" or "exportRequest" => batch.LatestExportJobId, _ => null };
        if (job.HasValue)
        {
            Enqueue(queue, logger, tenant, job.Value);
        }
        return result;
    }

    /// <summary>Dispatches a committed job; periodic recovery picks it up if the queue is unavailable.</summary>
    internal static void Enqueue(IJobService queue, ILogger logger, string tenant, Guid id)
    {
        try
        {
            queue.Enqueue<DeliveryWorker>(w => w.RunAsync(tenant, id, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Delivery job {JobId} awaits scheduled dispatch", id);
        }
    }

    /// <summary>Finds the first already delivered and charged version of the selected logical rows.</summary>
    private Task<List<int>> ChargedAsync(Guid batch, int[] numbers, CancellationToken ct) =>
        db.OrderLines.Where(l => l.BatchId == batch && numbers.Contains(l.Number) && l.Billable && l.PdfFileId != null)
            .Select(l => l.Number).ToListAsync(ct);

    /// <summary>Rejects stale references before a new customer selection is frozen.</summary>
    private static void RequireValidation(CertificateBatch batch, Guid id)
    {
        if (batch.ValidationId != id)
        {
            throw new StudioException(409, "VALIDATION_STALE", revision: batch.DataRevision);
        }
    }

    /// <summary>Serializes an internal immutable receipt or checkpoint using the same options as the HTTP contract.</summary>
    internal static string Encode<T>(T value) => JsonSerializer.Serialize(value, RosterReview.Json);

    /// <summary>Returns the stable polling address data for an admitted job.</summary>
    private static JobRef Reference(Guid id, string kind) => new(id, kind, "queued", 1000);
}
