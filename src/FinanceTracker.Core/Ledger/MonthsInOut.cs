using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <param name="Spent">Positive. Below zero when shops gave back more than was spent.</param>
/// <param name="HasData">Otherwise nothing is known of the month, which isn't the same as zero.</param>
public sealed record MonthInOut(YearMonth Month, decimal Income, decimal Spent, decimal Invested, bool HasData);

/// <summary>What came in, was spent and was invested in the months up to one, and which category changed most since the month before.</summary>
public sealed class MonthsInOut
{
    public const int Most = 6;

    // Less than this is not worth a sentence.
    private const decimal LeastChange = 30m;

    /// <summary>The oldest first, from the first one with data on.</summary>
    public required IReadOnlyList<MonthInOut> Months { get; init; }

    /// <summary>The spending category with the largest change since the month before, more being positive. Only when both months are complete.</summary>
    public required (string Id, string Name, decimal By)? Change { get; init; }

    /// <summary>The user's share is shown, but the ratio changed, so <see cref="Change"/> is that of the whole cost.</summary>
    public required bool ComparesWhole { get; init; }

    /// <param name="tag">Only what was spent under it. Income and investing have none.</param>
    /// <param name="said">What is said about the month already. A change in a category that is in it isn't told twice.</param>
    public static MonthsInOut For(Workspace workspace, YearMonth month, string? tag = null, bool leaveOutEvents = false, bool mine = false, MonthSentences? said = null)
    {
        var known = workspace.Months.ToHashSet();
        var summaries = Enumerable.Range(1 - Most, Most).Select(month.Add).SkipWhile(m => m != month && !known.Contains(m))
            .Select(m => MonthSummary.For(workspace, m, tag, leaveOutEvents, mine)).ToList();
        // At another ratio the user's share goes up or down while things cost the same.
        var first = new DateOnly(month.Year, month.Month, 1);
        var isWhole = mine && tag != Tags.Private && workspace.Sharing.Kinds.Any(k => k.Between(first.AddMonths(-1), first.AddMonths(1).AddDays(-1)).Count > 1);
        SpendingLine Spending(MonthSummary s) => (isWhole ? MonthSummary.For(workspace, s.Month, tag, leaveOutEvents) : s).SpendingByCategory;
        return new MonthsInOut
        {
            ComparesWhole = isWhole,
            Months = summaries.Select(s => new MonthInOut(s.Month, s.Income, s.SpendingByCategory.Total, s.Invested, known.Contains(s.Month))).ToList(),
            Change = summaries is [.., var before, var now] && known.Contains(before.Month) && MonthSentences.IsComplete(workspace, month) && MonthSentences.IsComplete(workspace, before.Month)
                ? ChangeOf(Spending(before), Spending(now), said) : null,
        };
    }

    /// <summary>The months of a year, from the first one with data to the last. No change is told, as that is between two months.</summary>
    public static MonthsInOut ForYear(MonthSummary year)
    {
        ILookup<YearMonth, decimal> Of(string section) => year.Behind(section).ToLookup(p => p.Row.Month, p => p.Amount);
        var (income, spending, investments) = (Of(CategoryTree.Income), Of(CategoryTree.Spending), Of(CategoryTree.Investments));
        return new MonthsInOut
        {
            ComparesWhole = false,
            Change = null,
            Months = HistorySummary.MonthsBetween(year.Covers[0], year.Covers[^1]).Select(m => new MonthInOut(m, income[m].Sum(), -spending[m].Sum(), -investments[m].Sum(), year.Covers.Contains(m))).ToList(),
        };
    }

    private static (string, string, decimal)? ChangeOf(SpendingLine before, SpendingLine now, MonthSentences? said)
    {
        var then = before.Children.ToDictionary(c => c.Id, c => c.Total);
        var changes = now.Children.Select(c => (c.Id, c.Name, By: c.Total - then.GetValueOrDefault(c.Id)))
            .Concat(before.Children.Where(b => now.Children.All(c => c.Id != b.Id)).Select(b => (b.Id, b.Name, By: -b.Total))).ToList();
        if (changes.Count == 0)
            return null;
        var most = changes.MaxBy(c => Math.Abs(c.By));
        if (Math.Abs(most.By) < LeastChange)
            return null;
        var isSaid = said?.Sentences.Any(s => s switch { AverageSentence a => a.CategoryId == most.Id, ExtremeSentence x => x.CategoryId == most.Id, _ => false }) == true;
        return isSaid ? null : most;
    }
}
