using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Identity.Contracts.DTOs;
using FSH.Modules.Identity.Contracts.Services;
using FSH.Modules.Identity.Contracts.v1.Tokens.TokenGeneration;
using FSH.Modules.Identity.Localization;
using FSH.Modules.Identity.Services;
using Mediator;

namespace FSH.Modules.Identity.Features.v1.Tokens.TokenGeneration;

public sealed class GenerateTokenCommandHandler(
    IIdentityService identityService,
    ISecurityAudit securityAudit,
    IRequestContext requestContext,
    LoginTokenIssuer issuer) : ICommandHandler<GenerateTokenCommand, TokenResponse>
{
    public async ValueTask<TokenResponse> Handle(GenerateTokenCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var identity = await identityService.ValidateCredentialsAsync(
            request.Email, request.Password, request.TwoFactorCode, cancellationToken).ConfigureAwait(false);
        if (identity is null)
        {
            await securityAudit.LoginFailedAsync(
                request.Email, requestContext.ClientId, "InvalidCredentials", requestContext.IpAddress ?? "unknown", cancellationToken).ConfigureAwait(false);
            throw new LocalizedUnauthorizedAccessException("Invalid credentials.")
            {
                MessageKey = "Identity.InvalidCredentials",
                ResourceSource = typeof(IdentityResources),
            };
        }

        return await issuer.IssueAsync(identity.Value.Subject, identity.Value.Claims, request.Email, cancellationToken).ConfigureAwait(false);
    }
}
