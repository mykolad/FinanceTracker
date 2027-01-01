using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

public enum Confidence { Low = 1, Medium = 2, High = 3 }

/// <summary>A category proposed for a row no rule covers.</summary>
/// <param name="Reason">One line the user can read, such as "Similar to 4 rows filed as Groceries".</param>
/// <param name="Alternatives">Up to two more categories, best first.</param>
public sealed record Suggestion(string CategoryId, Confidence Confidence, string Reason, IReadOnlyList<string> Alternatives)
{
    /// <summary>Which payment it was made for, where that can be changed: one typed in. Null for those of a bank.</summary>
    public string? For { get; set; }

    /// <summary>The same suggestion, made for this transaction as it is now.</summary>
    public Suggestion MadeFor(Transaction tx) => this with { For = About(tx) };

    /// <summary>Whether it is still about what the transaction says. Another date makes no difference.</summary>
    public bool IsFor(Transaction tx) => For == About(tx);

    /// <summary>What a transaction says that the user can change, or null for one that is as the bank has it.</summary>
    public static string? About(Transaction tx) => !tx.IsByHand ? null : FormattableString.Invariant($"{tx.Amount:0.00} {tx.Currency} {tx.Description}");

    /// <summary>
    /// Transfers and Investments are never filed on a suggestion alone: it would take a real
    /// payment out of spending without anyone noticing. Such a suggestion is only shown.
    /// </summary>
    public bool IsOnlyAHint(CategoryTree tree) =>
        tree.Leaf(CategoryId) is null || tree.SectionOf(CategoryId) is CategoryTree.Transfers or CategoryTree.Investments;
}

/// <summary>Who a row is about: the text corrections are remembered by.</summary>
public static class Merchant
{
    /// <summary>The counterparty, or the description when the bank gives no counterparty.</summary>
    public static string Text(Transaction tx) =>
        (string.IsNullOrWhiteSpace(tx.Counterparty) ? tx.Description : tx.Counterparty).Trim();

    public static bool IsCounterparty(Transaction tx) =>
        !string.IsNullOrWhiteSpace(tx.Counterparty) && tx.Counterparty.Trim() != tx.Description.Trim();

    /// <summary>
    /// The text without what changes from purchase to purchase: everything from the first digit on,
    /// as in "CITYFUEL 112" or "RIDE.EU/O/2411". Kept whole when too little would be left. A digit in a
    /// name, as in "AS G4S", isn't such a one, or that would be the same merchant as every other "AS G".
    /// </summary>
    public static string Stem(string text)
    {
        for (var digit = 0; digit < text.Length; digit++)
        {
            if (!char.IsAsciiDigit(text[digit]))
                continue;
            var start = digit;
            while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
                start--;
            var end = digit;
            while (end < text.Length && char.IsLetterOrDigit(text[end]))
                end++;
            if (IsNameWithDigit(text[start..digit], text[digit..end], text[..start]))
            {
                digit = end;
                continue;
            }
            var stem = text[..digit].TrimEnd(' ', '*', '#', '-', '/', '.', ',', ':', '(', '_');
            return stem.Length >= 4 ? stem : text;
        }
        return text;
    }

    /// <summary>
    /// Whether a word with a digit is a name: one digit between a letter or two on each side, as in "G4S", or one that starts with up to three
    /// letters after nothing but a company's form, as in "OÜ T1", where those letters alone would name nobody.
    /// </summary>
    private static bool IsNameWithDigit(string letters, string rest, string before)
    {
        if (letters.Length is 0 or > 3 || !letters.All(char.IsLetter))
            return false;
        var after = rest[1..];
        return (letters.Length <= 2 && after.Length is 1 or 2 && after.All(char.IsLetter))
            || (before.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words && words.All(w => CompanyWords.Contains(w.Replace(".", ""))));
    }

    public static string Key(Transaction tx) => Stem(Text(tx)).ToUpperInvariant();

    /// <summary>Whether the text names somebody, so that two rows with the same one belong together.</summary>
    public static bool IsNamed(Transaction tx) =>
        Key(tx) is var key && key != "" && !BankWording.IsGeneric(key) && !BankWording.IsGeneric(Text(tx));

