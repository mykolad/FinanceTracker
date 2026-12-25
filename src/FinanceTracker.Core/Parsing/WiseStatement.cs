using System.Text.RegularExpressions;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <param name="Amount">Signed, with the fee in it unless Wise lists that as an entry of its own.</param>
/// <param name="Fee">In the account's currency. 0 when there is none.</param>
/// <param name="Id">Wise's number, such as "TRANSFER-123". The two sides of a conversion have the same one.</param>
/// <param name="Text">What Wise says about it.</param>
/// <param name="Reference">What the one who paid wrote.</param>
internal sealed record WiseEntry(DateOnly Date, decimal Amount, string Currency, decimal Fee, string Id, string Text, string Reference, string Name, string Iban, int Line, string Raw)
{
    /// <summary>What kind it is, which only the CSV says apart from the text.</summary>
    public string Type { get; init; } = "";
}

/// <summary>
/// Turns what Wise's CSV and its XML both have into the same rows, so a payment is one row in whichever comes. Each currency is an
/// account of its own, as at Revolut: the CSV has no account number, so the name goes without one in both.
/// </summary>
internal static partial class WiseStatement
{
    internal const string Name = "Wise";
    private const string FeeId = "FEE-";
    private const string Conversion = "Transfer between own accounts";

    /// <summary>One side of a change from one currency into another. The other side has another amount, so an equal one is never it.</summary>
    public static bool IsConversion(Transaction tx) => tx.Bank == Name && tx.BankCategory == Conversion;

    /// <summary>To or from somebody. Of what comes in, Wise doesn't give the other account's number.</summary>
    public static bool IsTransfer(Transaction tx) => tx.Bank == Name && tx.BankCategory == "" && tx.Reference.StartsWith("TRANSFER-", StringComparison.Ordinal);

    public static string Account(string currency) => $"{Name} ({currency})";

    /// <summary>
    /// Wise can write a fee into the payment or list it apart, as the customer chooses. It is a row of its own here either way, or
    /// the same payment would have two amounts. That also leaves in a transfer only what arrives on the other side.
    /// </summary>
    public static IEnumerable<Transaction> Rows(IReadOnlyCollection<WiseEntry> entries, string accountIban, string sourceFile)
    {
        var listed = entries.Select(e => e.Id).Where(id => id.StartsWith(FeeId, StringComparison.Ordinal)).ToHashSet();
        foreach (var entry in entries)
        {
            var isFee = entry.Id.StartsWith(FeeId, StringComparison.Ordinal);
            var isConversion = entry.Type == "CONVERSION" || Converted().IsMatch(entry.Text);
            // What came in is there without its fee. In a conversion that is the fee of the other side, which has it already.
            var fee = !isFee && entry.Fee > 0 && (entry.Amount > 0 ? !isConversion : entry.Fee < -entry.Amount) && !listed.Contains(FeeId + entry.Id) ? entry.Fee : 0m;
            yield return isFee ? Fee(entry.Amount, entry.Id) : Payment(entry.Amount + fee);
            if (fee > 0)
                yield return Fee(-fee, FeeId + entry.Id);

            Transaction Fee(decimal amount, string id) => Row(amount, id, "Service fee", Name, "", "");
            Transaction Payment(decimal amount)
            {
                var known = Known().Match(entry.Text);
                var name = known.Groups["shop"].Success ? known.Groups["shop"].Value : entry.Name != "" ? entry.Name : known.Groups["name"].Value;
                // In plain words, which the rules for transfers go by.
                var category = entry.Type == "MONEY_ADDED" || entry.Text == "Topped up account" ? "Top up"
                    : isConversion ? Conversion : "";
                return Row(amount, entry.Id, entry.Reference != "" ? entry.Reference : entry.Text != "" ? entry.Text : name, name, entry.Iban, category);
            }
            Transaction Row(decimal amount, string id, string description, string name, string iban, string category) => new()
            {
                Date = entry.Date, Amount = amount, Currency = entry.Currency, Description = description, Counterparty = name, CounterpartyIban = iban, BankCategory = category,
                Bank = Name, Account = Account(entry.Currency), AccountIban = accountIban, Reference = id, SourceFile = sourceFile, SourceLine = entry.Line, RawLine = entry.Raw,
            };
        }
    }

    // The CSV names a shop on its own too, but without the town that the XML only has it with.
    [GeneratedRegex(@"^(Card transaction of .+? issued by (?<shop>.+?)( \(fee: [^)]*\))?|Received money from (?<name>.+?)( with reference .*)?|(Sent money to|Paid to) (?<name>.+?)( with reference .*)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Known();

    [GeneratedRegex(@"^Converted [\d.,]+ [A-Z]{3} to [\d.,]+ [A-Z]{3}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Converted();
}
