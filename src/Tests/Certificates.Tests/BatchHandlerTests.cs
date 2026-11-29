using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Context;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Batches;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class BatchHandlerTests
{
    /// <summary>Checks that refreshing reads saved progress and replaying creation still returns the original version and initial receipt.</summary>
    [Fact]
    public async Task Handle_Should_KeepInitialReceiptAndVersion_WhenNewerVersionAndBatchProgressExist()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("hashtextextended", (string _, int salt) => salt);
        connection.CreateFunction("pg_advisory_xact_lock", (int salt) => salt);
        var tenant = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        tenant.MultiTenantContext.Returns(new MultiTenantContext<AppTenantInfo>(new AppTenantInfo("acme", "acme")));
        var options = new DbContextOptionsBuilder<CertificatesDbContext>().UseSqlite(connection).Options;
        await using var db = new CertificatesDbContext(tenant, options, Options.Create(new DatabaseOptions()), Substitute.For<IHostEnvironment>());
        await db.Database.EnsureCreatedAsync();
        var user = Substitute.For<ICurrentUser>();
        user.GetTenant().Returns("acme");
        var create = new CreateBatchHandler(db, user, NullLogger<CreateBatchHandler>.Instance);
        var version = new CertificateTemplateVersion
        {
            TemplateId = Guid.NewGuid(), Name = "Workshop", VersionNumber = 1,
            Scene = new CertificateDraft().Scene, IdempotencyKey = "v1", RequestHash = "v1"
        };
        db.TemplateVersions.Add(version);
        await db.SaveChangesAsync();

        var command = new CreateBatchCommand(new CreateBatchRequest("Workshop batch", version.Id), "batch-key");
        BatchDto initial = await create.Handle(command, CancellationToken.None);
        var batch = await db.Batches.SingleAsync();
        batch.DataRevision = 1;
        batch.ImportId = Guid.NewGuid();
        db.TemplateVersions.Add(new CertificateTemplateVersion
        {
            TemplateId = version.TemplateId, Name = "New title", VersionNumber = 2, Scene = version.Scene,
            IdempotencyKey = "v2", RequestHash = "v2"
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var detail = await new GetBatchHandler(db).Handle(new GetBatchQuery(initial.BatchId), CancellationToken.None);
        detail.TemplateVersionId.ShouldBe(version.Id);
        detail.DataRevision.ShouldBe(1);
        detail.ImportId.ShouldBe(batch.ImportId);
        BatchDto replay = await create.Handle(command, CancellationToken.None);
        replay.BatchId.ShouldBe(initial.BatchId);
        replay.CreatedAt.ShouldBe(initial.CreatedAt);
        replay.DataRevision.ShouldBe(0);
        replay.ImportId.ShouldBeNull();
        var different = command with { Request = command.Request with { Name = "Different" } };
        var conflict = await Should.ThrowAsync<StudioException>(async () => await create.Handle(different, CancellationToken.None));
        conflict.Code.ShouldBe("IDEMPOTENCY_CONFLICT");
        (await db.Batches.CountAsync()).ShouldBe(1);
    }
}
