using System.Globalization;
using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What to invest each month: a share of income, or an amount. One of the two is set.</summary>
/// <param name="Currency">The one the amount was typed in. It counts only while that is the currency of the totals.</param>
public sealed record InvestingGoal(int? Percent, decimal? Amount, string? Currency)
{
    // An older version of the app reads only a whole number, and shows no goal for an amount.
    private const string AmountMark = "amount ";

    public static InvestingGoal OfIncome(int percent) => new(percent, null, null);

    public static InvestingGoal Of(decimal amount, string currency) => new(null, amount, currency);

    public static InvestingGoal? Parse(string? stored) =>
        stored?.StartsWith(AmountMark, StringComparison.Ordinal) == true
            ? Typed.Parse(stored[AmountMark.Length..]) is { Amount: > 0 } typed ? Of(typed.Amount, typed.Currency) : null
            : int.TryParse(stored, CultureInfo.InvariantCulture, out var percent) && percent is > 0 and <= 100 ? OfIncome(percent) : null;

    public override string ToString() => Percent?.ToString(CultureInfo.InvariantCulture) ?? AmountMark + new Typed(Amount ?? 0, Currency ?? "");
}

/// <summary>An amount the user typed in, stored as "600 EUR". The one most statements are in can become another, and these amounts can't.</summary>
public sealed record Typed(decimal Amount, string Currency)
{
    public static Typed? Parse(string? stored) => stored?.Split(' ') is [var number, { Length: > 0 } currency]
        && decimal.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? new(amount, currency) : null;

    public override string ToString() => $"{Amount.ToString(CultureInfo.InvariantCulture)} {Currency}";
}

/// <summary>What was invested in a month and the five before it, or in the months of a year, against the goal the user set, if any.</summary>
/// <param name="Months">Oldest first, with what was invested outside the accounts; null for a month with no rows, which isn't the same as zero.</param>
/// <param name="Set">The goal as the user set it.</param>
/// <param name="Goal">The amount to reach this month, or in the months of the year that have data. Null without a goal, for a share of income without income, or for an amount in another currency.</param>
/// <param name="IsYear">All the months count toward the goal, and not only the last one.</param>
/// <param name="Outside">How much of what was invested is what the user said they invest outside the imported accounts.</param>
public sealed record InvestingProgress(IReadOnlyList<(YearMonth Month, decimal? Invested)> Months, InvestingGoal? Set, decimal? Goal, decimal Outside, bool IsYear = false)
{
    private const int MonthsShown = 6;

    public decimal Invested => IsYear ? Total : Months[^1].Invested ?? 0;

    public decimal Total => Months.Sum(m => m.Invested ?? 0);

    /// <summary>What is still missing to reach the goal.</summary>
    public decimal Missing => Goal is { } goal ? Math.Max(0, goal - Invested) : 0;

    /// <summary>How much of the goal is reached, from 0 to 1.</summary>
    public decimal Reached => Goal is > 0 and var goal ? Math.Clamp(Invested / goal, 0, 1) : 0;

    /// <summary>What the user invests outside the accounts in the months of a summary, as far as they have data.</summary>
    public static decimal OutsideIn(Workspace workspace, MonthSummary summary) => summary.Covers.Where(workspace.Months.Contains).Sum(workspace.InvestedOutsideIn);

    public static InvestingProgress For(Workspace workspace, MonthSummary month)
    {
        var invested = workspace.CountedRows.Where(r => r.Currency == month.Currency).SelectMany(r => r.Parts)
            .Where(p => p.SectionId == CategoryTree.Investments && !(month.IsWithoutEvents && p.EventId is not null)).ToLookup(p => p.Row.Month, p => -p.Amount);
        // Of a year only what its summary adds up, or the goal could look reached with a month that isn't in it.
        var known = (month.IsYear ? month.Covers : workspace.Months).ToHashSet();
        var months = (month.IsYear ? HistorySummary.MonthsBetween(month.Covers[0], month.Covers[^1]) : Enumerable.Range(1 - MonthsShown, MonthsShown).Select(i => month.Month.Add(i)))
            .Select(m => (m, known.Contains(m) ? invested[m].Sum() + workspace.InvestedOutsideIn(m) : (decimal?)null)).ToList();
        var set = workspace.InvestingGoal;
        var goal = set?.Amount is { } amount ? set.Currency == month.Currency ? amount * month.Covers.Count : (decimal?)null : (set?.Percent is { } percent && month.Income > 0 ? Math.Round(month.Income * percent / 100, 2) : null);
        return new InvestingProgress(months, set, goal, OutsideIn(workspace, month), month.IsYear);
    }
}