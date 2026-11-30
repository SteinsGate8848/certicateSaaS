using Asp.Versioning.Builder;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Contracts.Authorization;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Certificates.Endpoints;

internal static class CertificateOperationsEndpoints
{
    /// <summary>Maps exact platform lookups and audited retries without exposing roster contents or private file links.</summary>
    internal static void Map(IEndpointRouteBuilder endpoints, ApiVersionSet versions)
    {
        var ops = endpoints.MapGroup("api/v{version:apiVersion}/ops/certificates/jobs")
            .WithApiVersionSet(versions).WithTags("Certificate operations").RequireAuthorization();
        ops.AddEndpointFilter<StudioProblemFilter>();
        ops.MapGet("", (Guid? jobId, Guid? orderId, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new SearchCertificateOperations(jobId, orderId), ct))
            .WithName("SearchCertificateOperations").WithSummary("Find a certificate job or order by its exact ID")
            .RequirePermission(CertificatePermissions.OperationsView).NoAuditBody();
        ops.MapPost("/{id:guid}/retry", async (Guid id, OperationsRetryRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var job = await mediator.Send(new RetryCertificateOperation(id, http.Request.Headers["Idempotency-Key"].ToString(), body.Reason), ct).ConfigureAwait(false);
            return TypedResults.Accepted($"/api/v1/ops/certificates/jobs?jobId={job.JobId}", job);
        }).WithName("RetryCertificateOperation").WithSummary("Retry a technical export failure on its original order")
            .RequirePermission(CertificatePermissions.OperationsRetry).NoAuditBody();
    }
}
