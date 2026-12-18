using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What was invested in a month and the five before it, against the goal the user set, if any.</summary>
/// <param name="Months">Oldest first; null for a month with no rows, which isn't the same as zero.</param>
/// <param name="Goal">The amount to reach this month, or null without a goal or without income.</param>
public sealed record InvestingProgress(IReadOnlyList<(YearMonth Month, decimal? Invested)> Months, int? Percent, decimal? Goal)
{
    private const int MonthsShown = 6;

    public decimal Invested => Months[^1].Invested ?? 0;

    public decimal Total => Months.Sum(m => m.Invested ?? 0);

    /// <summary>What is still missing to reach the goal.</summary>
    public decimal Missing => Goal is { } goal ? Math.Max(0, goal - Invested) : 0;

    /// <summary>How much of the goal is reached, from 0 to 1.</summary>
    public decimal Reached => Goal is > 0 and var goal ? Math.Clamp(Invested / goal, 0, 1) : 0;

    public static InvestingProgress For(Workspace workspace, MonthSummary month)
    {
        var invested = workspace.Rows.Where(r => r.Tx.Currency == month.Currency).SelectMany(r => r.Parts)
            .Where(p => p.SectionId == CategoryTree.Investments).ToLookup(p => p.Row.Month, p => -p.Amount);
        var known = workspace.Months.ToHashSet();
        var months = Enumerable.Range(1 - MonthsShown, MonthsShown).Select(i => month.Month.Add(i))
            .Select(m => (m, known.Contains(m) ? invested[m].Sum() : (decimal?)null)).ToList();
        var percent = workspace.InvestingGoal;
        return new InvestingProgress(months, percent, percent is { } p && month.Income > 0 ? Math.Round(month.Income * p / 100, 2) : null);
    }
}
