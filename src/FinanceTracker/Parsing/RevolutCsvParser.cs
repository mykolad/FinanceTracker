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

    public IEnumerable<Transaction> Parse(string path)
    {
        var rows = DelimitedReader.ReadFile(path, ',');

        var inTxSection = false;
        var account = "";
        var currency = "EUR";
        var inTable = false;

        foreach (var row in rows)
        {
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
                continue;
            }
            if (!inTxSection)
                continue;

            // Account/pocket heading, e.g. "Personal Account (EUR)" or "Subscriptions (EUR)".
            var heading = AccountHeading().Match(c0);
            if (heading.Success && string.IsNullOrEmpty(row.At(1)))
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
                continue;
            }

            if (!inTable)
                continue;

            // "Total" row, separator or blank line ends the table.
            if (c0 is "Total" or "---------" or "")
            {
                inTable = false;
                continue;
            }

            if (!TryParseDate(c0, out var date))
                continue;

            var amount = ParseMoney(row.At(3));
            if (amount is null)
                continue;

            yield return new Transaction
            {
                Date = date,
                Bank = Bank,
                // Currency stays in the name: "Personal Account" exists per
                // currency, and merging EUR with USD would silently add up
                // amounts that are not comparable.
                Account = $"Revolut {account} ({currency})",
                Description = row.At(1),
                Counterparty = row.At(1),
                Amount = amount.Value,
                Currency = currency,
                BankCategory = row.At(2),
                Reference = "",
            };
        }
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
