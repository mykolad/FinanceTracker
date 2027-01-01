using System.Globalization;
using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses a SEB "kontovv" account statement export, and that of a credit card, which has the same columns.
/// Semicolon-delimited, dd.MM.yyyy dates, comma decimal separator, and a
/// separate D/C column that carries the sign.
/// </summary>
public sealed partial class SebCsvParser : IStatementParser
{
    /// <summary>SEB writes "1 234,56": comma decimal, space thousands. Spelled out
    /// rather than taken from a culture, so the tool does not depend on the
    /// machine's installed locales.</summary>
    private static readonly NumberFormatInfo SebNumbers = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = " ",
    };

    internal const string Name = "SEB";

    public string Bank => Name;
    public string Statement => "Account or credit card statement";
    public string FileToExport => "Account or credit card statement from the internet bank";
    public string Covers => "One or more accounts or cards in one file";

    public bool CanParse(string path)
    {
        using var reader = new StreamReader(path);
        var header = reader.ReadLine() ?? "";
        return header.Contains("Document No.", StringComparison.OrdinalIgnoreCase)
            && header.Contains("Archive ID", StringComparison.OrdinalIgnoreCase);
    }

    public StatementParseResult Read(string path)
    {
        var records = DelimitedReader.ReadRecords(path, ';');
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        if (records.Count == 0)
            return new StatementParseResult(transactions, problems, []);

        // Column order is fixed in the SEB export, but resolve by header name so a
        // future column insert doesn't silently shift everything.
        var header = records[0].Fields;
        int Col(string name) => Array.FindIndex(header,
            h => h.Trim().Trim('"').Equals(name, StringComparison.OrdinalIgnoreCase));

        var iAccount = Col("Account");
        var iDate = Col("Date");
        var iOther = Col("Beneficiary's account");
        var iName = Col("Beneficiary's name");
        var iDc = Col("(D/C)");
        var iAmount = Col("Amount");
        var iArchive = Col("Archive ID");
        var iDescription = Col("Description");
        var iCurrency = Col("Currency");
        var sourceFile = Path.GetFileName(path);

        // Payments of cards that couldn't be read, each with its month when that could.
        var gaps = new List<(YearMonth? Month, string Reference)>();
        var alone = "";
        var isOfCard = records.Skip(1).Any(r => IsCardNumber(r.At(iAccount)));

        foreach (var row in records.Skip(1))
        {
            void Skip(RowProblem problem, YearMonth? month)
            {
                problems.Add(problem);
                if (isOfCard && row.At(iAccount) is var account && (IsCardNumber(account) || AccountNumber.Iban(account) == ""))
                    gaps.Add((month, row.At(iArchive)));
            }
            var rawDate = row.At(iDate);
            var rawAmount = row.At(iAmount);

            // Blank lines, and the opening/closing balance lines some exports carry. A card's statement has none of those.
            if (string.IsNullOrWhiteSpace(rawDate) && string.IsNullOrWhiteSpace(row.At(iArchive)) && (!isOfCard || row.Fields.All(string.IsNullOrWhiteSpace)))
                continue;

            if (!DateOnly.TryParseExact(rawDate, "dd.MM.yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                Skip(RowProblem.BadDate(row.Line, rawDate, row.Raw, "day.month.year"), null);
                continue;
            }

            if (!decimal.TryParse(rawAmount, NumberStyles.Number, SebNumbers, out var amount))
            {
                Skip(new RowProblem(row.Line, "amount", rawAmount, row.Raw, "Expected a number like 1 234,56."), YearMonth.Of(date));
                continue;
            }

            // "D" = debit (money out), "C" = credit (money in). Anything else leaves the sign unknown.
            var dc = row.At(iDc).ToUpperInvariant();
            if (dc is not ("D" or "C"))
            {
                Skip(new RowProblem(row.Line, "debit/credit mark", row.At(iDc), row.Raw, "Expected D or C."), YearMonth.Of(date));
                continue;
            }
            if (isOfCard && !IsCardNumber(row.At(iAccount)) && AccountNumber.Iban(row.At(iAccount)) == "")
            {
                Skip(new RowProblem(row.Line, "account", row.At(iAccount), row.Raw, "Expected the number of a card."), YearMonth.Of(date));
                continue;
            }
            // Money back on a card is a debit with a minus. On an account the mark alone says which way it went.
            var isCard = IsCardNumber(row.At(iAccount));
            var size = isCard ? amount : Math.Abs(amount);
            var signed = dc == "D" ? -size : size;

            var description = row.At(iDescription);
            var counterparty = isCard ? Shop(row.At(iName)) : row.At(iName);

            transactions.Add(new Transaction
            {
                Date = date,
                Bank = Bank,
                Account = isCard ? CardLabel(row.At(iAccount)) : AccountNumber.Label(Bank, row.At(iAccount)),
                AccountIban = AccountNumber.Iban(row.At(iAccount)),
                CounterpartyIban = AccountNumber.Iban(row.At(iOther)),
                Description = string.IsNullOrWhiteSpace(description) ? counterparty : description,
                Counterparty = counterparty,
                Amount = signed,
                Currency = string.IsNullOrWhiteSpace(row.At(iCurrency)) ? "EUR" : row.At(iCurrency),
                Reference = row.At(iArchive),
                SourceFile = sourceFile,
                SourceLine = row.Line,
                RawLine = row.Raw,
                AsOnCard = isCard ? (row.At(iName), string.IsNullOrWhiteSpace(description) ? row.At(iName) : description, dc == "D") : null,
            });
        }
        if (gaps.Count > 0)
        {
            // One that is under an account as well was read there, and its reference says so.
            var read = transactions.Where(t => t.IsCard).Select(t => t.Reference).ToHashSet();
            var unread = string.Join('\n', gaps.Select(g => CardGaps.Line(g.Month, read.Contains(g.Reference) ? "" : g.Reference)));
            transactions = transactions.Select(t => t.IsCard ? t.WithUnread(unread) : t).ToList();
            alone = isOfCard && !transactions.Any(t => t.IsCard) ? unread : "";
        }

        // SEB exports carry no balances, so there is nothing to check the rows against.
        return new StatementParseResult(transactions, problems, []) { Unread = alone };
    }

    private const string CardName = Name + " card";

    /// <summary>Whether a row's account is a credit card, by the name that the parser gave it.</summary>
    public static bool IsCard(string account) => account.StartsWith(CardName, StringComparison.Ordinal);

    // The card's own statement has its number with most of it hidden.
    private static bool IsCardNumber(string account) => account.StartsWith('*');

    // Every digit it shows, as two cards can end the same.
    private static string CardLabel(string number) => $"{CardName} …{string.Concat(number.Where(char.IsAsciiDigit))}";

    /// <summary>What a card's account was called before the app knew cards. Two cards, or a card and an account, can have had the same.</summary>
    public static string LabelBefore(string card) => $"{Name} …{card[^Math.Min(4, card.Length)..]}";

    /// <summary>
    /// A row as it would be read today. Before the app knew credit cards it took one for an account, and money back for a payment.
    /// The bank's own line is stored with every row, so that can be put right without importing it again.
    /// </summary>
    internal static Transaction AsCard(Transaction row) =>
        row.Bank != Name || row.IsCard || CardLine(row) is not { } fields ? row
            : row.With(CardLabel(fields[0]), Shop(row.Counterparty), string.IsNullOrWhiteSpace(fields[11]) ? Shop(row.Counterparty) : row.Description,
                fields[8].TrimStart().StartsWith('-') ? IsDebit(fields) ? Math.Abs(row.Amount) : -Math.Abs(row.Amount) : row.Amount);

    /// <summary>A card's row as it was before the app knew cards. Its id is made of that, so that it stays the same row.</summary>
    internal static Transaction Before(Transaction card)
    {
        var account = LabelBefore(card.Account);
        if (card.AsOnCard is { } read)
            return card.With(account, read.Name, read.Text, read.IsDebit ? -Math.Abs(card.Amount) : Math.Abs(card.Amount));
        if (CardLine(card) is not { } fields)
        {
            // The columns are in another order. What is needed is told by what it says.
            var all = (DelimitedReader.Parse(card.RawLine, ';').FirstOrDefault() ?? []).Select(f => f.Trim()).ToList();
            var isDebit = all.Where(f => f.ToUpperInvariant() is "D" or "C").ToList() is [var mark] && mark.ToUpperInvariant() == "D";
            var full = all.FirstOrDefault(f => f != "" && Shop(f) == card.Counterparty) ?? card.Counterparty;
            return card.With(account, full, all.Contains(card.Description) ? card.Description : full, isDebit ? -Math.Abs(card.Amount) : card.Amount);
        }
        var name = fields[4].Trim();
        return card.With(account, name, string.IsNullOrWhiteSpace(fields[11]) ? name : fields[11].Trim(), IsDebit(fields) ? -Math.Abs(card.Amount) : Math.Abs(card.Amount));
    }

    private static bool IsDebit(string[] fields) => fields[7].Trim().ToUpperInvariant() == "D";

    private static string[]? CardLine(Transaction row) =>
        DelimitedReader.Parse(row.RawLine, ';').FirstOrDefault() is { Length: 15 } fields && IsCardNumber(fields[0].TrimStart('\uFEFF')) && fields[10] == row.Reference ? fields : null;

    /// <summary>"(12.30 EUR) SHOP/TALLINN/EST" is the same shop at any price and in any town.</summary>
    private static string Shop(string text)
    {
        if (CardPayment().Match(text) is not { Success: true } match)
            return text;
        var name = match.Groups["name"].Value;
        return (PlaceAtEnd().Match(name) is { Success: true, Index: > 0 } place ? name[..place.Index] : name).Trim();
    }

    [GeneratedRegex(@"^\(-?[\d ., ]+ [A-Z]{3}\)\s*(?<name>\S.*)$")]
    private static partial Regex CardPayment();

    [GeneratedRegex(@"/[^/]*/[A-Z]{3}\s*$")]
    private static partial Regex PlaceAtEnd();

    /// <summary>The account numbers in a line of the statement, which has its columns in a fixed order.</summary>
    /// <param name="account">The row's account and reference as stored. Where the line doesn't have them in their places, it is from
    /// a file the user described, whose columns can be in any order.</param>
    public static (string Account, string Counterparty) Ibans(string raw, string account, string reference)
    {
        var fields = DelimitedReader.Parse(raw, ';').FirstOrDefault() ?? [];
        return fields.Length == 15 && fields[7].ToUpperInvariant() is "D" or "C" && AccountNumber.Label(Name, fields[0]) == account && fields[10] == reference
            ? (AccountNumber.Iban(fields[0]), AccountNumber.Iban(fields[3])) : ("", "");
    }
}
