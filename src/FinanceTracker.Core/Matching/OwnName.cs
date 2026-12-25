using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Matching;

/// <summary>
/// One of the user's names as banks write it. Money to or from that name stayed with the user. The whole name has to be there and
/// nothing else, in any order: "ANN" alone would also be somebody else, and "ANN EXAMPLE LTD" is a company.
/// </summary>
public sealed partial class OwnName(string? name)
{
    private readonly string _key = Parts(name ?? "") > 1 ? Key(name ?? "") : "";

    /// <summary>Whether it can be told from other names. A first name alone can't.</summary>
    public bool IsUsable => _key != "";

    public bool IsOtherSide(Transaction tx)
    {
        if (!IsUsable)
            return false;
        var text = Merchant.Text(tx);
        // Revolut writes "Payment from" and "To" in front of the name.
        return IsSame(text) || IsSame(WithoutLead(text));
    }

    /// <summary>The name alone, without the "Payment from" or "To" that Revolut writes in front of it.</summary>
    public static string WithoutLead(string text) => Lead().Replace(text, "");

    /// <summary>Each name once. Of two ways to write one, the one that can be used.</summary>
    public static IReadOnlyList<string> Distinct(IEnumerable<string> names) =>
        names.Select(n => n.Trim()).Where(n => n.Any(char.IsLetter)).GroupBy(Key).Select(g => g.FirstOrDefault(n => new OwnName(n).IsUsable) ?? g.First()).ToList();

    /// <summary>The same for two ways to write one name, such as with the surname first.</summary>
    public static string Key(string name) => string.Join(' ', Words(name));

    /// <summary>Whether a person's name on the other side has the given one in it, such as a first name. Good for a question only: others can be called that too.</summary>
    public static bool IsPartOfOtherSide(string name, Transaction tx)
    {
        var (part, whole) = (Words(name), Words(Lead().Replace(Merchant.Text(tx), "")));
        return part.Length > 0 && whole.Length <= 4 && whole.All(w => w.All(char.IsLetter)) && part.All(whole.Contains);
    }

    private bool IsSame(string text) => Key(text) == _key;

    // By spaces and commas only: "Anne-Marie" and "O'Connor" are one part of a name, though two words below.
    private static int Parts(string name) => name.Split([.. " ,;\t"]).Count(p => p.Any(char.IsLetter));

    // Without accents, as many banks leave them out. A sign that is in no name, such as "&", stays: "EXAMPLE & ANN" is a firm.
    private static string[] Words(string text) =>
        string.Concat(RowSearch.Fold(text).Select(c => char.IsLetterOrDigit(c) ? c.ToString() : char.IsWhiteSpace(c) || ",;.-'’".Contains(c) ? " " : $" {c} ")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();

    [GeneratedRegex(@"^\s*((payment|transfer|money)\s+)?(from|to)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Lead();
}