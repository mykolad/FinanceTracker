using System.Globalization;
using System.Text;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// A bank format the user described in the app: which column is which in a flat CSV table.
/// It is data, not code, so a new bank needs no new version of the app.
/// </summary>
public sealed record CsvFormat
{
    public required string Bank { get; init; }

    /// <summary>The account it was described with. Offered first, never assumed: a bank's accounts share one layout.</summary>
    public required string Account { get; init; }

    /// <summary>The column that says which account a row belongs to. Without one the user is asked for each file.</summary>
    public int? AccountColumn { get; init; }

    /// <summary>The header line, which is how files of this format are recognised later.</summary>
    public required string Header { get; init; }

    public char Delimiter { get; init; } = ';';
    public string DateFormat { get; init; } = "dd.MM.yyyy";
    public char DecimalSeparator { get; init; } = ',';
    public required int DateColumn { get; init; }
    public required int DescriptionColumn { get; init; }
    public required int AmountColumn { get; init; }
    public int? CounterpartyColumn { get; init; }
    public int? CurrencyColumn { get; init; }
    public int? BalanceColumn { get; init; }
    public int? ReferenceColumn { get; init; }

    /// <summary>Used when the file has no currency column.</summary>
    public string Currency { get; init; } = "EUR";

    /// <summary>What a newer version of the app, on another PC, put in the format that this one doesn't know. Kept and written back.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; init; }
}

