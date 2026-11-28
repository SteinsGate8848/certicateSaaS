using FluentValidation;
using FSH.Framework.Core.Exceptions;
using Microsoft.EntityFrameworkCore;
using FSH.Modules.Identity.Contracts.v1.Tokens.Google;
using FSH.Modules.Multitenancy.Contracts;
using FSH.Modules.Multitenancy.Contracts.v1.CreateTenant;
using FSH.Modules.Multitenancy.Contracts.v1.TenantProvisioning;
using Mediator;
using System.Security.Cryptography;
using System.Text;

namespace FSH.Modules.Identity.Features.v1.Tokens.Google;

internal static class GoogleWorkspaceId
{
    // Stable across sign-in retries and email changes. The ID grants no membership.
    public static string ForSubject(string subject) =>
        "g-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subject)).AsSpan(0, 16));
}

public sealed class CreateGoogleWorkspaceCommandHandler(
    IGoogleIdentityVerifier verifier, ITenantService tenants, IMediator mediator)
    : ICommandHandler<CreateGoogleWorkspaceCommand, GoogleWorkspaceRegistration>
{
    public async ValueTask<GoogleWorkspaceRegistration> Handle(CreateGoogleWorkspaceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var account = await verifier.VerifyAsync(command.Credential, cancellationToken).ConfigureAwait(false);
        string id = GoogleWorkspaceId.ForSubject(account.Subject);
        if (!await tenants.ExistsWithIdAsync(id, cancellationToken).ConfigureAwait(false))
        {
            string mailbox = account.Email.Split('@')[0];
            string workspaceName = $"{mailbox[..Math.Min(mailbox.Length, 64)]}'s workspace ({id[^12..]})";
            try
            {
                var result = await mediator.Send(
                    new CreateTenantCommand(id, workspaceName, null, account.Email, string.Empty, null) { GoogleOwnerSubject = account.Subject },
                    cancellationToken).ConfigureAwait(false);
                return new GoogleWorkspaceRegistration(result.Id, result.Status);
            }
            catch (Exception error) when (error is ValidationException or DbUpdateException)
            {
                // Two tabs can submit the first sign-in together. Only the winner starts provisioning.
                if (!await tenants.ExistsWithIdAsync(id, cancellationToken).ConfigureAwait(false))
                {
                    throw;
                }
            }
        }

        try
        {
            var provisioning = await mediator.Send(new GetTenantProvisioningStatusQuery(id), cancellationToken).ConfigureAwait(false);
            return new GoogleWorkspaceRegistration(id, provisioning.Status);
        }
        catch (NotFoundException ex) when (ex.MessageKey == "Multitenancy.ProvisioningNotFound")
        {
            // The winning request has saved the tenant and is still queuing its provisioning job.
            return new GoogleWorkspaceRegistration(id, "Pending");
        }
    }
}
