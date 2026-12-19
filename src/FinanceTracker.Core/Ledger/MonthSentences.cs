using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What a sentence is about. The user can turn each kind off.</summary>
public enum SentenceKind { Price, New, Missing, Average, Extreme }

/// <summary>Something to say about a month, by fixed rules. The words are the app's.</summary>
public abstract record Sentence(SentenceKind Kind, decimal PerYear);

public sealed record PriceSentence(RepeatPayment Payment, PriceChange Change)
    : Sentence(SentenceKind.Price, Math.Abs(Change.To - Change.From) * Payment.PerYear / Math.Max(0.01m, Payment.Amount));

public sealed record NewSentence(RepeatPayment Payment) : Sentence(SentenceKind.New, Payment.PerYear);

/// <param name="Date">When it should have come.</param>
public sealed record MissingSentence(RepeatPayment Payment, DateOnly Date) : Sentence(SentenceKind.Missing, Payment.PerYear);

/// <summary>What still has to come this month. Goes with <see cref="SentenceKind.Missing"/> in the settings.</summary>
public sealed record ExpectedSentence(IReadOnlyList<ExpectedPayment> Payments) : Sentence(SentenceKind.Missing, 0)
{
    public decimal Out => Payments.Where(p => !p.IsIncome).Sum(p => p.Payment.Amount);
    public decimal In => Payments.Where(p => p.IsIncome).Sum(p => p.Payment.Amount);
}

public sealed record AverageSentence(string CategoryId, string Name, decimal Spent, decimal Average) : Sentence(SentenceKind.Average, Math.Abs(Spent - Average) * 12);

/// <param name="Since">The latest month that was at least as low, or as high. Null when none was in the year looked at.</param>
/// <param name="Months">How many months that covers, this one included.</param>
public sealed record ExtremeSentence(string CategoryId, string Name, decimal Spent, bool IsLowest, YearMonth? Since, int Months) : Sentence(SentenceKind.Extreme, 0);

/// <summary>A regular payment or income that should come on a day.</summary>
public sealed record ExpectedPayment(DateOnly Date, RepeatPayment Payment, bool IsIncome)
{
    /// <summary>What should still come up to the end of the newest month, when that isn't all imported yet. The first one first.</summary>
    /// <param name="tag">Only what is tagged so, and only that part of it. Income has no tag, so it is left out then.</param>
    /// <param name="leaveOutEvents">Without what of the latest payment was for an event.</param>
    /// <param name="mine">With only the user's share of what is shared, at the ratio of the day it is due.</param>
    public static IReadOnlyList<ExpectedPayment> In(Workspace workspace, YearMonth month, string? tag = null, bool leaveOutEvents = false, bool mine = false)
    {
        var (end, last) = (workspace.Coverage.End, StatementCoverage.LastDay(month));
        if (YearMonth.Of(end) != month || end == last)
            return [];
        IEnumerable<ExpectedPayment> Of(RepeatPayments found, bool isIncome) => found.Active.Where(p => p.Currency == workspace.BaseCurrency)
            .Where(p => p.For(isIncome ? null : tag, leaveOutEvents) is not null)
            // Longer ago it isn't late: its account's statements are behind. One that is a few days late is expected the day after the statements end, as no day before that can have it.
            .SelectMany(p => p.Expected(new(month.Year, month.Month, 1), last).Where(d => d > end || (p.State != RepeatState.NotSeen && d > end.AddDays(-RepeatPayments.RecentDays)))
                .Select(d => new ExpectedPayment(d > end ? d : end.AddDays(1), (mine ? p.Mine(workspace.Sharing, isIncome ? null : tag, leaveOutEvents, d) : p.For(isIncome ? null : tag, leaveOutEvents))!, isIncome)));
        return Of(workspace.Repeats, false).Concat(tag is null ? Of(workspace.RepeatIncome, true) : []).Where(e => e.Date <= last).OrderBy(e => e.Date).ThenByDescending(e => e.Payment.Amount).ToList();
    }
}

