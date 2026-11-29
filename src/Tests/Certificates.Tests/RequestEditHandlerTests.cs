using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Context;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Edits;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class RequestEditHandlerTests
{
    [Fact]
    public async Task Handle_Should_ReplayReservedJob_AndRejectNewJob_WhenQuotaIsExhausted()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        // This single-connection test exercises quota and replay order. PostgreSQL serializes live requests.
        connection.CreateFunction("hashtextextended", (string _, int salt) => salt);
        connection.CreateFunction("pg_advisory_xact_lock", (int salt) => salt);
        var accessor = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        accessor.MultiTenantContext.Returns(new MultiTenantContext<AppTenantInfo>(new AppTenantInfo("acme", "acme")));
        var options = new DbContextOptionsBuilder<CertificatesDbContext>().UseSqlite(connection).Options;
        await using var db = new CertificatesDbContext(accessor, options, Options.Create(new DatabaseOptions()), Substitute.For<IHostEnvironment>());
        await db.Database.EnsureCreatedAsync();
        var draft = new CertificateDraft();
        db.Drafts.Add(draft);
        await db.SaveChangesAsync();
        var user = Substitute.For<ICurrentUser>();
        user.GetTenant().Returns("acme");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CertificateAI:Text:ActiveProvider"] = "DeepSeek",
            ["CertificateAI:Text:Providers:DeepSeek:ModelId"] = "fixture",
            ["CertificateAI:Text:MonthlyFreeEdits"] = "1"
        }).Build();
        var handler = new RequestEditHandler(db, user, config, Substitute.For<IJobService>(), NullLogger<RequestEditHandler>.Instance,
            new FSH.Modules.Certificates.Features.v1.Drafts.DraftAssetAccess(Substitute.For<Mediator.IMediator>(), db));
        var command = new RequestEditCommand(draft.Id, "first", new ReviseRequest(1, "revise", "Which heading?", [], []));
        const string key = "DEEPSEEK_API_KEY";
        string? original = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, null);
            var missing = await Should.ThrowAsync<StudioException>(async () => await handler.Handle(command, CancellationToken.None));
            missing.Status.ShouldBe(503);
            Environment.SetEnvironmentVariable(key, "test-process-only");
            JobRef first = await handler.Handle(command, CancellationToken.None);
            JobRef replay = await handler.Handle(command, CancellationToken.None);
            var rejected = await Should.ThrowAsync<StudioException>(async () =>
                await handler.Handle(command with { IdempotencyKey = "second" }, CancellationToken.None));

            replay.ShouldBe(first);
            rejected.Status.ShouldBe(429);
            rejected.Code.ShouldBe("AI_QUOTA_EXCEEDED");
            (await db.EditJobs.CountAsync()).ShouldBe(1);
            (await db.Drafts.SingleAsync()).Revision.ShouldBe(1);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, original);
        }
    }
}
