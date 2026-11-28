using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Multitenancy.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Multitenancy.Data;

internal sealed class GoogleMembershipConfiguration : IEntityTypeConfiguration<GoogleMembership>
{
    public void Configure(EntityTypeBuilder<GoogleMembership> builder)
    {
        builder.ToTable("GoogleMemberships", TenantDbContext.Schema);
        builder.HasKey(row => new { row.Subject, row.TenantId });
        builder.Property(row => row.Subject).HasMaxLength(255);
        builder.HasIndex(row => new { row.TenantId, row.UserId }).IsUnique();
        builder.HasOne<AppTenantInfo>().WithMany().HasForeignKey(row => row.TenantId);
    }
}
