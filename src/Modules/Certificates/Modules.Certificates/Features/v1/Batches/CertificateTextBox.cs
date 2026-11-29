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
            .GroupBy(e => e.GetProperty("fieldKey").GetString()!).ToDictionary(group => group.Key, group => group.Select(e =>
            {
                var style = e.GetProperty("style");
                float size = style.GetProperty(style.GetProperty("overflow").GetString() == "shrink" ? "minSizePt" : "sizePt").GetSingle();
                var font = style.GetProperty("fontId").GetString() == "serif-v1" ? Families.Value.Serif : Families.Value.Sans;
                var box = e.GetProperty("boxMm");
                return new CertificateTextBox(font, size, box[2].GetSingle() * 72 / 25.4f,
                    box[3].GetSingle() * 72 / 25.4f, style.GetProperty("maxLines").GetInt32());
            }).ToArray());
    }

    /// <summary>Measures shaped words at 72 DPI using the packaged font, explicit newlines, and the studio's 1.15 line height.</summary>
    internal bool Fits(string text)
    {
        using var font = new Font(Face);
        font.SetFunctionsOpenType();
        int units = Face.UnitsPerEm;
        font.SetScale(units, units);
        float availableUnits = WidthPt * units / SizePt;
        int lineCount = 0;
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            lineCount++;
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
                    return false;
                }
                line = word;
                lineCount++;
                if (lineCount > MaxLines)
                {
                    return false;
                }
            }
        }
        return lineCount <= MaxLines && lineCount * SizePt * 1.15f <= HeightPt;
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
            using var blob = Blob.FromStream(source);
            return new Face(blob, 0);
        }
        return (Load("NotoSerif"), Load("NotoSans"));
    }
}
