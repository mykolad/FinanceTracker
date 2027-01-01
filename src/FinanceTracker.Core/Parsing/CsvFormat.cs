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
    public int? AccountColumn { get; set; }

    /// <summary>The header line, which is how files of this format are recognised later.</summary>
    public required string Header { get; init; }

    public char Delimiter { get; set; } = ';';
    public string DateFormat { get; set; } = "dd.MM.yyyy";
    public char DecimalSeparator { get; set; } = ',';
    public required int DateColumn { get; init; }
    public required int DescriptionColumn { get; init; }
    public required int AmountColumn { get; init; }
    public int? CounterpartyColumn { get; set; }
    public int? CurrencyColumn { get; set; }
    public int? BalanceColumn { get; set; }
    public int? ReferenceColumn { get; set; }

    /// <summary>The column that says whether money went out or came in, where the amounts have no minus: D or C, or the same in another language.</summary>
    public int? DirectionColumn { get; set; }

    /// <summary>Money that came in, where the file has a column of its own for it. <see cref="AmountColumn"/> is what went out then.</summary>
    public int? MoneyInColumn { get; set; }

    /// <summary>Used when the file has no currency column.</summary>
    public string Currency { get; set; } = "EUR";

    /// <summary>What a newer version of the app, on another PC, put in the format that this one doesn't know. Kept and written back.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }
}

