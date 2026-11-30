namespace FSH.Modules.Certificates.Features.v1;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1032", Justification = "A studio error requires an HTTP status and a stable code.")]
public sealed class StudioException(int status, string code, string? field = null, int? revision = null, Guid? orderId = null) : Exception(code)
{
    internal Guid? OrderId { get; } = orderId;
    internal int Status { get; } = status;
    internal string Code { get; } = code;
    internal string? Field { get; } = field;
    internal int? Revision { get; } = revision;

    /// <summary>Creates a validation failure for a specific scene property.</summary>
    /// <param name="path">Path the client can use to locate the invalid value.</param>
    /// <returns>An INVALID_SCENE error mapped to HTTP 422.</returns>
    internal static StudioException Invalid(string path)
    {
        return new StudioException(422, "INVALID_SCENE", path);
    }

    /// <summary>Creates a conflict response when a writer has an obsolete draft revision.</summary>
    /// <param name="revision">Revision currently stored for the draft.</param>
    /// <returns>A DRAFT_REVISION_CONFLICT error mapped to HTTP 409 with the current revision.</returns>
    internal static StudioException Conflict(int revision)
    {
        return new StudioException(409, "DRAFT_REVISION_CONFLICT", revision: revision);
    }
}
