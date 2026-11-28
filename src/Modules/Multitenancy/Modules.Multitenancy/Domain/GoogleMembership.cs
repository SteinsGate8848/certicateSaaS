namespace FSH.Modules.Multitenancy.Domain;

public sealed class GoogleMembership
{
    public bool IsFounder { get; init; }
    public required string Subject { get; init; }
    public required string TenantId { get; init; }
    public required string UserId { get; init; }
}