/// <summary>The few things worth saying about a month: at most four, the ones that cost most first. No praise, no blame, no advice.</summary>
public sealed class MonthSentences
{
    private const int Most = 4, MonthsCompared = 6, FewestMonths = 3;
    private const decimal LeastApart = 30m, LeastShare = 0.15m;

    // Against less than this a percentage says nothing.
    private const decimal LeastAverage = 1m;

    public required IReadOnlyList<Sentence> Sentences { get; init; }

    /// <summary>The statements end before the month does, so its totals can't be compared yet.</summary>
    /// <summary>The user's share was asked for, but the ratio changed in the months compared, so their whole costs are compared.</summary>
    public bool ComparesWhole { get; init; }

    public required bool IsIncomplete { get; init; }

    /// <summary>Months up to this one that there is data for, when they are too few to compare with. Empty otherwise.</summary>
    public required IReadOnlyList<YearMonth> TooFew { get; init; }

    public bool IsEmpty => Sentences.Count == 0 && !IsIncomplete && TooFew.Count == 0;

    /// <summary>How far everything is known. The last day of a complete month.</summary>
    public required DateOnly KnownUntil { get; init; }

    /// <summary>Whether nothing more is to come for a month: every account in use has all of it, and nothing is still due in its last days.</summary>
    public static bool IsComplete(Workspace workspace, YearMonth month) =>
        workspace.Coverage.KnownUntil(month) == StatementCoverage.LastDay(month) && ExpectedPayment.In(workspace, month).Count == 0;

