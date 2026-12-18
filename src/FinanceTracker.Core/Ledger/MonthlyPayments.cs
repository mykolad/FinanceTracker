using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

/// <summary>
/// Tells the payments that come every month, such as a kindergarten or a subscription. They happen with or without a
/// trip, so they aren't ticked for the user when an event is put together.
/// </summary>
public sealed class MonthlyPayments
{
    private const int MonthsLooked = 5, MonthsNeeded = 4;
    private const decimal MostApart = 0.15m;

    private static readonly HashSet<string> RegularCategories = new(
        new[] { "Rent", "Electricity", "Gas", "Water", "Waste", "Security", "Internet & TV" }.Select(s => CategoryTree.SeedId("Spending", "Home", s))
            .Append(CategoryTree.SeedId("Spending", "Subscriptions")));

    private readonly ILookup<(string, string), LedgerRow> _byMerchant;
    private readonly HashSet<string> _ownRules;
    private readonly CategoryTree _tree;

    public MonthlyPayments(Workspace workspace)
    {
        _tree = workspace.Tree;
        _byMerchant = workspace.Rows.Where(r => r.Tx.Amount < 0 && Merchant.IsNamed(r.Tx)).ToLookup(r => (Merchant.Key(r.Tx), r.Tx.Currency));
        // The ones the app comes with cover whole chains, and what it learned came from filing, not from writing a rule.
        _ownRules = workspace.Rules.Where(r => !r.Learned && r.ChangedAt != "" && r.Kind == RuleKind.Category).Select(r => r.Id).ToHashSet();
    }

    /// <summary>Why a payment counts as monthly, or null when it doesn't.</summary>
    public string? Reason(LedgerRow row)
    {
        if (row.Tx.Amount >= 0 || !Merchant.IsNamed(row.Tx))
            return null;
        var paid = _byMerchant[(Merchant.Key(row.Tx), row.Tx.Currency)].Where(r => Math.Abs(r.Tx.Amount - row.Tx.Amount) <= MostApart * Math.Abs(row.Tx.Amount)).Select(r => r.Month).ToHashSet();
        // This month and the four before it, or any such stretch it is in: the first months there is data for have none before.
        if (Enumerable.Range(1 - MonthsLooked, MonthsLooked).Any(start => Enumerable.Range(start, MonthsLooked).Count(i => paid.Contains(row.Month.Add(i))) >= MonthsNeeded))
        {
            var since = row.Month;
            // A month can be skipped, as one was above.
            while (paid.Contains(since.Add(-1)) || paid.Contains(since.Add(-2)))
                since = since.Add(paid.Contains(since.Add(-1)) ? -1 : -2);
            return $"Paid every month since {since.Label}.";
        }
        return row.Source == RowSource.Rule && _ownRules.Contains(row.RuleId) && row.CategoryId is { } id && _tree.SelfAndAncestors(id).Any(n => RegularCategories.Contains(n.Id))
            ? $"Your rule '{row.RuleName}' files it as {_tree.ShortPath(id)}." : null;
    }
}
