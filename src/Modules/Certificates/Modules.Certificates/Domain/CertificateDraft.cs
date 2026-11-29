using System.Text.Json;
using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Domain;

public sealed class CertificateDraft
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public int Revision { get; private set; } = 1;
    public string Scene { get; private set; } = """{"schemaVersion":1,"page":{"widthMm":297,"heightMm":210,"backgroundColor":"#FFFFFF"},"fields":[],"elements":[]}""";

    /// <summary>Replaces the in-memory scene and advances the revision once. The save handler validates the scene and commits the change.</summary>
    /// <param name="scene">Complete, validated scene for the expected revision.</param>
    public void Save(JsonElement scene)
    {
        Scene = scene.GetRawText();
        Revision++;
    }

    /// <summary>Builds the response for the current draft and revision.</summary>
    /// <returns>A snapshot containing the draft ID and its parsed scene.</returns>
    public DraftDto ToDto()
    {
        return new DraftDto(Id, Revision, null, JsonSerializer.Deserialize<JsonElement>(Scene));
    }
}
