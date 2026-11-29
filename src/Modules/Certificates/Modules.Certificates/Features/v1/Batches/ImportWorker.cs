using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CsvHelper;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Files.Contracts.v1.Queries;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class ImportWorker(IServiceScopeFactory scopes, IMultiTenantStore<AppTenantInfo> tenants,
    IHttpClientFactory clients, IConfiguration config, ILogger<ImportWorker> logger)
{
    /// <summary>Claims a durable job in its original tenant. A lost worker can be replaced after five minutes.
    /// The batch revision and parsed records become visible together and only after successful parsing.</summary>
    /// <param name="tenantId">Tenant captured at admission, restored before any file or database access.</param>
    /// <param name="jobId">Public polling ID of the queued import.</param>
    /// <param name="cancellationToken">Leaves a cancelled job recoverable when its lease expires.</param>
    /// <returns>Completes after publication, failure, or discovery that another worker owns the job.</returns>
    public async Task RunAsync(string tenantId, Guid jobId, CancellationToken cancellationToken = default)
    {
        var tenant = await tenants.GetAsync(tenantId).ConfigureAwait(false);
        if (tenant is null)
        {
            return;
        }
        using var scope = scopes.CreateScope();
        var db = CertificatesDbContext.ResolveDatabase(scope, tenant);
        DateTime now = DateTime.UtcNow;
        Guid lease = Guid.NewGuid();
        int claimed = await db.Imports.Where(x => x.JobId == jobId &&
                (x.Status == "queued" || (x.Status == "running" && x.LeaseUntilUtc <= now)))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "running").SetProperty(x => x.LeaseId, lease)
                .SetProperty(x => x.LeaseUntilUtc, now.AddMinutes(5)), cancellationToken).ConfigureAwait(false);
        if (claimed == 0)
        {
            return;
        }

        var job = await db.Imports.SingleAsync(x => x.JobId == jobId, cancellationToken).ConfigureAwait(false);
        // Request the private source under the original user's current Files permissions.
        var principal = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, job.RequestedBy.ToString()),
            new Claim(CustomClaims.Tenant, tenantId)], "CertificateJob");
        scope.ServiceProvider.GetRequiredService<ICurrentUserInitializer>().SetCurrentUser(new ClaimsPrincipal(principal));
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        RosterCsv? roster = null;
        string? failure = null;
        using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        downloadTimeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken downloadToken = downloadTimeout.Token;
        try
        {
            var link = await mediator.Send(new GetFileDownloadUrlQuery(job.FileAssetId), cancellationToken).ConfigureAwait(false);
            using var client = clients.CreateClient("CertificateRoster");
            using var response = await client.GetAsync(link.Url, HttpCompletionOption.ResponseHeadersRead, downloadToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long max = config.GetValue<long>("Files:Categories:certificate-csv:MaxBytes");
            await response.Content.LoadIntoBufferAsync(max, downloadToken).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            roster = await RosterCsv.ParseAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is CsvHelperException or DecoderFallbackException or StudioException)
        {
            failure = "CSV_UNREADABLE";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or CustomException ||
            (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            failure = "CSV_DOWNLOAD_FAILED";
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var batch = await db.LockBatchAsync(job.BatchId, cancellationToken).ConfigureAwait(false);
        // Re-load the lease under the batch lock so a stalled worker cannot publish a successor's result.
        await db.Entry(job).ReloadAsync(cancellationToken).ConfigureAwait(false);
        if (job.LeaseId != lease || job.Status != "running")
        {
            return;
        }
        if (roster is not null)
        {
            try
            {
                batch.ApplyImport(job);
                job.ColumnsJson = JsonSerializer.Serialize(roster.Columns);
                job.SamplesJson = JsonSerializer.Serialize(roster.Samples);
                job.RecordsJson = roster.RecordsJson;
                job.SourceLines = roster.SourceLines;
                job.RecordCount = roster.SourceLines.Length / 2;
            }
            catch (StudioException error)
            {
                failure = error.Code;
            }
        }
        job.ErrorCode = failure;
        job.Status = failure is null ? "succeeded" : "failed";
        job.LeaseUntilUtc = null;
        batch.ActiveJobIds = batch.ActiveJobIds.Where(id => id != jobId).ToArray();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            logger.LogWarning("CSV import {JobId} for batch {BatchId} failed with {ErrorCode}", jobId, batch.Id, failure);
        }
        else if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("CSV import {JobId} for batch {BatchId} saved {RecordCount} records at revision {Revision}",
                jobId, batch.Id, job.RecordCount, batch.DataRevision);
        }
    }
}
