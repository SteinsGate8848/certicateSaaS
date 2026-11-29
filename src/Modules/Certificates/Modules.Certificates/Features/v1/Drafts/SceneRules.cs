using System.Text.Json;
using System.Text.Json.Nodes;

namespace FSH.Modules.Certificates.Features.v1.Drafts;

internal static class SceneRules
{
    /// <summary>Checks the scene schema, supported paper dimensions, geometry, styles and field bindings in memory.</summary>
    /// <param name="scene">Untrusted full scene from a save request or a proposed edit. The caller checks file ownership separately.</param>
    /// <exception cref="StudioException">A required property is missing or invalid. The error identifies the first failing path.</exception>
    internal static void Validate(JsonElement scene)
    {
        Object(scene, "scene", ["schemaVersion", "page", "fields", "elements"]);
        Require(Integer(scene, "schemaVersion", "scene") == 1, "schemaVersion");
        JsonElement page = Member(scene, "page", "page");
        Object(page, "page", ["widthMm", "heightMm", "backgroundColor"]);
        decimal width = Number(page, "widthMm", "page");
        decimal height = Number(page, "heightMm", "page");
        (decimal shortSide, decimal longSide) = (Math.Min(width, height), Math.Max(width, height));
        Require((shortSide, longSide) is (210, 297) or (215.9m, 279.4m), "page");
        Color(page, "backgroundColor", "page");

        var fieldKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (field, index) in Items(scene, "fields", 64))
        {
            string path = $"fields[{index}]";
            Object(field, path, ["key", "label", "type", "required", "sample", "displayFormat"]);
            Require(fieldKeys.Add(Text(field, "key", path, 100)), path + ".key");
            Text(field, "label", path, 200);
            string type = Text(field, "type", path, 10);
            Require(type is "text" or "date", path + ".type");
            Boolean(field, "required", path);
            if (field.TryGetProperty("sample", out _))
            {
                Text(field, "sample", path, 1000, allowEmpty: true);
            }
            if (type == "date")
            {
                Text(field, "displayFormat", path, 80);
            }
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (element, index) in Items(scene, "elements", 200))
        {
            string path = $"elements[{index}]";
            string kind = Text(element, "kind", path, 12);
            string[] attributes = kind switch
            {
                "text" => ["text", "style"],
                "field" => ["fieldKey", "style"],
                "image" => ["fileAssetId", "fit", "role"],
                _ => throw StudioException.Invalid(path + ".kind")
            };
            Object(element, path, ["id", "kind", "locked", "boxMm", .. attributes]);
            Require(ids.Add(Text(element, "id", path, 100)), path + ".id");
            Boolean(element, "locked", path);
            ValidateBox(Member(element, "boxMm", path + ".boxMm"), width, height, path + ".boxMm");
            if (kind == "image")
            {
                Require(Guid.TryParseExact(Text(element, "fileAssetId", path, 36), "D", out Guid fileId) && fileId != Guid.Empty, path + ".fileAssetId");
                Require(Text(element, "fit", path, 10) is "contain" or "cover", path + ".fit");
                Require(Text(element, "role", path, 20) is "signature" or "background" or "logo", path + ".role");
                continue;
            }
            if (kind == "field")
            {
                Require(fieldKeys.Contains(Text(element, "fieldKey", path, 100)), path + ".fieldKey");
            }
            else
            {
                Text(element, "text", path, 4000, allowEmpty: true);
            }
            ValidateStyle(Member(element, "style", path + ".style"), path + ".style");
        }
    }

    /// <summary>Compares two structurally valid scenes to protect locked layers and existing field bindings.</summary>
    /// <param name="previous">Saved scene at the base revision.</param>
    /// <param name="next">Proposed replacement. A locked layer may be unlocked in a separate save.</param>
    /// <exception cref="StudioException">A locked layer changed or moved in the layer order, or a retained field element changed its binding.</exception>
    /// <param name="allowNewBackground">A verified generation candidate may insert a bottom layer while preserving the order of all existing layers.</param>
    internal static void ValidateTransition(JsonElement previous, JsonElement next, bool allowNewBackground = false)
    {
        var elements = next.GetProperty("elements").EnumerateArray().Select((item, index) => (item, index))
            .ToDictionary(pair => pair.item.GetProperty("id").GetString()!, StringComparer.Ordinal);
        // A new bottom layer shifts every existing index by one without changing the stack of saved layers.
        int shift = 0;
        var nextLayers = next.GetProperty("elements");
        if (allowNewBackground && nextLayers.GetArrayLength() > 0 && nextLayers[0].TryGetProperty("role", out var role) && role.GetString() == "background")
        {
            string? bottomId = nextLayers[0].GetProperty("id").GetString();
            bool inserted = !previous.GetProperty("elements").EnumerateArray().Any(x => x.GetProperty("id").GetString() == bottomId);
            shift = inserted ? 1 : 0;
        }
        foreach (var (before, index) in Items(previous, "elements", 200))
        {
            string id = before.GetProperty("id").GetString()!;
            string path = $"elements.{id}";
            bool exists = elements.TryGetValue(id, out var after);
            if (before.GetProperty("locked").GetBoolean())
            {
                // Unlocking is a separate save. Changing content in the same request is rejected.
                Require(exists && after.index == index + shift, path + ".locked");
                JsonNode unlocked = JsonNode.Parse(before.GetRawText())!;
                unlocked["locked"] = after.item.GetProperty("locked").GetBoolean();
                Require(JsonNode.DeepEquals(unlocked, JsonNode.Parse(after.item.GetRawText())), path + ".locked");
            }
            if (exists && before.TryGetProperty("fieldKey", out var binding))
            {
                Require(after.item.TryGetProperty("fieldKey", out var current) && JsonElement.DeepEquals(binding, current), path + ".fieldKey");
            }
        }
    }

    /// <summary>Requires a positive rectangle contained within the page.</summary>
    /// <param name="box">JSON array of left, top, width and height in millimetres.</param>
    /// <param name="width">Page width in millimetres.</param>
    /// <param name="height">Page height in millimetres.</param>
    /// <param name="path">Error path for this rectangle.</param>
    private static void ValidateBox(JsonElement box, decimal width, decimal height, string path)
    {
        Require(box.ValueKind == JsonValueKind.Array && box.GetArrayLength() == 4, path);
        decimal[] values = box.EnumerateArray().Select(n => NumericValue(n, path)).ToArray();
        Require(values[0] >= 0 && values[1] >= 0 && values[2] > 0 && values[3] > 0 &&
            values[2] <= width && values[3] <= height && values[0] <= width - values[2] && values[1] <= height - values[3], path);
    }

    /// <summary>Checks the font, point sizes, line limit, alignment, overflow mode and color of a text style.</summary>
    /// <param name="style">Style object for a text or bound-field element.</param>
    /// <param name="path">Parent path used to identify invalid style properties.</param>
    private static void ValidateStyle(JsonElement style, string path)
    {
        Object(style, path, ["fontId", "sizePt", "minSizePt", "color", "align", "maxLines", "overflow"]);
        Require(Text(style, "fontId", path, 50) is "serif-v1" or "sans-v1", path + ".fontId");
        decimal size = Number(style, "sizePt", path);
        decimal minimum = Number(style, "minSizePt", path);
        Require(size is > 0 and <= 400, path + ".sizePt");
        Require(minimum > 0 && minimum <= size, path + ".minSizePt");
        Require(Integer(style, "maxLines", path) is >= 1 and <= 50, path + ".maxLines");
        Require(Text(style, "align", path, 20) is "left" or "center" or "right", path + ".align");
        Require(Text(style, "overflow", path, 20) is "shrink" or "error", path + ".overflow");
        Color(style, "color", path);
    }

    /// <summary>Reads a bounded scene array before its items are validated individually.</summary>
    /// <param name="scene">Object containing the array.</param>
    /// <param name="name">Required array property.</param>
    /// <param name="limit">Maximum accepted array length.</param>
    /// <returns>Each item paired with its zero-based index for field errors.</returns>
    private static IEnumerable<(JsonElement Value, int Index)> Items(JsonElement scene, string name, int limit)
    {
        JsonElement items = Member(scene, name, name);
        Require(items.ValueKind == JsonValueKind.Array && items.GetArrayLength() <= limit, name);
        return items.EnumerateArray().Select((item, index) => (item, index));
    }

    /// <summary>Requires a color string consisting of a hash followed by six hexadecimal digits.</summary>
    /// <param name="obj">Object containing the required property.</param>
    /// <param name="name">Property name.</param>
    /// <param name="path">Parent path used to report a validation failure.</param>
    private static void Color(JsonElement obj, string name, string path)
    {
        string color = Text(obj, name, path, 7);
        Require(color.Length == 7 && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit), path + "." + name);
    }

    /// <summary>Requires a JSON true or false value for the named property.</summary>
    /// <param name="obj">Object containing the required property.</param>
    /// <param name="name">Property name.</param>
    /// <param name="path">Parent path used to report a validation failure.</param>
    private static void Boolean(JsonElement obj, string name, string path)
    {
        Require(Member(obj, name, path + "." + name).ValueKind is JsonValueKind.True or JsonValueKind.False, path + "." + name);
    }

    /// <summary>Reads a required string and enforces the caller's length and whitespace rules.</summary>
    /// <param name="obj">Object containing the required property.</param>
    /// <param name="name">Property name.</param>
    /// <param name="path">Parent path used to report a validation failure.</param>
    /// <param name="max">Maximum string length.</param>
    /// <param name="allowEmpty">Whether empty or whitespace-only text is permitted.</param>
    /// <returns>The original string, preserving its whitespace.</returns>
    private static string Text(JsonElement obj, string name, string path, int max, bool allowEmpty = false)
    {
        JsonElement property = Member(obj, name, path + "." + name);
        string? value = property.ValueKind == JsonValueKind.String ? property.GetString() : null;
        Require(value is not null && value.Length <= max && (allowEmpty || !string.IsNullOrWhiteSpace(value)), path + "." + name);
        return value!;
    }

    /// <summary>Reads a required JSON integer property.</summary>
    /// <param name="obj">Object containing the required property.</param>
    /// <param name="name">Property name.</param>
    /// <param name="path">Parent path used to report a validation failure.</param>
    /// <returns>The value as a signed 32-bit integer.</returns>
    private static int Integer(JsonElement obj, string name, string path)
    {
        JsonElement value = Member(obj, name, path + "." + name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : throw StudioException.Invalid(path + "." + name);
    }

    /// <summary>Reads a required decimal-valued JSON property.</summary>
    /// <param name="obj">Object containing the required property.</param>
    /// <param name="name">Property name.</param>
    /// <param name="path">Parent path used to report a validation failure.</param>
    /// <returns>The property's decimal value.</returns>
    private static decimal Number(JsonElement obj, string name, string path)
    {
        return NumericValue(Member(obj, name, path + "." + name), path + "." + name);
    }

    /// <summary>Checks that a JSON number can be represented as a decimal.</summary>
    /// <param name="value">Number to convert.</param>
    /// <param name="path">Path to report when conversion fails.</param>
    /// <returns>The decimal value used by the page and geometry rules.</returns>
    private static decimal NumericValue(JsonElement value, string path)
    {
        return value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number) ? number : throw StudioException.Invalid(path);
    }

    /// <summary>Checks object shape and rejects duplicate or unrecognized property names.</summary>
    /// <param name="obj">Scene object to inspect.</param>
    /// <param name="path">Path of the object.</param>
    /// <param name="allowed">Permitted property names. The caller checks required members separately.</param>
    private static void Object(JsonElement obj, string path, string[] allowed)
    {
        Require(obj.ValueKind == JsonValueKind.Object, path);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            Require(keys.Add(property.Name) && allowed.Contains(property.Name, StringComparer.Ordinal), path + "." + property.Name);
        }
    }

    /// <summary>Looks up a required property before its value is validated.</summary>
    /// <param name="obj">Expected parent object.</param>
    /// <param name="name">Required property name.</param>
    /// <param name="path">Error path to report if the property cannot be read.</param>
    /// <returns>The property's JSON value.</returns>
    private static JsonElement Member(JsonElement obj, string name, string path)
    {
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : throw StudioException.Invalid(path);
    }

    /// <summary>Reports a scene error at the supplied path when a validation condition fails.</summary>
    /// <param name="valid">Whether the scene satisfies this rule.</param>
    /// <param name="path">Path exposed to the client on failure.</param>
    private static void Require(bool valid, string path)
    {
        if (!valid)
        {
            throw StudioException.Invalid(path);
        }
    }
}
