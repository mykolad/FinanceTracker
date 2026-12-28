using System.Globalization;
using System.Text.RegularExpressions;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses a Revolut "consolidated statement" export.
///
/// The file is not a flat table: it is a report with summary blocks, then a
/// "Current Accounts Transaction Statements" section holding one table per
/// account/pocket, then fund/investment sections. We walk it as a state machine
/// and only take transaction tables from the current-accounts section.
/// </summary>
public sealed partial class RevolutCsvParser : IStatementParser
{
    private const string TxSection = "Current Accounts Transaction Statements";

    public string Bank => RevolutAccounts.Bank;
    public string Statement => "All accounts in one file";
    public string FileToExport => "Consolidated statement";
    public string Covers => "All accounts and pockets in one file";

    public bool CanParse(string path)
    {
        // The report's own headings. The bank's name alone proves nothing: another bank's statement
        // can hold a payment to Revolut.
        static string FirstCell(string line) => line.TrimStart('\uFEFF').Split(',')[0].Trim().Trim('"');
        return File.ReadLines(path).Take(40).Select(FirstCell).Any(c => c is "Consolidated statement" or "Current Accounts Summaries")
            || File.ReadLines(path).Select(FirstCell).Any(c => c == TxSection);
    }

    public StatementParseResult Read(string path)
    {
        var rows = DelimitedReader.ReadRecords(path, ',');
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        var balances = new Dictionary<string, (decimal? Opening, decimal? Closing)>();

        var inTxSection = false;
        var account = "";
        var currency = "EUR";
        var inTable = false;
        // The last "Money in/out" column: with another currency there can be two, one of them in euros.
        var amountAt = 3;
        var inBalanceTable = false;
        var summaryAccount = "";
        var numbers = new Dictionary<string, string>();
        var isCurrentAccounts = true;
        var sourceFile = Path.GetFileName(path);
        DateOnly? made = null, end = null;

        foreach (var record in rows)
        {
            var row = record.Fields;
            var c0 = row.At(0);

            // Above the first section: what it covers, and when it was made.
            if (!inTxSection && c0 == "Consolidated statement" && TryParseDate(row.At(1).Replace("Generated on ", ""), out var on))
                made = on;
            if (!inTxSection && c0 == "Period" && row.At(1).Split(" - ") is [_, var to] && TryParseDate(to.Trim(), out var until))
                end = until;

            // Top-level section switch. Everything after the current-accounts
            // section (funds, investments, glossary) is out of scope.
            if (c0 == TxSection)
            {
                inTxSection = true;
                inTable = false;
                continue;
            }
            if (c0.EndsWith("Transaction Statements", StringComparison.Ordinal) && c0 != TxSection)
            {
                inTxSection = false;
                summaryAccount = "";
                continue;
            }

            var heading = AccountHeading().Match(c0);
            var isHeading = heading.Success && string.IsNullOrEmpty(row.At(1));

            if (!inTxSection)
            {
                // Funds and investments have summaries of their own, and their rows aren't imported.
                if (c0.EndsWith(" Summaries", StringComparison.Ordinal))
                {
                    isCurrentAccounts = c0 == "Current Accounts Summaries";
                    (summaryAccount, inBalanceTable) = ("", false);
                }
                if (!isCurrentAccounts)
                    continue;
                ReadBalances(row, isHeading ? c0 : null, balances, ref summaryAccount, ref inBalanceTable);
                if (c0 == "Account Number (IBAN)" && summaryAccount != "")
                    numbers[summaryAccount] = AccountNumber.Iban(row.At(1));
                continue;
            }

            // Account/pocket heading, e.g. "Personal Account (EUR)" or "Subscriptions (EUR)".
            if (isHeading)
            {
                account = heading.Groups[1].Value.Trim();
                currency = heading.Groups[2].Value;
                inTable = false;
                continue;
            }

            // Column header of a transaction table.
            if (c0 == "Date" && row.At(1) == "Description")
            {
                inTable = true;
                amountAt = Math.Max(3, Array.FindLastIndex(row, c => c == "Money in/out"));
                continue;
            }

            if (!inTable)
                continue;

            // "Total" row, separator or blank line ends the table.
            if (c0 is "Total" or "---------" || row.All(string.IsNullOrEmpty))
            {
                inTable = false;
                continue;
            }

            if (!TryParseDate(c0, out var date))
            {
                problems.Add(RowProblem.BadDate(record.Line, c0, record.Raw, "a date like Nov 3, 2026"));
                continue;
            }

            var ownAt = amountAt > 3 && CurrencyOf(row.At(3)) == currency ? 3 : amountAt;
            var amount = ParseMoney(row.At(ownAt));
            if (amount is null)
            {
                problems.Add(new RowProblem(record.Line, "amount", row.At(ownAt), record.Raw, "Expected an amount like -€12.40."));
                continue;
            }

            transactions.Add(new Transaction
            {
                Date = date,
                Bank = Bank,
                Account = RevolutAccounts.Name(account, currency),
                AccountIban = numbers.GetValueOrDefault($"{account} ({currency})", ""),
                Description = row.At(1),
                Counterparty = row.At(1),
                Amount = amount.Value,
                Currency = currency,
                BankCategory = row.At(2),
                Reference = "",
                BalanceAfter = ParseMoney(row.At(amountAt + 1)),
                BankValue = amountAt > 3 ? ValueOf(row.At(ownAt == 3 ? amountAt : 3), amount.Value, currency) : ValueIn(row.At(3), amount.Value, currency),
                SourceFile = sourceFile,
                SourceLine = record.Line,
                RawLine = record.Raw,
            });
        }

        // Every account the summary names, not only those with a table further down: a file cut off
        // between two tables has to fail the check of the account that is missing.
        var checks = new List<BalanceCheck>();
        foreach (var (key, stated) in balances)
        {
            if (stated is not ({ } opening, { } closing) || AccountHeading().Match(key) is not { Success: true } named)
                continue;
            var (name, accountCurrency) = (named.Groups[1].Value.Trim(), named.Groups[2].Value);
            var accountName = RevolutAccounts.Name(name, accountCurrency);
            checks.Add(new BalanceCheck(accountName, accountCurrency, opening, closing,
                transactions.Where(t => t.Account == accountName).Sum(t => t.Amount)));
        }
        return new StatementParseResult(transactions, problems, WithBalances(transactions, checks))
        {
            Until = end is { } last ? transactions.Select(t => t.Account).Concat(checks.Where(c => c.Passed).Select(c => c.Account)).Distinct().ToDictionary(a => a, _ => StatementParseResult.LastFullDay(last, made)) : new Dictionary<string, DateOnly>(),
        };
    }

