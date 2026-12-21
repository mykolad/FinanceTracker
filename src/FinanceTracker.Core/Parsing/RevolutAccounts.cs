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
    ///
    /// Revolut can call a merchant one thing in one export and another in the next ("Shop" and "The Shop"), so what no name
    /// finds a partner for goes by the running balance.
    /// </summary>
    public static List<StatementPair> Pair(IEnumerable<Transaction> transactions)
    {
        // Its XML names accounts by number, which would look like a pocket here. RepeatedStatement is what sees to that.
        var revolut = transactions.Where(t => t.Bank == Bank && !t.IsXml).ToList();
        if (!revolut.Any(t => t.IsBrief))
            return [];
        var full = revolut.Where(t => !t.IsBrief).ToLookup(Key);
        var pairs = Match(revolut.Where(t => t.IsBrief).GroupBy(Key), full).ToList();
        // A consolidated row stored without its balance is still the same payment when nothing else differs.
        var paired = pairs.Select(p => p.Brief.Id).ToHashSet();
        var noBalance = revolut.Where(t => !t.IsBrief && !IsPocket(t) && t.BalanceAfter is null).ToLookup(LooseKey);
        pairs.AddRange(Match(revolut.Where(t => t.IsBrief && !IsPocket(t) && !paired.Contains(t.Id)).GroupBy(LooseKey), noBalance));
        paired = pairs.SelectMany(p => new[] { p.Brief.Id, p.Full.Id }).ToHashSet();
        var renamed = revolut.Where(t => !paired.Contains(t.Id) && NamelessKey(t) is not null).ToLookup(t => t.IsBrief);
        var fullByBalance = renamed[false].ToLookup(NamelessKey);
        // Money back in between can leave two payments with the same balance. With a partner for only some of them nothing says
        // whose it is, and twice on screen is better than a payment of another merchant gone unseen.
        var (inBrief, inFull) = (Balances(revolut.Where(t => t.IsBrief)), Balances(revolut.Where(t => !t.IsBrief)));
        pairs.AddRange(Match(renamed[true].GroupBy(NamelessKey).Where(g => g.Count() == fullByBalance[g.Key].Count() && HasSameBefore(g.First(), inBrief, inFull)), fullByBalance));
        return pairs;
    }

    // By id, so every PC pairs them alike.
    private static IEnumerable<StatementPair> Match<TKey>(IEnumerable<IGrouping<TKey, Transaction>> brief, ILookup<TKey, Transaction> full) => brief.SelectMany(g =>
    {
        var (briefs, fulls) = (g.OrderBy(t => t.Id, StringComparer.Ordinal).ToList(), full[g.Key].OrderBy(t => t.Id, StringComparer.Ordinal).ToList());
        return briefs.Zip(fulls, (b, f) => new StatementPair(b, f, IsSure: briefs.Count == 1 && fulls.Count == 1));
    });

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
        var fresh = after.Where(t => !idsBefore.Contains(t.Id)).ToList();
        // By what tells them best first, over all rows, so that none takes the place of another's exact match.
        var replaced = before.Where(t => !idsAfter.Contains(t.Id)).ToList();
        Take((old, t) => Key(t) == Key(old));
        Take((old, t) => t.BalanceAfter is null && LooseKey(t) == LooseKey(old));
        Take((old, t) => NamelessKey(old) is { } key && NamelessKey(t) == key);
        return fresh.Select(t => t.Id).Concat(others).ToList();

        void Take(Func<Transaction, Transaction, bool> isSame)
        {
            var byDay = fresh.ToLookup(t => (t.Date, t.Amount));
            var taken = new HashSet<string>();
            replaced.RemoveAll(old => byDay[(old.Date, old.Amount)].FirstOrDefault(t => !taken.Contains(t.Id) && isSame(old, t)) is { } same && taken.Add(same.Id));
            fresh.RemoveAll(t => taken.Contains(t.Id));
        }
    }

    // Both statements give an account of its own the same running balance, which tells equal payments
    // apart. For pockets the single-account one only has the balance of all together.
    private static (DateOnly, decimal, string, string, string, decimal?) Key(Transaction t) =>
        IsPocket(t) ? (t.Date, t.Amount, t.Currency, t.Description, "", null) : (t.Date, t.Amount, t.Currency, t.Description, t.Account, t.BalanceAfter);

    private static (DateOnly, decimal, string, string, string, decimal?) LooseKey(Transaction t) => Key(t) with { Item6 = null };

    /// <summary>
    /// What a payment is known by when its name differs from one export to the next: the balance it left on its account. Null where that
    /// proves nothing: for a pocket, and for a balance that is missing or can be wrong.
    /// </summary>
    internal static (DateOnly, decimal, string, string, decimal)? NamelessKey(Transaction t) =>
        t is { Bank: Bank, IsXml: false, IsDoubtful: false, BalanceAfter: { } balance } && !IsPocket(t) ? (t.Date, t.Amount, t.Currency, t.Account, balance) : null;

    /// <summary>The amounts that brought an account to a balance on a day.</summary>
    internal static ILookup<(string, string, DateOnly, decimal), decimal> Balances(IEnumerable<Transaction> rows) =>
        rows.Where(t => t.BalanceAfter is not null).ToLookup(t => (t.Account, t.Currency, t.Date, t.BalanceAfter!.Value), t => t.Amount);

    /// <summary>
    /// Whether two sets of rows say the same about how the account came to the balance it had before a payment. When only one of them has
    /// the money that brought it back there, they can hold different parts of the day, and the payment in each is another one.
    /// </summary>
    internal static bool HasSameBefore(Transaction t, ILookup<(string, string, DateOnly, decimal), decimal> one, ILookup<(string, string, DateOnly, decimal), decimal> other)
    {
        var before = (t.Account, t.Currency, t.Date, t.BalanceAfter!.Value - t.Amount);
        return one[before].Order().SequenceEqual(other[before].Order());
    }

    /// <summary>Whether a row is from a pocket. Every name but the bank's own two is one, as the user can call pockets anything.</summary>
    public static bool IsPocket(Transaction t) => !OwnAccounts.Any(a => t.Account == Name(a, t.Currency));

    private static readonly string[] OwnAccounts = ["Personal Account", "Joint Account"];

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex Currency();
}

/// <summary>One transaction in two statement layouts.</summary>
/// <param name="IsSure">False when there are several equal ones, so which is which can't be told. They still count once each.</param>
public sealed record StatementPair(Transaction Brief, Transaction Full, bool IsSure);
