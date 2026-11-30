using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence.Context;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Certificates.Data;

public sealed class CertificatesDbContext(
    IMultiTenantContextAccessor<AppTenantInfo> tenant, DbContextOptions<CertificatesDbContext> options,
    IOptions<DatabaseOptions> settings, IHostEnvironment environment)
    : BaseDbContext(tenant, options, settings, environment)
{
    public DbSet<CertificateTemplateVersion> TemplateVersions => Set<CertificateTemplateVersion>();
    public DbSet<CertificateRosterOperation> RosterOperations => Set<CertificateRosterOperation>();
    public DbSet<CertificateOrder> Orders => Set<CertificateOrder>();
    public DbSet<CertificateOrderLine> OrderLines => Set<CertificateOrderLine>();
    public DbSet<CertificateImport> Imports => Set<CertificateImport>();
    public DbSet<CertificateBatch> Batches => Set<CertificateBatch>();
    public DbSet<CertificateDraft> Drafts => Set<CertificateDraft>();
    public DbSet<CertificateEditJob> EditJobs => Set<CertificateEditJob>();

    /// <summary>Installs the tenant in a fresh scope before resolving its database context.</summary>
    /// <param name="scope">Worker-owned scope that controls the context lifetime.</param>
    /// <param name="tenant">Tenant whose data the job may access.</param>
    /// <returns>The certificate database context bound to that tenant.</returns>
    internal static CertificatesDbContext ResolveDatabase(IServiceScope scope, AppTenantInfo tenant)
    {
        scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>().MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);
        return scope.ServiceProvider.GetRequiredService<CertificatesDbContext>();
    }

    /// <summary>Locks a tenant-visible batch until the enclosing transaction ends, serializing import admission and publication.</summary>
    internal async Task<CertificateBatch> LockBatchAsync(Guid id, CancellationToken ct)
    {
        string? tenantId = TenantInfo?.Id;
        return await Batches.FromSqlInterpolated($"""SELECT * FROM certificates."Batches" WHERE "Id" = {id} AND "TenantId" = {tenantId} FOR UPDATE""")
            .SingleOrDefaultAsync(ct).ConfigureAwait(false) ?? throw new Features.v1.StudioException(404, "BATCH_NOT_FOUND");
    }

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

        var order = modelBuilder.Entity<CertificateOrder>();
        order.Property(o => o.HistoryJson).HasColumnType("jsonb").HasDefaultValue("[]");
        order.HasIndex(o => o.QuoteId).IsUnique();
        order.HasIndex(o => new { o.Status, o.DeadlineUtc });
        order.HasOne<CertificateBatch>().WithMany().HasForeignKey(o => o.BatchId);
        order.HasOne<CertificateRosterOperation>().WithMany().HasForeignKey(o => o.QuoteId).OnDelete(DeleteBehavior.Restrict);
        var line = modelBuilder.Entity<CertificateOrderLine>();
        line.HasKey(l => new { l.OrderId, l.Number });
        line.HasOne<CertificateOrder>().WithMany().HasForeignKey(l => l.OrderId);
        line.HasIndex(l => new { l.BatchId, l.Number }).IsUnique().HasFilter("\"Billable\" AND \"PdfFileId\" IS NOT NULL");

        var import = modelBuilder.Entity<CertificateImport>();
        import.Property<string>("TenantId").HasMaxLength(64);
        import.Property(x => x.IdempotencyKey).HasMaxLength(128);
        import.Property(x => x.Status).HasMaxLength(32);
        import.Property(x => x.LeaseId).IsConcurrencyToken();
        import.Property(x => x.ConfirmedRulesJson).HasColumnType("jsonb");
        import.Property(x => x.OverridesJson).HasColumnType("jsonb");
        import.Property(x => x.RecordsJson).HasColumnType("jsonb");
        import.Property(x => x.ColumnsJson).HasColumnType("jsonb");
        import.Property(x => x.SamplesJson).HasColumnType("jsonb");
        import.HasIndex("TenantId", nameof(CertificateImport.IdempotencyKey)).IsUnique();
        import.HasIndex(x => x.JobId).IsUnique();
        import.HasIndex("TenantId", nameof(CertificateImport.Status), nameof(CertificateImport.LeaseUntilUtc));
        import.HasOne<CertificateBatch>().WithMany().HasForeignKey(x => x.BatchId);

        var review = modelBuilder.Entity<CertificateRosterOperation>();
        review.Property<string>("TenantId").HasMaxLength(64);
        review.Property(x => x.Key).HasMaxLength(128);
        review.HasIndex("TenantId", nameof(CertificateRosterOperation.Key)).IsUnique();
        review.HasIndex("TenantId", nameof(CertificateRosterOperation.Kind), nameof(CertificateRosterOperation.Status));
        review.HasOne<CertificateImport>().WithMany().HasForeignKey(x => x.ImportId);
        review.Property(x => x.RequestJson).HasColumnType("jsonb");
        review.Property(x => x.ResultJson).HasColumnType("jsonb");
        review.Property(x => x.ReceiptJson).HasColumnType("jsonb");
        review.Property(x => x.IssuesJson).HasColumnType("jsonb");
        review.Property(x => x.RowGroupsJson).HasColumnType("jsonb");
        review.Property(x => x.OverridesJson).HasColumnType("jsonb");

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
