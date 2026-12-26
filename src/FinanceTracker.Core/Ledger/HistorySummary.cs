using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>Spending, positive, split by whose it is.</summary>
public readonly record struct SpendingSplit(decimal Shared, decimal Private, decimal Untagged)
{
    public decimal Total => Shared + Private + Untagged;

    public static SpendingSplit operator +(SpendingSplit a, SpendingSplit b) => new(a.Shared + b.Shared, a.Private + b.Private, a.Untagged + b.Untagged);

    public static SpendingSplit Of(IEnumerable<LedgerPart> parts) => parts.Aggregate(new SpendingSplit(), (sum, p) => sum + p.Tag switch
    {
        Tags.Shared => new(-p.Amount, 0, 0),
        Tags.Private => new(0, -p.Amount, 0),
        _ => new(0, 0, -p.Amount),
    });
}

/// <summary>One bar of the chart: a month, or a year when there are too many months to draw.</summary>
/// <param name="MonthsWithData">Months in it that anything was imported for. None means unknown, not zero.</param>
/// <param name="Spending">Negative, as money out.</param>
/// <param name="InEvents">How much of the spending each event had, biggest first. Empty when events are left out.</param>
public sealed record HistoryPeriod(YearMonth From, YearMonth To, int MonthsWithData, decimal Income, decimal Spending, decimal Investments, SpendingSplit Split, EventShare InEvents)
{
    public decimal Net => Income + Spending + Investments;
}

/// <summary>The part of some spending that belongs to events.</summary>
/// <param name="Split">Positive, as spent. Negative where an event only got money back.</param>
public sealed record EventShare(SpendingSplit Split, IReadOnlyList<(string EventId, decimal Amount)> Events)
{
    public decimal Total => Split.Total;

    /// <summary>
    /// How to draw spending with the part of events apart. The two are as long together as the spending alone would be,
    /// also when an event got money back.
    /// </summary>
    public (SpendingSplit Ordinary, decimal Events) Drawn(SpendingSplit all)
    {
        static SpendingSplit Positive(SpendingSplit s) => new(Math.Max(0, s.Shared), Math.Max(0, s.Private), Math.Max(0, s.Untagged));
        var bar = Positive(all);
        var events = Math.Clamp(Total, 0, bar.Total);
        var ordinary = Positive(new(all.Shared - Split.Shared, all.Private - Split.Private, all.Untagged - Split.Untagged));
        if (events == 0 || ordinary.Total == 0)
            ordinary = bar;
        var scale = ordinary.Total == 0 ? 0 : (bar.Total - events) / ordinary.Total;
        return (new(ordinary.Shared * scale, ordinary.Private * scale, ordinary.Untagged * scale), events);
    }

    /// <param name="parts">Any parts: only spending in an event counts.</param>
    public static EventShare Of(IEnumerable<LedgerPart> parts)
    {
        var inEvents = parts.Where(p => p.EventId is not null && p.SectionId == CategoryTree.Spending).ToList();
        return new EventShare(SpendingSplit.Of(inEvents), inEvents.GroupBy(p => p.EventId!).Select(g => (g.Key, -g.Sum(p => p.Amount))).OrderByDescending(e => e.Item2).ThenBy(e => e.Key, StringComparer.Ordinal).ToList());
    }
}

/// <summary>A category or subcategory over the whole range.</summary>
/// <param name="Periods">Its spending in each of the range's periods.</param>
/// <param name="Change">More or less than the year before, over the months both years have; null when there are none.</param>
/// <param name="InEvents">The part of each period's spending that belongs to events.</param>
public sealed record HistoryLine(string Id, string Name, IReadOnlyList<SpendingSplit> Periods, decimal? Change, IReadOnlyList<HistoryLine> Children, IReadOnlyList<EventShare> InEvents)
{
    public decimal Total => Periods.Sum(p => p.Total);
}

