using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses what users saved from Spiir before it closed in June 2026: payments of all their banks, with the category each had there.
///
/// Spiir had a simple export, ten columns without a header line, and an advanced one with a header. No real file was at hand,
/// only the rows of a forum post from 2021, so this is strict: what doesn't fit is reported and not guessed.
/// </summary>
public sealed partial class SpiirCsvParser : IStatementParser
{
    internal const string Name = "Spiir";

    /// <summary>Between Spiir's main category and category in <see cref="Transaction.BankCategory"/>.</summary>
    internal const string CategorySeparator = " › ";

    private const int SimpleColumns = 10;
    private static readonly Layout Simple = new(';', SimpleColumns, Account: 0, Date: 1, Description: 2, MainCategory: 3, Category: 4, Amount: 6, Currency: 9, HasHeader: false);

    // With the last two no bank's own file is taken for it.
    private static readonly string[] Needed = ["AccountName", "Date", "Description", "Amount", "Currency", "MainCategoryName", "CategoryName"];

    private sealed record Layout(char Delimiter, int Columns, int Account, int Date, int Description, int MainCategory, int Category, int Amount, int Currency, bool HasHeader);

    public string Bank => Name;
    public string Statement => "Simple or advanced export";
    public string FileToExport => "Export saved before Spiir closed";
    public string Covers => "All accounts in one file";

