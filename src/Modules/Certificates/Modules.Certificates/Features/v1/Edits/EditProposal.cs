using System.Text.Json;
using System.Text.Json.Nodes;
using FSH.Modules.Certificates.Features.v1.Drafts;

namespace FSH.Modules.Certificates.Features.v1.Edits;

internal static class EditProposal
{
    /// <summary>Resolves an explicit selection or finds unlocked text layers for an unselected request.</summary>
    /// <param name="scene">Validated base scene for this revision.</param>
    /// <param name="selection">User-selected IDs. An empty selection triggers heading discovery.</param>
    /// <returns>Eligible target IDs, possibly empty or ambiguous.</returns>
    /// <exception cref="StudioException">An explicit ID is duplicated, locked or absent.</exception>
    internal static string[] ResolveTargets(JsonElement scene, string[] selection)
    {
        var unlocked = scene.GetProperty("elements").EnumerateArray().Where(e => !e.GetProperty("locked").GetBoolean()).ToArray();
        if (selection.Length == 0)
        {
            // Without a selection ask about text headings first; never silently edit multiple possible headings.
            return unlocked.Where(e => e.GetProperty("kind").GetString() == "text")
                .Select(e => e.GetProperty("id").GetString()!).ToArray();
        }
        var available = unlocked.Select(e => e.GetProperty("id").GetString()).ToHashSet(StringComparer.Ordinal);
        if (!selection.All(available.Contains) || selection.Distinct(StringComparer.Ordinal).Count() != selection.Length)
        {
            throw new StudioException(422, "INVALID_SELECTION", "targetElementIds");
        }
        return selection;
    }

    /// <summary>Builds the clarification result for an ambiguous selection.</summary>
    /// <param name="ids">Eligible layer IDs the client can offer to the user.</param>
    /// <returns>A question and element IDs for a follow-up request.</returns>
    internal static JsonElement Clarify(string[] ids)
    {
        return JsonSerializer.SerializeToElement(new { outcome = "needsClarification", question = "Which element would you like to edit?", elementIds = ids });
    }

    /// <summary>Applies allowlisted changes to a copy of the base scene or validates a clarification question.</summary>
    /// <param name="scene">Validated base scene. Its contents remain available for comparison.</param>
    /// <param name="revision">Base revision the candidate must later be applied against.</param>
    /// <param name="candidateId">Server-generated ID to attach to a proposal.</param>
    /// <param name="targets">Unlocked IDs previously resolved against this scene.</param>
    /// <param name="response">Untrusted JSON from the text provider.</param>
    /// <returns>A clarification result or a complete, validated candidate with its changed element IDs. Persistence belongs to the worker.</returns>
    /// <exception cref="StudioException">The response requests an unsupported change, produces no change or violates a scene rule.</exception>
    internal static JsonElement Merge(JsonElement scene, int revision, Guid candidateId, string[] targets, JsonElement response)
    {
        string? outcome = StringProperty(response, "outcome");
        if (outcome == "needsClarification")
        {
            string? question = StringProperty(response, "question");
            if (string.IsNullOrWhiteSpace(question) || question.Length > 300 || !response.TryGetProperty("elementIds", out var ids) ||
                ids.ValueKind != JsonValueKind.Array)
            {
                throw InvalidOutput();
            }
            string[] options = ids.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? i.GetString()! : "").ToArray();
            if (options.Length == 0 || !options.All(id => targets.Contains(id, StringComparer.Ordinal)))
            {
                throw InvalidOutput();
            }
            return JsonSerializer.SerializeToElement(new { outcome, question, elementIds = options });
        }
        if (outcome != "proposal" || !response.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array ||
            changes.GetArrayLength() is 0 or > 200)
        {
            throw InvalidOutput();
        }

        // Start from the saved revision. Only leaf assignments against the approved selection are possible.
        JsonNode candidate = JsonNode.Parse(scene.GetRawText())!;
        var elements = candidate["elements"]!.AsArray().ToDictionary(e => (string)e!["id"]!, e => e!.AsObject(), StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var assignments = new HashSet<(string, string)>();
        foreach (JsonElement change in changes.EnumerateArray())
        {
            string? id = StringProperty(change, "elementId");
            string? property = StringProperty(change, "property");
            if (id is null || property is null || !targets.Contains(id, StringComparer.Ordinal) ||
                !change.TryGetProperty("value", out var value) || !assignments.Add((id, property)))
            {
                throw InvalidOutput();
            }
            var element = elements[id];
            JsonObject owner = element;
            string key = property;
            switch (property)
            {
                case "text" when (string?)element["kind"] == "text":
                case "boxMm":
                    break;
                case "style.color" or "style.sizePt" or "style.minSizePt" or "style.fontId" or "style.align" or "style.overflow" or "style.maxLines"
                    when element["style"] is JsonObject style:
                    owner = style;
                    key = property[6..];
                    break;
                default:
                    throw InvalidOutput();
            }
            JsonNode? replacement = JsonNode.Parse(value.GetRawText());
            if (!JsonNode.DeepEquals(owner[key], replacement))
            {
                owner[key] = replacement;
                changed.Add(id);
            }
        }
        if (changed.Count == 0)
        {
            throw InvalidOutput();
        }
        JsonElement complete = JsonSerializer.SerializeToElement(candidate);
        SceneRules.Validate(complete);
        SceneRules.ValidateTransition(scene, complete);
        return JsonSerializer.SerializeToElement(new { outcome, candidateId, baseRevision = revision, changedElementIds = changed, scene = complete });
    }

    /// <summary>Reads an optional string from untrusted provider JSON.</summary>
    /// <param name="value">JSON value that may contain the property.</param>
    /// <param name="key">Property name to look up.</param>
    /// <returns>The string, or null if the object or property has the wrong shape.</returns>
    private static string? StringProperty(JsonElement value, string key)
    {
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    }

    /// <summary>Creates the error used when a provider reply cannot become a valid edit.</summary>
    /// <returns>An AI_OUTPUT_INVALID exception for the worker's validation and repair path.</returns>
    private static StudioException InvalidOutput()
    {
        return new StudioException(422, "AI_OUTPUT_INVALID");
    }
}
