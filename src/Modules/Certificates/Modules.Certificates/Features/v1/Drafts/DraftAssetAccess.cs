using System.Text.Json;
using FluentValidation;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Certificates.Contracts.Authorization;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using FSH.Modules.Identity.Contracts.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FSH.Modules.Certificates.Features.v1.Drafts;

public sealed class DraftFilePolicy(CertificatesDbContext db, IUserPermissionService permissions) : IFileAccessPolicy
{
    internal const string DraftOwner = "CertificateDraft";
    internal const string Category = "certificate-signature";
    public string OwnerType => DraftOwner;
    public bool RequiresCleanDownload => true;

    /// <summary>Checks whether the caller can attach a file to a draft in the current tenant.</summary>
    /// <param name="ownerId">Requested draft ID. An absent ID cannot own an upload.</param>
    /// <param name="currentUserId">Identity whose draft design permission is checked.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>True when the draft exists in this tenant and the caller may design it.</returns>
    public Task<bool> CanAttachAsync(Guid? ownerId, string currentUserId, CancellationToken cancellationToken)
    {
        return HasAccessAsync(ownerId, currentUserId, CertificatePermissions.Design, cancellationToken);
    }

    /// <summary>Checks whether the caller may read files owned by the referenced draft.</summary>
    /// <param name="context">File metadata containing the owning draft ID.</param>
    /// <param name="currentUserId">Identity whose draft view permission is checked.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>True when the draft is visible to the tenant and the caller has view permission. Published versions retain access to their exact file IDs. The download handler also checks scan status.</returns>
    public async Task<bool> CanReadAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!await permissions.HasPermissionAsync(currentUserId, CertificatePermissions.View, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }
        return await db.Drafts.AnyAsync(x => x.Id == context.OwnerId, cancellationToken).ConfigureAwait(false)
            || await db.TemplateVersions.AnyAsync(v => v.AssetIds.Contains(context.FileAssetId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Protects files that may still be referenced by a draft or a pending candidate.</summary>
    /// <param name="context">File submitted for deletion.</param>
    /// <param name="currentUserId">Identity requesting deletion.</param>
    /// <param name="cancellationToken">Supplied by the Files module. This decision requires no I/O.</param>
    /// <returns>False for every draft-owned file.</returns>
    public Task<bool> CanDeleteAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken)
    {
        // Drafts retain their file references across edits and pending AI candidates.
        return Task.FromResult(false);
    }

    /// <summary>Checks a single permission and looks up the owner through the tenant-filtered draft set.</summary>
    /// <param name="ownerId">Draft to look up.</param>
    /// <param name="userId">Caller to authorize.</param>
    /// <param name="permission">Draft permission required for this operation.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>True only when the owner exists and the user holds the specified permission.</returns>
    private async Task<bool> HasAccessAsync(Guid? ownerId, string userId, string permission, CancellationToken cancellationToken)
    {
        return ownerId.HasValue && await permissions.HasPermissionAsync(userId, permission, cancellationToken).ConfigureAwait(false)
            && await db.Drafts.AnyAsync(x => x.Id == ownerId, cancellationToken).ConfigureAwait(false);
    }
}

public sealed class RequestUploadUrlCommandValidator : AbstractValidator<RequestUploadUrlCommand>
{
    /// <summary>Restricts draft uploads to private, size-limited PNG or JPEG signature, logo, background and reference categories.</summary>
    /// <param name="configuration">Host settings used to verify that private S3 storage is configured.</param>
    public RequestUploadUrlCommandValidator(IConfiguration configuration)
    {
        When(x => string.Equals(x.OwnerType, DraftFilePolicy.DraftOwner, StringComparison.OrdinalIgnoreCase)
            || (x.Category != null && x.Category.StartsWith("certificate-", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(x.Category, Batches.BatchFilePolicy.Category, StringComparison.OrdinalIgnoreCase)), () =>
        {
            RuleFor(x => x.OwnerType).Equal(DraftFilePolicy.DraftOwner);
            RuleFor(x => x.Category).Must(category => category is DraftFilePolicy.Category or "certificate-reference" or "certificate-logo" or "certificate-background");
            RuleFor(x => x.Visibility).Equal(Visibility.Private);
            RuleFor(x => x.OwnerId).NotEmpty();
            RuleFor(x => x.ContentType).Must(type => type is "image/png" or "image/jpeg");
            // Local storage serves files directly from wwwroot. Only S3 issues private signed URLs.
            RuleFor(x => x.Category).Must(_ => string.Equals(configuration["Storage:Provider"], "s3", StringComparison.OrdinalIgnoreCase))
                .WithMessage("Configure private S3 storage for certificate images.");
        });
    }
}

public sealed class DraftAssetAccess(IMediator mediator, CertificatesDbContext db)
{
    /// <summary>Checks every distinct file reference in a structurally validated scene against Files metadata.</summary>
    /// <param name="draftId">Draft owning the images or copied from the version retaining those exact images.</param>
    /// <param name="scene">Scene whose image elements contain validated file IDs.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>Completes when every image is available, clean, private and owned by the draft.</returns>
    /// <exception cref="StudioException">An image is missing, inaccessible or unsuitable for this draft.</exception>
    internal async Task ValidateSceneAsync(Guid draftId, JsonElement scene, CancellationToken cancellationToken)
    {
        var verified = new HashSet<(Guid, string)>();
        foreach (JsonElement element in scene.GetProperty("elements").EnumerateArray())
        {
            if (element.GetProperty("kind").GetString() != "image")
            {
                continue;
            }
            Guid fileId = element.GetProperty("fileAssetId").GetGuid();
            string role = element.GetProperty("role").GetString()!;
            if (!verified.Add((fileId, role)))
            {
                continue;
            }

            string path = $"elements.{element.GetProperty("id").GetString()}.fileAssetId";
            await RequireImageAsync(draftId, fileId, "certificate-" + role, path, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Returns a clean private image of the requested category owned by the draft or inherited from its exact source version.</summary>
    internal async Task<FileAssetDto> RequireImageAsync(Guid draftId, Guid fileId, string category, string path, CancellationToken cancellationToken)
    {
        FileAssetDto asset;
        try
        {
            asset = await mediator.Send(new GetFileMetadataQuery(fileId), cancellationToken).ConfigureAwait(false);
        }
        catch (NotFoundException)
        {
            throw StudioException.Invalid(path);
        }
        // Only published layer assets may be inherited. Reference photos always belong to this draft.
        bool owned = asset.OwnerId == draftId;
        if (!owned && category != "certificate-reference")
        {
            owned = await db.TemplateVersions.AnyAsync(v => v.AssetIds.Contains(fileId)
                && db.Drafts.Any(d => d.Id == draftId && d.FromTemplateVersionId == v.Id), cancellationToken).ConfigureAwait(false);
        }
        if (!owned || asset.OwnerType != DraftFilePolicy.DraftOwner || (asset.Category ?? DraftFilePolicy.Category) != category ||
            asset.Visibility != Visibility.Private || asset.Status != FileAssetStatus.Available || asset.ScanStatus != 1 ||
            asset.ContentType is not ("image/png" or "image/jpeg"))
        {
            throw StudioException.Invalid(path);
        }
        return asset;
    }
}