    // A row without a balance of its own gets the one that follows from the opening balance, as long as
    // every other balance and the closing one agree. Without it the row can't be told from its copy in a
    // single-account statement (RevolutAccounts.Pair), so where that fails the account doesn't pass.
    private static List<BalanceCheck> WithBalances(List<Transaction> transactions, List<BalanceCheck> checks)
    {
        foreach (var rows in transactions.Select((t, i) => (Tx: t, Index: i)).GroupBy(r => (r.Tx.Account, r.Tx.Currency)).ToList())
        {
            var at = checks.FindIndex(c => (c.Account, c.Currency) == rows.Key);
            var hasAny = rows.Any(r => r.Tx.BalanceAfter is not null);
            var hasAll = rows.All(r => r.Tx.BalanceAfter is not null);
            // An account that doesn't add up to its summary has failed already. What is still worth knowing is whether
            // its balances jump, so they are checked against each other.
            var hasFailed = hasAll && at >= 0 && !checks[at].Passed;
            // The same goes for an account without a summary.
            var isOnItsOwn = at < 0 || hasFailed;
            var canCheck = isOnItsOwn ? hasAny : checks[at].Passed;
            decimal Opening(List<(Transaction Tx, int Index)> oldestFirst)
            {
                if (!isOnItsOwn)
                    return checks[at].Opening;
                var first = oldestFirst.FindIndex(r => r.Tx.BalanceAfter is not null);
                return oldestFirst[first].Tx.BalanceAfter!.Value - oldestFirst.Take(first + 1).Sum(r => r.Tx.Amount);
            }
            // Statements run oldest first or newest first. Usually only one of the two fits the dates and balances.
            List<(Transaction Tx, int Index)>[] directions = [rows.ToList(), rows.Reverse().ToList()];
            var fits = !canCheck ? [] : directions.Select(d => Balances(d, Opening(d))).OfType<List<(int Index, decimal Balance)>>().ToList();
            if (fits.Count > 0 && fits.All(f => f.OrderBy(b => b.Index).SequenceEqual(fits[0].OrderBy(b => b.Index))))
            {
                foreach (var (index, balance) in fits[0])
                    transactions[index] = transactions[index].WithBalance(balance);
                continue;
            }
            // A pocket's rows are matched without their balances, so there it is enough that they add up.
            if (fits.Count > 0 && RevolutAccounts.IsPocket(rows.First().Tx))
                continue;
            var check = at < 0 ? WithoutSummary(rows.Key.Account, rows.Key.Currency, directions) : checks[at];
            checks.RemoveAll(c => c == check);
            checks.Add(check with { HasGap = true, IsUnclear = fits.Count > 1 });
        }
        return checks;
    }

    // What the first and the last running balance say, for an account without a summary. Nothing when the dates
    // don't tell which of them is the first.
    private static BalanceCheck WithoutSummary(string account, string currency, IEnumerable<List<(Transaction Tx, int Index)>> directions)
    {
        var ordered = directions.Where(IsInOrder).ToList();
        if (ordered is not [var rows] || rows.FindIndex(r => r.Tx.BalanceAfter is not null) is not (>= 0 and var first))
            return new BalanceCheck(account, currency, 0m, 0m, 0m);
        var last = rows.FindLastIndex(r => r.Tx.BalanceAfter is not null);
        return new BalanceCheck(account, currency, rows[first].Tx.BalanceAfter!.Value - rows.Take(first + 1).Sum(r => r.Tx.Amount),
            rows[last].Tx.BalanceAfter!.Value + rows.Skip(last + 1).Sum(r => r.Tx.Amount), rows.Sum(r => r.Tx.Amount));
    }

