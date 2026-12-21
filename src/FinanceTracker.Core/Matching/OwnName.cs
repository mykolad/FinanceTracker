using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Matching;

/// <summary>
/// The user's name as banks write it. Money to or from that name stayed with the user. The whole name has to be there and
/// nothing else, in any order: "ANN" alone would also be somebody else, and "ANN EXAMPLE LTD" is a company.
/// </summary>
public sealed partial class OwnName(string? name)
{
    private readonly string _key = Parts(name ?? "") > 1 && Words(name ?? "") is var words ? string.Join(' ', words) : "";

    /// <summary>Whether it can be told from other names. A first name alone can't.</summary>
    public bool IsUsable => _key != "";

    public bool IsOtherSide(Transaction tx)
    {
        if (!IsUsable)
            return false;
        var text = Merchant.Text(tx);
        // Revolut writes "Payment from" and "To" in front of the name.
        return IsSame(text) || IsSame(Lead().Replace(text, ""));
    }

    private bool IsSame(string text) => string.Join(' ', Words(text)) == _key;

    // By spaces and commas only: "Anne-Marie" and "O'Connor" are one part of a name, though two words below.
    private static int Parts(string name) => name.Split([.. " ,;\t"]).Count(p => p.Any(char.IsLetter));

    // Without accents, as many banks leave them out. A sign that is in no name, such as "&", stays: "EXAMPLE & ANN" is a firm.
    private static string[] Words(string text) =>
        string.Concat(RowSearch.Fold(text).Select(c => char.IsLetterOrDigit(c) ? c.ToString() : char.IsWhiteSpace(c) || ",;.-'’".Contains(c) ? " " : $" {c} ")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();

    [GeneratedRegex(@"^\s*((payment|transfer|money)\s+)?(from|to)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Lead();
}