using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence.Context;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Certificates.Data;

public sealed class CertificatesDbContext(
    IMultiTenantContextAccessor<AppTenantInfo> tenant, DbContextOptions<CertificatesDbContext> options,
    IOptions<DatabaseOptions> settings, IHostEnvironment environment)
    : BaseDbContext(tenant, options, settings, environment)
{
    public DbSet<CertificateTemplateVersion> TemplateVersions => Set<CertificateTemplateVersion>();
    public DbSet<CertificateBatch> Batches => Set<CertificateBatch>();
    public DbSet<CertificateDraft> Drafts => Set<CertificateDraft>();
    public DbSet<CertificateEditJob> EditJobs => Set<CertificateEditJob>();

    /// <summary>Applies tenant database settings, then disables sensitive EF logging for scene and prompt values.</summary>
    /// <param name="optionsBuilder">EF options for this tenant-scoped context.</param>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        base.OnConfiguring(optionsBuilder);
        // Drafts and edit jobs can contain recipient details and private design instructions.
        optionsBuilder.EnableSensitiveDataLogging(false);
    }

    /// <summary>Maps draft revisions, job leases and tenant-scoped idempotency keys before applying the shared tenant conventions.</summary>
    /// <param name="modelBuilder">EF model to configure for the certificates schema.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema("certificates");
        var draft = modelBuilder.Entity<CertificateDraft>();
        draft.Property(x => x.Scene).HasColumnType("jsonb");
        draft.Property(x => x.Revision).IsConcurrencyToken();

        var version = modelBuilder.Entity<CertificateTemplateVersion>();
        version.Property<string>("TenantId").HasMaxLength(64);
        version.Property(x => x.Name).HasMaxLength(160);
        version.Property(x => x.IdempotencyKey).HasMaxLength(128);
        version.Property(x => x.Scene).HasColumnType("jsonb");
        version.HasIndex("TenantId", nameof(CertificateTemplateVersion.TemplateId), nameof(CertificateTemplateVersion.VersionNumber)).IsUnique();
        version.HasIndex("TenantId", nameof(CertificateTemplateVersion.IdempotencyKey)).IsUnique();

        var batch = modelBuilder.Entity<CertificateBatch>();
        batch.Property<string>("TenantId").HasMaxLength(64);
        batch.Property(x => x.Name).HasMaxLength(160);
        batch.Property(x => x.IdempotencyKey).HasMaxLength(128);
        batch.Property(x => x.Status).HasMaxLength(32);
        batch.HasIndex("TenantId", nameof(CertificateBatch.IdempotencyKey)).IsUnique();
        batch.HasOne<CertificateTemplateVersion>().WithMany()
            .HasForeignKey(x => x.TemplateVersionId).OnDelete(DeleteBehavior.Restrict);

        var job = modelBuilder.Entity<CertificateEditJob>();
        job.Property<string>("TenantId").HasMaxLength(64);
        job.Property(x => x.IdempotencyKey).HasMaxLength(128);
        job.HasIndex("TenantId", nameof(CertificateEditJob.IdempotencyKey)).IsUnique();
        job.HasIndex("TenantId", nameof(CertificateEditJob.CreatedUtc));
        job.HasIndex(x => x.CandidateId).IsUnique();
        job.Property(x => x.LeaseId).IsConcurrencyToken();
        job.Property(x => x.BaseScene).HasColumnType("jsonb");
        job.Property(x => x.ResultJson).HasColumnType("jsonb");
        job.HasOne<CertificateDraft>().WithMany().HasForeignKey(x => x.DraftId);
        base.OnModelCreating(modelBuilder);
    }
}
