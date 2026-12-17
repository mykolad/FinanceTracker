using System.Text.RegularExpressions;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>How the accounts and rows of Revolut's two statement layouts go together.</summary>
public static partial class RevolutAccounts
{
    public const string Bank = "Revolut";

    // Currency stays in the name: "Personal Account" exists per currency, and merging EUR
    // with USD would silently add up amounts that are not comparable.
    public static string Name(string account, string currency) => $"{Bank} {account} ({currency})";

    /// <summary>
    /// The account behind a product of the single-account statement, or null for one the app doesn't know.
    /// "Savings" is every pocket of a currency together, with one running balance, and nothing in the
    /// file says which pocket a payment came from.
    /// </summary>
    public static string? FromProduct(string product, string currency) => product switch
    {
        "Current" => Name("Personal Account", currency),
        "Savings" => Name("Pockets", currency),
        _ => null,
    };

    public static bool IsCurrency(string text) => Currency().IsMatch(text);

    /// <summary>
    /// The rows of single-account statements that a consolidated statement has too, each with its
    /// counterpart. Only one of the two may count, and that is the consolidated one: it names the pocket
    /// and gives the bank's category.
    ///
    /// Every row finds at most one partner, so two equal payments are never taken for one. A single-account
    /// statement has the rows of all pockets, so when fewer pockets are known by name, what is left over
    /// is a payment from another one and stays.
    /// </summary>
    public static List<(Transaction Brief, Transaction Full)> Pair(IEnumerable<Transaction> transactions)
    {
        var revolut = transactions.Where(t => t.Bank == Bank).ToList();
        if (!revolut.Any(t => t.IsBrief))
            return [];
        static (DateOnly, decimal, string, string, string) Key(Transaction t) => (t.Date, t.Amount, t.Currency, t.Description, Kind(t));
        var full = revolut.Where(t => !t.IsBrief).GroupBy(Key).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Id, StringComparer.Ordinal).ToList());
        // By id, so every PC pairs them alike.
        return revolut.Where(t => t.IsBrief).GroupBy(Key).Where(g => full.ContainsKey(g.Key))
            .SelectMany(g => g.OrderBy(t => t.Id, StringComparer.Ordinal).Zip(full[g.Key])).ToList();
    }

    // Any other account, such as a joint one, is not among the pockets and only matches itself.
    private static string Kind(Transaction t) =>
        t.Account.EndsWith($"Account ({t.Currency})", StringComparison.Ordinal) ? t.Account : Name("Pockets", t.Currency);

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex Currency();
}
