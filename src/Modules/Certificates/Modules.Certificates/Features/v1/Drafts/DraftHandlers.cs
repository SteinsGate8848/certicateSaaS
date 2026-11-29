using System.Text.Json;
using FluentValidation;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Certificates.Features.v1.Drafts;

public sealed class CreateDraftCommandValidator : AbstractValidator<CreateDraftCommand>
{
    /// <summary>Rejects an empty source ID. A missing source requests a blank draft.</summary>
    public CreateDraftCommandValidator()
    {
        RuleFor(request => request.FromTemplateVersionId).NotEqual(Guid.Empty);
    }
}

public sealed class CreateDraftHandler(CertificatesDbContext db) : ICommandHandler<CreateDraftCommand, DraftDto>
{
    /// <summary>Creates a blank draft or an independent copy of a published version in the current tenant.</summary>
    /// <param name="command">Optional source version in the current tenant.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>The new draft ID, revision 1 and the copied or empty scene.</returns>
    public async ValueTask<DraftDto> Handle(CreateDraftCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var draft = new CertificateDraft();
        if (command.FromTemplateVersionId is Guid source)
        {
            var version = await db.TemplateVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == source, cancellationToken).ConfigureAwait(false)
                ?? throw new StudioException(404, "TEMPLATE_NOT_FOUND");
            draft = CertificateDraft.FromVersion(version);
        }
        db.Drafts.Add(draft);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return draft.ToDto();
    }
}

public sealed class GetDraftHandler(CertificatesDbContext db) : IQueryHandler<GetDraftQuery, DraftDto>
{
    /// <summary>Reads one draft through the current tenant's query filter.</summary>
    /// <param name="query">Draft ID from the route.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>The complete persisted draft snapshot.</returns>
    /// <exception cref="StudioException">The ID is missing or belongs to another tenant (HTTP 404).</exception>
    public async ValueTask<DraftDto> Handle(GetDraftQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var draft = await db.Drafts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == query.DraftId, cancellationToken).ConfigureAwait(false);
        return draft?.ToDto() ?? throw new StudioException(404, "DRAFT_NOT_FOUND");
    }
}

public sealed class SaveDraftCommandValidator : AbstractValidator<SaveDraftCommand>
{
    /// <summary>Requires a positive expected revision. Scene and candidate checks run against the persisted draft in the handler.</summary>
    public SaveDraftCommandValidator()
    {
        RuleFor(request => request.Edit.ExpectedRevision).GreaterThan(0);
    }
}

public sealed class SaveDraftHandler(CertificatesDbContext db, DraftAssetAccess assets) : ICommandHandler<SaveDraftCommand, DraftDto>
{
    /// <summary>Validates and saves a complete replacement scene against the caller's expected revision.</summary>
    /// <param name="command">Target draft, expected revision, complete scene and optional candidate ID. A candidate must match its stored scene.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>The persisted draft with its revision advanced once.</returns>
    /// <exception cref="StudioException">The draft is unavailable (404), another writer advanced its revision (409), or scene, candidate or asset checks failed (422).</exception>
    public async ValueTask<DraftDto> Handle(SaveDraftCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var draft = await db.Drafts.SingleOrDefaultAsync(x => x.Id == command.DraftId, cancellationToken).ConfigureAwait(false)
            ?? throw new StudioException(404, "DRAFT_NOT_FOUND");
        SaveDraftRequest edit = command.Edit;
        if (draft.Revision != edit.ExpectedRevision)
        {
            throw StudioException.Conflict(draft.Revision);
        }

        // Compare the submitted candidate with the exact document approved by the worker.
        if (edit.CandidateId.HasValue)
        {
            string? result = await db.EditJobs.Where(x => x.CandidateId == edit.CandidateId && x.DraftId == draft.Id
                && x.BaseRevision == draft.Revision && (x.Status == "succeeded" || x.Status == "partiallySucceeded")).Select(x => x.ResultJson)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (result is null || edit.Scene.ValueKind != JsonValueKind.Object ||
                !JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(result).GetProperty("scene"), edit.Scene))
            {
                throw new StudioException(422, "INVALID_CANDIDATE", "candidateId");
            }
        }

        SceneRules.Validate(edit.Scene);
        SceneRules.ValidateTransition(draft.ToDto().Scene, edit.Scene, allowNewBackground: edit.CandidateId.HasValue);
        await assets.ValidateSceneAsync(draft.Id, edit.Scene, cancellationToken).ConfigureAwait(false);
        draft.Save(edit.Scene);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A second editor committed after the read; return the persisted revision.
            int current = await db.Drafts.Where(x => x.Id == draft.Id).Select(x => x.Revision).SingleAsync(cancellationToken).ConfigureAwait(false);
            throw StudioException.Conflict(current);
        }
        return draft.ToDto();
    }
}
