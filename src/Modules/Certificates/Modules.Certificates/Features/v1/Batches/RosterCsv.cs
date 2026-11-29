using System.Globalization;
using System.Text;
using System.Text.Json;
using CsvHelper;
using CsvHelper.Configuration;
using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Features.v1.Batches;

internal sealed record RosterCsv(CsvColumn[] Columns, CsvSample[] Samples, int[] SourceLines, string RecordsJson)
{
    /// <summary>Parses strict UTF-8 records, preserving column positions, untrimmed values and physical line coordinates.
    /// The caller owns the bounded input stream. Only the first five records enter the public sample.</summary>
    internal static async Task<RosterCsv> ParseAsync(Stream source, CancellationToken ct)
    {
        using var reader = new StreamReader(source, new UTF8Encoding(false, true), false, leaveOpen: true);
        if (reader.Peek() == '\uFEFF')
        {
            reader.Read();
        }
        var settings = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            IgnoreBlankLines = false,
            ExceptionMessagesContainRawData = false,
            BadDataFound = _ => throw InvalidCsv()
        };
        using var parser = new CsvParser(reader, settings);
        CsvColumn[]? columns = null;
        List<CsvSample> samples = [];
        List<int> lines = [];
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();
        int nextLine = 1;
        while (await parser.ReadAsync().ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            string raw = parser.RawRecord;
            int first = nextLine;
            nextLine += CountLineBreaks(raw);
            if (raw is "\n" or "\r" or "\r\n")
            {
                continue;
            }
            // CsvHelper also yields a record for a quoted field that reaches EOF before its closing quote.
            if (raw.Contains('\0', StringComparison.Ordinal) || raw.Count(c => c == '"') % 2 != 0 || parser.Count > 16384)
            {
                throw InvalidCsv();
            }
            string[] cells = parser.Record!;
            if (columns is null)
            {
                columns = cells.Select((header, index) => new CsvColumn("c" + (index + 1), header, ColumnLetter(index + 1))).ToArray();
                continue;
            }
            if (cells.Length != columns.Length)
            {
                throw InvalidCsv();
            }
            int last = raw.EndsWith('\r') || raw.EndsWith('\n') ? nextLine - 1 : nextLine;
            lines.Add(first);
            lines.Add(last);
            JsonSerializer.Serialize(writer, cells);
            if (samples.Count < 5)
            {
                int number = samples.Count + 1;
                var values = new Dictionary<string, string>(columns.Length);
                for (int i = 0; i < columns.Length; i++)
                {
                    values.Add(columns[i].Id, cells[i]);
                }
                samples.Add(new CsvSample("r" + number, number, first, last, values));
            }
        }
        if (columns is null || lines.Count == 0)
        {
            throw InvalidCsv();
        }
        writer.WriteEndArray();
        await writer.FlushAsync(ct).ConfigureAwait(false);
        return new RosterCsv(columns, [.. samples], [.. lines], Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    /// <summary>Counts CRLF, LF and CR as physical line breaks, including those inside quoted fields.</summary>
    private static int CountLineBreaks(string raw)
    {
        int count = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\r' || (raw[i] == '\n' && (i == 0 || raw[i - 1] != '\r')))
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>Maps a one-based column position to its spreadsheet letter up to XFD.</summary>
    private static string ColumnLetter(int number)
    {
        Span<char> letters = stackalloc char[3];
        int start = letters.Length;
        while (number > 0)
        {
            number--;
            letters[--start] = (char)('A' + number % 26);
            number /= 26;
        }
        return new string(letters[start..]);
    }

    /// <summary>Creates a safe file-level error without including recipient data.</summary>
    private static StudioException InvalidCsv()
    {
        return new StudioException(422, "CSV_UNREADABLE");
    }
}
