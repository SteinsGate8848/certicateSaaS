using FSH.Modules.Multitenancy.Contracts;
using FSH.Modules.Multitenancy.Data;
using FSH.Modules.Multitenancy.Domain;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Multitenancy.Services;

internal sealed class GoogleMembershipDirectory(TenantDbContext database) : IGoogleMembershipDirectory
{
    public Task<string?> FindUserAsync(string subject, string tenantId, CancellationToken cancellationToken = default)
    {
        return database.Set<GoogleMembership>()
            .Where(row => row.Subject == subject && row.TenantId == tenantId)
            .Select(row => row.UserId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<string?> FindFounderUserIdAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        return database.Set<GoogleMembership>()
            .Where(row => row.IsFounder && row.TenantId == tenantId)
            .Select(row => row.UserId)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