/// <summary>What the first lines of an unknown file look like: a starting point for describing its format.</summary>
public sealed record CsvGuess(string Header, char Delimiter, string[] Columns, string DateFormat, char DecimalSeparator,
    int? Date, int? Description, int? Amount, int? Counterparty, int? Currency, int? Balance, int? Reference, int? Account)
{
    /// <summary>The first rows below the header.</summary>
    public IReadOnlyList<string[]> Rows { get; init; } = [];

    /// <summary>The column that says D or C, told by what is in it.</summary>
    public int? Direction { get; init; }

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
        var all = File.ReadLines(path, CsvFormatParser.EncodingOf(path)).Where(l => !string.IsNullOrWhiteSpace(l)).Take(CsvFormatParser.LinesAbove + 11).ToList();
        // Some banks write the account and the period above the table. The header is then the first line with as many columns as the one below it.
        var (start, delimiter) = Enumerable.Range(0, Math.Min(all.Count, CsvFormatParser.LinesAbove)).Select(i => (Line: i, Delimiter: DelimiterOf(all[i])))
            .FirstOrDefault(h => Fields(h.Line, h.Delimiter) is { Length: >= 3 } names && Math.Abs(names.Length - Fields(h.Line + 1, h.Delimiter).Length) <= 1
                // Names of columns, and not a payment.
                && names.All(n => n == "" || n.Any(char.IsLetter)), (Line: 0, Delimiter: DelimiterOf(all.FirstOrDefault() ?? "")));
        string[] Fields(int line, char by) => line < all.Count ? DelimitedReader.Parse(all[line], by).FirstOrDefault() ?? [] : [];
        var lines = all.Skip(start).Take(11).ToList();
        var header = lines.FirstOrDefault() ?? "";
        var rows = DelimitedReader.Parse(string.Join('\n', lines), delimiter);
        var columns = rows.FirstOrDefault() ?? [];
        int? Find(string[] words) =>
            words.Select(w => Array.FindIndex(columns, c => c.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Where(i => i >= 0).Select(i => (int?)i).FirstOrDefault();

        var date = Find(DateWords);
        var amount = Find(AmountWords);
        var sample = rows.Skip(1).ToList();
        // Not where the amounts have a minus already.
        int[] directions = amount is not { } a || sample.Any(r => r.At(a).IndexOfAny(['-', '−']) >= 0) ? [] : [.. Enumerable.Range(0, columns.Length).Where(c => sample.Count > 0 && sample.All(r => CsvFormatParser.IsMoneyOut(r.At(c)) is not null))];
        return new CsvGuess(header, delimiter, columns, DateFormatOf(sample, date) ?? DateFormats[0], DecimalSeparatorOf(sample, amount),
            date, Find(DescriptionWords), amount, Find(CounterpartyWords), Find(CurrencyWords), Find(BalanceWords), Find(ReferenceWords),
            // "Beneficiary's account" is the other side's, so only a column named just for the account is guessed.
            Array.FindIndex(columns, c => AccountWords.Any(w => c.Trim().Equals(w, StringComparison.OrdinalIgnoreCase))) is >= 0 and var own ? own : null)
        {
            Rows = sample,
            Direction = directions is [var only] ? only : null,
        };
    }

    private static char DelimiterOf(string line) => new[] { ';', ',', '\t', '|' }.MaxBy(d => line.Count(c => c == d));

    /// <summary>How the dates in a column are written, or null when no format fits all of them.</summary>
    public static string? DateFormatOf(IReadOnlyList<string[]> rows, int? column) => column is not { } c || rows.Count == 0 ? null
        : DateFormats.FirstOrDefault(f => rows.All(r => DateOnly.TryParseExact(r.At(c), f, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)));

    /// <summary>Whichever separator comes last in an amount is the decimal one: 1.234,56 or 1,234.56.</summary>
    public static char DecimalSeparatorOf(IReadOnlyList<string[]> rows, int? column)
    {
        var amounts = column is { } c ? rows.Select(r => r.At(c)).ToList() : [];
        return amounts.Count(v => v.LastIndexOf('.') > v.LastIndexOf(',')) > amounts.Count(v => v.LastIndexOf(',') > v.LastIndexOf('.')) ? '.' : ',';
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

    /// <summary>How many lines above the table are looked at.</summary>
    internal const int LinesAbove = 30;

    public bool CanParse(string path)
    {
        var header = Normalise(format.Header);
        return header != "" && File.ReadLines(path, EncodingOf(path)).Where(l => !string.IsNullOrWhiteSpace(l)).Take(LinesAbove).Any(l => Normalise(l) == header);
    }

    /// <summary>Banks that don't write UTF-8 mostly write Western European letters in one byte. Read as UTF-8 those would be lost.</summary>
    internal static Encoding EncodingOf(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // With such a mark in front the reader knows by itself.
        return bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] || System.Text.Unicode.Utf8.IsValid(bytes) ? Encoding.UTF8 : Encoding.Latin1;
    }

    private static readonly string[] Out = ["D", "DT", "DR", "DEBIT", "DBIT", "DEEBET", "S", "SOLL"], In = ["C", "K", "CR", "KT", "CREDIT", "CRDT", "KREEDIT", "H", "HABEN"];

    /// <summary>What a column says that tells money out from money in. Null for any other text.</summary>
    internal static bool? IsMoneyOut(string value) => Out.Contains(value.ToUpperInvariant()) ? true : In.Contains(value.ToUpperInvariant()) ? false : null;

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

        var records = DelimitedReader.ReadRecords(path, format.Delimiter, EncodingOf(path)).Where(r => r.Fields.Any(f => f != "")).ToList();
        var header = Normalise(format.Header);
        foreach (var row in records.Skip(Math.Max(0, records.FindIndex(r => Normalise(r.Raw) == header)) + 1))
        {
            if (!DateOnly.TryParseExact(row.At(format.DateColumn), format.DateFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                problems.Add(RowProblem.BadDate(row.Line, row.At(format.DateColumn), row.Raw,
                    format.DateFormat == "dd.MM.yyyy" ? "day.month.year" : $"a date like {new DateOnly(2026, 11, 30).ToString(format.DateFormat, CultureInfo.InvariantCulture)}"));
                continue;
            }
            var written = row.At(format.AmountColumn);
            var read = Number(written, numbers);
            // A column each for money out and money in: one of them is empty or zero.
            if (format.MoneyInColumn is { } moneyIn && (written == "" || read == 0) && row.At(moneyIn) is { Length: > 0 } came)
                (written, read) = (came, Number(came, numbers));
            else if (format.MoneyInColumn is not null)
                read = read is { } went ? -Math.Abs(went) : null;
            if (read is not { } amount)
            {
                problems.Add(new RowProblem(row.Line, "amount", written, row.Raw,
                    $"Expected a number like 1234{format.DecimalSeparator}56."));
                continue;
            }
            // With a column each for out and in, those say it already.
            if (format.MoneyInColumn is null && format.DirectionColumn is { } direction)
            {
                if (IsMoneyOut(row.At(direction)) is not { } isOut)
                {
                    problems.Add(new RowProblem(row.Line, "direction", row.At(direction), row.Raw, "Expected D or C."));
                    continue;
                }
                // Money back on a card can be a debit with a minus.
                amount = isOut ? -amount : amount;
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
