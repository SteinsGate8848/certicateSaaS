using System.Text.Json;
using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record DraftDto(Guid DraftId, int Revision, Guid? FromTemplateVersionId, JsonElement Scene);
public sealed record CreateDraftCommand(Guid? FromTemplateVersionId = null) : ICommand<DraftDto>;
public sealed record GetDraftQuery(Guid DraftId) : IQuery<DraftDto>;
public sealed record SaveDraftRequest(int ExpectedRevision, JsonElement Scene, Guid? CandidateId = null);
public sealed record SaveDraftCommand(Guid DraftId, SaveDraftRequest Edit) : ICommand<DraftDto>;
public sealed record ReviseRequest(int BaseRevision, string Mode, string Prompt, string[] TargetElementIds, Guid[] ReferenceFileIds)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool BackgroundOnly { get; init; }
}
public sealed record RequestEditCommand(Guid DraftId, string IdempotencyKey, ReviseRequest Edit) : ICommand<JobRef>;
public sealed record GetJobQuery(Guid JobId) : IQuery<JobDto>;
public sealed record JobRef(Guid JobId, string Kind, string Status, int PollAfterMs);
public sealed record JobProgress(int Total, int Completed);
public sealed record JobError(string Code, string Message, bool Retryable);
public sealed record JobDto(Guid JobId, string Kind, string Status, int PollAfterMs, JobProgress Progress, JsonElement? Result, JobError? Error);