    /// <param name="tag">Only sentences about spending tagged so.</param>
    /// <param name="leaveOutEvents">Compares months without the payments of events, on both sides.</param>
    /// <param name="mine">Compares the user's share of shared costs. What a regular payment costs stays its price.</param>
    public static MonthSentences For(Workspace workspace, YearMonth month, string? tag = null, bool leaveOutEvents = false, bool mine = false)
    {
        var isComplete = IsComplete(workspace, month);
        var found = new List<Sentence>();
        var payments = workspace.Repeats.All.Where(p => p.Currency == workspace.BaseCurrency).ToList();
        // Each goes by the payments it is about, with their tags, events and amounts, so a later payment doesn't change what
        // an earlier month says.
        foreach (var p in payments)
        {
            foreach (var change in p.PriceChanges.Where(c => YearMonth.Of(c.Since) == month))
            {
                var at = p.Paid.First(d => d.Date == change.Since);
                // The last one at the old price: one between can have been a one-off.
                var before = p.Paid.TakeWhile(d => d != at).MinBy(d => (Math.Abs(d.Amount - change.From), -d.Date.DayNumber))!;
                var (from, to) = (p.Own(before, tag, leaveOutEvents), p.Own(at, tag, leaveOutEvents));
                // It was tagged otherwise before: then the old price is compared, for as much of it as is tagged so now.
                if (from == 0)
                    from = Math.Round(change.From * to / at.Amount, 2);
                var own = tag is null && !leaveOutEvents ? change : new PriceChange(change.Since, from, to);
                // Otherwise only another part of a split bill went up.
                if (own.To > 0 && own.From > 0 && own.From != own.To)
                    found.Add(new PriceSentence(p, own));
            }
            if (p.HasBegun && YearMonth.Of(p.Since) == month && p.Own(p.Paid[0], tag, leaveOutEvents) is > 0 and var first)
                found.Add(new NewSentence(p with { Amount = first, Varies = false }));
            foreach (var (date, last) in workspace.Repeats.MissedIn(p, month))
            {
                // Where most were another amount than the last one, the average of the year up to then. What came later has no say.
                var year = p.Paid.Where(d => d.Date <= last.Date && d.Date > last.Date.AddYears(-1)).ToList();
                var varies = year.Count(d => d.Amount == last.Amount) * 2 < year.Count;
                if (p.Own(last, tag, leaveOutEvents) > 0 && Math.Round((varies ? year : [last]).Average(d => p.Own(d, tag, leaveOutEvents)), 2) is > 0 and var amount)
                    found.Add(new MissingSentence(p with { Amount = amount, Varies = varies }, date));
            }
        }
        if (!isComplete && ExpectedPayment.In(workspace, month, tag, leaveOutEvents, mine) is { Count: > 0 } expected)
            found.Add(new ExpectedSentence(expected));

        var months = workspace.Months.Where(m => m.CompareTo(month) < 0 && IsComplete(workspace, m)).OrderDescending().ToList();
        // At another ratio the user's share goes up or down while what things cost stays the same. Then the whole costs are compared.
        var isWhole = mine && workspace.Sharing.Kinds.Any(k => k.Between(new DateOnly(month.Year, month.Month, 1).AddMonths(-12), new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1)).Count > 1);
        if (isComplete && months.Count >= FewestMonths)
            found.AddRange(Compared(workspace, month, months, tag, leaveOutEvents, mine && !isWhole));
        return new MonthSentences
        {
            ComparesWhole = isWhole,
            Sentences = found.Where(s => workspace.IsTold(s.Kind)).OrderBy(s => s.Kind).ThenBy(s => s is ExpectedSentence).ThenByDescending(s => s.PerYear).Take(Most).ToList(),
            IsIncomplete = !isComplete,
            KnownUntil = workspace.Coverage.KnownUntil(month),
            TooFew = isComplete && months.Count < FewestMonths && (workspace.IsTold(SentenceKind.Average) || workspace.IsTold(SentenceKind.Extreme)) ? [.. months.Order(), month] : [],
        };
    }

    private static IEnumerable<Sentence> Compared(Workspace workspace, YearMonth month, List<YearMonth> before, string? tag, bool leaveOutEvents, bool mine)
    {
        Dictionary<string, decimal> Spent(YearMonth m) => MonthSummary.For(workspace.RowsAs(mine), workspace.Tree, m, workspace.BaseCurrency, null, tag, leaveOutEvents)
            .SpendingByCategory.Children.ToDictionary(c => c.Id, c => c.Total);
        var now = Spent(month);
        // A year back is as far as "since" is of interest.
        var past = before.TakeWhile(m => m.CompareTo(month.Add(-13)) > 0).Select(m => (Month: m, Spent: Spent(m))).ToList();
        var recent = past.Where(p => p.Month.CompareTo(month.Add(-MonthsCompared)) >= 0).ToList();
        foreach (var node in workspace.Tree.Children(CategoryTree.Spending))
        {
            var spent = now.GetValueOrDefault(node.Id);
            if (recent.Count >= FewestMonths && recent.Average(p => p.Spent.GetValueOrDefault(node.Id)) is >= LeastAverage and var average && Math.Abs(spent - average) >= Math.Max(LeastApart, LeastShare * average))
            {
                yield return new AverageSentence(node.Id, node.Name, spent, average);
                // One sentence about a category is enough.
                if (workspace.IsTold(SentenceKind.Average))
                    continue;
            }
            // Only over months in a row: in one that isn't there it can have been lower.
            var inRow = past.TakeWhile((p, i) => p.Month == month.Add(-1 - i)).Select(p => (p.Month, Spent: p.Spent.GetValueOrDefault(node.Id))).ToList();
            foreach (var isLowest in new[] { true, false })
            {
                var run = inRow.TakeWhile(p => isLowest ? p.Spent > spent : p.Spent < spent).ToList();
                if (run.Count < MonthsCompared || (spent <= 0 && isLowest) || run.Min(p => Math.Abs(p.Spent - spent)) < LeastApart)
                    continue;
                yield return new ExtremeSentence(node.Id, node.Name, spent, isLowest, run.Count < inRow.Count ? inRow[run.Count].Month : null, run.Count + 1);
            }
        }
    }
}
