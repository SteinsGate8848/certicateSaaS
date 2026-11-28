using FSH.Framework.Core.Exceptions;
using FSH.Modules.Identity.Localization;
using Google.Apis.Auth;
using Microsoft.Extensions.Configuration;

namespace FSH.Modules.Identity.Features.v1.Tokens.Google;

public sealed record VerifiedGoogleAccount(string Subject, string Email);

public interface IGoogleIdentityVerifier
{
    Task<VerifiedGoogleAccount> VerifyAsync(string credential, CancellationToken cancellationToken = default);
}

internal sealed class GoogleIdentityVerifier(IConfiguration configuration) : IGoogleIdentityVerifier
{
    internal const string ClientIdKey = "Authentication:Google:ClientId";

    public async Task<VerifiedGoogleAccount> VerifyAsync(string credential, CancellationToken cancellationToken = default)
    {
        string? clientId = configuration[ClientIdKey];
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new NotFoundException("Google sign-in is disabled.").Localized<IdentityResources>("Identity.GoogleDisabled");
        }

        GoogleJsonWebSignature.Payload payload;
        try
        {
            var settings = new GoogleJsonWebSignature.ValidationSettings { Audience = [clientId] };
            payload = await GoogleJsonWebSignature.ValidateAsync(credential, settings)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidJwtException)
        {
            throw InvalidCredential();
        }

        if (!payload.EmailVerified || string.IsNullOrWhiteSpace(payload.Email) || string.IsNullOrWhiteSpace(payload.Subject))
        {
            throw InvalidCredential();
        }

        return new VerifiedGoogleAccount(payload.Subject, payload.Email);
    }

    private static CustomException InvalidCredential() =>
        new UnauthorizedException("Invalid Google credential.").Localized<IdentityResources>("Identity.GoogleInvalid");
}
