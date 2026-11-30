using System.Text.Json;
using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Domain;

/// <summary>Locks the quoted rows until settlement. Sandbox receipts represent the provider side of the local authorization.</summary>
public sealed class CertificateOrder : IAuditExempt
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid BatchId { get; init; }
    public Guid QuoteId { get; init; }
    public Guid ValidationId { get; init; }
    public Guid RequestedBy { get; init; }
    public string Currency { get; init; } = default!;
    public int UnitAmountMinor { get; init; }
    public int QuotedAmountMinor { get; init; }
    public int? SettledAmountMinor { get; set; }
    public string Status { get; set; } = "awaitingPayment";
    public DateTime DeadlineUtc { get; set; }
    public string HistoryJson { get; private set; } = "[]";
    public DateTime? LastProviderCheckUtc { get; set; }
    public bool ProviderUnavailable { get; set; }
    public DateTime? NextProviderCheckUtc { get; set; }
    public string? CreemProductId { get; init; }
    public string? CreemCheckoutId { get; set; }
    public string? CreemCheckoutUrl { get; set; }
    public string? CreemTransactionId { get; set; }
    public Guid? PaymentEventId { get; set; }
    public string? ProviderReceipt { get; set; }
    public Guid? LatestJobId { get; set; }
    public int Attempts { get; set; }

    /// <summary>Appends a transition in the same locked transaction as its order state, with safe correlation references only.</summary>
    internal void Record(string name, string source, Guid? job = null, string? reference = null)
    {
        var history = History().ToList();
        history.Add(new(DateTime.UtcNow, name, source, Status, job, reference));
        HistoryJson = JsonSerializer.Serialize(history);
    }

    /// <summary>Returns the persisted transition history. Orders created before history was introduced have an empty history.</summary>
    internal IReadOnlyList<OrderEvent> History() => JsonSerializer.Deserialize<List<OrderEvent>>(HistoryJson) ?? [];
}

/// <summary>A frozen order row tracks its durable PDF and whether this order owns its first successful charge.</summary>
public sealed class CertificateOrderLine : IAuditExempt
{
    public Guid OrderId { get; init; }
    public Guid BatchId { get; init; }
    public int Number { get; init; }
    public bool Billable { get; init; }
    public Guid? LastAttemptId { get; set; }
    public Guid? ReservedFileId { get; set; }
    public Guid? PdfFileId { get; set; }
    public string? ErrorCode { get; set; }
}
