using System.Text.Json;
using System.Text.Json.Nodes;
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
    public Guid? RequestedBy { get; init; }
    public string? ImageModel { get; init; }
    public string? VisionModel { get; init; }
    public string? ReferenceStyle { get; set; }
    public bool ImageAttempted { get; set; }
    public Guid? BackgroundFileId { get; set; }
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

    /// <summary>Records the model, request ID and token counts for one completed generation step. Provider replies and image bytes are excluded.</summary>
    public void RecordGenerationCall(string step, string? model, string? requestId, string? usage, string? errorCode = null)
    {
        var calls = TokenUsage is null ? new JsonObject() : JsonNode.Parse(TokenUsage)!.AsObject();
        calls[step] = new JsonObject
        {
            ["model"] = model, ["requestId"] = requestId, ["usage"] = usage is null ? null : JsonNode.Parse(usage), ["errorCode"] = errorCode
        };
        TokenUsage = calls.ToJsonString();
    }

    /// <summary>Marks a failed generation step, retaining any usage checkpoint from before a storage failure.</summary>
    internal void RecordGenerationFailure(string step, string? model, string code)
    {
        var calls = TokenUsage is null ? new JsonObject() : JsonNode.Parse(TokenUsage)!.AsObject();
        if (calls[step] is not JsonObject checkpoint)
        {
            RecordGenerationCall(step, model, null, null, code);
            return;
        }
        checkpoint["errorCode"] = code;
        TokenUsage = calls.ToJsonString();
    }

    /// <summary>Persists end-to-end milliseconds, including queue and recovery time, alongside the existing provider usage.</summary>
    internal void RecordCompletion(DateTime completedUtc)
    {
        var usage = TokenUsage is null ? new JsonObject() : JsonNode.Parse(TokenUsage)!.AsObject();
        usage["elapsedMs"] = Math.Max(0L, (long)(completedUtc - CreatedUtc).TotalMilliseconds);
        TokenUsage = usage.ToJsonString();
    }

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
