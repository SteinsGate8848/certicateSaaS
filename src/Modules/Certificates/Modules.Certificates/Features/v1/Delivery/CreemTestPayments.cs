using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed class CreemTestPayments(HttpClient client, IConfiguration config, IHostEnvironment environment, IJobService queue,
    ILogger<CreemTestPayments> logger, IServiceScopeFactory scopes, IMultiTenantStore<AppTenantInfo> tenants)
{
    /// <summary>Gets the official test product price for a fixed, tax-inclusive one-time purchase and freezes it in E1.</summary>
    internal Task<(string Product, int UnitPrice, string Currency)> PriceAsync(CancellationToken ct) =>
        ReadPriceAsync(config["CREEM_TEST_PRODUCT_ID"], ct);

    /// <summary>Reads the chosen test product by ID, including a previously quoted product after a configuration change.</summary>
    private async Task<(string Product, int UnitPrice, string Currency)> ReadPriceAsync(string? id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new StudioException(503, "CREEM_PRODUCT_UNAVAILABLE");
        }
        var product = await SendAsync(HttpMethod.Get, "products?product_id=" + Uri.EscapeDataString(id), null, ct).ConfigureAwait(false);
        if (Text(product, "id") != id || Text(product, "mode") != "test" || Text(product, "billing_type") != "onetime" ||
            Text(product, "tax_mode") != "inclusive" || Text(product, "currency") is not { Length: 3 } currency ||
            !product.TryGetProperty("price", out var price) || !price.TryGetInt32(out int unit) || unit < 1)
        {
            throw new StudioException(503, "CREEM_PRODUCT_UNAVAILABLE");
        }
        return (id, unit, currency);
    }

    /// <summary>Stores the hosted checkout before exposing its address. Replays share the same order, product, units and merchant request ID.</summary>
    internal async Task<CertificateOrder> CheckoutAsync(CertificatesDbContext db, CertificateOrder original, string tenant, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await db.LockBatchAsync(original.BatchId, ct).ConfigureAwait(false);
        var order = await db.Orders.SingleAsync(o => o.Id == original.Id, ct).ConfigureAwait(false);
        await db.Entry(order).ReloadAsync(ct).ConfigureAwait(false);
        if (order.CreemCheckoutId is null && order.Status == "awaitingPayment" && order.CreemProductId is not null)
        {
            var price = await ReadPriceAsync(order.CreemProductId, ct).ConfigureAwait(false);
            if (price.UnitPrice != order.UnitAmountMinor || price.Currency != order.Currency)
            {
                order.Status = "expired";
                order.Record("providerPriceChanged", "creemTest");
                var batch = await db.Batches.SingleAsync(b => b.Id == order.BatchId, ct).ConfigureAwait(false);
                await DeliveryWorker.UnlockAsync(db, batch, order.Id, ct).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return order;
            }
            var body = new { product_id = order.CreemProductId, request_id = order.Id.ToString(), units = order.QuotedAmountMinor / order.UnitAmountMinor,
                success_url = config["FrontendOptions:DefaultOrigin"]!.TrimEnd('/') + "/batches/" + order.BatchId + "?orderId=" + order.Id,
                metadata = new { tenantId = tenant, batchId = order.BatchId, orderId = order.Id } };
            var data = await SendAsync(HttpMethod.Post, "checkouts", body, ct).ConfigureAwait(false);
            string? url = Text(data, "checkout_url");
            if (!MatchesReservation(data, order, tenant) || Text(data, "id") is not { Length: > 0 } id ||
                !Uri.TryCreate(url, UriKind.Absolute, out var link) || link.Scheme != Uri.UriSchemeHttps ||
                !(link.Host == "creem.io" || link.Host.EndsWith(".creem.io", StringComparison.OrdinalIgnoreCase)))
            {
                throw new StudioException(502, "CREEM_INVALID_RESPONSE");
            }
            order.Record("checkoutCreated", "creemTest", reference: id);
            order.LastProviderCheckUtc = DateTime.UtcNow;
            order.ProviderUnavailable = false;
            order.CreemCheckoutId = id;
            order.CreemCheckoutUrl = url;
            order.NextProviderCheckUtc = DateTime.UtcNow.AddMinutes(1);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return order;
    }

    /// <summary>Checks the test checkout against the submitted tenant, batch, order and quantity before exposing the hosted URL.</summary>
    internal static bool MatchesReservation(JsonElement checkout, CertificateOrder order, string tenant)
    {
        ArgumentNullException.ThrowIfNull(order);
        string orderId = order.Id.ToString();
        // Creem returns request_id on retrieval but may omit it on creation. The creation response echoes merchant metadata.
        if (Text(checkout, "mode") != "test" || !checkout.TryGetProperty("metadata", out var metadata) ||
            Text(metadata, "tenantId") != tenant || Text(metadata, "batchId") != order.BatchId.ToString() || Text(metadata, "orderId") != orderId ||
            (checkout.TryGetProperty("request_id", out _) && Text(checkout, "request_id") != orderId))
        {
            return false;
        }

        if (!checkout.TryGetProperty("product", out var product) || !checkout.TryGetProperty("units", out var units) || !units.TryGetInt32(out int count))
        {
            return false;
        }
        string? productId = product.ValueKind == JsonValueKind.String ? product.GetString() : Text(product, "id");
        return productId == order.CreemProductId && count > 0 && (long)count * order.UnitAmountMinor == order.QuotedAmountMinor;
    }

    /// <summary>Returns the last committed order during a provider outage and records a bounded-delay reconciliation attempt.</summary>
    internal async Task<CertificateOrder> SynchronizeAsync(CertificatesDbContext db, CertificateOrder original, string tenant, CancellationToken ct)
    {
        try
        {
            return await RefreshAsync(db, original, tenant, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is StudioException or HttpRequestException or OperationCanceledException or JsonException)
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.LockBatchAsync(original.BatchId, ct).ConfigureAwait(false);
            var order = await db.Orders.SingleAsync(o => o.Id == original.Id, ct).ConfigureAwait(false);
            if (order.Status is "awaitingPayment" or "refundPending")
            {
                string reason = error is StudioException problem ? problem.Code : "CREEM_TEST_UNAVAILABLE";
                if (!order.ProviderUnavailable)
                {
                    order.Record("providerCheckDeferred", "creemTest", reference: reason);
                }
                order.ProviderUnavailable = true;
                order.LastProviderCheckUtc = DateTime.UtcNow;
                order.NextProviderCheckUtc = DateTime.UtcNow.AddMinutes(1);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return order;
        }
    }

    /// <summary>Reconciles checkout or refund using an authenticated test API read. The browser supplies no payment status or amounts.</summary>
    internal async Task<CertificateOrder> RefreshAsync(CertificatesDbContext db, CertificateOrder original, string tenant, CancellationToken ct, string source = "creemTestLookup")
    {
        if (original.CreemCheckoutId is null)
        {
            return await CheckoutAsync(db, original, tenant, ct).ConfigureAwait(false);
        }
        bool refund = original.Status == "refundPending";
        string path = refund ? "transactions?transaction_id=" + Uri.EscapeDataString(original.CreemTransactionId!) :
            "checkouts?checkout_id=" + Uri.EscapeDataString(original.CreemCheckoutId);
        var data = await SendAsync(HttpMethod.Get, path, null, ct).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var batch = await db.LockBatchAsync(original.BatchId, ct).ConfigureAwait(false);
        var order = await db.Orders.SingleAsync(o => o.Id == original.Id, ct).ConfigureAwait(false);
        await db.Entry(order).ReloadAsync(ct).ConfigureAwait(false);
        bool start = false;
        if (order.ProviderUnavailable)
        {
            order.Record("providerReachable", "creemTest");
        }
        order.LastProviderCheckUtc = DateTime.UtcNow;
        order.ProviderUnavailable = false;
        order.NextProviderCheckUtc = DateTime.UtcNow.AddMinutes(1);
        if (refund && order.Status == "refundPending")
        {
            int refunded = ReadRefundedAmount(data, order);
            string? status = Text(data, "status");
            if (status is "refunded" or "partially_refunded" && refunded > 0 && refunded == order.QuotedAmountMinor - order.SettledAmountMinor)
            {
                order.Status = "settled";
                order.Record("refundConfirmed", "creemTest", reference: order.CreemTransactionId);
                await DeliveryWorker.UnlockAsync(db, batch, order.Id, ct).ConfigureAwait(false);
            }
            else if (status == "paid" && refunded == 0 && order.SettledAmountMinor == 0 && order.ProviderReceipt is null)
            {
                // The refund endpoint returns the entire remaining charge. Keep partial adjustments pending until the exact amount is confirmed.
                var receipt = await SendAsync(HttpMethod.Post, "refunds", new { transaction_id = order.CreemTransactionId }, ct).ConfigureAwait(false);
                order.ProviderReceipt = Text(receipt, "id") ?? order.CreemTransactionId;
                order.Record("refundRequested", "creemTest", reference: order.CreemTransactionId);
            }
        }
        else if (!refund && order.Status == "awaitingPayment" && Text(data, "status") == "completed")
        {
            order.CreemTransactionId = PaidTransaction(data, order);
            DeliveryCommands.Authorize(db, batch, order, source);
            start = true;
        }
        else if (order.Status == "awaitingPayment" && Text(data, "status") == "expired" && Text(data, "mode") == "test" &&
            Text(data, "id") == order.CreemCheckoutId && Text(data, "request_id") == order.Id.ToString())
        {
            order.Status = "expired";
            order.Record("checkoutExpired", "creemTest", reference: order.CreemCheckoutId);
            await DeliveryWorker.UnlockAsync(db, batch, order.Id, ct).ConfigureAwait(false);
        }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        if (start)
        {
            DeliveryCommands.Enqueue(queue, logger, tenant, order.LatestJobId!.Value);
        }
        return order;
    }

    /// <summary>Reads refunded minor units from the order's test transaction. Creem returns null before the first refund.</summary>
    internal static int ReadRefundedAmount(JsonElement transaction, CertificateOrder order)
    {
        if (Text(transaction, "mode") != "test" || Text(transaction, "id") != order.CreemTransactionId ||
            Text(transaction, "currency") != order.Currency || !transaction.TryGetProperty("refunded_amount", out var value))
        {
            throw new StudioException(502, "CREEM_INVALID_RESPONSE");
        }
        if (value.ValueKind == JsonValueKind.Null)
        {
            return 0;
        }
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int refunded) || refunded < 0 || refunded > order.QuotedAmountMinor)
        {
            throw new StudioException(502, "CREEM_INVALID_RESPONSE");
        }
        return refunded;
    }

    /// <summary>Accepts a paid one-time transaction only when the provider confirms the merchant order, checkout, frozen product, currency and gross charge.</summary>
    internal static string PaidTransaction(JsonElement data, CertificateOrder order)
    {
        if (Text(data, "mode") != "test" || Text(data, "status") != "completed" || Text(data, "id") != order.CreemCheckoutId ||
            Text(data, "request_id") != order.Id.ToString() || !data.TryGetProperty("order", out var sale) || sale.ValueKind != JsonValueKind.Object ||
            Text(sale, "status") != "paid" || Text(sale, "product") != order.CreemProductId || Text(sale, "currency") != order.Currency ||
            !sale.TryGetProperty("amount", out var amount) || !amount.TryGetInt32(out int gross) || gross != order.QuotedAmountMinor ||
            (sale.TryGetProperty("amount_paid", out var paid) && paid.ValueKind != JsonValueKind.Null && (!paid.TryGetInt32(out int charged) || charged != gross)) ||
            Text(sale, "transaction") is not { Length: > 0 } transaction)
        {
            throw new StudioException(409, "CREEM_PAYMENT_MISMATCH");
        }
        return transaction;
    }

    /// <summary>Verifies the exact raw body before resolving its tenant; the signed notification triggers independent provider lookup.</summary>
    internal async Task<int> NotifyAsync(byte[] raw, string signature, CancellationToken ct)
    {
        string? secret = config["CREEM_TEST_WEBHOOK_SECRET"];
        if (!environment.IsDevelopment() || string.IsNullOrWhiteSpace(secret))
        {
            return 503;
        }
        if (!VerifySignature(raw, signature, secret))
        {
            return 401;
        }
        using var json = JsonDocument.Parse(raw);
        var root = json.RootElement;
        if (Text(root, "eventType") != "checkout.completed")
        {
            return 200;
        }
        if (!root.TryGetProperty("object", out var data) || Text(data, "mode") != "test" ||
            !data.TryGetProperty("metadata", out var metadata) || Text(metadata, "tenantId") is not { Length: > 0 } tenantId ||
            !Guid.TryParse(Text(data, "request_id"), out Guid id))
        {
            return 400;
        }
        var tenant = await tenants.GetAsync(tenantId).ConfigureAwait(false);
        if (tenant is null)
        {
            return 404;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        var pending = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && o.CreemProductId != null, ct).ConfigureAwait(false);
        if (pending is null || pending.CreemCheckoutId != Text(data, "id"))
        {
            return 409;
        }
        if (pending.Status == "awaitingPayment")
        {
            await RefreshAsync(db, pending, tenantId, ct, "creemTestWebhook").ConfigureAwait(false);
        }
        return 200;
    }

    /// <summary>Compares Creem's HMAC-SHA256 header in constant time; malformed headers reject the event.</summary>
    internal static bool VerifySignature(byte[] raw, string signature, string secret)
    {
        Span<byte> supplied = stackalloc byte[32];
        if (signature.Length != 64 || Convert.FromHexString(signature, supplied, out _, out int length) != System.Buffers.OperationStatus.Done || length != supplied.Length)
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(supplied, HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), raw));
    }

    /// <summary>Calls only the pinned test API with its test credential and translates remote failures without logging signed URLs or payloads.</summary>
    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var key = config["CREEM_TEST_API_KEY"];
        if (!environment.IsDevelopment() || string.IsNullOrWhiteSpace(key))
        {
            throw new StudioException(503, "CREEM_TEST_UNAVAILABLE");
        }
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("x-api-key", key);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new StudioException(502, "CREEM_TEST_UNAVAILABLE");
        }
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one optional string without accepting a value of another JSON type.</summary>
    private static string? Text(JsonElement data, string property) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
