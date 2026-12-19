using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What a sentence is about. The user can turn each kind off.</summary>
public enum SentenceKind { Price, New, Missing, Average, Extreme }

/// <summary>Something to say about a month, by fixed rules. The words are the app's.</summary>
public abstract record Sentence(SentenceKind Kind, decimal PerYear);

public sealed record PriceSentence(RepeatPayment Payment, PriceChange Change)
    : Sentence(SentenceKind.Price, Math.Abs(Change.To - Change.From) * Payment.PerYear / Math.Max(0.01m, Payment.Amount));

public sealed record NewSentence(RepeatPayment Payment) : Sentence(SentenceKind.New, Payment.PerYear);

public sealed record MissingSentence(RepeatPayment Payment) : Sentence(SentenceKind.Missing, Payment.PerYear);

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
    /// <summary>What should still come up to the end of a month that isn't all imported yet, the first one first.</summary>
    /// <param name="tag">Only payments tagged so. Income has no tag, so it is left out then.</param>
    public static IReadOnlyList<ExpectedPayment> In(Workspace workspace, YearMonth month, string? tag = null)
    {
        if (MonthSentences.IsComplete(workspace, month) || workspace.Repeats.End.Month != month.Month || workspace.Repeats.End.Year != month.Year)
            return [];
        var (end, last) = (workspace.Repeats.End, new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1));
        IEnumerable<ExpectedPayment> Of(RepeatPayments found, bool isIncome) => found.Active.Where(p => p.Currency == workspace.BaseCurrency && (tag is null || p.Tag == tag))
            // One that is a few days late is expected the day after the statements end, as no day before that can have it.
            .SelectMany(p => p.Expected(new(month.Year, month.Month, 1), last).Where(d => d > end || (p.State != RepeatState.NotSeen && d > p.Latest.Date))
                .Select(d => new ExpectedPayment(d > end ? d : end.AddDays(1), p, isIncome)));
        return Of(workspace.Repeats, false).Concat(tag is null ? Of(workspace.RepeatIncome, true) : []).Where(e => e.Date <= last).OrderBy(e => e.Date).ThenByDescending(e => e.Payment.Amount).ToList();
    }
}

/// <summary>The few things worth saying about a month: at most four, the ones that cost most first. No praise, no blame, no advice.</summary>
public sealed class MonthSentences
{
    private const int Most = 4, MonthsCompared = 6, FewestMonths = 3;
    private const decimal LeastApart = 30m, LeastShare = 0.15m;

    public required IReadOnlyList<Sentence> Sentences { get; init; }

    /// <summary>The statements end before the month does, so its totals can't be compared yet.</summary>
    public required bool IsIncomplete { get; init; }

    /// <summary>Months up to this one that there is data for, when they are too few to compare with. Empty otherwise.</summary>
    public required IReadOnlyList<YearMonth> TooFew { get; init; }

    public bool IsEmpty => Sentences.Count == 0 && !IsIncomplete && TooFew.Count == 0;

    /// <summary>Whether nothing more can come for a month: there are later statements, or they run to its end but for a quiet day or two.</summary>
    public static bool IsComplete(Workspace workspace, YearMonth month)
    {
        var end = workspace.Repeats.End;
        return YearMonth.Of(end).CompareTo(month) > 0 || end >= new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-3);
    }

    /// <param name="tag">Only sentences about spending tagged so.</param>
    /// <param name="leaveOutEvents">Compares months without the payments of events, on both sides.</param>
    public static MonthSentences For(Workspace workspace, YearMonth month, string? tag = null, bool leaveOutEvents = false)
    {
        var isComplete = IsComplete(workspace, month);
        var found = new List<Sentence>();
        var payments = workspace.Repeats.All.Where(p => p.Currency == workspace.BaseCurrency && (tag is null || p.Tag == tag)).ToList();
        found.AddRange(payments.SelectMany(p => p.PriceChanges.Where(c => YearMonth.Of(c.Since) == month).Select(c => new PriceSentence(p, c))));
        found.AddRange(payments.Where(p => p.HasBegun && YearMonth.Of(p.Since) == month).Select(p => new NewSentence(p)));
        found.AddRange(payments.Where(p => !p.IsEndedByUser && p.State is RepeatState.NotSeen or RepeatState.Ended && YearMonth.Of(p.Next) == month).Select(p => new MissingSentence(p)));
        if (!isComplete && ExpectedPayment.In(workspace, month, tag) is { Count: > 0 } expected)
            found.Add(new ExpectedSentence(expected));

        var months = workspace.Months.Where(m => m.CompareTo(month) < 0).OrderDescending().ToList();
        if (isComplete && months.Count >= FewestMonths)
            found.AddRange(Compared(workspace, month, months, tag, leaveOutEvents));
        return new MonthSentences
        {
            Sentences = found.Where(s => workspace.IsTold(s.Kind)).OrderBy(s => s.Kind).ThenBy(s => s is ExpectedSentence).ThenByDescending(s => s.PerYear).Take(Most).ToList(),
            IsIncomplete = !isComplete,
            TooFew = isComplete && months.Count < FewestMonths && (workspace.IsTold(SentenceKind.Average) || workspace.IsTold(SentenceKind.Extreme)) ? [.. months.Order(), month] : [],
        };
    }

    private static IEnumerable<Sentence> Compared(Workspace workspace, YearMonth month, List<YearMonth> before, string? tag, bool leaveOutEvents)
    {
        Dictionary<string, decimal> Spent(YearMonth m) => MonthSummary.For(workspace.Rows, workspace.Tree, m, workspace.BaseCurrency, null, tag, leaveOutEvents)
            .SpendingByCategory.Children.ToDictionary(c => c.Id, c => c.Total);
        var now = Spent(month);
        // A year back is as far as "since" is of interest.
        var past = before.TakeWhile(m => m.CompareTo(month.Add(-13)) > 0).Select(m => (Month: m, Spent: Spent(m))).ToList();
        var recent = past.Where(p => p.Month.CompareTo(month.Add(-MonthsCompared)) >= 0).ToList();
        foreach (var node in workspace.Tree.Children(CategoryTree.Spending))
        {
            var spent = now.GetValueOrDefault(node.Id);
            if (recent.Count >= FewestMonths && recent.Average(p => p.Spent.GetValueOrDefault(node.Id)) is > 0 and var average && Math.Abs(spent - average) >= Math.Max(LeastApart, LeastShare * average))
            {
                yield return new AverageSentence(node.Id, node.Name, spent, Math.Round(average, 2));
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
