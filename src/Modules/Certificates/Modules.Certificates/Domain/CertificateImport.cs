using FSH.Modules.Auditing.Contracts;

namespace FSH.Modules.Certificates.Domain;

/// <summary>One private roster upload, its durable parse job, and the immutable successful parse snapshot.</summary>
public sealed class CertificateImport : IAuditExempt
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid JobId { get; init; } = Guid.CreateVersion7();
    public Guid BatchId { get; init; }
    public Guid FileAssetId { get; init; }
    public int ExpectedDataRevision { get; init; }
    public string IdempotencyKey { get; init; } = default!;
    public Guid RequestedBy { get; init; }
    public string Status { get; set; } = "queued";
    public Guid? LeaseId { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public int RecordCount { get; set; }
    public string? ErrorCode { get; set; }
    public string? ConfirmedRulesJson { get; set; }
    public string? OverridesJson { get; set; }
    public string[] AcknowledgedWarnings { get; set; } = [];
    public string? RecordsJson { get; set; }
    public string? ColumnsJson { get; set; }
    public string? SamplesJson { get; set; }
    // Consecutive pairs give the inclusive physical line range for each logical row, including non-sample rows.
    public int[] SourceLines { get; set; } = [];
}
