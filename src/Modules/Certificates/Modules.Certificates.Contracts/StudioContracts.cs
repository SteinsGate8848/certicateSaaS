using System.Text.Json;
using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record DraftDto(Guid DraftId, int Revision, Guid? FromTemplateVersionId, JsonElement Scene);
public sealed record CreateDraftCommand(Guid? FromTemplateVersionId = null) : ICommand<DraftDto>;
public sealed record GetDraftQuery(Guid DraftId) : IQuery<DraftDto>;
public sealed record SaveDraftRequest(int ExpectedRevision, JsonElement Scene, Guid? CandidateId = null);
public sealed record SaveDraftCommand(Guid DraftId, SaveDraftRequest Edit) : ICommand<DraftDto>;
