using System.Net;
using System.Net.Http.Headers;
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

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed class DeliveryFilePolicy(CertificatesDbContext db, IUserPermissionService permissions) : IFileAccessPolicy
{
    internal Guid? WorkerBatch { get; set; }
    public string OwnerType => "CertificateDelivery";
    public bool RequiresCleanDownload => true;

    /// <summary>Allows only the issuance worker handling this batch to create a delivery asset.</summary>
    public Task<bool> CanAttachAsync(Guid? ownerId, string currentUserId, CancellationToken cancellationToken) =>
        Task.FromResult(ownerId.HasValue && ownerId == WorkerBatch);

    /// <summary>Authorizes the worker's private staging files or a tenant viewer's published PDFs and archives.</summary>
    public async Task<bool> CanReadAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.OwnerId is not Guid batch)
        {
            return false;
        }
        if (batch == WorkerBatch)
        {
            return true;
        }
        return await permissions.HasPermissionAsync(currentUserId, CertificatePermissions.View, cancellationToken).ConfigureAwait(false) &&
            (await db.OrderLines.AnyAsync(l => l.BatchId == batch && l.PdfFileId == context.FileAssetId, cancellationToken).ConfigureAwait(false) ||
            await db.RosterOperations.AnyAsync(o => o.BatchId == batch && o.PublishedFileIds.Contains(context.FileAssetId), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Retains all published versions and prevents visibility changes on private delivery assets.</summary>
    public Task<bool> CanDeleteAsync(FileAccessContext context, string currentUserId, CancellationToken cancellationToken) => Task.FromResult(false);
}

internal sealed class DeliveryFiles(IMediator mediator, IHttpClientFactory clients, DeliveryFilePolicy policy)
{
    /// <summary>Copies only an authorized file into the destination, with a bounded download time and no credentials in logs.</summary>
    internal async Task CopyAsync(Guid fileId, Stream destination, CancellationToken ct)
    {
        var link = await mediator.Send(new GetFileDownloadUrlQuery(fileId, true), ct).ConfigureAwait(false);
        using var client = clients.CreateClient("CertificateRoster");
        using var response = await client.GetAsync(link.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>Recovers a reserved PDF only if private bytes arrived and passed scanning. An abandoned reservation may be replaced.</summary>
    internal async Task<bool> ResumeAsync(Guid batchId, Guid id, CancellationToken ct)
    {
        policy.WorkerBatch = batchId;
        try
        {
            var metadata = await mediator.Send(new GetFileMetadataQuery(id), ct).ConfigureAwait(false);
            if (metadata.OwnerId != batchId || metadata.OwnerType != policy.OwnerType)
            {
                return false;
            }
            if (metadata.Status == FileAssetStatus.PendingUpload)
            {
                metadata = await mediator.Send(new FinalizeUploadCommand(id), ct).ConfigureAwait(false);
            }
            return metadata.Status == FileAssetStatus.Available && metadata.Visibility == Visibility.Private && metadata.ScanStatus == 1;
        }
        catch (CustomException ex) when (ex.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    /// <summary>Uploads a private artifact through Files and returns its ID only after clean finalization. Checkpoint receives the reservation before transfer.</summary>
    internal async Task<Guid> SaveAsync(Guid batchId, string name, Stream bytes, Func<Guid, Task> checkpoint, CancellationToken ct)
    {
        policy.WorkerBatch = batchId;
        bool zip = name.EndsWith(".zip", StringComparison.Ordinal);
        string mime = zip ? "application/zip" : "application/pdf";
        var upload = await mediator.Send(new RequestUploadUrlCommand(policy.OwnerType, batchId, name, mime, bytes.Length, Visibility.Private,
            zip ? "issuance-zip" : "issuance-pdf"), ct).ConfigureAwait(false);
        await checkpoint(upload.FileAssetId).ConfigureAwait(false);
        bytes.Position = 0;
        using var request = new HttpRequestMessage(HttpMethod.Put, upload.UploadUrl);
        request.Content = new StreamContent(bytes);
        foreach (var (key, value) in upload.RequiredHeaders)
        {
            if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(key, value);
            }
        }
        using var client = clients.CreateClient("CertificateRoster");
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var file = await mediator.Send(new FinalizeUploadCommand(upload.FileAssetId), ct).ConfigureAwait(false);
        if (file.Status != FileAssetStatus.Available || file.ScanStatus != 1 || file.Visibility != Visibility.Private)
        {
            throw new StudioException(503, "FILE_UNAVAILABLE");
        }
        return file.Id;
    }
}
