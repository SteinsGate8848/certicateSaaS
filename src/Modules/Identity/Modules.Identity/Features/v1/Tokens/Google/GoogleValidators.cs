using FluentValidation;
using FSH.Modules.Identity.Contracts.v1.Tokens.Google;

namespace FSH.Modules.Identity.Features.v1.Tokens.Google;

public sealed class CreateGoogleWorkspaceCommandValidator : AbstractValidator<CreateGoogleWorkspaceCommand>
{
    public CreateGoogleWorkspaceCommandValidator()
    {
        RuleFor(row => row.Credential).NotEmpty().MaximumLength(8192);
    }
}

public sealed class GoogleSignInCommandValidator : AbstractValidator<GoogleSignInCommand>
{
    public GoogleSignInCommandValidator()
    {
        RuleFor(row => row.Credential).NotEmpty().MaximumLength(8192);
        RuleFor(row => row.TwoFactorCode).MaximumLength(16);
    }
}
