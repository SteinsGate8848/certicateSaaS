using System.Globalization;
using System.Text.Json;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1.Batches;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

internal sealed record SampleRow(int Number, string Reason);
internal sealed record QuoteRows(int[] Selected, int[] Billable, string? CreemProductId = null);
internal sealed record PreviewSample(string RowId, string Reason, Guid WatermarkedPdfFileId);

internal sealed class DeliverySnapshot(JsonElement scene, RowOutcome[] groups, string[][] records, RosterRules rules)
{
    internal JsonElement Scene => scene;

    /// <summary>Reads the immutable template, original import and validation-time cell overrides for this batch.</summary>
    internal static async Task<DeliverySnapshot> LoadAsync(CertificatesDbContext db, CertificateBatch batch, Guid validationId, CancellationToken ct)
    {
        var validation = await db.RosterOperations.AsNoTracking().SingleOrDefaultAsync(o => o.BatchId == batch.Id &&
            o.Id == validationId && o.Kind == "validate" && o.Status == "succeeded", ct).ConfigureAwait(false)
            ?? throw new StudioException(409, "VALIDATION_STALE");
        var raw = await db.Imports.Where(i => i.Id == validation.ImportId).Select(i => i.RecordsJson).SingleAsync(ct).ConfigureAwait(false);
        var records = JsonSerializer.Deserialize<string[][]>(raw!)!;
        var changes = RosterReview.Overrides(validation.OverridesJson);
        foreach (string rowId in changes.Keys)
        {
            RosterReview.ApplyOverrides(rowId, records[RosterReview.Index(rowId, 'r', records.Length)], changes);
        }
        var version = await db.TemplateVersions.Where(v => v.Id == batch.TemplateVersionId).Select(v => v.Scene).SingleAsync(ct).ConfigureAwait(false);
        return new(JsonSerializer.Deserialize<JsonElement>(version), Read<RowOutcome[]>(validation.RowGroupsJson!), records, Read<RosterRules>(validation.RequestJson));
    }

    /// <summary>Expands the selected row into display strings, applying the same date format as validation.</summary>
    internal Dictionary<string, string> Values(int number)
    {
        string[] record = records[number - 1];
        var values = rules.Mapping.ToDictionary(m => m.FieldKey, m => record[RosterReview.Index(m.ColumnId, 'c', record.Length)]);
        foreach (var field in scene.GetProperty("fields").EnumerateArray())
        {
            string key = field.GetProperty("key").GetString()!;
            if (field.GetProperty("type").GetString() == "date" && values.TryGetValue(key, out string? value) &&
                DateOnly.TryParseExact(value.Trim(), rules.DateInputFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                values[key] = date.ToString(field.GetProperty("displayFormat").GetString(), CultureInfo.GetCultureInfo("en-US"));
            }
        }
        return values;
    }

    /// <summary>Resolves canonical row IDs and rejects missing, duplicate or ineligible rows before freezing selection.</summary>
    internal int[] Select(string[]? ids, bool allowReview)
    {
        var eligible = groups.Where(g => g.Status == "ready" || (allowReview && g.Status == "review")).Select(g => g.Number).ToHashSet();
        int[] selected = ids is null ? eligible.Order().ToArray() : ids.Select(id => RosterReview.Index(id, 'r', records.Length) + 1).ToArray();
        if (selected.Length == 0 || selected.Distinct().Count() != selected.Length || selected.Any(n => !eligible.Contains(n)))
        {
            throw new StudioException(422, "INVALID_DELIVERY_ROWS", "rowIds");
        }
        return selected;
    }

    /// <summary>Selects explicit ready/review rows or distinct representatives from ready rows only.</summary>
    internal SampleRow[] Samples(PreviewRequest request)
    {
        if (request.Strategy == "selected")
        {
            return Select(request.RowIds, true).Select(n => new SampleRow(n, "selected")).ToArray();
        }
        int[] ready = Select(null, false);
        var name = rules.Mapping.SingleOrDefault(m => m.FieldKey == "recipientName");
        int longest = name is null ? ready[0] : ready.MaxBy(n => records[n - 1][RosterReview.Index(name.ColumnId, 'c', records[n - 1].Length)].Length);
        return new[] { new SampleRow(ready[0], "firstReady"), new SampleRow(longest, "longestName") }.DistinctBy(s => s.Number).ToArray();
    }

    /// <summary>Deserializes one server-owned receipt with the module's web naming conventions.</summary>
    internal static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, RosterReview.Json)!;
}
