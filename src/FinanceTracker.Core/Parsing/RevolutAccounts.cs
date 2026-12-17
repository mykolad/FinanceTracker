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
    public static List<StatementPair> Pair(IEnumerable<Transaction> transactions)
    {
        var revolut = transactions.Where(t => t.Bank == Bank).ToList();
        if (!revolut.Any(t => t.IsBrief))
            return [];
        var full = revolut.Where(t => !t.IsBrief).ToLookup(Key);
        // By id, so every PC pairs them alike.
        return revolut.Where(t => t.IsBrief).GroupBy(Key).SelectMany(g =>
        {
            var (briefs, fulls) = (g.OrderBy(t => t.Id, StringComparer.Ordinal).ToList(), full[g.Key].OrderBy(t => t.Id, StringComparer.Ordinal).ToList());
            return briefs.Zip(fulls, (brief, other) => new StatementPair(brief, other, IsSure: briefs.Count == 1 && fulls.Count == 1));
        }).ToList();
    }

    /// <summary>The rows that count: all but those a consolidated statement has too.</summary>
    public static List<Transaction> Counted(IReadOnlyCollection<Transaction> transactions)
    {
        var covered = Pair(transactions).Select(p => p.Brief.Id).ToHashSet();
        return transactions.Where(t => !covered.Contains(t.Id)).ToList();
    }

    /// <summary>
    /// Which of these rows are additions once the incoming ones are in. A row that only takes the place of the
    /// same one from another statement isn't.
    /// </summary>
    public static List<string> Added(IReadOnlyCollection<Transaction> existing, IReadOnlyCollection<Transaction> incoming)
    {
        // Only Revolut's rows can stand for each other.
        var others = incoming.Where(t => t.Bank != Bank).Select(t => t.Id).Except(existing.Select(t => t.Id)).ToList();
        (existing, incoming) = (existing.Where(t => t.Bank == Bank).ToList(), incoming.Where(t => t.Bank == Bank).ToList());
        var (before, after) = (Counted(existing), Counted([.. existing, .. incoming]));
        var (idsBefore, idsAfter) = (before.Select(t => t.Id).ToHashSet(), after.Select(t => t.Id).ToHashSet());
        var replaced = before.Where(t => !idsAfter.Contains(t.Id)).CountBy(Key).ToDictionary();
        return after.Where(t => !idsBefore.Contains(t.Id)).GroupBy(Key)
            .SelectMany(g => g.Skip(replaced.GetValueOrDefault(g.Key))).Select(t => t.Id).Concat(others).ToList();
    }

    // Both statements give an account of its own the same running balance, which tells equal payments
    // apart. For pockets the single-account one only has the balance of all together.
    private static (DateOnly, decimal, string, string, string, decimal?) Key(Transaction t) =>
        IsPocket(t) ? (t.Date, t.Amount, t.Currency, t.Description, "", null) : (t.Date, t.Amount, t.Currency, t.Description, t.Account, t.BalanceAfter);

    /// <summary>Whether a row is from a pocket. Every name but the bank's own two is one, as the user can call pockets anything.</summary>
    public static bool IsPocket(Transaction t) => !OwnAccounts.Any(a => t.Account == Name(a, t.Currency));

    private static readonly string[] OwnAccounts = ["Personal Account", "Joint Account"];

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex Currency();
}

/// <summary>One transaction in two statement layouts.</summary>
/// <param name="IsSure">False when there are several equal ones, so which is which can't be told. They still count once each.</param>
public sealed record StatementPair(Transaction Brief, Transaction Full, bool IsSure);
