using System.Text.Json;
using FSH.Modules.Certificates.Contracts;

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

    /// <summary>Builds a polling reference from the persisted job status.</summary>
    /// <returns>The job ID, kind and status, with a 1500 ms polling interval for pending work and zero for a terminal job.</returns>
    public JobRef ToReference()
    {
        bool pending = Status is "queued" or "running";
        return new JobRef(Id, "aiEdit", Status, pending ? 1500 : 0);
    }

    /// <summary>Projects the stored job into the response used by the polling endpoint.</summary>
    /// <returns>The current status, progress and any saved result or error. Reading this snapshot does not run the worker.</returns>
    public JobDto ToDto()
    {
        JobRef reference = ToReference();
        var progress = new JobProgress(1, reference.PollAfterMs == 0 ? 1 : 0);
        return new JobDto(Id, reference.Kind, Status, reference.PollAfterMs, progress,
            ResultJson is null ? null : JsonSerializer.Deserialize<JsonElement>(ResultJson),
            ErrorJson is null ? null : JsonSerializer.Deserialize<JobError>(ErrorJson));
    }
}
