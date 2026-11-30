using System.Text.Json;
using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Features.v1.Operations;

internal static class CertificateAiDiagnostics
{
    /// <summary>Reads legacy token totals and per-step checkpoints. Projects only model identifiers, numeric counts and internal error codes.</summary>
    internal static OperationsAiDiagnostics Read(string provider, string model, string promptVersion, string? json)
    {
        List<OperationsAiCall> calls = [];
        long? elapsed = null;
        if (json is not null)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new(provider, model, promptVersion, null, calls);
            }
            elapsed = Count(root, "elapsedMs");
            if (Count(root, "total_tokens") is not null || Count(root, "totalTokenCount") is not null)
            {
                calls.Add(Call("text", provider, model, root, null));
            }
            foreach (var field in root.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.Object ||
                    field.Name is not ("text1" or "text2" or "layout" or "layout1" or "layout2" or "vision" or "decoration"))
                {
                    continue;
                }
                var step = field.Value;
                var usage = step.TryGetProperty("usage", out var tokens) ? tokens : default;
                string stepProvider = field.Name is "vision" or "decoration" ? "Gemini" : provider;
                calls.Add(Call(field.Name, stepProvider, step.TryGetProperty("model", out var name) ? name.GetString() : null,
                    usage, step.TryGetProperty("errorCode", out var error) ? error.GetString() : null));
            }
        }
        return new(provider, model, promptVersion, elapsed, calls);
    }

    /// <summary>Normalizes the counters reported by DeepSeek and Gemini. Unreported usage remains null.</summary>
    private static OperationsAiCall Call(string step, string provider, string? model, JsonElement usage, string? error)
    {
        return new(step, provider, model, Count(usage, "prompt_tokens") ?? Count(usage, "promptTokenCount"),
            Count(usage, "completion_tokens") ?? Count(usage, "candidatesTokenCount"), Count(usage, "total_tokens") ?? Count(usage, "totalTokenCount"), error);
    }

    /// <summary>Accepts a nonnegative numeric usage value from an optional provider object.</summary>
    private static long? Count(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out long count) && count >= 0 ? count : null;
    }
}
