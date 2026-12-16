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

    public string Bank => "Revolut";

    public bool CanParse(string path)
    {
        var head = File.ReadLines(path).Take(40);
        return head.Any(l => l.Contains("Revolut", StringComparison.OrdinalIgnoreCase));
    }

    public StatementParseResult Read(string path)
    {
        var rows = DelimitedReader.ReadRecords(path, ',');
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        var balances = new Dictionary<string, (decimal? Opening, decimal? Closing)>();
        var accounts = new List<(string Name, string Currency)>();

        var inTxSection = false;
        var account = "";
        var currency = "EUR";
        var inTable = false;
        var inBalanceTable = false;
        var summaryAccount = "";
        var sourceFile = Path.GetFileName(path);

        foreach (var record in rows)
        {
            var row = record.Fields;
            var c0 = row.At(0);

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
                ReadBalances(row, isHeading ? c0 : null, balances, ref summaryAccount, ref inBalanceTable);
                continue;
            }

            // Account/pocket heading, e.g. "Personal Account (EUR)" or "Subscriptions (EUR)".
            if (isHeading)
            {
                account = heading.Groups[1].Value.Trim();
                currency = heading.Groups[2].Value;
                accounts.Add((account, currency));
                inTable = false;
                continue;
            }

            // Column header of a transaction table.
            if (c0 == "Date" && row.At(1) == "Description")
            {
                inTable = true;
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

            var amount = ParseMoney(row.At(3));
            if (amount is null)
            {
                problems.Add(new RowProblem(record.Line, "amount", row.At(3), record.Raw, "Expected an amount like -€12.40."));
                continue;
            }

            transactions.Add(new Transaction
            {
                Date = date,
                Bank = Bank,
                Account = AccountName(account, currency),
                Description = row.At(1),
                Counterparty = row.At(1),
                Amount = amount.Value,
                Currency = currency,
                BankCategory = row.At(2),
                Reference = "",
                BalanceAfter = ParseMoney(row.At(4)),
                SourceFile = sourceFile,
                SourceLine = record.Line,
                RawLine = record.Raw,
            });
        }

        var checks = new List<BalanceCheck>();
        foreach (var (name, accountCurrency) in accounts.Distinct())
        {
            if (balances.GetValueOrDefault($"{name} ({accountCurrency})") is not ({ } opening, { } closing))
                continue;
            var accountName = AccountName(name, accountCurrency);
            checks.Add(new BalanceCheck(accountName, accountCurrency, opening, closing,
                transactions.Where(t => t.Account == accountName).Sum(t => t.Amount)));
        }
        return new StatementParseResult(transactions, problems, checks);
    }

    // Currency stays in the name: "Personal Account" exists per currency, and merging EUR
    // with USD would silently add up amounts that are not comparable.
    private static string AccountName(string account, string currency) => $"Revolut {account} ({currency})";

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

    [GeneratedRegex(@"^(.+?)\s*\(([A-Z]{3})\)$")]
    private static partial Regex AccountHeading();

    [GeneratedRegex(@"(-?)\s*[€$£]?\s*(-?[\d,]+\.?\d*)")]
    private static partial Regex MoneyValue();
}
