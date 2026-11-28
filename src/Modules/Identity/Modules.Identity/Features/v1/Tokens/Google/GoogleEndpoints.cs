using FSH.Modules.Identity.Contracts.v1.Tokens.Google;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace FSH.Modules.Identity.Features.v1.Tokens.Google;

internal static class GoogleEndpoints
{
    internal static void MapGoogleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/token/google").AllowAnonymous();
        group.MapGet("/config", (IConfiguration config) => TypedResults.Ok(new { ClientId = config[GoogleIdentityVerifier.ClientIdKey] }));
        group.MapPost("/workspace", async (CreateGoogleWorkspaceCommand command, IMediator mediator, CancellationToken ct) =>
            TypedResults.Ok(await mediator.Send(command, ct).ConfigureAwait(false))).RequireRateLimiting("auth");
        group.MapPost("/issue", async (GoogleSignInCommand command, IMediator mediator, CancellationToken ct) =>
            TypedResults.Ok(await mediator.Send(command, ct).ConfigureAwait(false))).RequireRateLimiting("auth");
    }
}