    /// <summary>
    /// Whether it went to or came from a person, by bank transfer: two to four words, none of them a company's. The same person can be paid for very
    /// different things, so what is learned of them goes by the description too. A company taken for one is only learned a little slower.
    /// </summary>
    public static bool IsPerson(Transaction tx) => !tx.IsCard && Text(tx) is var text && OwnName.WithoutLead(text) is var name && (tx.IsBankTransfer || name != text)
        && name.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries) is { Length: >= 2 and <= 4 } words
        && words.All(w => w.All(c => char.IsLetter(c) || c is '-' or '\'' or '’' or '.')) && !words.Any(w => CompanyWords.Contains(w.Replace(".", "")));

    /// <summary>What a payment to somebody was for, or "" where the bank only says the name again or writes the same for any payment.</summary>
    public static string Memo(Transaction tx)
    {
        var (text, name) = (tx.Description.Trim(), OwnName.WithoutLead(Text(tx)));
        // "To FRIEND EXAMPLE", "Sent money to FRIEND EXAMPLE".
        if (text.EndsWith(name, StringComparison.OrdinalIgnoreCase) && text[..^name.Length].Split(' ', StringSplitOptions.RemoveEmptyEntries).All(LabelWords.Contains))
            return "";
        // "Lunch 1" and "Lunch 2" are for the same, "Invoice 1 for rent" and "Invoice 2 for food" aren't.
        var digit = text.AsSpan().IndexOfAnyInRange('0', '9');
        var memo = digit >= 0 && text.Skip(digit).Any(char.IsLetter) ? text : Stem(text);
        return !BankWording.IsGeneric(memo) && !BankWording.IsGeneric(text) ? memo : "";
    }

    private static readonly HashSet<string> LabelWords = new(StringComparer.OrdinalIgnoreCase) { "sent", "paid", "received", "money", "payment", "transfer", "to", "from" };

    // What kind of company it is by law, which says nothing about which one, where the banks that are read are.
    private static readonly HashSet<string> CompanyForms = new(StringComparer.OrdinalIgnoreCase)
    {
        "OÜ", "OU", "AS", "MTÜ", "MTU", "SA", "TÜ", "KÜ", "KU", "FIE", "SIA", "UAB", "VšĮ", "Oy", "Oyj", "AB", "Abp", "ApS", "A/S", "GmbH", "AG", "KG", "SE", "eV", "BV", "NV", "SARL", "SAS", "Srl", "SpA", "SL",
        "Ltd", "Limited", "LLC", "LLP", "PLC", "Inc", "Corp", "Co",
    };

    // How companies, associations and offices end or begin their names there.
    private static readonly HashSet<string> CompanyWords = new(CompanyForms, StringComparer.OrdinalIgnoreCase)
    {
        "Ühistu", "Korteriühistu", "Aiandusühistu", "Haldus", "Association", "Company", "Group", "Bank", "Pank", "Amet", "Vallavalitsus", "Linnavalitsus", "Kool", "Lasteaed", "Kindlustus", "Insurance", "Energia", "Selts", "Filiaal",
    };

    /// <summary>The words of the merchant's name, without what kind of company it is.</summary>
    internal static IReadOnlyList<string> NameWords(Transaction tx) =>
        [.. Key(tx).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !CompanyForms.Contains(w.Replace(".", "").Trim(',', '"', '(', ')')))
            .SelectMany(w => new string([.. w.Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries))];

    /// <summary>
    /// Whether one name has the whole other one in it, as "BENU APTEEK" has "BENU". Not where what is left says that it is another business, as in "COOP PANK".
    /// </summary>
    internal static bool IsOneInTheOther(IReadOnlyList<string> one, IReadOnlyList<string> other)
    {
        var (part, whole) = one.Count <= other.Count ? (one, other) : (other, one);
        if (part.Count == 0 || (part.Count == 1 && part[0].Length < 4))
            return false;
        for (var start = 0; start + part.Count <= whole.Count; start++)
            if (whole.Skip(start).Take(part.Count).SequenceEqual(part))
                return !whole.Take(start).Concat(whole.Skip(start + part.Count)).Any(CompanyWords.Contains);
        return false;
    }

    /// <summary>The same for rows that belong together. A row that names nobody is on its own.</summary>
    public static string GroupKey(Transaction tx) => IsNamed(tx) ? Key(tx) : "row " + tx.Id;
}

/// <summary>Wording banks use for any payment, which says nothing about who got the money.</summary>
public static class BankWording
{
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "mobile payment", "mobiilimakse", "payment", "transfer", "bank transfer", "instant payment", "makse", "ülekanne",
        "välkmakse", "maksekorraldus", "payment order", "money transfer", "sent from revolut",
    };

    public static bool IsGeneric(string text) => Generic.Contains(text.Trim());
}
