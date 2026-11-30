using System.Net;
using FSH.Modules.Auditing.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

internal static class CreateSandboxPaymentEndpoint
{
    /// <summary>Maps the development provider's hosted form and signed callback. Reading the checkout URL has no payment side effects.</summary>
    internal static RouteGroupBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var routes = endpoints.MapGroup(SandboxCheckout.PathPrefix).AllowAnonymous().ExcludeFromDescription().NoAuditBody();
        routes.MapGet("/checkout", (string t, SandboxCheckout provider, HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            var ticket = provider.Read(t, "checkout");
            if (ticket is null || ticket.Expires <= DateTime.UtcNow)
            {
                return Results.BadRequest();
            }
            var html = $"""
                <!doctype html><html lang="en"><meta charset="utf-8"><title>Certificate payment sandbox</title>
                <main><h1>Local payment sandbox</h1><p>Order {ticket.OrderId}</p>
                <p>Authorize {ticket.Amount / 100m:F2} {WebUtility.HtmlEncode(ticket.Currency)} in test funds.</p>
                <form method="post" action="authorize"><input type="hidden" name="ticket" value="{WebUtility.HtmlEncode(t)}">
                <button type="submit">Authorize test payment</button></form></main></html>
                """;
            return Results.Content(html, "text/html; charset=utf-8");
        });
        routes.MapPost("/authorize", async (HttpRequest request, SandboxCheckout provider, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest();
            }
            var form = await request.ReadFormAsync(ct).ConfigureAwait(false);
            var outcome = await provider.PayAsync(form["ticket"].ToString(), ct).ConfigureAwait(false);
            return outcome.Redirect is null ? Results.StatusCode(outcome.Status) : Results.Redirect(outcome.Redirect);
        });
        routes.MapPost("/callback", async (SandboxCallback callback, SandboxCheckout provider, CancellationToken ct) =>
        {
            var ticket = provider.Read(callback.Receipt, "authorization");
            if (ticket is null)
            {
                return Results.Unauthorized();
            }
            return await provider.ConfirmAsync(ticket, callback.Receipt, ct).ConfigureAwait(false) ? Results.Ok() : Results.Conflict();
        });
        return routes;
    }

    public sealed record SandboxCallback(string Receipt);

}
