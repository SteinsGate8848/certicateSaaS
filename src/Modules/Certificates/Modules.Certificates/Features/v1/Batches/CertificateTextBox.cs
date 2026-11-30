using System.Runtime.InteropServices;
using System.Text.Json;
using HarfBuzzSharp;

namespace FSH.Modules.Certificates.Features.v1.Batches;

internal sealed record CertificateTextBox(Face Face, float SizePt, float WidthPt, float HeightPt, int MaxLines)
{
    private static readonly Lazy<(Face Serif, Face Sans)> Families = new(LoadFonts);

    /// <summary>Reads bound text boxes in physical points. A shrinkable box uses its minimum size to decide whether any allowed size fits.</summary>
    internal static Dictionary<string, CertificateTextBox[]> FromScene(JsonElement scene)
    {
        return scene.GetProperty("elements").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "field")
            .GroupBy(e => e.GetProperty("fieldKey").GetString()!).ToDictionary(group => group.Key, group => group.Select(FromElement).ToArray());
    }

    /// <summary>Builds a physical text box using the packaged face and minimum permitted size.</summary>
    internal static CertificateTextBox FromElement(JsonElement element)
    {
        var style = element.GetProperty("style");
        float minimum = style.GetProperty(style.GetProperty("overflow").GetString() == "shrink" ? "minSizePt" : "sizePt").GetSingle();
        var face = style.GetProperty("fontId").GetString() == "serif-v1" ? Families.Value.Serif : Families.Value.Sans;
        var box = element.GetProperty("boxMm");
        return new(face, minimum, box[2].GetSingle() * 72 / 25.4f, box[3].GetSingle() * 72 / 25.4f, style.GetProperty("maxLines").GetInt32());
    }

    /// <summary>Checks the validation boundary at the smallest permitted physical size.</summary>
    internal bool Fits(string text) => Lines(text, SizePt) is not null;

    /// <summary>Finds the largest fitting size within a tenth of a point and returns the exact shaped line breaks used for output.</summary>
    internal (float Size, string[] Lines) Layout(string text, float preferred)
    {
        var full = Lines(text, preferred);
        if (full is not null)
        {
            return (preferred, full);
        }
        float lower = SizePt;
        float upper = preferred;
        var best = Lines(text, lower) ?? throw new StudioException(422, "TEXT_OVERFLOW");
        while (upper - lower > 0.1f)
        {
            float middle = (upper + lower) / 2;
            if (Lines(text, middle) is { } lines)
            {
                lower = middle;
                best = lines;
            }
            else
            {
                upper = middle;
            }
        }
        return (lower, best);
    }

    /// <summary>Wraps complete shaped words with the studio's 1.15 line height, rejecting unsupported glyphs and overflow.</summary>
    private string[]? Lines(string text, float size)
    {
        using var font = new Font(Face);
        font.SetFunctionsOpenType();
        int units = Face.UnitsPerEm;
        font.SetScale(units, units);
        float availableUnits = WidthPt * units / size;
        var lines = new List<string>();
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = string.Empty;
            foreach (string word in paragraph.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (FitsWidth(candidate, font, availableUnits))
                {
                    line = candidate;
                    continue;
                }
                if (line.Length == 0 || !FitsWidth(word, font, availableUnits))
                {
                    return null;
                }
                lines.Add(line);
                line = word;
            }
            lines.Add(line);
            if (lines.Count > MaxLines || lines.Count * size * 1.15f > HeightPt)
            {
                return null;
            }
        }
        return lines.ToArray();
    }

    /// <summary>Shapes a candidate line using OpenType metrics and requires a glyph for each rendered cluster.</summary>
    private static bool FitsWidth(string text, Font font, float availableUnits)
    {
        using var buffer = new HarfBuzzSharp.Buffer();
        buffer.AddUtf16(text);
        buffer.GuessSegmentProperties();
        font.Shape(buffer);
        long width = 0;
        foreach (var position in buffer.GlyphPositions)
        {
            width += position.XAdvance;
        }
        return Math.Abs(width) <= availableUnits && buffer.GlyphInfos.All(g => g.Codepoint != 0);
    }

    /// <summary>Loads the versioned server font pair once from the module assembly, independent of the host OS.</summary>
    private static (Face Serif, Face Sans) LoadFonts()
    {
        var assembly = typeof(CertificateTextBox).Assembly;
        Face Load(string name)
        {
            string resource = assembly.GetManifestResourceNames().Single(x => x.EndsWith("." + name + ".ttf", StringComparison.Ordinal));
            using var source = assembly.GetManifestResourceStream(resource)!;
            using var copy = new MemoryStream();
            source.CopyTo(copy);
            byte[] bytes = copy.ToArray();
            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                // The face outlives this loader. Give HarfBuzz its own copy before releasing the managed buffer.
                using var blob = new Blob(pinned.AddrOfPinnedObject(), bytes.Length, MemoryMode.Duplicate);
                return new Face(blob, 0);
            }
            finally
            {
                pinned.Free();
            }
        }
        return (Load("NotoSerif"), Load("NotoSans"));
    }
}
