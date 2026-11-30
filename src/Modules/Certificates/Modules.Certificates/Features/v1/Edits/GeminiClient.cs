using System.Net.Http.Json;
using System.Text.Json;

namespace FSH.Modules.Certificates.Features.v1.Edits;

/// <summary>Calls the native Gemini API. Callers supply the model snapshot and retain validated results.</summary>
public sealed class GeminiClient(HttpClient client)
{
    private static readonly string[] ImageModalities = ["TEXT", "IMAGE"];

    /// <summary>Generates a JSON response from trusted instructions and user-provided text or inline image parts.</summary>
    internal async Task<ModelReply> TextAsync(string model, string instructions, object[] parts, object schema, CancellationToken ct)
    {
        var body = await SendAsync(model, new
        {
            systemInstruction = new { parts = new[] { new { text = instructions } } },
            contents = new[] { new { role = "user", parts } },
            generationConfig = new { responseMimeType = "application/json", responseJsonSchema = schema }
        }, ct).ConfigureAwait(false);
        string content = string.Concat(Parts(body).Where(p => !p.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True)
            .Where(p => p.TryGetProperty("text", out _)).Select(p => p.GetProperty("text").GetString()));
        return new ModelReply(content, body.GetProperty("modelVersion").GetString(), body.TryGetProperty("responseId", out var id) ? id.GetString() : null,
            body.TryGetProperty("usageMetadata", out var usage) ? usage.GetRawText() : null);
    }

    /// <summary>Requests one decorative raster, returning only supported image bytes. Never retries a paid call.</summary>
    internal async Task<(byte[] Bytes, string Mime, string? Model, string? RequestId, string? Usage)> ImageAsync(string model, string direction, bool landscape, CancellationToken ct)
    {
        var body = await SendAsync(model, new
        {
            contents = new[] { new { parts = new[] { new { text = "Create only a print-quality decorative certificate border and background. Leave the center empty. No letters, names, numbers, logos, people or signatures. Visual direction: " + direction } } } },
            generationConfig = new { responseModalities = ImageModalities, imageConfig = new { aspectRatio = landscape ? "4:3" : "3:4" } }
        }, ct).ConfigureAwait(false);
        foreach (var part in Parts(body))
        {
            if (part.TryGetProperty("inlineData", out var image) && image.TryGetProperty("mimeType", out var mime) &&
                mime.GetString() is "image/png" or "image/jpeg" && image.TryGetProperty("data", out var data)
                && data.TryGetBytesFromBase64(out byte[]? bytes) && bytes.Length is > 0 and <= 10485760)
            {
                return (bytes, mime.GetString()!, body.GetProperty("modelVersion").GetString(),
                    body.TryGetProperty("responseId", out var id) ? id.GetString() : null,
                    body.TryGetProperty("usageMetadata", out var usage) ? usage.GetRawText() : null);
            }
        }
        throw new StudioException(422, "AI_OUTPUT_INVALID");
    }

    /// <summary>Reads the first completed candidate. Blocked or empty responses cannot become a proposal.</summary>
    private static JsonElement.ArrayEnumerator Parts(JsonElement body)
    {
        if (!body.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0 ||
            !candidates[0].TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts))
        {
            throw new StudioException(422, "AI_OUTPUT_INVALID");
        }
        return parts.EnumerateArray();
    }

    /// <summary>Sends one request to the fixed Google origin and reads its JSON envelope. Credentials stay in a request-local header.</summary>
    private async Task<JsonElement> SendAsync(string model, object payload, CancellationToken ct)
    {
        string? key = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model) || !model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_'))
        {
            throw new StudioException(503, "AI_NOT_CONFIGURED");
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{model}:generateContent");
        request.Headers.Add("x-goog-api-key", key);
        request.Content = JsonContent.Create(payload);
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        CertificateTextEditor.EnsureProviderSuccess(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
    }
}
