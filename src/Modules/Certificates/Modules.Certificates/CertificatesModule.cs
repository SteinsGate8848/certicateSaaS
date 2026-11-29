using Asp.Versioning;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Web.Modules;
using FSH.Framework.Web.Idempotency;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Contracts.Authorization;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Endpoints;
using FSH.Modules.Certificates.Features.v1.Drafts;
using FSH.Modules.Files.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: FshModule(typeof(FSH.Modules.Certificates.CertificatesModule), 910)]

namespace FSH.Modules.Certificates;

public sealed class CertificatesModule : IModule
{
    /// <summary>Registers draft persistence and file ownership checks during host startup.</summary>
    /// <param name="builder">Host whose service collection receives the module registrations.</param>
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PermissionConstants.Register(CertificatePermissions.All);
        builder.Services.AddHeroDbContext<CertificatesDbContext>();
        builder.Services.AddScoped<IDbInitializer, CertificatesDbInitializer>();
        builder.Services.AddScoped<IFileAccessPolicy, DraftFilePolicy>();
        builder.Services.AddScoped<DraftAssetAccess>();
    }

    /// <summary>Maps the authenticated draft creation, read and save endpoints.</summary>
    /// <param name="endpoints">Route builder for the API host.</param>
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var versions = endpoints.NewApiVersionSet().HasApiVersion(new ApiVersion(1)).ReportApiVersions().Build();
        var group = endpoints.MapGroup("api/v{version:apiVersion}/certificates")
            .WithTags("Certificates").WithApiVersionSet(versions).RequireAuthorization();
        group.AddEndpointFilter<StudioProblemFilter>();

        // D1 accepts an empty body and returns 201 with a Location header for the new draft.
        group.MapPost("/drafts", async (CreateDraftCommand? body, IMediator mediator, CancellationToken ct) =>
        {
            DraftDto draft = await mediator.Send(body ?? new CreateDraftCommand(), ct).ConfigureAwait(false);
            return TypedResults.Created($"/api/v1/certificates/drafts/{draft.DraftId}", draft);
        }).WithName("CreateCertificateDraft").RequirePermission(CertificatePermissions.Design).WithIdempotency();

        // D2 binds the draft ID from the route. Tenant visibility is enforced by the query.
        group.MapGet("/drafts/{id:guid}", (Guid id, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new GetDraftQuery(id), ct)).WithName("GetCertificateDraft").RequirePermission(CertificatePermissions.View);

        // D3 combines the route ID with the complete scene and expected revision from the body.
        group.MapPut("/drafts/{id:guid}", (Guid id, SaveDraftRequest body, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new SaveDraftCommand(id, body), ct)).WithName("SaveCertificateDraft").RequirePermission(CertificatePermissions.Design);
    }
}
