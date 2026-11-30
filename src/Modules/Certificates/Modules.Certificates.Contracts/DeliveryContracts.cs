using FSH.Framework.Shared.Persistence;
using Mediator;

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
public sealed record PreviewCommand(Guid BatchId, string Key, PreviewRequest Request) : ICommand<JobRef>;
public sealed record QuoteCommand(Guid BatchId, string Key, QuoteRequest Request) : ICommand<QuoteDto>;
public sealed record OrderCommand(Guid BatchId, string Key, OrderRequest Request) : ICommand<OrderDto>;
public sealed record ExportCommand(Guid BatchId, string Key, ExportRequest Request) : ICommand<JobRef>;
public sealed record ReadOrderQuery(Guid BatchId, Guid OrderId) : IQuery<OrderDto>;
public sealed record IssuedRowsQuery(Guid BatchId, Guid OrderId, int PageNumber, int PageSize) : IQuery<PagedResponse<IssuedRow>>;
