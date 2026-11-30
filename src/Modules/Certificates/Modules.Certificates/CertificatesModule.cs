using Asp.Versioning;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Web.Modules;
using FSH.Framework.Web.Idempotency;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Contracts.Authorization;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Features.v1.Delivery;
using FSH.Modules.Certificates.Endpoints;
using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Certificates.Features.v1.Batches;
using FSH.Modules.Certificates.Features.v1.Drafts;
using FSH.Modules.Certificates.Features.v1.Edits;
using Hangfire;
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
    /// <summary>Registers draft persistence, file ownership checks, the edit worker and its text, vision and private storage clients during host startup.</summary>
    /// <param name="builder">Host whose service collection receives the module registrations.</param>
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PermissionConstants.Register(CertificatePermissions.All);
        builder.Services.AddHeroDbContext<CertificatesDbContext>();
        builder.Services.AddScoped<IDbInitializer, CertificatesDbInitializer>();
        builder.Services.AddScoped<IFileAccessPolicy, DraftFilePolicy>();
        builder.Services.AddScoped<DraftAssetAccess>();
        builder.Services.AddScoped<IFileAccessPolicy, BatchFilePolicy>();
        builder.Services.AddScoped<DeliveryFilePolicy>();
        builder.Services.AddScoped<IFileAccessPolicy>(sp => sp.GetRequiredService<DeliveryFilePolicy>());
        builder.Services.AddScoped<DeliveryWorker>();
        builder.Services.AddScoped<SandboxCheckout>();
