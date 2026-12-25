using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Rules;

namespace FinanceTracker.Suggestions;

/// <summary>What else a choice about a whole merchant would change, in every month, and the rule for it.</summary>
public static class Teaching
{
    /// <summary>
    /// Whether the user files this merchant in more than one way, going by the rows they decided about. One way
    /// for all of it would then be wrong.
    /// </summary>
    /// <param name="chosen">The rows being filed, which say nothing about the others.</param>
    public static bool IsMixed(IReadOnlyList<LedgerRow> rows, Transaction of, string categoryId, IReadOnlySet<string> chosen) =>
        rows.Any(r => !chosen.Contains(r.Id) && IsSameMerchant(r.Tx, of) && Habits.IsDecided(r) && !r.IsKept
            && (r.IsSplit ? !r.IsFromPastChoices : r.CategoryId != categoryId));

    /// <summary>
    /// The merchant's rows that aren't among the ones being filed and that a rule for all of it would change.
    /// </summary>
    public static IReadOnlyList<LedgerRow> Others(IReadOnlyList<LedgerRow> rows, Transaction of, string categoryId, IReadOnlySet<string> chosen, CategoryTree tree) =>
        rows.Where(r => !chosen.Contains(r.Id) && !r.IsPayingBack && (!r.IsSplit || r.IsFromPastChoices) && IsChanged(r, of, categoryId, tree)).ToList();

    // Money back goes by the rule too.
    private static bool IsChanged(LedgerRow row, Transaction of, string categoryId, CategoryTree tree)
    {
        var isRefiled = IsSameMerchant(row.Tx, of) || (tree.Leaf(categoryId) is { } leaf && tree.SectionOf(leaf.Id) == CategoryTree.Spending && IsOpenRefund(row, of));
        return isRefiled && !row.IsUserCategory && !row.IsLeftOpen && row.CategoryId != categoryId;
    }

    /// <summary>
    /// A learned rule that matches all rows of this merchant and nothing else there is, or null. "QUIBBLE 1" would
    /// make one for everything that starts with QUIBBLE, and that can be somebody else.
    /// </summary>
    internal static AppRule? ExactRule(IReadOnlyList<LedgerRow> rows, Transaction of, CategoryTree tree)
    {
        var own = rows.Where(r => IsSameMerchant(r.Tx, of)).ToList();
        var ids = own.Select(r => r.Id).ToHashSet();
        var matcher = new RuleMatcher();
        // The same merchant can come with or without a counterparty, so each way it is written is tried.
        foreach (var row in own.DistinctBy(r => (Merchant.Text(r.Tx), Merchant.IsCounterparty(r.Tx))).Take(10))
        {
            if (RuleAnalysis.FromRow(row, 0, learned: true) is not { } rule)
                return null;
            var compiled = new CompiledRule(rule);
            // Money back goes by the rule too, so that has to be from the same merchant.
            if (rows.All(r => compiled.Matches(matcher, r.Tx, tree, null) == ids.Contains(r.Id)
                && (!compiled.MatchesTurnedAround(matcher, r.Tx, tree, null) || (Merchant.IsNamed(r.Tx) && Merchant.Key(r.Tx) == Merchant.Key(of)))))
                return rule;
        }
        return null;
    }

    // One that the user, or a rule about incoming money, has an answer for stays as it is. A rule for the payments
    // that filed it until now gives way to the new one.
    private static bool IsOpenRefund(LedgerRow row, Transaction of) =>
        row is { IsUserCategory: false, IsLeftOpen: false } && (row.RuleName == "" || row.IsRefundByRule) && IsRefund(row.Tx, of);

    private static bool IsRefund(Transaction tx, Transaction of) => tx.Amount > 0 && of.Amount < 0 && Merchant.IsNamed(tx) && Merchant.Key(tx) == Merchant.Key(of);

    internal static bool IsSameMerchant(Transaction a, Transaction b) => a.Amount < 0 == b.Amount < 0 && Merchant.IsNamed(a) && Merchant.Key(a) == Merchant.Key(b);
}
