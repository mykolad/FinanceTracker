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

    public static List<string[]> Parse(string text, char delimiter)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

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
                    fields.Add(field.ToString().Trim());
                    field.Clear();
                    rows.Add(fields.ToArray());
                    fields.Clear();
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString().Trim());
            rows.Add(fields.ToArray());
        }

        return rows;
    }

    public static string At(this string[] row, int index) =>
        index >= 0 && index < row.Length ? row[index] : "";
}
