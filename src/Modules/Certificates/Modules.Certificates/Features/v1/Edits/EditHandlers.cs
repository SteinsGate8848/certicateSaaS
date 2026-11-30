using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Framework.Jobs.Services;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1.Drafts;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Edits;

public sealed class RequestEditCommandValidator : AbstractValidator<RequestEditCommand>
{
    /// <summary>Validates the layout or revision request envelope, key and input limits. Element ownership and revision are checked when loading the draft.</summary>
    public RequestEditCommandValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Edit.Mode).Must(mode => mode is "generate" or "revise");
        RuleFor(x => x.Edit.Prompt).NotEmpty().MaximumLength(2000);
        RuleFor(x => x.Edit.BaseRevision).GreaterThan(0);
        RuleFor(x => x.Edit.TargetElementIds).NotNull().Must(ids => ids is { Length: <= 200 });
        RuleFor(x => x.Edit.ReferenceFileIds).NotNull().Must(ids => ids is { Length: <= 3 } && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Length);
        RuleFor(x => x.Edit.TargetElementIds).Empty().When(x => x.Edit.Mode == "generate");
        RuleFor(x => x.Edit.ReferenceFileIds).Empty().When(x => x.Edit.Mode == "revise" && !LayoutProposal.IsBackgroundOnly(x.Edit));
    }
}

public sealed class RequestEditHandler(CertificatesDbContext db, ICurrentUser currentUser, IConfiguration config,
    IJobService queue, ILogger<RequestEditHandler> logger, DraftAssetAccess assets) : ICommandHandler<RequestEditCommand, JobRef>
{
    /// <summary>Reserves a tenant-scoped edit job for the saved revision and queues it after commit.</summary>
    /// <param name="command">Target draft, idempotency key and validated edit request. Identical replays reuse their reservation.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>A polling reference for the original or newly accepted job. The draft is updated only when a candidate is saved.</returns>
    /// <exception cref="StudioException">The draft or reference is unavailable, the key or revision conflicts, selection is invalid, quota is exhausted or the provider is unconfigured.</exception>
    public async ValueTask<JobRef> Handle(RequestEditCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        string tenant = currentUser.GetTenant() ?? throw new StudioException(404, "DRAFT_NOT_FOUND");
        string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { command.DraftId, command.Edit })));

        // The tenant lock serializes both key reservation and counting the last free slot across API replicas.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({tenant}, 73191))", cancellationToken).ConfigureAwait(false);
        var replay = await db.EditJobs.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == command.IdempotencyKey, cancellationToken).ConfigureAwait(false);
        if (replay is not null)
        {
            if (replay.RequestHash != hash)
            {
                throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
            }
            return new JobRef(replay.Id, "aiEdit", "queued", 1500);
        }

        var draft = await db.Drafts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == command.DraftId, cancellationToken).ConfigureAwait(false)
            ?? throw new StudioException(404, "DRAFT_NOT_FOUND");
        if (draft.Revision != command.Edit.BaseRevision)
        {
            throw StudioException.Conflict(draft.Revision);
        }
        bool backgroundOnly = LayoutProposal.IsBackgroundOnly(command.Edit);
        bool layout = command.Edit.Mode == "generate" || backgroundOnly;
        if (command.Edit.Mode == "revise")
        {
            JsonElement saved = draft.ToDto().Scene;
            string[] selected = command.Edit.TargetElementIds;
            if (!backgroundOnly || selected.Length > 0)
            {
                EditProposal.ResolveTargets(saved, selected);
            }
            if (backgroundOnly && selected.Any(id => !saved.GetProperty("elements").EnumerateArray().Any(layer =>
                layer.GetProperty("id").GetString() == id && layer.TryGetProperty("role", out var role) && role.GetString() == "background")))
            {
                throw new StudioException(422, "INVALID_SELECTION", "targetElementIds");
            }
        }
        foreach (Guid reference in command.Edit.ReferenceFileIds)
        {
            await assets.RequireImageAsync(draft.Id, reference, "certificate-reference", "referenceFileIds", cancellationToken).ConfigureAwait(false);
        }
        string provider = config["CertificateAI:Text:ActiveProvider"] ?? throw new StudioException(503, "AI_NOT_CONFIGURED");
        string? model = config[$"CertificateAI:Text:Providers:{provider}:ModelId"];
        string? credential = provider switch { "DeepSeek" => "DEEPSEEK_API_KEY", "Gemini" => "GEMINI_API_KEY", _ => null };
        if (string.IsNullOrWhiteSpace(model) || credential is null || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(credential)))
        {
            throw new StudioException(503, "AI_NOT_CONFIGURED");
        }
        DateTime now = DateTime.UtcNow;
        var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        int limit = config.GetValue<int>("CertificateAI:Text:MonthlyFreeEdits");
        if (await db.EditJobs.CountAsync(x => x.CreatedUtc >= month, cancellationToken).ConfigureAwait(false) >= limit)
        {
            throw new StudioException(429, "AI_QUOTA_EXCEEDED");
        }

        var job = new CertificateEditJob
        {
            DraftId = draft.Id, BaseRevision = draft.Revision, BaseScene = draft.Scene,
            IdempotencyKey = command.IdempotencyKey, RequestHash = hash,
            RequestJson = JsonSerializer.Serialize(command.Edit), Provider = provider, ModelId = model,
            PromptVersion = layout ? LayoutProposal.PromptVersion : CertificateTextEditor.PromptVersion,
            RequestedBy = currentUser.GetUserId(), ImageModel = config["Gemini:ImageModel"],
            VisionModel = config["CertificateAI:Text:Providers:Gemini:ModelId"]
        };
        db.EditJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        // The periodic recovery job also finds this row if the queue is temporarily unavailable.
        try
        {
            queue.Enqueue<EditWorker>(worker => worker.RunAsync(tenant, job.Id, CancellationToken.None));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "Certificate edit {JobId} persisted for scheduled recovery", job.Id);
        }
        return job.ToReference();
    }
}

