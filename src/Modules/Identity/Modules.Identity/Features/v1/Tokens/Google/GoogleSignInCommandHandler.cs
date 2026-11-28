using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Identity.Contracts.DTOs;
using FSH.Modules.Identity.Contracts.Services;
using FSH.Modules.Identity.Contracts.v1.Tokens.Google;
using FSH.Modules.Identity.Localization;
using FSH.Modules.Identity.Services;
using FSH.Modules.Multitenancy.Contracts;
using FSH.Modules.Multitenancy.Contracts.v1.TenantProvisioning;
using Mediator;
using System.Security.Claims;

namespace FSH.Modules.Identity.Features.v1.Tokens.Google;

public sealed class GoogleSignInCommandHandler(
    IGoogleIdentityVerifier verifier,
    IMultiTenantContextAccessor<AppTenantInfo> context,
    IGoogleMembershipDirectory directory,
    IIdentityService identity,
    IMediator mediator,
    LoginTokenIssuer issuer) : ICommandHandler<GoogleSignInCommand, TokenResponse>
{
    public async ValueTask<TokenResponse> Handle(GoogleSignInCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        string? tenant = context.MultiTenantContext.TenantInfo?.Id;
        if (string.IsNullOrWhiteSpace(tenant) || string.Equals(tenant, MultitenancyConstants.Root.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenException("Select a tenant workspace.").Localized<IdentityResources>("Identity.GoogleTenantRequired");
        }

        var account = await verifier.VerifyAsync(command.Credential, cancellationToken).ConfigureAwait(false);
        string? userId = await directory.FindUserAsync(account.Subject, tenant, cancellationToken).ConfigureAwait(false);
        if (userId is null || tenant != GoogleWorkspaceId.ForSubject(account.Subject))
        {
            throw new UnauthorizedException("This Google account has no access to this workspace.")
                .Localized<IdentityResources>("Identity.GoogleWorkspaceDenied");
        }

        var provisioning = await mediator.Send(new GetTenantProvisioningStatusQuery(tenant), cancellationToken).ConfigureAwait(false);
        if (provisioning.Status != "Completed")
        {
            throw new CustomException("Workspace setup is incomplete.", errors: null, System.Net.HttpStatusCode.Conflict)
                .Localized<IdentityResources>("Identity.GoogleSetupIncomplete");
        }

        var login = await identity.ValidateLinkedUserAsync(userId, command.TwoFactorCode, cancellationToken).ConfigureAwait(false);
        if (login is null)
        {
            throw new UnauthorizedException("Invalid credentials.").Localized<IdentityResources>("Identity.InvalidCredentials");
        }

        var (subject, claims) = login.Value;
        string email = claims.FirstOrDefault(claim => claim.Type == ClaimTypes.Email)?.Value ?? account.Email;
        return await issuer.IssueAsync(subject, claims, email, cancellationToken).ConfigureAwait(false);
    }
}
