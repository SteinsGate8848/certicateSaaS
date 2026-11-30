using System.Text.Json;
using FSH.Modules.Auditing.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

internal static class UpdateCreemPaymentEndpoint
{
    /// <summary>Receives a bounded raw Creem event and verifies the signature before tenant lookup or deserialization.</summary>
    internal static RouteHandlerBuilder Map(IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPost("/certificate-payments/creem-test/webhook", async (HttpRequest request, CreemTestPayments creem, CancellationToken ct) =>
        {
            const int max = 65536;
            using var bytes = new MemoryStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (bytes.Length + read > max)
                {
                    return Results.StatusCode(413);
                }
                await bytes.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            try
            {
                int status = await creem.NotifyAsync(bytes.ToArray(), request.Headers["creem-signature"].ToString(), ct).ConfigureAwait(false);
                return Results.StatusCode(status);
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
        }).AllowAnonymous().ExcludeFromDescription().NoAuditBody();
    }
}
