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
    public string? For { get; init; }

    /// <summary>The same suggestion, made for this transaction as it is now.</summary>
    public Suggestion MadeFor(Transaction tx) => this with { For = Of(tx) };

    /// <summary>Whether it is still about what the transaction says. Another date makes no difference.</summary>
    public bool IsFor(Transaction tx) => For == Of(tx);

    private static string? Of(Transaction tx) => !tx.IsByHand ? null : FormattableString.Invariant($"{tx.Amount:0.00} {tx.Currency} {tx.Description}");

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
    /// as in "CITYFUEL 112" or "RIDE.EU/O/2411". Kept whole when too little would be left.
    /// </summary>
    public static string Stem(string text)
    {
        var digit = text.AsSpan().IndexOfAnyInRange('0', '9');
        if (digit < 0)
            return text;
        var stem = text[..digit].TrimEnd(' ', '*', '#', '-', '/', '.', ',', ':', '(', '_');
        return stem.Length >= 4 ? stem : text;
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

    // How companies, associations and offices end or begin their names where the banks that are read are.
    private static readonly HashSet<string> CompanyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "OÜ", "OU", "AS", "MTÜ", "MTU", "SA", "TÜ", "KÜ", "KU", "FIE", "Ühistu", "Korteriühistu", "Aiandusühistu", "Haldus", "Association", "SIA", "UAB", "VšĮ", "Oy", "Oyj", "AB", "ApS", "A/S", "GmbH", "AG", "KG", "SE", "eV", "BV", "NV", "SARL", "SAS", "Srl", "SpA", "SL",
        "Ltd", "Limited", "LLC", "LLP", "PLC", "Inc", "Corp", "Co", "Company", "Group", "Bank", "Pank", "Amet", "Vallavalitsus", "Linnavalitsus", "Kool", "Lasteaed", "Kindlustus", "Insurance", "Energia", "Selts", "Filiaal",
    };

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