/// <summary>The same months a year earlier. Only months that both years have data for are compared, on both sides.</summary>
/// <param name="Income">How much more came in now than then, and so on for the others.</param>
public sealed record YearBefore(int Months, decimal Income, decimal Spending, decimal Investments, decimal Net);

/// <summary>What moved on an account, transfers and everything else included, in the account's own currency.</summary>
/// <param name="Out">Negative.</param>
/// <param name="IsForInvesting">Whether all of it is. Accounts of two banks can have one name, and are one line then.</param>
public sealed record AccountLine(string Account, string Currency, int Transactions, decimal In, decimal Out, bool IsForInvesting = false)
{
    public decimal Change => In + Out;
}

/// <summary>
/// Many months together. What counts is the same as in <see cref="MonthSummary"/>: no transfers, and
/// nothing uncategorized or in another currency without a rate to convert it at, which are counted apart.
/// </summary>
public sealed class HistorySummary
{
    // More months than this make bars too thin to tell apart.
    private const int MostMonths = 24;

    public required YearMonth From { get; init; }
    public required YearMonth To { get; init; }
    public required IReadOnlyList<HistoryPeriod> Periods { get; init; }
    public required IReadOnlyList<HistoryLine> SpendingByCategory { get; init; }
    public required YearBefore? Before { get; init; }

    /// <summary>What was spent on events in the range, also when they are left out of everything else.</summary>
    public required EventShare Events { get; init; }

    /// <summary>Every event with a payment in the range, also one that only has income or another currency there.</summary>
    public IReadOnlyList<string> EventIds => Events.Events.Select(e => e.EventId).Concat(Rows.SelectMany(r => r.EventIds)).Distinct().ToList();

    /// <summary>The totals are without the payments of events, to see what an ordinary month costs.</summary>
    public required bool IsWithoutEvents { get; init; }

    /// <summary>Every transaction in the range, counted in the totals or not, newest first.</summary>
    public required IReadOnlyList<LedgerRow> Rows { get; init; }
    public required IReadOnlyList<LedgerRow> Uncategorized { get; init; }
    public required IReadOnlyList<LedgerRow> OtherCurrency { get; init; }

    /// <summary>In another currency and counted all the same.</summary>
    public required IReadOnlyList<LedgerRow> Converted { get; init; }

    /// <summary>Whether a period is a year rather than a month.</summary>
    public required bool IsByYear { get; init; }

    public int MonthsWithData => Periods.Sum(p => p.MonthsWithData);
    public decimal Income => Periods.Sum(p => p.Income);
    public decimal Spending => Periods.Sum(p => p.Spending);
    public decimal Investments => Periods.Sum(p => p.Investments);
    public decimal Net => Income + Spending + Investments;

    /// <summary>Over the months there is data for, so a month that wasn't imported doesn't pull it down.</summary>
    public decimal PerMonth(decimal total) => MonthsWithData == 0 ? 0 : total / MonthsWithData;

    /// <summary>What a period would have at the average of the whole range.</summary>
    public decimal Average(decimal total, HistoryPeriod period) => PerMonth(total) * period.MonthsWithData;

    /// <param name="period">One of the periods, or null for the whole range.</param>
    public IReadOnlyList<LedgerRow> RowsIn(HistoryPeriod? period) => period is null ? Rows
        : Rows.Where(r => r.Month.CompareTo(period.From) >= 0 && r.Month.CompareTo(period.To) <= 0).ToList();

