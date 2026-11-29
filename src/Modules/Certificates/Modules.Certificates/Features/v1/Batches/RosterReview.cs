using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Features.v1.Batches;

internal sealed record RosterField(string Key, string Label, bool Required, string Type, string? DisplayFormat);
internal sealed record RowOutcome(int Number, string Status, string[] ReasonCodes);

internal static class RosterReview
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Converts a stable one-based wire ID to a bounded zero-based array index. Aliases such as r01 are invalid.</summary>
    internal static int Index(string? id, char prefix, int count)
    {
        if (id is not { Length: > 1 } || id[0] != prefix || id[1] == '0' ||
            !int.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1 || n > count)
        {
            throw new StudioException(422, "INVALID_ROSTER_REFERENCE");
        }
        return n - 1;
    }

    /// <summary>Checks mapping and filter references against the immutable version and import, then canonicalizes unordered AND conditions.</summary>
    internal static RosterRules Confirm(ValidateRosterRequest request, RosterField[] fields, int columnCount)
    {
        var available = fields.ToDictionary(f => f.Key);
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mapping in request.Mapping)
        {
            Index(mapping.ColumnId, 'c', columnCount);
            if (!available.ContainsKey(mapping.FieldKey) || !mapped.Add(mapping.FieldKey))
            {
                throw new StudioException(422, "INVALID_ROSTER_MAPPING", "mapping");
            }
        }
        if (fields.Any(f => f.Required && !mapped.Contains(f.Key)))
        {
            throw new StudioException(422, "FIELD_UNMAPPED", "mapping");
        }
        foreach (var filter in request.Filters)
        {
            Index(filter.ColumnId, 'c', columnCount);
        }
        return new(request.Mapping.OrderBy(m => m.FieldKey, StringComparer.Ordinal).ToArray(),
            request.Filters.Distinct().OrderBy(f => f.ColumnId, StringComparer.Ordinal).ThenBy(f => f.Op, StringComparer.Ordinal)
                .ThenBy(f => f.Value, StringComparer.Ordinal).ToArray(), request.DateInputFormat);
    }

    /// <summary>Loads sparse edits separately from the original CSV. Missing cells still use the imported string.</summary>
    internal static Dictionary<string, Dictionary<string, string>> Overrides(string? json)
    {
        return json is null ? [] : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json)!;
    }

    /// <summary>Overlays corrections on a freshly deserialized row or API sample without altering the stored source values.</summary>
    internal static void ApplyOverrides(string rowId, string[] values, Dictionary<string, Dictionary<string, string>> overrides)
    {
        if (overrides.TryGetValue(rowId, out var changes))
        {
            foreach (var (column, value) in changes)
            {
                values[Index(column, 'c', values.Length)] = value;
            }
        }
    }

    /// <summary>Produces disjoint row states and cell-level issues for one immutable rules and data snapshot.</summary>
    internal static (List<RowOutcome> Rows, List<RosterIssue> Issues) Evaluate(Guid validationId, string[][] records, int[] lines,
        CsvColumn[] columns, JsonElement scene, RosterRules rules, HashSet<string> acknowledged, CancellationToken ct,
        IReadOnlyDictionary<int, string[]>? originalRows = null)
    {
        var fields = scene.GetProperty("fields").Deserialize<RosterField[]>(Json)!.ToDictionary(f => f.Key);
        var bindings = rules.Mapping.Select(m => (Field: fields[m.FieldKey], Column: Index(m.ColumnId, 'c', columns.Length))).ToArray();
        var filters = rules.Filters.Select(f => (Column: Index(f.ColumnId, 'c', columns.Length), Filter: f)).ToArray();
        var layouts = CertificateTextBox.FromScene(scene);
        int? nameIndex = bindings.Where(b => b.Field.Key == "recipientName").Select(b => (int?)b.Column).SingleOrDefault();

        // Duplicate warnings only compare eligible records. A changed peer set invalidates its old acknowledgements.
        var eligible = new bool[records.Length];
        var names = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < records.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string[] row = records[i];
            eligible[i] = filters.All(f => Matches(row[f.Column], f.Filter));
            if (eligible[i] && nameIndex is int index && !string.IsNullOrWhiteSpace(row[index]))
            {
                string name = row[index].Trim();
                if (!names.TryGetValue(name, out var peers))
                {
                    peers = [];
                    names.Add(name, peers);
                }
                peers.Add(i);
            }
        }
        var duplicates = names.Where(p => p.Value.Count > 1)
            .ToDictionary(p => p.Key, p => Fingerprint(p.Value), StringComparer.OrdinalIgnoreCase);
        List<RowOutcome> rows = new(records.Length);
        List<RosterIssue> issues = [];
        for (int i = 0; i < records.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            int number = i + 1;
            if (!eligible[i])
            {
                rows.Add(new(number, "excluded", ["FILTER_NOT_MATCHED"]));
                continue;
            }
            List<RosterIssue> rowIssues = [];
            foreach (var (field, col) in bindings)
            {
                string raw = records[i][col];
                string display = raw;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    if (field.Required)
                    {
                        Add("REQUIRED_VALUE_MISSING", "error", field.Label + " is required.", "Enter a value for this field.");
                    }
                    continue;
                }
                if (field.Type == "date")
                {
                    if (!DateOnly.TryParseExact(raw.Trim(), rules.DateInputFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        Add("INVALID_DATE", "error", "The date does not match the confirmed format.", "Enter a valid date using " + rules.DateInputFormat + ".");
                        continue;
                    }
                    display = date.ToString(field.DisplayFormat, CultureInfo.GetCultureInfo("en-US"));
                }
                if (layouts.TryGetValue(field.Key, out var boxes) && boxes.Any(box => !box.Fits(display)))
                {
                    Add("TEXT_OVERFLOW", "error", "The value does not fit the template text box.", "Shorten the value or select a suitable template.");
                }
                if (field.Key == "recipientName" && duplicates.TryGetValue(raw.Trim(), out string? peerSet))
                {
                    Add("DUPLICATE_NAME", "warning", "This name occurs more than once.", "Check the source roster before confirming.", peerSet);
                }

                // The public ID belongs to this validation; the fingerprint follows only the same warning and evidence.
                void Add(string code, string severity, string message, string suggestion, string? evidence = null)
                {
                    CsvColumn column = columns[col];
                    string fingerprint = Fingerprint(new { number, column.Id, field.Key, code, raw, evidence });
                    if (severity == "warning" && acknowledged.Contains(fingerprint))
                    {
                        return;
                    }
                    rowIssues.Add(new(validationId.ToString("N") + "." + fingerprint, "cell", severity, code, message, suggestion,
                        "r" + number, number, lines[i * 2], lines[i * 2 + 1], column.Id, column.Letter, column.Header, field.Key,
                        originalRows is not null && originalRows.TryGetValue(i, out var source) ? source[col] : raw, raw));
                }
            }
            string status = rowIssues.Count == 0 ? "ready" : "review";
            if (rowIssues.Any(x => x.Severity == "error"))
            {
                status = "blocked";
            }
            rows.Add(new(number, status, rowIssues.Select(x => x.Code).Distinct().ToArray()));
            issues.AddRange(rowIssues);
        }
        return (rows, issues);
    }

    /// <summary>Performs an ordinal value comparison or an explicit empty-cell check.</summary>
    private static bool Matches(string value, RosterFilter filter)
    {
        return filter.Op switch
        {
            "equals" => value == filter.Value,
            "notEquals" => value != filter.Value,
            "isEmpty" => value.Length == 0,
            "isNotEmpty" => value.Length != 0,
            _ => throw new StudioException(422, "INVALID_ROSTER_FILTER")
        };
    }

    /// <summary>Hashes structured input so replay and warning identities preserve string boundaries and encoding.</summary>
    internal static string Fingerprint<T>(T value)
    {
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));
    }
}
