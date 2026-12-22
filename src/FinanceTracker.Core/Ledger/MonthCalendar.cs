using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>One day of a month.</summary>
/// <param name="IsKnown">False after the newest statement: nothing is known of it yet.</param>
/// <param name="Spent">Positive. Negative when more came back than was spent.</param>
/// <param name="Level">How much that is for this month: 0 for nothing, 1 to 4 by quarters of the days with spending.</param>
public sealed record CalendarDay(DateOnly Date, bool IsKnown, decimal Spent, decimal Income, int Level,
    IReadOnlyList<LedgerPart> Parts, IReadOnlyList<RepeatPayment> Regular, IReadOnlyList<ExpectedPayment> Expected)
{
    /// <summary>Whether there is something to say about it. Cash can be typed in for a day before its statement is there.</summary>
    public bool IsShown => IsKnown || Parts.Count > 0;
}

/// <summary>
/// A month day by day. The shades go by how its days compare with each other, so that a rent doesn't make the rest look empty.
/// </summary>
public sealed class MonthCalendar
{
    public required YearMonth Month { get; init; }
    public required IReadOnlyList<CalendarDay> Days { get; init; }

    /// <summary>Up to where levels 1, 2 and 3 go.</summary>
    public required IReadOnlyList<decimal> Limits { get; init; }

    /// <summary>How many cells stand before the 1st when weeks begin on Monday.</summary>
    public int Before => ((int)Days[0].Date.DayOfWeek + 6) % 7;

    /// <param name="summary">The month as it is shown: its tag, and with or without events.</param>
    public static MonthCalendar For(Workspace workspace, MonthSummary summary)
    {
        var month = summary.Month;
        var first = new DateOnly(month.Year, month.Month, 1);
        // A day that any account has something of is shown, also when another one's statement is behind. Of the last two, days with
        // something still due aren't taken for quiet ones.
        var expectedThen = ExpectedPayment.In(workspace, month, summary.Tag, summary.IsWithoutEvents, summary.IsMine);
        // With no statement at all, no day is known. Those with something typed in are shown all the same.
        var end = workspace.Coverage.IsEmpty ? default : workspace.Coverage.End;
        // One with only what was typed in has nothing imported yet, but a gap between statements isn't waited for.
        var last = YearMonth.Of(end).CompareTo(month) < 0 ? end : YearMonth.Of(end) != month || MonthSentences.IsComplete(workspace, month) ? first.AddMonths(1).AddDays(-1) : end;
        var parts = workspace.RowsAs(summary.IsMine).Where(r => r.Month == month && r.Tx.Currency == summary.Currency).SelectMany(r => r.Parts)
            .Where(p => (p.SectionId == CategoryTree.Spending && (summary.Tag is null || p.Tag == summary.Tag)) || (summary.Tag is null && p.SectionId is CategoryTree.Income or CategoryTree.Investments))
            .Where(p => !summary.IsWithoutEvents || p.EventId is null).ToLookup(p => p.Row.Tx.Date);
        var expected = expectedThen.ToLookup(e => e.Date);
        var dates = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month)).Select(first.AddDays).ToList();
        decimal Sum(DateOnly date, string section) => parts[date].Where(p => p.SectionId == section).Sum(p => p.Amount);
        var spent = dates.Select(d => -Sum(d, CategoryTree.Spending)).ToList();
        var some = spent.Where(s => s > 0).Order().ToList();
        // To the nearest 5, so that the legend reads well.
        var limits = new[] { 0.25m, 0.5m, 0.75m }.Select(q => some.Count == 0 ? 5 : Math.Max(5, Math.Round(some[(int)Math.Ceiling(q * some.Count) - 1] / 5, MidpointRounding.AwayFromZero) * 5)).ToList();
        return new MonthCalendar
        {
            Month = month,
            Limits = limits,
            Days = dates.Select((d, i) => new CalendarDay(d, d <= last, spent[i], Sum(d, CategoryTree.Income), spent[i] <= 0 ? 0 : 1 + limits.Count(l => spent[i] > l),
                parts[d].OrderBy(p => p.Amount).ToList(),
                parts[d].Select(p => workspace.Repeats.Of(p.Row)).OfType<RepeatPayment>().Where(p => !workspace.Repeats.TurnedDown.Contains(p)).Distinct().ToList(), expected[d].ToList())).ToList(),
        };
    }
}
