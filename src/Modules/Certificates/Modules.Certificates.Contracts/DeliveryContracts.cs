namespace FSH.Modules.Certificates.Contracts;

public sealed record PreviewRequest(Guid ValidationId, string Strategy, string[]? RowIds);
public sealed record QuoteSelection(string Mode, string[]? RowIds);
public sealed record QuoteRequest(Guid ValidationId, Guid PreviewId, QuoteSelection Selection);
public sealed record OrderRequest(Guid QuoteId);
public sealed record ExportRequest(Guid OrderId, Guid? RetryOfJobId);
public sealed record QuoteDto(Guid QuoteId, Guid ValidationId, Guid PreviewId, int SelectedCount, int BillableCount,
    int UnitAmountMinor, int TotalAmountMinor, string Currency, DateTime ExpiresAt);
public sealed record OrderEvent(DateTime AtUtc, string Event, string Source, string Status, Guid? JobId, string? Reference);
public sealed record OrderDto(Guid OrderId, Guid QuoteId, string Status, string Currency, int QuotedAmountMinor,
    int? SettledAmountMinor, int AdjustmentAmountMinor, string AdjustmentStatus, string? CheckoutUrl, string PaymentProvider, string SyncStatus,
    DateTime? LastProviderCheckUtc, DateTime? NextProviderCheckUtc, IReadOnlyList<OrderEvent> Timeline);
public sealed record IssuedRow(string RowId, string Status, Guid? PdfFileId, string? ErrorCode);
