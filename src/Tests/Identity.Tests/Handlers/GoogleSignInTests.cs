using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Identity.Contracts.Services;
using FSH.Modules.Identity.Contracts.v1.Tokens.Google;
using FSH.Modules.Identity.Features.v1.Tokens.Google;
using FSH.Modules.Multitenancy.Contracts;
using Mediator;
using FSH.Modules.Multitenancy.Contracts.v1.CreateTenant;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Shouldly;

namespace Identity.Tests.Handlers;

public sealed class GoogleSignInTests
{
    [Fact]
    public async Task Handle_Should_RejectRootBeforeValidatingCredentials()
    {
        var context = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        context.MultiTenantContext.TenantInfo.Returns(new AppTenantInfo { Id = "root" });
        var verifier = Substitute.For<IGoogleIdentityVerifier>();
        var handler = new GoogleSignInCommandHandler(verifier, context, Substitute.For<IGoogleMembershipDirectory>(),
            Substitute.For<IIdentityService>(), Substitute.For<IMediator>(), null!);

        await Should.ThrowAsync<ForbiddenException>(async () =>
            await handler.Handle(new GoogleSignInCommand("credential"), CancellationToken.None));

        verifier.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_Should_RejectAccessToAnotherWorkspace()
    {
        var context = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        context.MultiTenantContext.TenantInfo.Returns(new AppTenantInfo { Id = "acme" });
        var verifier = Substitute.For<IGoogleIdentityVerifier>();
        verifier.VerifyAsync("credential", CancellationToken.None).Returns(new VerifiedGoogleAccount("subject", "teacher@example.org"));
        var directory = Substitute.For<IGoogleMembershipDirectory>();
        directory.FindUserAsync("subject", "acme", CancellationToken.None).Returns((string?)null);
        var identity = Substitute.For<IIdentityService>();
        var handler = new GoogleSignInCommandHandler(verifier, context, directory, identity, Substitute.For<IMediator>(), null!);

        var error = await Should.ThrowAsync<UnauthorizedException>(async () =>
            await handler.Handle(new GoogleSignInCommand("credential"), CancellationToken.None));

        error.MessageKey.ShouldBe("Identity.GoogleWorkspaceDenied");
        identity.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task Verify_Should_RejectMalformedCredentialWithConfiguredAudience()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [GoogleIdentityVerifier.ClientIdKey] = "web-client.apps.googleusercontent.com",
        }).Build();
        var verifier = new GoogleIdentityVerifier(config);

        var error = await Should.ThrowAsync<UnauthorizedException>(() => verifier.VerifyAsync("invalid"));
        error.MessageKey.ShouldBe("Identity.GoogleInvalid");
    }

    [Fact]
    public async Task Handle_Should_UseVerifiedFounderAndDefaultPlan_WhenCreatingOrganization()
    {
        var verifier = Substitute.For<IGoogleIdentityVerifier>();
        verifier.VerifyAsync("credential", CancellationToken.None)
            .Returns(new VerifiedGoogleAccount("stable-subject", "founder@example.org"));
        var mediator = Substitute.For<IMediator>();
        var id = GoogleWorkspaceId.ForSubject("stable-subject");
#pragma warning disable CA2012 // NSubstitute records this call to configure the mediator's ValueTask.
        mediator.Send(Arg.Any<CreateTenantCommand>(), CancellationToken.None)
            .Returns(new ValueTask<CreateTenantCommandResponse>(new CreateTenantCommandResponse(id, "job", "Pending")));
#pragma warning restore CA2012
        var handler = new CreateGoogleWorkspaceCommandHandler(verifier, Substitute.For<ITenantService>(), mediator);

        var result = await handler.Handle(new CreateGoogleWorkspaceCommand("credential"), CancellationToken.None);

        result.TenantId.ShouldBe(id);
        string expectedName = $"founder's workspace ({id[^12..]})";
        await mediator.Received(1).Send(Arg.Is<CreateTenantCommand>(command =>
            command.Id == id && command.Name == expectedName && command.GoogleOwnerSubject == "stable-subject"
            && command.AdminEmail == "founder@example.org" && command.ConnectionString == null && command.PlanKey == null),
            CancellationToken.None);
    }

    [Fact]
    public void CreateTenant_Should_IgnoreGoogleOwnerInExternalRequest()
    {
        var command = JsonSerializer.Deserialize<CreateTenantCommand>(
            """{"Id":"school","Name":"School","GoogleOwnerSubject":"unverified"}""");
        command.ShouldNotBeNull().GoogleOwnerSubject.ShouldBeNull();
    }

    [Fact]
    public void Create_Should_RequireGoogleCredential()
    {
        var result = new CreateGoogleWorkspaceCommandValidator().Validate(new CreateGoogleWorkspaceCommand(""));
        result.IsValid.ShouldBeFalse();
        result.Errors.Count.ShouldBe(1);
    }
}