    /// <summary>The accounts with transactions in a period, those in the base currency first and then by how much moved.</summary>
    public IReadOnlyList<AccountLine> Accounts(HistoryPeriod? period, string baseCurrency) =>
        // Of a split row only the lines that are in an event are left out.
        RowsIn(period).Where(r => r.Added is null).Select(r => (r.Tx, r.IsAccountForInvesting, Amount: !IsWithoutEvents || r.IsPayingBack ? r.Tx.Amount : r.Parts.Where(p => p.EventId is null).Sum(p => p.Original), IsIn: !IsWithoutEvents || r.IsPayingBack || r.Parts.Any(p => p.EventId is null)))
            .Where(r => r.IsIn).GroupBy(r => (r.Tx.Account, r.Tx.Currency)).Select(g => new AccountLine(g.Key.Account, g.Key.Currency, g.Count(),
                g.Where(r => r.Amount > 0).Sum(r => r.Amount), g.Where(r => r.Amount < 0).Sum(r => r.Amount), g.All(r => r.IsAccountForInvesting)))
            .OrderBy(a => a.Currency != baseCurrency).ThenBy(a => a.Currency, StringComparer.Ordinal).ThenByDescending(a => a.In - a.Out).ThenBy(a => a.Account, StringComparer.Ordinal).ToList();

    public HistoryLine? Find(string id) => SpendingByCategory.SelectMany(c => c.Children.Prepend(c)).FirstOrDefault(l => l.Id == id);

    /// <param name="tag">Only what is tagged so; null for everything.</param>
    /// <param name="compare">Whether to look at the year before.</param>
    /// <param name="leaveOutEvents">Without the payments of events, in the year before too.</param>
    public static HistorySummary For(Workspace workspace, YearMonth from, YearMonth to, string? tag = null, bool compare = true, bool leaveOutEvents = false, bool mine = false) =>
        For(workspace.RowsAs(mine), workspace.Tree, workspace.BaseCurrency, from, to, tag, compare, leaveOutEvents, workspace.Months);

    public static HistorySummary For(IReadOnlyList<LedgerRow> allRows, CategoryTree tree, string currency, YearMonth from, YearMonth to,
        string? tag = null, bool compare = true, bool leaveOutEvents = false, IReadOnlyList<YearMonth>? monthsWithData = null)
    {
        var withData = (monthsWithData ?? allRows.Select(r => r.Month)).ToHashSet();
        var months = MonthsBetween(from, to);
        var byYear = months.Count > MostMonths;
        var starts = byYear ? months.GroupBy(m => m.Year).Select(g => (From: g.First(), To: g.Last())).ToList() : months.Select(m => (From: m, To: m)).ToList();
        bool IsIn(YearMonth month) => month.CompareTo(from) >= 0 && month.CompareTo(to) <= 0;

        var rows = allRows.Where(r => IsIn(r.Month)).ToList();
        var all = Counted(rows, currency, tag);
        List<LedgerPart> Kept(List<LedgerPart> from) => leaveOutEvents ? from.Where(p => p.EventId is null).ToList() : from;
        var parts = Kept(all);
        var partsIn = starts.Select(s => parts.Where(p => p.Row.Month.CompareTo(s.From) >= 0 && p.Row.Month.CompareTo(s.To) <= 0).ToList()).ToList();
        var periods = starts.Select((s, i) => new HistoryPeriod(s.From, s.To, MonthsBetween(s.From, s.To).Count(withData.Contains),
            Section(partsIn[i], CategoryTree.Income), Section(partsIn[i], CategoryTree.Spending), Section(partsIn[i], CategoryTree.Investments),
            SpendingSplit.Of(partsIn[i].Where(p => p.SectionId == CategoryTree.Spending)), EventShare.Of(partsIn[i]))).ToList();

        // A range of more than a year has the year before in it already.
        var compared = compare && months.Count <= 12 ? months.Where(m => withData.Contains(m) && withData.Contains(m.Add(-12))).ToHashSet() : [];
        var now = parts.Where(p => compared.Contains(p.Row.Month)).ToList();
        var then = compared.Count == 0 ? [] : Kept(Counted(allRows.Where(r => compared.Contains(r.Month.Add(12))), currency, tag));
        decimal Change(string section) => Section(now, section) - Section(then, section);
        var (income, spending, investments) = (Change(CategoryTree.Income), Change(CategoryTree.Spending), Change(CategoryTree.Investments));

        return new HistorySummary
        {
            From = from,
            To = to,
            IsByYear = byYear,
            Periods = periods,
            SpendingByCategory = Lines(tree, CategoryTree.Spending, partsIn, compared.Count == 0 ? null : (now, then)),
            Before = compared.Count == 0 ? null : new YearBefore(compared.Count, income, spending, investments, income + spending + investments),
            Events = EventShare.Of(all),
            IsWithoutEvents = leaveOutEvents,
            Rows = rows,
            Uncategorized = rows.Where(r => r.Currency == currency && r.Parts.Any(p => p.CategoryId is null)).ToList(),
            OtherCurrency = rows.Where(r => r.Currency != currency && r.IsInTotals).ToList(),
            Converted = rows.Where(r => r.Parts.Any(p => p.Converted is not null && p.CategoryId is not null && !(leaveOutEvents && p.EventId is not null) && (tag is null || p.Tag == tag))).ToList(),
        };
    }

