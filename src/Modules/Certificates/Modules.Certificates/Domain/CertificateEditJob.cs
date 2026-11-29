namespace FSH.Modules.Certificates.Domain;

public sealed class CertificateEditJob
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid DraftId { get; init; }
    public int BaseRevision { get; init; }
    public string IdempotencyKey { get; init; } = default!;
    public string RequestHash { get; init; } = default!;
    public string RequestJson { get; init; } = default!;
    public string BaseScene { get; init; } = default!;
    public string Provider { get; init; } = default!;
    public string ModelId { get; init; } = default!;
    public string PromptVersion { get; init; } = default!;
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public string Status { get; set; } = "queued";
    public Guid? LeaseId { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public Guid? CandidateId { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorJson { get; set; }
    public int Attempts { get; set; }
    public string? PendingReply { get; set; }
    public string? ActualModel { get; set; }
    public string? ProviderRequestId { get; set; }
    public string? TokenUsage { get; set; }
}
