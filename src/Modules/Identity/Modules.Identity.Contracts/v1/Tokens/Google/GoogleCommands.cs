using FSH.Modules.Identity.Contracts.DTOs;
using Mediator;

namespace FSH.Modules.Identity.Contracts.v1.Tokens.Google;

public sealed record GoogleWorkspaceRegistration(string TenantId, string Status);
public sealed record CreateGoogleWorkspaceCommand(string Credential) : ICommand<GoogleWorkspaceRegistration>;
public sealed record GoogleSignInCommand(string Credential, string? TwoFactorCode = null) : ICommand<TokenResponse>;