    public bool CanParse(string path)
    {
        using var reader = new StreamReader(path);
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                return LayoutOf(line) is not null;
        }
        return false;
    }

    private static Layout? LayoutOf(string line)
    {
        foreach (var delimiter in (char[])[';', ',', '\t'])
        {
            var columns = DelimitedReader.Parse(line, delimiter).FirstOrDefault() ?? [];
            int Col(string name) => Array.FindIndex(columns, c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (Needed.All(n => Col(n) >= 0))
                return new Layout(delimiter, columns.Length, Col("AccountName"), Col("Date"), Col("Description"), Col("MainCategoryName"), Col("CategoryName"), Col("Amount"), Col("Currency"), HasHeader: true);
        }
        var fields = DelimitedReader.Parse(line, Simple.Delimiter).FirstOrDefault() ?? [];
        return fields.Length == SimpleColumns && Day(fields[Simple.Date]) is not null && Number(fields[Simple.Amount]) is not null
            && RevolutAccounts.IsCurrency(fields[Simple.Currency]) ? Simple : null;
    }

    public StatementParseResult Read(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        // Saved again by a program that writes Windows' own character set, where æ, ø and å are one byte.
        if (text.Contains('\uFFFD'))
            text = File.ReadAllText(path, Encoding.Latin1);
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        var first = text.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "";
        if (LayoutOf(first) is not { } layout)
            return new StatementParseResult(transactions, problems, []);

        foreach (var row in Records(text, layout).Where(r => !string.IsNullOrWhiteSpace(r.Raw)).Skip(layout.HasHeader ? 1 : 0))
        {
            if (row.Fields.Length != layout.Columns)
            {
                problems.Add(new RowProblem(row.Line, "row", row.Raw, row.Raw, $"Expected {layout.Columns} columns and found {row.Fields.Length}."));
                continue;
            }
            if (Day(row.At(layout.Date)) is not { } date)
            {
                problems.Add(RowProblem.BadDate(row.Line, row.At(layout.Date), row.Raw, "a date like 30-11-2025"));
                continue;
            }
            if (Number(row.At(layout.Amount)) is not { } amount)
            {
                problems.Add(new RowProblem(row.Line, "amount", row.At(layout.Amount), row.Raw, "Expected a number like -1234,56."));
                continue;
            }
            if (!RevolutAccounts.IsCurrency(row.At(layout.Currency)))
            {
                problems.Add(new RowProblem(row.Line, "currency", row.At(layout.Currency), row.Raw, "Expected a code like DKK."));
                continue;
            }
            transactions.Add(new Transaction
            {
                Date = date,
                Bank = Name,
                Account = $"{Name} {row.At(layout.Account)}".TrimEnd(),
                Description = row.At(layout.Description),
                Amount = amount,
                Currency = row.At(layout.Currency),
                BankCategory = string.Join(CategorySeparator, new[] { row.At(layout.MainCategory), row.At(layout.Category) }.Where(c => c != "")),
                // Its ids aren't used: the simple export has none, and Excel cuts them short when it saves the file. Without them a
                // payment is the same one in every export. The balance isn't either, as nothing says how it goes with split payments.
                SourceFile = Path.GetFileName(path),
                SourceLine = row.Line,
                RawLine = row.Raw,
            });
        }
        return new StatementParseResult(transactions, problems, []);
    }

    // The advanced export doesn't quote, so a quotation mark in a shop's name is part of it, as in: ZORBLE 12" MARKET. DelimitedReader takes
    // any mark for the start of a quoted text, and would join two such rows into one payment. Here only a field that is in quotation marks as
    // a whole is quoted, as in the simple export and where Excel saved the other one. Only the simple one, which quotes everything, can
    // have line breaks in a field.
    private static IEnumerable<DelimitedRecord> Records(string text, Layout layout)
    {
        var (start, line, startLine) = (0, 1, 1);
        var fields = new List<string>();
        for (var at = 0; at <= text.Length;)
        {
            var quoted = (layout.HasHeader ? QuotedInLine() : Quoted()).Match(text, at);
            var isQuoted = quoted.Success && (at + quoted.Length == text.Length || text[at + quoted.Length] is '\r' or '\n' || text[at + quoted.Length] == layout.Delimiter);
            var end = isQuoted ? at + quoted.Length : text.IndexOfAny([layout.Delimiter, '\n'], at) is >= 0 and var next ? next : text.Length;
            fields.Add(isQuoted ? quoted.Groups["text"].Value.Replace("\"\"", "\"").Trim() : text[at..end].Trim());
            line += text.AsSpan(at, end - at).Count('\n');
            if (end < text.Length && text[end] == '\r')
                end = text.IndexOf('\n', end) is >= 0 and var newLine ? newLine : text.Length;
            at = end + 1;
            if (end < text.Length && text[end] == layout.Delimiter)
                continue;
            yield return new DelimitedRecord([.. fields], startLine, text[start..end].TrimEnd('\r'));
            fields.Clear();
            (start, startLine) = (at, ++line);
        }
    }

    /// <summary>The fields of one row as it is stored, taken apart as <see cref="Read"/> does.</summary>
    internal static string[] FieldsOf(string line, char delimiter)
    {
        string[] Fields(bool hasHeader) => Records(line, Simple with { Delimiter = delimiter, HasHeader = hasHeader }).FirstOrDefault()?.Fields ?? [];
        return Fields(hasHeader: false) is { Length: SimpleColumns } simple && delimiter == Simple.Delimiter ? simple : Fields(hasHeader: true);
    }

    private static DateOnly? Day(string text) =>
        DateOnly.TryParseExact(text.Split(' ', 'T')[0], ["dd-MM-yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // "1.234" could be either, and a point taken for the wrong thing makes an amount a thousand times too large.
    private static decimal? Number(string text) =>
        Amount().IsMatch(text) && decimal.TryParse(text.Replace(".", "").Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ? amount : null;

    [GeneratedRegex(@"^-?(?:[0-9]+(?:,[0-9]+)?|[0-9]{1,3}(?:\.[0-9]{3})+,[0-9]+)$")]
    private static partial Regex Amount();

    [GeneratedRegex("\\G *\"(?<text>(?>(?:[^\"]|\"\")*))\" *")]
    private static partial Regex Quoted();

    [GeneratedRegex("\\G *\"(?<text>(?>(?:[^\"\\r\\n]|\"\")*))\" *")]
    private static partial Regex QuotedInLine();
}