    private static bool IsInOrder(List<(Transaction Tx, int Index)> rows) => rows.Zip(rows.Skip(1)).All(p => p.First.Tx.Date <= p.Second.Tx.Date);

    // The balance after each row, going from the oldest; null when a date or a stated balance says otherwise.
    private static List<(int Index, decimal Balance)>? Balances(List<(Transaction Tx, int Index)> oldestFirst, decimal opening)
    {
        var balance = opening;
        var balances = oldestFirst.Select(r => (r.Index, Balance: balance += r.Tx.Amount)).ToList();
        return IsInOrder(oldestFirst) && oldestFirst.Zip(balances).All(r => r.First.Tx.BalanceAfter is not { } stated || stated == r.Second.Balance) ? balances : null;
    }

    /// <summary>
    /// The balances stated ahead of the transactions, in either layout Revolut uses: a block per
    /// account with "Opening balance" and "Closing balance" lines, or one table with a line per account.
    /// </summary>
    private static void ReadBalances(string[] row, string? heading,
        Dictionary<string, (decimal? Opening, decimal? Closing)> balances, ref string summaryAccount, ref bool inBalanceTable)
    {
        if (heading is not null)
        {
            summaryAccount = heading;
            inBalanceTable = false;
            return;
        }
        if (row.At(1) == "Opening balance" && row.At(4) == "Closing balance")
        {
            inBalanceTable = true;
            return;
        }
        if (inBalanceTable)
        {
            if (string.IsNullOrEmpty(row.At(0)))
                inBalanceTable = false;
            else
                balances[row.At(0)] = (ParseMoney(row.At(1)), ParseMoney(row.At(4)));
            return;
        }
        if (summaryAccount == "")
            return;
        // The label sits in the third column, with the amount after it.
        var known = balances.GetValueOrDefault(summaryAccount);
        if (row.At(2) == "Opening balance")
            balances[summaryAccount] = (ParseMoney(row.At(3)), known.Closing);
        else if (row.At(2) == "Closing balance")
            balances[summaryAccount] = (known.Opening, ParseMoney(row.At(3)));
    }

    /// <summary>What an amount is worth in another currency, from the brackets after it: "-$20.00 (-€18.40)".</summary>
    private static (decimal, string)? ValueIn(string text, decimal amount, string currency) =>
        InBrackets().Matches(text).FirstOrDefault(m => ParseMoney(m.Groups[1].Value) == Math.Abs(amount)) is { } found ? ValueOf(found.Groups[2].Value, amount, currency) : null;

    /// <summary>The same for a row's whole line, as it is stored.</summary>
    internal static (decimal, string)? ValueInLine(string line, decimal amount, string currency) =>
        DelimitedReader.Parse(line, ',').FirstOrDefault() is { } row ? ValueIn(row.At(3), amount, currency) : null;

    /// <summary>Whether a row's line is from a table that has what is in two currencies in two columns. In the other table an amount and the balance after it say the same currency.</summary>
    internal static bool HasTwoAmounts(string line) => DelimitedReader.Parse(line, ',').FirstOrDefault() is { } row
        && (row.At(8) != "" || (row.At(3) != "" && row.At(4) != "" && CurrencyOf(row.At(3)) != CurrencyOf(row.At(4))));

    // Always in the same direction: nothing is gained in one currency and lost in another.
    private static (decimal, string)? ValueOf(string text, decimal amount, string currency) =>
        CurrencyOf(text) is { } of && of != currency && ParseMoney(text) is { } value ? (Math.Abs(value) * (amount < 0 ? -1 : 1), of) : null;

    private static string? CurrencyOf(string text) => text.Contains('€') ? "EUR" : text.Contains('£') ? "GBP" : text.Contains('$') ? "USD" : null;

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "MMM d, yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);

    /// <summary>
    /// Money looks like "€250.00", "-€2.50" or "$0.00 (€0.00)". Take the first
    /// amount, keep the sign, ignore the currency symbol and any bracketed
    /// EUR equivalent.
    /// </summary>
    private static decimal? ParseMoney(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var match = MoneyValue().Match(value);
        if (!match.Success)
            return null;

        var digits = match.Groups[2].Value.Replace(",", "");
        if (!decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
            return null;

        return match.Groups[1].Value == "-" ? -amount : amount;
    }

    [GeneratedRegex(@"([\d,]+\.?\d*)\s*\((-?\s*[€$£]\s*[\d,]+\.?\d*)\)")]
    private static partial Regex InBrackets();

    [GeneratedRegex(@"^(.+?)\s*\(([A-Z]{3})\)$")]
    private static partial Regex AccountHeading();

    [GeneratedRegex(@"(-?)\s*[€$£]?\s*(-?[\d,]+\.?\d*)")]
    private static partial Regex MoneyValue();
}
