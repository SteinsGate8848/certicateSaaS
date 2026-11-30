using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record SearchCertificateOperations(Guid? JobId, Guid? OrderId) : IQuery<OperationsResult>;
public sealed record RetryCertificateOperation(Guid JobId, string? Key, string Reason) : ICommand<JobRef>;
public sealed record OperationsRetryRequest(string Reason);
public sealed record OperationsResult(IReadOnlyList<OperationsItem> Items);
public sealed record OperationsItem(string TenantId, Guid? JobId, string Kind, string Status,
    int? Succeeded = null, int? Failed = null, string? ErrorCode = null, bool Retryable = false,
    Guid? OrderId = null, string? OrderStatus = null, string? Currency = null, int? QuotedAmountMinor = null,
    int? SettledAmountMinor = null, int? AdjustmentAmountMinor = null, OperationsAiDiagnostics? Ai = null);
public sealed record OperationsAiDiagnostics(string Provider, string Model, string PromptVersion, long? ElapsedMs,
    IReadOnlyList<OperationsAiCall> Calls);
public sealed record OperationsAiCall(string Step, string Provider, string? Model, long? InputTokens, long? OutputTokens,
    long? TotalTokens, string? ErrorCode);
