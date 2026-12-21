using System.Globalization;
using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What to invest each month: a share of income, or an amount in the currency of the totals. One of the two is set.</summary>
public sealed record InvestingGoal(int? Percent, decimal? Amount)
{
    // An older version of the app reads only a whole number, and shows no goal for an amount.
    private const string AmountMark = "amount ";

    public static InvestingGoal OfIncome(int percent) => new(percent, null);

    public static InvestingGoal Of(decimal amount) => new(null, amount);

    public static InvestingGoal? Parse(string? stored) =>
        stored?.StartsWith(AmountMark, StringComparison.Ordinal) == true
            ? decimal.TryParse(stored[AmountMark.Length..], NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0 ? Of(amount) : null
            : int.TryParse(stored, CultureInfo.InvariantCulture, out var percent) && percent is > 0 and <= 100 ? OfIncome(percent) : null;

    public override string ToString() => Percent?.ToString(CultureInfo.InvariantCulture) ?? AmountMark + Amount?.ToString(CultureInfo.InvariantCulture);
}

/// <summary>What was invested in a month and the five before it, against the goal the user set, if any.</summary>
/// <param name="Months">Oldest first, with what was invested outside the accounts; null for a month with no rows, which isn't the same as zero.</param>
/// <param name="Set">The goal as the user set it.</param>
/// <param name="Goal">The amount to reach this month, or null without a goal, or for a share of income without income.</param>
/// <param name="Outside">How much of this month's is what the user said they invest outside the imported accounts.</param>
public sealed record InvestingProgress(IReadOnlyList<(YearMonth Month, decimal? Invested)> Months, InvestingGoal? Set, decimal? Goal, decimal Outside)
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
            .Select(m => (m, known.Contains(m) ? invested[m].Sum() + workspace.InvestedOutsideIn(m) : (decimal?)null)).ToList();
        var set = workspace.InvestingGoal;
        var goal = set?.Amount ?? (set?.Percent is { } percent && month.Income > 0 ? Math.Round(month.Income * percent / 100, 2) : null);
        return new InvestingProgress(months, set, goal, known.Contains(month.Month) ? workspace.InvestedOutsideIn(month.Month) : 0);
    }
}