public sealed class GetJobHandler(CertificatesDbContext db) : IQueryHandler<GetJobQuery, JobDto>
{
    /// <summary>Reads an edit or CSV import job for the current tenant without loading private roster values.</summary>
    /// <param name="query">Job ID returned when the edit was accepted.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>The current polling snapshot, including a result or error when available.</returns>
    /// <exception cref="StudioException">The job is missing or inaccessible in this tenant (HTTP 404).</exception>
    public async ValueTask<JobDto> Handle(GetJobQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var job = await db.EditJobs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == query.JobId, cancellationToken).ConfigureAwait(false);
        if (job is not null)
        {
            return job.ToDto();
        }
        var import = await db.Imports.Where(x => x.JobId == query.JobId)
            .Select(x => new { x.Id, x.JobId, x.Status, x.ExpectedDataRevision, x.RecordCount, x.ErrorCode })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (import is null)
        {
            var validation = await db.RosterOperations.Where(o => (o.Kind == "validate" || o.Kind == "preview" || o.Kind == "export") && o.Id == query.JobId)
                .Select(o => new { o.Id, o.Kind, o.Status, o.ResultJson, o.ErrorCode, o.TotalRows, o.CompletedRows }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new StudioException(404, "JOB_NOT_FOUND");
            bool inProgress = validation.Status is "running" or "queued";
            int validationCompleted = inProgress ? 0 : 1;
            return new JobDto(validation.Id, validation.Kind, validation.Status, inProgress ? 1000 : 0,
                validation.Kind == "validate" ? new JobProgress(1, validationCompleted) : new JobProgress(validation.TotalRows, validation.CompletedRows),
                validation.ResultJson is null ? null : JsonSerializer.Deserialize<JsonElement>(validation.ResultJson),
                validation.ErrorCode switch
                {
                    null => null,
                    "ZIP_FAILED" or "PREVIEW_RENDER_FAILED" => new JobError(validation.ErrorCode, "The artifact could not be delivered. Retry after recovery.", true),
                    "TEXT_LAYOUT_UNAVAILABLE" => new JobError(validation.ErrorCode, "The text layout service is unavailable. Try again later.", true),
                    _ => new JobError(validation.ErrorCode, "Review the roster and confirmed rules before retrying.", false)
                });
        }
        bool pending = import.Status is "queued" or "running";
        JsonElement? result = import.Status == "succeeded" ? JsonSerializer.SerializeToElement(new
        {
            importId = import.Id, dataRevision = import.ExpectedDataRevision + 1, recordCount = import.RecordCount
        }) : null;
        JobError? error = import.ErrorCode switch
        {
            null => null,
            "CSV_UNREADABLE" => new(import.ErrorCode, "Use a UTF-8 CSV file.", false),
            "CSV_DOWNLOAD_FAILED" => new(import.ErrorCode, "The uploaded file could not be read. Try again.", true),
            _ => new(import.ErrorCode, "Refresh the batch before replacing the roster.", false)
        };
        return new JobDto(import.JobId, "import", import.Status, pending ? 1500 : 0, new JobProgress(1, pending ? 0 : 1), result, error);
    }
}