/// <summary>What the first lines of an unknown file look like: a starting point for describing its format.</summary>
public sealed record CsvGuess(string Header, char Delimiter, string[] Columns, string DateFormat, char DecimalSeparator,
    int? Date, int? Description, int? Amount, int? Counterparty, int? Currency, int? Balance, int? Reference, int? Account)
{
    public static readonly string[] DateFormats =
        ["dd.MM.yyyy", "yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy", "dd-MM-yyyy", "yyyy.MM.dd", "yyyyMMdd", "MMM d, yyyy"];

    // Header words in English, Estonian, Latvian, Lithuanian and German.
    private static readonly string[] DateWords = ["date", "kuupäev", "datums", "data", "datum", "buchung"];
    private static readonly string[] DescriptionWords = ["description", "selgitus", "details", "purpose", "apraksts", "paskirtis", "verwendungszweck", "memo", "text"];
    private static readonly string[] AmountWords = ["amount", "summa", "suma", "betrag"];
    private static readonly string[] CounterpartyWords = ["beneficiary", "payee", "saaja", "maksja", "name", "counterparty", "empfänger", "nimi"];
    private static readonly string[] CurrencyWords = ["currency", "valuuta", "valūta", "valiuta", "währung"];
    private static readonly string[] BalanceWords = ["balance", "saldo", "jääk", "atlikums", "likutis"];
    private static readonly string[] AccountWords = ["account", "konto", "iban", "sąskait", "konts"];
    private static readonly string[] ReferenceWords = ["archive", "reference", "viitenumber", "arhiveerimis", "transaction id"];

    public static CsvGuess FromFile(string path)
    {
        var lines = File.ReadLines(path, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)).Take(11).ToList();
        var header = lines.FirstOrDefault() ?? "";
        var delimiter = new[] { ';', ',', '\t', '|' }.MaxBy(d => header.Count(c => c == d));
        var rows = DelimitedReader.Parse(string.Join('\n', lines), delimiter);
        var columns = rows.FirstOrDefault() ?? [];
        int? Find(string[] words) =>
            words.Select(w => Array.FindIndex(columns, c => c.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Where(i => i >= 0).Select(i => (int?)i).FirstOrDefault();

        var date = Find(DateWords);
        var amount = Find(AmountWords);
        var sample = rows.Skip(1).ToList();
        var dateFormat = date is { } d
            ? DateFormats.FirstOrDefault(f => sample.Count > 0 && sample.All(r =>
                DateOnly.TryParseExact(r.At(d), f, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            : null;
        // Whichever separator comes last in an amount is the decimal one: 1.234,56 or 1,234.56.
        var amounts = amount is { } a ? sample.Select(r => r.At(a)).ToList() : [];
        var commas = amounts.Count(v => v.LastIndexOf(',') > v.LastIndexOf('.'));
        var points = amounts.Count(v => v.LastIndexOf('.') > v.LastIndexOf(','));
        return new CsvGuess(header, delimiter, columns, dateFormat ?? DateFormats[0], points > commas ? '.' : ',',
            date, Find(DescriptionWords), amount, Find(CounterpartyWords), Find(CurrencyWords), Find(BalanceWords), Find(ReferenceWords),
            // "Beneficiary's account" is the other side's, so only a column named just for the account is guessed.
            Array.FindIndex(columns, c => AccountWords.Any(w => c.Trim().Equals(w, StringComparison.OrdinalIgnoreCase))) is >= 0 and var own ? own : null);
    }
}

/// <summary>Reads files of a <see cref="CsvFormat"/> the user described.</summary>
/// <param name="account">Whose statement the file is, when the file itself doesn't say.</param>
public sealed class CsvFormatParser(CsvFormat format, string? account = null) : IStatementParser
{
    public CsvFormat Format => format;

    public string Bank => format.Bank;
    public string Statement => "Added by you";
    public string FileToExport => "Statement";
    public string Covers => format.AccountColumn is null ? "One account in each file" : "One or more accounts in one file";

    /// <summary>Whether a file can't tell the two formats apart, as that goes by the header line.</summary>
    internal static bool HaveSameHeader(CsvFormat one, CsvFormat other) => Normalise(one.Header) == Normalise(other.Header);

    public bool CanParse(string path) =>
        Normalise(File.ReadLines(path, Encoding.UTF8).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "") == Normalise(format.Header);

    public StatementParseResult Read(string path)
    {
        var numbers = new NumberFormatInfo
        {
            NumberDecimalSeparator = format.DecimalSeparator.ToString(),
            NumberGroupSeparator = format.DecimalSeparator == ',' ? "." : ",",
        };
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        var sourceFile = Path.GetFileName(path);

        foreach (var row in DelimitedReader.ReadRecords(path, format.Delimiter)
                     .Where(r => r.Fields.Any(f => f != "")).Skip(1))
        {
            if (!DateOnly.TryParseExact(row.At(format.DateColumn), format.DateFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                problems.Add(RowProblem.BadDate(row.Line, row.At(format.DateColumn), row.Raw,
                    format.DateFormat == "dd.MM.yyyy" ? "day.month.year" : $"a date like {new DateOnly(2026, 11, 30).ToString(format.DateFormat, CultureInfo.InvariantCulture)}"));
                continue;
            }
            if (Number(row.At(format.AmountColumn), numbers) is not { } amount)
            {
                problems.Add(new RowProblem(row.Line, "amount", row.At(format.AmountColumn), row.Raw,
                    $"Expected a number like 1234{format.DecimalSeparator}56."));
                continue;
            }
            var counterparty = Optional(row, format.CounterpartyColumn);
            var description = row.At(format.DescriptionColumn);
            var currency = Optional(row, format.CurrencyColumn);
            transactions.Add(new Transaction
            {
                Date = date,
                Bank = format.Bank,
                // Like SEB's: the end of a long account number is enough to tell accounts apart.
                Account = Optional(row, format.AccountColumn) is { Length: > 0 } number
                    ? $"{format.Bank} {(number.Length > 8 ? "…" + number[^4..] : number)}" : account ?? format.Account,
                Description = description == "" ? counterparty : description,
                Counterparty = counterparty,
                Amount = amount,
                Currency = currency == "" ? format.Currency : currency.ToUpperInvariant(),
                Reference = Optional(row, format.ReferenceColumn),
                BalanceAfter = Number(Optional(row, format.BalanceColumn), numbers),
                SourceFile = sourceFile,
                SourceLine = row.Line,
                RawLine = row.Raw,
            });
        }
        return new StatementParseResult(transactions, problems, BalanceChecks(transactions));
    }

    // A flat table states no opening balance, but a running balance that jumps still shows a missing row.
    // Each currency has a balance of its own.
    private static List<BalanceCheck> BalanceChecks(List<Transaction> rows) =>
        rows.GroupBy(r => (r.Account, r.Currency)).Where(g => BalanceGap.Find(g.ToList()) is not null).Select(g =>
        {
            var sum = g.Sum(r => r.Amount);
            return new BalanceCheck(g.Key.Account, g.Key.Currency, 0m, sum + BalanceGap.TotalMissing(g.ToList()), sum) { HasGap = true };
        }).ToList();

    private static string Optional(DelimitedRecord row, int? column) => column is { } c ? row.At(c) : "";

    private static decimal? Number(string value, NumberFormatInfo numbers)
    {
        // Banks write thousands with ordinary, no-break and narrow no-break spaces, and minus as U+2212.
        var cleaned = value.Replace(" ", "").Replace(" ", "").Replace(" ", "").Replace('−', '-');
        return decimal.TryParse(cleaned, NumberStyles.Number, numbers, out var number) ? number : null;
    }

    private static string Normalise(string header) =>
        header.Trim('﻿', ' ', '\r').Replace("\"", "").ToUpperInvariant();
}
