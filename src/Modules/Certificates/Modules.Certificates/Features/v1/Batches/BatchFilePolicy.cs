using FluentValidation;
using FSH.Modules.Certificates.Contracts.Authorization;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class BatchFilePolicy(CertificatesDbContext db, IUserPermissionService permissions) : IFileAccessPolicy
{
    internal const string Owner = "CertificateBatch";
    internal const string Category = "certificate-csv";
    public string OwnerType => Owner;
    public bool RequiresCleanDownload => true;

    /// <summary>Authorizes a new attachment only for a designer of an existing tenant batch.</summary>
    public Task<bool> CanAttachAsync(Guid? ownerId, string currentUserId, CancellationToken cancellationToken)
    {
        return HasAccessAsync(ownerId, currentUserId, CertificatePermissions.Design, cancellationToken);
    }

    /// <summary>Allows a viewer of the owning tenant batch to retrieve its private roster.</summary>
    public Task<bool> CanReadAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return HasAccessAsync(context.OwnerId, currentUserId, CertificatePermissions.View, cancellationToken);
    }

    /// <summary>Retains the original private source even after replacement. Visibility changes use this same decision.</summary>
    public Task<bool> CanDeleteAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }

    /// <summary>Checks the caller's permission and resolves the owner through the tenant query filter.</summary>
    private async Task<bool> HasAccessAsync(Guid? id, string user, string permission, CancellationToken ct)
    {
        return id.HasValue && await permissions.HasPermissionAsync(user, permission, ct).ConfigureAwait(false)
            && await db.Batches.AnyAsync(x => x.Id == id, ct).ConfigureAwait(false);
    }
}

public sealed class RequestUploadUrlCommandValidator : AbstractValidator<RequestUploadUrlCommand>
{
    /// <summary>Rejects wrong owners, formats, visibility and storage configuration before issuing a signed URL.</summary>
    public RequestUploadUrlCommandValidator(IConfiguration configuration)
    {
        When(x => string.Equals(x.OwnerType, BatchFilePolicy.Owner, StringComparison.OrdinalIgnoreCase)
            || string.Equals(x.Category, BatchFilePolicy.Category, StringComparison.OrdinalIgnoreCase), () =>
        {
            RuleFor(x => x.OwnerType).Equal(BatchFilePolicy.Owner);
            RuleFor(x => x.OwnerId).NotEmpty();
            RuleFor(x => x.Category).Equal(BatchFilePolicy.Category);
            RuleFor(x => x.Visibility).Equal(Visibility.Private);
            RuleFor(x => x.FileName).Must(name => string.Equals(Path.GetExtension(name), ".csv", StringComparison.OrdinalIgnoreCase));
            RuleFor(x => x.ContentType).Equal("text/csv");
            RuleFor(x => x.SizeBytes).InclusiveBetween(1, configuration.GetValue<long>("Files:Categories:certificate-csv:MaxBytes"));
            RuleFor(x => x.Category).Must(_ => string.Equals(configuration["Storage:Provider"], "s3", StringComparison.OrdinalIgnoreCase))
                .WithMessage("Configure private S3 storage for certificate rosters.");
        });
    }
}
