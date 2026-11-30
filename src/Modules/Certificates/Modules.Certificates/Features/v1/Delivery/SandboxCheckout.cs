using System.Security.Cryptography;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed class SandboxCheckout(IHostEnvironment environment, IConfiguration config, IDataProtectionProvider protection,
    IServiceScopeFactory scopes, IMultiTenantStore<AppTenantInfo> tenants, IJobService queue, ILogger<SandboxCheckout> logger)
{
    internal const string PathPrefix = "/certificate-sandbox";
    internal sealed record Ticket(string Tenant, Guid BatchId, Guid OrderId, int Amount, string Currency, DateTime Expires, Guid EventId);

    /// <summary>Rejects payment creation unless the local development provider and its loopback address are configured.</summary>
    internal void RequireEnabled()
    {
        if (!environment.IsDevelopment() || !config.GetValue<bool>("CertificateDelivery:SandboxEnabled") ||
            !Uri.TryCreate(config["CertificateDelivery:SandboxOrigin"], UriKind.Absolute, out var uri) || !uri.IsLoopback)
        {
            throw new StudioException(503, "PAYMENT_UNAVAILABLE");
        }
    }

    /// <summary>Builds the E2/E3 response and issues a scoped checkout capability only while authorization is outstanding.</summary>
    internal OrderDto Describe(CertificateOrder order, string tenant)
    {
        string? url = null;
        if (order.CreemProductId is not null)
        {
            url = order.Status == "awaitingPayment" ? order.CreemCheckoutUrl : null;
        }
        else if (order.Status == "awaitingPayment" && order.DeadlineUtc > DateTime.UtcNow)
        {
            RequireEnabled();
            var ticket = new Ticket(tenant, order.BatchId, order.Id, order.QuotedAmountMinor, order.Currency, order.DeadlineUtc, Guid.Empty);
            url = config["CertificateDelivery:SandboxOrigin"]!.TrimEnd('/') + PathPrefix + "/checkout?t=" + Protect(ticket, "checkout");
        }
        int adjustment = order.SettledAmountMinor.HasValue ? order.QuotedAmountMinor - order.SettledAmountMinor.Value : 0;
        DateTime? nextCheck = order.Status is "awaitingPayment" or "refundPending" ? order.NextProviderCheckUtc : null;
        string adjustmentStatus = order.Status == "refundPending" ? "pending" : "completed";
        return new(order.Id, order.QuoteId, order.Status, order.Currency, order.QuotedAmountMinor, order.SettledAmountMinor,
            adjustment, adjustment > 0 ? adjustmentStatus : "none", url, order.CreemProductId is null ? "localSandbox" : "creemTest",
            order.ProviderUnavailable ? "retrying" : "current", order.LastProviderCheckUtc, nextCheck, order.History());
    }

    /// <summary>Books the local provider authorization separately, then delivers its authenticated event to the merchant.</summary>
    internal async Task<(int Status, string? Redirect)> PayAsync(string token, CancellationToken ct)
    {
        var ticket = Read(token, "checkout");
        if (ticket is null || ticket.Expires <= DateTime.UtcNow)
        {
            return (400, null);
        }
        var tenant = await tenants.GetAsync(ticket.Tenant).ConfigureAwait(false);
        if (tenant is null)
        {
            return (404, null);
        }
        string receipt;
        using (var scope = scopes.CreateScope())
        {
            var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.LockBatchAsync(ticket.BatchId, ct).ConfigureAwait(false);
            var order = await db.Orders.SingleOrDefaultAsync(o => o.Id == ticket.OrderId && o.BatchId == ticket.BatchId, ct).ConfigureAwait(false);
            if (order is null || order.CreemProductId is not null || order.QuotedAmountMinor != ticket.Amount || order.Currency != ticket.Currency ||
                (order.Status != "awaitingPayment" && order.ProviderReceipt is null))
            {
                return (409, null);
            }
            if (order.ProviderReceipt is null)
            {
                var booked = ticket with { EventId = Guid.NewGuid() };
                order.ProviderReceipt = Protect(booked, "authorization");
                order.Record("providerAuthorized", "localSandbox", reference: booked.EventId.ToString());
            }
            receipt = order.ProviderReceipt;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        return await ConfirmAsync(Read(receipt, "authorization")!, receipt, ct).ConfigureAwait(false)
            ? (302, config["FrontendOptions:DefaultOrigin"]!.TrimEnd('/') + "/batches/" + ticket.BatchId + "?orderId=" + ticket.OrderId)
            : (409, null);
    }

    /// <summary>Reconciles a signed, booked provider event under a batch lock; duplicate delivery cannot schedule another export.</summary>
    internal async Task<bool> ConfirmAsync(Ticket ticket, string receipt, CancellationToken ct, string source = "sandboxCallback")
    {
        var tenant = await tenants.GetAsync(ticket.Tenant).ConfigureAwait(false);
        if (tenant is null)
        {
            return false;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var batch = await db.LockBatchAsync(ticket.BatchId, ct).ConfigureAwait(false);
        var order = await db.Orders.SingleOrDefaultAsync(o => o.BatchId == batch.Id && o.Id == ticket.OrderId, ct).ConfigureAwait(false);
        if (order is null || order.CreemProductId is not null || order.ProviderReceipt != receipt || order.Currency != ticket.Currency || order.QuotedAmountMinor != ticket.Amount ||
            ticket.EventId == Guid.Empty)
        {
            return false;
        }
        if (order.PaymentEventId.HasValue)
        {
            return order.PaymentEventId == ticket.EventId;
        }
        if (order.Status != "awaitingPayment")
        {
            return false;
        }
        order.PaymentEventId = ticket.EventId;
        order.LastProviderCheckUtc = DateTime.UtcNow;
        DeliveryCommands.Authorize(db, batch, order, source);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        DeliveryCommands.Enqueue(queue, logger, ticket.Tenant, order.LatestJobId!.Value);
        return true;
    }

    /// <summary>Polls a previously booked authorization after interrupted callback delivery.</summary>
    internal async Task ReconcileAsync(string receipt, CancellationToken ct)
    {
        if (Read(receipt, "authorization") is { } ticket)
        {
            await ConfirmAsync(ticket, receipt, ct, "sandboxLookup").ConfigureAwait(false);
        }
    }

    /// <summary>Authenticates browser tickets and provider events with separate persisted data protection purposes.</summary>
    private string Protect(Ticket ticket, string purpose) =>
        protection.CreateProtector("Certificate.LocalSandbox.v1", purpose).Protect(DeliveryCommands.Encode(ticket));

    /// <summary>Verifies the expected issuer purpose before using tenant or amount from an untrusted token.</summary>
    internal Ticket? Read(string value, string purpose)
    {
        if (!environment.IsDevelopment() || !config.GetValue<bool>("CertificateDelivery:SandboxEnabled") || string.IsNullOrEmpty(value) || value.Length > 4096)
        {
            return null;
        }
        try
        {
            return DeliverySnapshot.Read<Ticket>(protection.CreateProtector("Certificate.LocalSandbox.v1", purpose).Unprotect(value));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
