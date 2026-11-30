using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Certificates.Contracts.Authorization;

public static class CertificatePermissions
{
    private const string Resource = "Certificates.Drafts";
    public const string View = "Permissions." + Resource + ".View";
    public const string Design = "Permissions." + Resource + ".Design";

    private const string Operations = "Certificates.Operations";
    public const string OperationsView = "Permissions." + Operations + ".View";
    public const string OperationsRetry = "Permissions." + Operations + ".Retry";

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View certificate drafts", ActionConstants.View, Resource, IsBasic: true),
        new("Design certificate drafts", "Design", Resource, IsBasic: true),
        new("View certificate operations", ActionConstants.View, Operations, IsRoot: true),
        new("Retry certificate delivery failures", "Retry", Operations, IsRoot: true)
    ];
}
