namespace FSH.Modules.Multitenancy.Contracts;

public interface IGoogleMembershipDirectory
{
    Task<string?> FindUserAsync(string subject, string tenantId, CancellationToken cancellationToken = default);
    Task<string?> FindFounderUserIdAsync(string tenantId, CancellationToken cancellationToken = default);
}
