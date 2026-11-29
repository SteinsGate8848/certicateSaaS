using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Domain;

/// <summary>An immutable publication. Versions with the same template ID form one tenant asset.</summary>
public sealed class CertificateTemplateVersion
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TemplateId { get; init; }
    public int VersionNumber { get; init; }
    public string Name { get; init; } = default!;
    public string Scene { get; init; } = default!;
    public Guid[] AssetIds { get; init; } = [];
    public DateTime PublishedAt { get; init; } = DateTime.UtcNow;
    public string IdempotencyKey { get; init; } = default!;
    public string RequestHash { get; init; } = default!;

    /// <summary>Returns public version metadata without exposing the private scene or replay key.</summary>
    public TemplateVersionDto ToDto()
    {
        return new(TemplateId, Id, VersionNumber, Name, null, PublishedAt);
    }
}
