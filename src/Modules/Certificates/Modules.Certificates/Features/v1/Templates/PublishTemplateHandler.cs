using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1.Drafts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Mediator;

namespace FSH.Modules.Certificates.Features.v1.Templates;

public sealed class PublishTemplateCommandValidator : AbstractValidator<PublishTemplateCommand>
{
    /// <summary>Validates the publication name, revision, replay key and optional destination pair.</summary>
    public PublishTemplateCommandValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.Name).NotEmpty().MaximumLength(160);
        RuleFor(x => x.Request.ExpectedRevision).GreaterThan(0);
        RuleFor(x => x.Request).Must(r => r.TemplateId.HasValue == r.ExpectedLatestVersionId.HasValue);
    }
}

public sealed class PublishTemplateHandler(CertificatesDbContext db, ICurrentUser user, DraftAssetAccess assets,
    ILogger<PublishTemplateHandler> logger) : ICommandHandler<PublishTemplateCommand, TemplateVersionDto>
{
    /// <summary>Publishes one tenant draft revision and returns version metadata. Replays reuse the first publication.</summary>
    /// <param name="command">Draft ID, expected revision, replay key and optional destination version.</param>
    /// <param name="cancellationToken">Cancels database and asset validation operations.</param>
    /// <returns>The original or newly published version with its persisted timestamp.</returns>
    /// <exception cref="StudioException">The draft or target is invisible, the replay differs, or the expected revision or version is stale.</exception>
    public async ValueTask<TemplateVersionDto> Handle(PublishTemplateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;
        string tenant = user.GetTenant() ?? throw new StudioException(404, "DRAFT_NOT_FOUND");
        string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { command.DraftId, request })));

        // Serialize key reservation and version numbering for this tenant, across API hosts.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({tenant}, 73192))", cancellationToken).ConfigureAwait(false);
        var replay = await db.TemplateVersions.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == command.IdempotencyKey, cancellationToken).ConfigureAwait(false);
        if (replay is not null)
        {
            if (replay.RequestHash != hash)
            {
                throw new StudioException(409, "IDEMPOTENCY_CONFLICT");
            }
            return replay.ToDto();
        }

        // Hold the source revision stable until its immutable snapshot is committed.
        var draft = await db.Drafts.FromSqlInterpolated($"SELECT * FROM certificates.\"Drafts\" WHERE \"Id\" = {command.DraftId} AND \"TenantId\" = {tenant} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new StudioException(404, "DRAFT_NOT_FOUND");
        if (draft.Revision != request.ExpectedRevision)
        {
            throw StudioException.Conflict(draft.Revision);
        }
        int nextNumber = 1;
        if (request.TemplateId is Guid existing)
        {
            var latest = await db.TemplateVersions.Where(x => x.TemplateId == existing).OrderByDescending(x => x.VersionNumber)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new StudioException(404, "TEMPLATE_NOT_FOUND");
            if (latest.Id != request.ExpectedLatestVersionId)
            {
                throw new StudioException(409, "TEMPLATE_VERSION_CONFLICT");
            }
            nextNumber = latest.VersionNumber + 1;
        }

        JsonElement scene = draft.ToDto().Scene;
        await assets.ValidateSceneAsync(draft.Id, scene, cancellationToken).ConfigureAwait(false);
        var version = new CertificateTemplateVersion
        {
            TemplateId = request.TemplateId ?? Guid.NewGuid(), VersionNumber = nextNumber, Name = request.Name.Trim(),
            Scene = draft.Scene, AssetIds = scene.GetProperty("elements").EnumerateArray().Where(x => x.GetProperty("kind").GetString() == "image")
                .Select(x => x.GetProperty("fileAssetId").GetGuid()).Distinct().ToArray(),
            IdempotencyKey = command.IdempotencyKey, RequestHash = hash
        };
        db.TemplateVersions.Add(version);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        // PostgreSQL stores microsecond timestamps. Return the same persisted precision on first publish and replay.
        await db.Entry(version).ReloadAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Published template {TemplateId} version {VersionNumber} from draft {DraftId}", version.TemplateId, nextNumber, draft.Id);
        }
        return version.ToDto();
    }
}
