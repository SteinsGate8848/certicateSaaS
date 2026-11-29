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
    /// <returns>True when the draft is visible to the tenant and the caller has view permission. The download handler also checks scan status.</returns>
    public Task<bool> CanReadAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return HasAccessAsync(context.OwnerId, currentUserId, CertificatePermissions.View, cancellationToken);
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
    /// <summary>Registers upload rules for private PNG or JPEG certificate signatures owned by a draft.</summary>
    /// <param name="configuration">Host settings used to verify that private S3 storage is configured.</param>
    public RequestUploadUrlCommandValidator(IConfiguration configuration)
    {
        When(x => string.Equals(x.OwnerType, DraftFilePolicy.DraftOwner, StringComparison.OrdinalIgnoreCase)
            || string.Equals(x.Category, DraftFilePolicy.Category, StringComparison.OrdinalIgnoreCase), () =>
        {
            RuleFor(x => x.OwnerType).Equal(DraftFilePolicy.DraftOwner);
            RuleFor(x => x.Category).Equal(DraftFilePolicy.Category);
            RuleFor(x => x.Visibility).Equal(Visibility.Private);
            RuleFor(x => x.OwnerId).NotEmpty();
            RuleFor(x => x.ContentType).Must(type => type is "image/png" or "image/jpeg");
            // Local storage serves files directly from wwwroot. Only S3 issues private signed URLs.
            RuleFor(x => x.Category).Must(_ => string.Equals(configuration["Storage:Provider"], "s3", StringComparison.OrdinalIgnoreCase))
                .WithMessage("Configure private S3 storage for certificate signatures.");
        });
    }
}

public sealed class DraftAssetAccess(IMediator mediator)
{
    /// <summary>Checks every distinct file reference in a structurally validated scene against Files metadata.</summary>
    /// <param name="draftId">Only this draft may own the referenced images.</param>
    /// <param name="scene">Scene whose image elements contain validated file IDs.</param>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>Completes when every image is available, clean, private and owned by the draft.</returns>
    /// <exception cref="StudioException">An image is missing, inaccessible or unsuitable for this draft.</exception>
    internal async Task ValidateSceneAsync(Guid draftId, JsonElement scene, CancellationToken cancellationToken)
    {
        var verified = new HashSet<Guid>();
        foreach (JsonElement element in scene.GetProperty("elements").EnumerateArray())
        {
            if (element.GetProperty("kind").GetString() != "image")
            {
                continue;
            }
            Guid fileId = element.GetProperty("fileAssetId").GetGuid();
            if (!verified.Add(fileId))
            {
                continue;
            }

            string path = $"elements.{element.GetProperty("id").GetString()}.fileAssetId";
            FileAssetDto asset;
            try
            {
                asset = await mediator.Send(new GetFileMetadataQuery(fileId), cancellationToken).ConfigureAwait(false);
            }
            catch (NotFoundException)
            {
                throw StudioException.Invalid(path);
            }
            if (asset.OwnerType != DraftFilePolicy.DraftOwner || asset.OwnerId != draftId || asset.Visibility != Visibility.Private ||
                asset.Status != FileAssetStatus.Available || asset.ScanStatus != 1 || asset.ContentType is not ("image/png" or "image/jpeg"))
            {
                throw StudioException.Invalid(path);
            }
        }
    }
}
