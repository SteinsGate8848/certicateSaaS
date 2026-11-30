using FSH.Modules.Auditing.Contracts;

namespace FSH.Modules.Certificates.Domain;

/// <summary>Durable receipt for one review submission. Validation keeps its result snapshot and corrections retain their submitted delta.</summary>
public sealed class CertificateRosterOperation : IAuditExempt
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid BatchId { get; init; }
    public Guid ImportId { get; init; }
    public Guid RequestedBy { get; init; }
    public string Kind { get; init; } = default!;
    public string Key { get; init; } = default!;
    public string RequestHash { get; init; } = default!;
    public string RequestJson { get; init; } = default!;
    public int ExpectedRevision { get; init; }
    public string Status { get; set; } = "queued";
    public int? ResultRevision { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorCode { get; set; }
    public string? IssuesJson { get; set; }
    public string? RowGroupsJson { get; set; }
    public string? ReceiptJson { get; set; }
    public Guid[] PublishedFileIds { get; set; } = [];
    public int TotalRows { get; set; }
    public int CompletedRows { get; set; }
    public string? OverridesJson { get; set; }
}
