using System.Net.Http.Headers;
using FSH.Modules.Certificates.Features.v1.Drafts;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using Mediator;

namespace FSH.Modules.Certificates.Features.v1.Edits;

/// <summary>Transfers only private, tenant-authorized images through the Files module's signed upload/download lifecycle.</summary>
public sealed class DraftImageTransfer(HttpClient client, IMediator mediator, DraftAssetAccess assets)
{
    /// <summary>Downloads an authorized reference as an inline Gemini part. No signed URL is sent to a provider.</summary>
    internal async Task<object> ReadReferenceAsync(Guid draftId, Guid id, CancellationToken ct)
    {
        var file = await assets.RequireImageAsync(draftId, id, "certificate-reference", "referenceFileIds", ct).ConfigureAwait(false);
        var download = await mediator.Send(new GetFileDownloadUrlQuery(id, true), ct).ConfigureAwait(false);
        using var response = await client.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(5242880, ct).ConfigureAwait(false);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return new { inlineData = new { mimeType = file.ContentType, data = Convert.ToBase64String(bytes) } };
    }

    /// <summary>Uploads one generated image for the submitting user and returns its ID after private storage and scanning succeed.</summary>
    /// <param name="draftId">Draft that will own the generated private file.</param>
    /// <param name="bytes">Generated image bytes, already bounded by the image adapter.</param>
    /// <param name="mime">PNG or JPEG media type.</param>
    /// <param name="checkpoint">Persists the reserved asset ID before the signed PUT.</param>
    /// <param name="ct">Cancels file and storage I/O.</param>
    /// <returns>The ID of the finalized, clean private background.</returns>
    internal async Task<Guid> SaveBackgroundAsync(Guid draftId, byte[] bytes, string mime, Func<Guid, Task> checkpoint, CancellationToken ct)
    {
        string name = mime == "image/png" ? "certificate-background.png" : "certificate-background.jpg";
        var upload = await mediator.Send(new RequestUploadUrlCommand(DraftFilePolicy.DraftOwner, draftId, name, mime,
            bytes.Length, Visibility.Private, "certificate-background"), ct).ConfigureAwait(false);
        await checkpoint(upload.FileAssetId).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Put, upload.UploadUrl);
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(mime);
        foreach (var (header, value) in upload.RequiredHeaders)
        {
            if (!string.Equals(header, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.TryAddWithoutValidation(header, value);
            }
        }
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await ResolveBackgroundAsync(draftId, upload.FileAssetId, ct).ConfigureAwait(false);
    }

    /// <summary>Resumes a reserved upload after a process restart; already finalized files are reused without another image purchase.</summary>
    internal async Task<Guid> ResolveBackgroundAsync(Guid draftId, Guid fileId, CancellationToken ct)
    {
        var file = await mediator.Send(new GetFileMetadataQuery(fileId), ct).ConfigureAwait(false);
        if (file.OwnerId != draftId || file.OwnerType != DraftFilePolicy.DraftOwner || file.Category != "certificate-background")
        {
            throw new StudioException(422, "INVALID_SCENE");
        }
        if (file.Status == FileAssetStatus.PendingUpload)
        {
            file = await mediator.Send(new FinalizeUploadCommand(fileId), ct).ConfigureAwait(false);
        }
        if (file.Status != FileAssetStatus.Available || file.ScanStatus != 1 || file.Visibility != Visibility.Private)
        {
            throw new StudioException(422, "INVALID_SCENE");
        }
        return file.Id;
    }
}
