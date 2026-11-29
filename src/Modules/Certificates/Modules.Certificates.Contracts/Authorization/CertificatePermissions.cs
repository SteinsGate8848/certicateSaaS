using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Certificates.Contracts.Authorization;

public static class CertificatePermissions
{
    private const string Resource = "Certificates.Drafts";
    public const string View = "Permissions." + Resource + ".View";
    public const string Design = "Permissions." + Resource + ".Design";

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View certificate drafts", ActionConstants.View, Resource, IsBasic: true),
        new("Design certificate drafts", "Design", Resource, IsBasic: true)
    ];
}
