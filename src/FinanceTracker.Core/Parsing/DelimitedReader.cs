using System.Text;

namespace FinanceTracker.Parsing;

/// <summary>
/// Minimal RFC4180-style reader with a configurable delimiter. Both banks quote
/// fields that contain the delimiter, so a naive Split() would corrupt rows.
/// </summary>
public static class DelimitedReader
{
    public static List<string[]> ReadFile(string path, char delimiter)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        return Parse(text, delimiter);
    }

    public static List<string[]> Parse(string text, char delimiter) =>
        ParseRecords(text, delimiter).Select(r => r.Fields).ToList();

    public static List<DelimitedRecord> ReadRecords(string path, char delimiter, Encoding? encoding = null) =>
        ParseRecords(File.ReadAllText(path, encoding ?? Encoding.UTF8), delimiter);

    /// <summary>
    /// The same rows with the line each one starts on and its raw text, so a problem can be
    /// shown exactly as it stands in the file.
    /// </summary>
    public static List<DelimitedRecord> ParseRecords(string text, char delimiter)
    {
        var rows = new List<DelimitedRecord>();
        var line = 1;
        var startLine = 1;
        var start = 0;
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        void EndRecord(int end)
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            rows.Add(new DelimitedRecord(fields.ToArray(), startLine, text[start..end].TrimEnd('\r')));
            fields.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n')
                line++;

            if (inQuotes)
            {
                if (c == '"')
                {
                    // Doubled quote inside a quoted field is a literal quote.
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case var _ when c == delimiter:
                    fields.Add(field.ToString().Trim());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    EndRecord(i);
                    start = i + 1;
                    startLine = line;
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || fields.Count > 0)
            EndRecord(text.Length);

        return rows;
    }

    public static string At(this string[] row, int index) =>
        index >= 0 && index < row.Length ? row[index] : "";
}

/// <summary>One record: its fields, the 1-based line it starts on, and its text as it stands in the file.</summary>
public sealed record DelimitedRecord(string[] Fields, int Line, string Raw)
{
    public string At(int index) => Fields.At(index);
}
