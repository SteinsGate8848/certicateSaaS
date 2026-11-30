using FSH.Modules.Certificates.Features.v1;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;

namespace FSH.Modules.Certificates.Endpoints;

internal sealed class StudioProblemFilter(IStringLocalizer<CertificatesResources> messages) : IEndpointFilter
{
    /// <summary>Invokes the endpoint and translates certificate business errors into localized HTTP problem details.</summary>
    /// <param name="context">Current request, including its trace identifier.</param>
    /// <param name="next">Next filter or endpoint handler.</param>
    /// <returns>The endpoint result, or a problem with the business code and any field errors or current revision. Other exceptions propagate.</returns>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (StudioException problem)
        {
            string detail = messages[problem.Code];
            var extensions = new Dictionary<string, object?> { ["code"] = problem.Code, ["traceId"] = context.HttpContext.TraceIdentifier };
            if (problem.OrderId.HasValue)
            {
                extensions["orderId"] = problem.OrderId;
            }
            if (problem.Revision.HasValue)
            {
                extensions["currentRevision"] = problem.Revision;
            }
            if (problem.Field is not null)
            {
                extensions["errors"] = new Dictionary<string, string[]> { [problem.Field] = [detail] };
            }
            return Results.Problem(statusCode: problem.Status, title: detail, detail: detail, extensions: extensions);
        }
    }
}