#pragma warning disable S1075 // Test credentials are sent exclusively to the fixed Creem test origin.
        builder.Services.AddHttpClient<CreemTestPayments>(client =>
        {
            client.BaseAddress = new Uri("https://test-api.creem.io/v1/");
            client.Timeout = TimeSpan.FromSeconds(15);
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
#pragma warning restore S1075
        builder.Services.AddScoped<DeliveryFiles>();
        builder.Services.AddScoped<ImportWorker>();
        builder.Services.AddScoped<RosterValidationWorker>();
        builder.Services.AddHttpClient("CertificateRoster").RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddScoped<EditWorker>();
        builder.Services.AddScoped<TemplateGenerator>();
#pragma warning disable S1075
        builder.Services.AddHttpClient<GeminiClient>(client =>
        {
            client.BaseAddress = new Uri("https://generativelanguage.googleapis.com/");
            client.Timeout = TimeSpan.FromSeconds(120);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
#pragma warning restore S1075
        builder.Services.AddHttpClient<DraftImageTransfer>().ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        builder.Services.AddHttpClient<CertificateTextEditor>(client =>
        {
            // This client carries the DeepSeek credential only to the provider's fixed HTTPS origin.
#pragma warning disable S1075
            client.BaseAddress = new Uri("https://api.deepseek.com/");
#pragma warning restore S1075
            client.Timeout = TimeSpan.FromSeconds(60);
        });
    }

    /// <summary>Maps the authenticated draft, template and job endpoints and schedules recovery when a recurring job manager is available.</summary>
    /// <param name="endpoints">Route builder for the API host. Its service provider supplies the job scheduler.</param>
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var versions = endpoints.NewApiVersionSet().HasApiVersion(new ApiVersion(1)).ReportApiVersions().Build();
        var group = endpoints.MapGroup("api/v{version:apiVersion}/certificates")
            .WithTags("Certificates").WithApiVersionSet(versions).RequireAuthorization();
        group.AddEndpointFilter<StudioProblemFilter>();
        CertificateOperationsEndpoints.Map(endpoints, versions);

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

        // D4 accepts a revise request and an idempotency header. The 202 response points to its polling URL.
        group.MapPost("/drafts/{id:guid}/ai-edits", async (Guid id, ReviseRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            string key = http.Request.Headers["Idempotency-Key"].ToString();
            JobRef job = await mediator.Send(new RequestEditCommand(id, key, body), ct).ConfigureAwait(false);
            return TypedResults.Accepted($"/api/v1/certificates/jobs/{job.JobId}", job);
        }).WithName("RequestCertificateEdit").RequirePermission(CertificatePermissions.Design);

        // J1 polls both edit and import jobs. A successful edit proposal still needs a separate D3 request.
        group.MapGet("/jobs/{id:guid}", (Guid id, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new GetJobQuery(id), ct)).WithName("GetCertificateJob").RequirePermission(CertificatePermissions.View);

        group.MapPost("/drafts/{id:guid}/publish", async (Guid id, PublishRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var version = await mediator.Send(new PublishTemplateCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct).ConfigureAwait(false);
            return TypedResults.Created($"/api/v1/certificates/template-versions/{version.TemplateVersionId}", version);
        }).WithName("PublishCertificateTemplate").RequirePermission(CertificatePermissions.Design);
        group.MapGet("/templates", (string? search, int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new SearchTemplatesQuery(search, pageNumber ?? 1, pageSize ?? 20), ct)).WithName("SearchCertificateTemplates").RequirePermission(CertificatePermissions.View);
        group.MapGet("/templates/{id:guid}/versions", (Guid id, int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new ListVersionsQuery(id, pageNumber ?? 1, pageSize ?? 20), ct)).WithName("ListCertificateVersions").RequirePermission(CertificatePermissions.View);
        group.MapGet("/template-versions/{id:guid}", (Guid id, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new ReadVersionQuery(id), ct)).WithName("ReadCertificateVersion").RequirePermission(CertificatePermissions.View);

        // B1 starts a batch at the selected version; B2 restores the same batch after navigation or refresh.
        group.MapPost("/batches", async (CreateBatchRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var command = new CreateBatchCommand(body, http.Request.Headers["Idempotency-Key"].ToString());
            BatchDto batch = await mediator.Send(command, ct).ConfigureAwait(false);
            return TypedResults.Created($"/api/v1/certificates/batches/{batch.BatchId}", batch);
        }).WithName("CreateCertificateBatch").WithSummary("Start a batch from a published template version")
            .RequirePermission(CertificatePermissions.Design);
        group.MapGet("/batches/{id:guid}", (Guid id, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new GetBatchQuery(id), ct)).WithName("GetCertificateBatch").WithSummary("Read batch preparation progress")
            .RequirePermission(CertificatePermissions.View);

        group.MapGet("/batches", (int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new ListBatchesQuery(pageNumber ?? 1, pageSize ?? 20), ct)).WithName("ListCertificateBatches")
            .RequirePermission(CertificatePermissions.View);
        group.MapPost("/batches/{id:guid}/imports", async (Guid id, ImportRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var command = new StartImportCommand(id, body, http.Request.Headers["Idempotency-Key"].ToString());
            var job = await mediator.Send(command, ct).ConfigureAwait(false);
            return TypedResults.Accepted($"/api/v1/certificates/jobs/{job.JobId}", job);
        }).WithName("ImportCertificateRoster").RequirePermission(CertificatePermissions.Design);
        group.MapGet("/batches/{id:guid}/imports/{importId:guid}", (Guid id, Guid importId, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new GetImportQuery(id, importId), ct)).WithName("GetCertificateImport")
            .RequirePermission(CertificatePermissions.View).NoAuditBody();

        group.MapPost("/batches/{id:guid}/validations", async (Guid id, ValidateRosterRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var job = await mediator.Send(new ValidateRosterCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct).ConfigureAwait(false);
            return TypedResults.Accepted($"/api/v1/certificates/jobs/{job.JobId}", job);
        }).WithName("ValidateCertificateRoster").RequirePermission(CertificatePermissions.Design).NoAuditBody();
        group.MapPatch("/batches/{id:guid}/data", (Guid id, CorrectRosterRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new CorrectRosterCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct))
            .WithName("CorrectCertificateRoster").RequirePermission(CertificatePermissions.Design).NoAuditBody();
        group.MapGet("/batches/{id:guid}/issues", (Guid id, Guid validationId, string? severity, string? code, string? rowId,
            int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new ListRosterIssuesQuery(id, validationId, severity, code, rowId, pageNumber ?? 1, pageSize ?? 20), ct))
            .WithName("ListCertificateRosterIssues").RequirePermission(CertificatePermissions.View).NoAuditBody();
        group.MapGet("/batches/{id:guid}/rows", (Guid id, Guid validationId, string? status, int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new ListRosterRowsQuery(id, validationId, status, pageNumber ?? 1, pageSize ?? 20), ct))
            .WithName("ListCertificateRosterRows").RequirePermission(CertificatePermissions.View).NoAuditBody();

        group.MapPost("/batches/{id:guid}/previews", async (Guid id, PreviewRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var job = await mediator.Send(new PreviewCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct).ConfigureAwait(false);
            return TypedResults.Accepted($"/api/v1/certificates/jobs/{job.JobId}", job);
        }).WithName("CertificatePreviewCommand").RequirePermission(CertificatePermissions.Design).NoAuditBody();
        group.MapPost("/batches/{id:guid}/quotes", async (Guid id, QuoteRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var quote = await mediator.Send(new QuoteCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct).ConfigureAwait(false);
            return TypedResults.Created($"/api/v1/certificates/batches/{id}/quotes/{quote.QuoteId}", quote);
        }).WithName("CertificateQuoteCommand").RequirePermission(CertificatePermissions.Design).NoAuditBody();
        group.MapPost("/batches/{id:guid}/orders", async (Guid id, OrderRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var order = await mediator.Send(new OrderCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct).ConfigureAwait(false);
            return TypedResults.Created($"/api/v1/certificates/batches/{id}/orders/{order.OrderId}", order);
        }).WithName("CertificateOrderCommand").RequirePermission(CertificatePermissions.Design).NoAuditBody();
        group.MapPost("/batches/{id:guid}/exports", async (Guid id, ExportRequest body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var job = await mediator.Send(new ExportCommand(id, http.Request.Headers["Idempotency-Key"].ToString(), body), ct).ConfigureAwait(false);
            return TypedResults.Accepted($"/api/v1/certificates/jobs/{job.JobId}", job);
        }).WithName("CertificateExportCommand").RequirePermission(CertificatePermissions.Design).NoAuditBody();
        group.MapGet("/batches/{id:guid}/orders/{orderId:guid}", (Guid id, Guid orderId, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new ReadOrderQuery(id, orderId), ct)).WithName("ReadCertificateOrder").RequirePermission(CertificatePermissions.View).NoAuditBody();
        group.MapGet("/batches/{id:guid}/results", (Guid id, Guid orderId, int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new IssuedRowsQuery(id, orderId, pageNumber ?? 1, pageSize ?? 20), ct)).WithName("ReadIssuedCertificateRows")
            .RequirePermission(CertificatePermissions.View).NoAuditBody();
        if (endpoints.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            CreateSandboxPaymentEndpoint.Map(endpoints);
            UpdateCreemPaymentEndpoint.Map(endpoints);
        }

        var recurring = endpoints.ServiceProvider.GetService<IRecurringJobManager>();
        recurring?.AddOrUpdate<EditWorker>("certificates-recover-edits", worker => worker.RecoverAsync(CancellationToken.None),
            Cron.Minutely(), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
    }
}
