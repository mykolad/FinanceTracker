using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

/// <summary>
/// A question about the user's numbers as the app understood it: which transactions, and what of them. The answer is worked out from those
/// (<see cref="Answer"/>), so it is never something a model says.
/// </summary>
public sealed record LedgerQuestion(Wanted Wanted, RowSearch Search)
{
    /// <param name="modelAnswer">What the model made of the question (<see cref="QuestionPrompt"/>).</param>
    /// <returns>Null when it can't be answered from the transactions, or not surely enough.</returns>
    public static LedgerQuestion? Understand(string? modelAnswer, string question, Workspace workspace, DateOnly today)
    {
        // Two periods are a comparison.
        if (SpokenPeriod.Find(question, today) is { Count: > 1 })
            return null;
        var daysOf = EventSummary.All(workspace).Where(e => e.First is not null).ToDictionary(e => e.Event.Id, e => new SpokenPeriod(e.First!.Value, e.Last!.Value, ""));
        var asked = QuestionPrompt.Parse(modelAnswer, question, workspace.Tree, workspace.Events.All, daysOf, today, name => new RowSearch { Text = name }.Find(workspace).Hits.Count > 0);
        if (asked is null)
            return null;
        var period = SpokenPeriod.Find(question, today).FirstOrDefault();
        // The flight of the summer trip was paid for in spring.
        if (asked.EventId is { } id && period is not null && SpokenPeriod.IsSeason(question, today))
            period = null;
        var (from, to) = (period?.From, period?.To);
        if (asked.Wanted == Wanted.Left)
        {
            // Income and spending are only comparable over whole months.
            if (asked is not { CategoryId: null, Name: null, EventId: null, Tag: null } || workspace.Months.Count == 0
                || (period is not null && (period.From.Day != 1 || (period.To != today && period.To.AddDays(1).Day != 1))))
                return null;
            (from, to) = (from ?? FirstDay(workspace.Months[^1]), to ?? LastDay(workspace.Months[0]));
        }
        // The month that isn't over would make the average smaller.
        if (asked.Wanted == Wanted.Average && LastDay(YearMonth.Of(today).Add(-1)) is var end && (to ?? today) > end && (from ?? DateOnly.MinValue) <= end && workspace.Months.Any(m => m.CompareTo(YearMonth.Of(today)) < 0))
            to = end;
        return new LedgerQuestion(asked.Wanted, new RowSearch
        {
            Text = asked.Name ?? "",
            EventId = asked.EventId,
            Tag = asked.Tag,
            From = from,
            To = to,
            // With a name or an event everything of it counts, also what has no category yet.
            CategoryId = asked.CategoryId ?? (asked.Wanted == Wanted.Left || ((asked.Name ?? asked.EventId) is not null && asked.Wanted is not Wanted.Invested) ? null : asked.Wanted switch
            {
                Wanted.Received => CategoryTree.Income,
                Wanted.Invested => CategoryTree.Investments,
                _ => CategoryTree.Spending,
            }),
        });
    }

    private static DateOnly FirstDay(YearMonth month) => new(month.Year, month.Month, 1);
    private static DateOnly LastDay(YearMonth month) => FirstDay(month).AddMonths(1).AddDays(-1);
}

/// <summary>What the transactions of a <see cref="LedgerQuestion"/> come to, in the currency of the totals. Transfers between own accounts never count.</summary>
/// <param name="Amount">Positive the way it was asked: what was spent, received or put aside. For what was left, negative when more was spent.</param>
/// <param name="Back">With a name only: what came the other way, which <paramref name="Amount"/> doesn't have.</param>
/// <param name="Hits">What was counted. The largest first when that was asked, and otherwise the newest.</param>
/// <param name="Months">Months that have data, for an average.</param>
/// <param name="OtherCurrency">Found but not counted.</param>
/// <param name="Uncategorized">Payments that fit but for having no category, so they aren't counted.</param>
/// <param name="Income">With <paramref name="Spent"/> and <paramref name="Invested"/>, for what was left.</param>
public sealed record Answer(Wanted Wanted, string Currency, decimal Amount, decimal Back, IReadOnlyList<SearchHit> Hits, int Months, int OtherCurrency, int Uncategorized, decimal Income = 0, decimal Spent = 0, decimal Invested = 0)
{
    /// <summary>A usual month.</summary>
    public decimal PerMonth => Months == 0 ? 0 : Math.Round(Amount / Months, 2);

    public static Answer For(Workspace workspace, LedgerQuestion question)
    {
        var (search, measure, currency) = (question.Search, question.Wanted, workspace.BaseCurrency);
        var months = workspace.Months.Where(m => (search.From is not { } from || m.CompareTo(YearMonth.Of(from)) >= 0) && (search.To is not { } to || m.CompareTo(YearMonth.Of(to)) <= 0)).ToList();
        if (measure == Wanted.Left)
        {
            // As Summary has it, with the user's own share, or it would be nobody's.
            var sums = months.Select(m => MonthSummary.For(workspace, m, mine: true)).ToList();
            return new Answer(measure, currency, sums.Sum(s => s.Net), 0, search.Find(workspace).Hits.Where(h => h.Row.Tx.Currency == currency && h.Row.Parts.Any(p => p.CategoryId is not null && p.SectionId != CategoryTree.Transfers)).ToList(), months.Count, sums.Sum(s => s.OtherCurrency.Count), sums.Sum(s => s.Uncategorized.Count),
                sums.Sum(s => s.Income), -sums.Sum(s => s.Spending), sums.Sum(s => s.Invested));
        }
        var found = search.Find(workspace).Hits.Where(h => !h.Row.IsTransfer && !h.Row.IsPayingBack).ToList();
        // The line of a split payment that went to another own account isn't spent either.
        var hits = found.Where(h => h.Row.Tx.Currency == currency)
            .Select(h => search is { CategoryId: null, Tag: null, EventId: null } && h.Row.IsSplit ? h with { Amount = h.Row.Parts.Where(p => p.SectionId != CategoryTree.Transfers).Sum(p => p.Whole) } : h).ToList();
        var isIn = measure == Wanted.Received || (search.CategoryId is { } id && workspace.Tree.Find(id) is not null && workspace.Tree.SectionOf(id) == CategoryTree.Income);
        // A category takes what came back off, as Summary does. Of a name it isn't known what the other way means.
        var isByName = search.CategoryId is null && search.EventId is null;
        var (forward, back) = (hits.Where(h => isIn ? h.Amount > 0 : h.Amount < 0).ToList(), hits.Where(h => isIn ? h.Amount < 0 : h.Amount > 0).ToList());
        decimal Sum(List<SearchHit> of) => of.Sum(h => Math.Abs(h.Amount));
        var counted = measure is Wanted.Count or Wanted.Largest || isByName ? forward : hits;
        return new Answer(measure, currency, isByName || measure is Wanted.Count or Wanted.Largest ? Sum(forward) : Sum(forward) - Sum(back), isByName ? Sum(back) : 0,
            measure == Wanted.Largest ? counted.OrderByDescending(h => Math.Abs(h.Amount)).ToList() : counted, months.Count, found.Count - hits.Count,
            search.CategoryId is null or RowSearch.None || isIn ? 0 : (search with { CategoryId = RowSearch.None }).Find(workspace).Hits.Count(h => h.Amount < 0 && h.Row.Tx.Currency == currency));
    }
}