    private static List<LedgerPart> Counted(IEnumerable<LedgerRow> rows, string currency, string? tag) =>
        rows.Where(r => r.Currency == currency).SelectMany(r => r.Parts).Where(p => p.Currency == currency && p.CategoryId is not null && (tag is null || p.Tag == tag)).ToList();

    private static decimal Section(IEnumerable<LedgerPart> parts, string section) => parts.Where(p => p.SectionId == section).Sum(p => p.Amount);

    private static List<HistoryLine> Lines(CategoryTree tree, string parentId, List<List<LedgerPart>> periods, (List<LedgerPart> Now, List<LedgerPart> Then)? compared) =>
        tree.Children(parentId).Select(node =>
        {
            var leaves = tree.LeavesUnder(node.Id).Select(l => l.Id).ToHashSet();
            List<LedgerPart> Under(List<LedgerPart> parts) => parts.Where(p => leaves.Contains(p.CategoryId!)).ToList();
            var own = periods.Select(Under).ToList();
            (List<LedgerPart> Now, List<LedgerPart> Then)? ownCompared = compared is { } c ? (Under(c.Now), Under(c.Then)) : null;
            return (HasAny: own.Any(p => p.Count > 0) || ownCompared is { Then.Count: > 0 }, Line: new HistoryLine(node.Id, node.Name, own.Select(p => SpendingSplit.Of(p)).ToList(),
                ownCompared is { } o ? SpendingSplit.Of(o.Now).Total - SpendingSplit.Of(o.Then).Total : null, Lines(tree, node.Id, own, ownCompared), own.Select(EventShare.Of).ToList()));
        }).Where(x => x.HasAny).Select(x => x.Line).OrderByDescending(l => l.Total).ToList();

    internal static List<YearMonth> MonthsBetween(YearMonth from, YearMonth to)
    {
        var months = new List<YearMonth>();
        for (var month = from; month.CompareTo(to) <= 0; month = month.Add(1))
            months.Add(month);
        return months;
    }
}

/// <summary>A range to choose on the History page.</summary>
public sealed record HistoryRange(string Name, YearMonth From, YearMonth To)
{
    /// <summary>The last twelve months, each calendar year and everything, up to the newest month there is data for.</summary>
    public static IReadOnlyList<HistoryRange> For(IReadOnlyList<YearMonth> monthsWithData)
    {
        if (monthsWithData.Count == 0)
            return [];
        var (oldest, newest) = (monthsWithData.Min(), monthsWithData.Max());
        var ranges = new List<HistoryRange> { new("Last 12 months", newest.Add(-11), newest) };
        // Up to the newest month: the rest of this year isn't missing, it just hasn't happened.
        // A year without data is there too, as it has a bar among the years.
        ranges.AddRange(Enumerable.Range(oldest.Year, newest.Year - oldest.Year + 1).Reverse()
            .Select(y => new HistoryRange($"{y}", new YearMonth(y, 1), y == newest.Year ? newest : new YearMonth(y, 12))));
        if (oldest.Year != newest.Year)
            ranges.Add(new("All time", oldest, newest));
        return ranges;
    }
}
