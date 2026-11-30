using System.Globalization;
using System.Text.Json;
using FSH.Modules.Certificates.Features.v1.Batches;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

internal static class CertificatePdf
{
    /// <summary>Registers versioned embedded faces for deterministic document output on every worker.</summary>
    static CertificatePdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        foreach (string name in new[] { "NotoSerif", "NotoSans" })
        {
            var assembly = typeof(CertificatePdf).Assembly;
            using var font = assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + name + ".ttf", StringComparison.Ordinal)))!;
            FontManager.RegisterFontFromStream(font);
        }
    }

    /// <summary>Renders one immutable scene in millimetres with its resolved fields and image bytes. Only preview adds the final watermark layer.</summary>
    internal static byte[] Render(JsonElement scene, Dictionary<string, string> values, Dictionary<Guid, byte[]> images, bool preview)
    {
        var paper = scene.GetProperty("page");
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(paper.GetProperty("widthMm").GetSingle(), paper.GetProperty("heightMm").GetSingle(), Unit.Millimetre);
            page.Margin(0);
            page.PageColor(paper.GetProperty("backgroundColor").GetString()!);
            page.Content().Layers(layers =>
            {
                layers.PrimaryLayer().Extend();
                foreach (var element in scene.GetProperty("elements").EnumerateArray())
                {
                    var box = element.GetProperty("boxMm");
                    var area = layers.Layer().PaddingLeft(box[0].GetSingle(), Unit.Millimetre).PaddingTop(box[1].GetSingle(), Unit.Millimetre)
                        .Width(box[2].GetSingle(), Unit.Millimetre).Height(box[3].GetSingle(), Unit.Millimetre);
                    string? kind = element.GetProperty("kind").GetString();
                    if (kind == "image")
                    {
                        byte[] data = images[element.GetProperty("fileAssetId").GetGuid()];
                        string mime = data[0] == 0x89 ? "image/png" : "image/jpeg";
                        string fit = element.GetProperty("fit").GetString() == "cover" ? "slice" : "meet";
                        string w = box[2].GetSingle().ToString(CultureInfo.InvariantCulture);
                        string h = box[3].GetSingle().ToString(CultureInfo.InvariantCulture);
                        string encoded = Convert.ToBase64String(data);
                        area.Svg($"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='{w}' height='{h}' viewBox='0 0 {w} {h}'><image width='{w}' height='{h}' preserveAspectRatio='xMidYMid {fit}' xlink:href='data:{mime};base64,{encoded}'/></svg>").FitArea();
                        continue;
                    }
                    string content = kind == "text" ? element.GetProperty("text").GetString()! :
                        values.GetValueOrDefault(element.GetProperty("fieldKey").GetString()!, string.Empty);
                    if (string.IsNullOrWhiteSpace(content))
                    {
                        continue;
                    }
                    var style = element.GetProperty("style");
                    var layout = CertificateTextBox.FromElement(element).Layout(content, style.GetProperty("sizePt").GetSingle());
                    string font = style.GetProperty("fontId").GetString() == "serif-v1" ? "Noto Serif" : "Noto Sans";
                    area.AlignMiddle().Column(column =>
                    {
                        foreach (string line in layout.Lines)
                        {
                            var lineBox = column.Item().Height(layout.Size * 1.15f).AlignMiddle();
                            var aligned = style.GetProperty("align").GetString() switch
                            {
                                "center" => lineBox.AlignCenter(), "right" => lineBox.AlignRight(), _ => lineBox.AlignLeft()
                            };
                            aligned.Text(line).FontFamily(font).FontSize(layout.Size).FontColor(style.GetProperty("color").GetString()!).LineHeight(1);
                        }
                    });
                }
                if (preview)
                {
                    layers.Layer().AlignCenter().AlignMiddle().Rotate(-22).Text("PREVIEW").FontFamily("Noto Sans")
                        .FontSize(42).FontColor("#70909090");
                }
            });
        })).GeneratePdf();
    }
}
