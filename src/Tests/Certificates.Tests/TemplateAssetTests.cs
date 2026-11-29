using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts.Authorization;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1.Drafts;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class TemplateAssetTests
{
    [Fact]
    public async Task CanReadAsync_Should_RequirePublishedFileAndPermission_WhenSourceDraftIsGone()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var tenant = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        tenant.MultiTenantContext.Returns(new MultiTenantContext<AppTenantInfo>(new AppTenantInfo("acme", "acme")));
        var options = new DbContextOptionsBuilder<CertificatesDbContext>().UseSqlite(connection).Options;
        await using var db = new CertificatesDbContext(tenant, options, Options.Create(new DatabaseOptions()), Substitute.For<IHostEnvironment>());
        await db.Database.EnsureCreatedAsync();

        var file = new FileAccessContext(Guid.NewGuid(), "CertificateDraft", Guid.NewGuid(), "designer", 1);
        db.TemplateVersions.Add(new CertificateTemplateVersion
        {
            TemplateId = Guid.NewGuid(), VersionNumber = 1, Name = "Published", Scene = new CertificateDraft().Scene,
            AssetIds = [file.FileAssetId], IdempotencyKey = "publish", RequestHash = "hash"
        });
        await db.SaveChangesAsync();
        var permissions = Substitute.For<IUserPermissionService>();
        permissions.HasPermissionAsync("reader", CertificatePermissions.View, Arg.Any<CancellationToken>()).Returns(true);
        var policy = new DraftFilePolicy(db, permissions);

        (await policy.CanReadAsync(file, "reader", CancellationToken.None)).ShouldBeTrue();
        (await policy.CanReadAsync(file with { FileAssetId = Guid.NewGuid() }, "reader", CancellationToken.None)).ShouldBeFalse();
        (await policy.CanReadAsync(file, "stranger", CancellationToken.None)).ShouldBeFalse();
    }
}
