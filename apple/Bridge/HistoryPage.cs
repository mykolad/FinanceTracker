using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>Spending over several months, or that of one category or account.</summary>
/// <param name="Range">"6", a year such as "2026", or "all".</param>
/// <param name="Ranges">The ones to choose from.</param>
/// <param name="Choices">The same as Summary has, so changing them here changes them there.</param>
/// <param name="From">The first month, such as "2026-06".</param>
/// <param name="Covers">How many months have data, the one that isn't over too.</param>
/// <param name="Average">Of the months that are over, as the highest and the lowest. Null where none is.</param>
/// <param name="Open">The month that isn't over, or null where all are.</param>
/// <param name="Periods">The bars: months, or years where there are too many months.</param>
/// <param name="Lines">The categories, or what a part is made of.</param>
/// <param name="Accounts">None for a part.</param>
/// <param name="Events">With their spending in this time, also when it is left out of everything else.</param>
public sealed record HistoryAnswer(string Range, IReadOnlyList<string> Ranges, string Currency, SummaryChoices Choices, bool HasTags, bool HasRatio, string? Ratio, bool HasEvents, string? ForPartner,
    string? From, string? To, int Covers, int Payments, string Total, string? Average, HistoryMonth? Highest, HistoryMonth? Lowest, string? Open, IReadOnlyList<HistoryPeriodBar> Periods, string Shared, string Private, string Untagged,
    IReadOnlyList<HistoryRow> Lines, IReadOnlyList<HistoryRow> Accounts, IReadOnlyList<EventAmount> Events, string EventsTotal, int Uncategorized, string? UncategorizedMonth, string Name);

public sealed record HistoryMonth(string Month, string Total);

/// <param name="Id">"2026-07", or "2026" for a year.</param>
/// <param name="HasData">False where nothing was imported, which isn't the same as nothing spent.</param>
/// <param name="IsOpen">Not over yet.</param>
public sealed record HistoryPeriodBar(string Id, string Total, string Shared, string Private, string Untagged, bool HasData, bool IsOpen);

/// <param name="What">"category Id", "account Name" or "partner": what <see cref="HistoryPage.Part"/> takes.</param>
/// <param name="PerMonth">Over the months that are over. Null where none is.</param>
/// <param name="Bars">Each month or year against its own highest, 0 to 1.</param>
public sealed record HistoryRow(string What, string Name, string Icon, string Total, string? PerMonth, int Payments, IReadOnlyList<double> Bars);

/// <summary>
/// History counts as Summary does, month by month. The month that isn't over is in the sums and in no average, highest or lowest, and the last six
/// months are the last six that are over.
/// </summary>
public static class HistoryPage
{
    private const string Kept = "historyRange", Six = "6", All = "all";
    private const int MostMonths = 24, MostYears = 3;

    /// <param name="range">Null for the one chosen before.</param>
    public static HistoryAnswer Answer(Workspace data, string? range = null) => Of(data, range, null);

    /// <summary>One category, account, or what the partner paid.</summary>
    public static HistoryAnswer Part(Workspace data, string? range, string? what) => Of(data, range, what);

    private static HistoryAnswer Of(Workspace data, string? range, string? what)
    {
        if (range is not null && range != data.GetLocal(Kept))
            data.SetLocal(Kept, range);
        range ??= data.GetLocal(Kept);
        var known = data.Months.Order().ToList();
        var choices = SummaryPage.Choices(data);
        List<string> ranges = [Six, .. known.Select(m => m.Year).Distinct().OrderDescending().Take(MostYears).Select(y => $"{y}"), All];
        if (range is null || !ranges.Contains(range))
            range = Six;
        if (known.Count == 0)
            return new(range, ranges, data.BaseCurrency, choices, data.SharesCosts, data.Sharing.HasRatio, null, false, null, null, null, 0, 0, Text(0), null, null, null, null, [], Text(0), Text(0), Text(0), [], [], [], Text(0), 0, null, "");

        YearMonth? open = MonthSentences.IsComplete(data, known[^1]) ? null : known[^1];
        var over = known.Where(m => m != open).ToList();
        var (from, to) = range switch
        {
            // With no month that is over there is still one to show.
            Six when over.Count > 0 => (over[^1].Add(-5) is var start && start.CompareTo(known[0]) < 0 ? known[0] : over[^1].Add(-5), over[^1]),
            Six or All => (known[0], known[^1]),
            _ => (known.First(m => $"{m.Year}" == range), known.Last(m => $"{m.Year}" == range)),
        };
        bool IsIn(YearMonth month) => month.CompareTo(from) >= 0 && month.CompareTo(to) <= 0;
        var covered = known.Where(IsIn).ToList();
        over = [.. over.Where(IsIn)];

        var rows = data.RowsAs(choices.Mine).Where(r => IsIn(r.Month)).ToList();
        var spent = rows.SelectMany(r => r.Parts).Where(p => p.SectionId == CategoryTree.Spending && p.CategoryId is not null && p.Currency == data.BaseCurrency && (choices.Tag is null || p.Tag == choices.Tag)).ToList();
        var events = EventShare.Of(spent);
        var hasEvents = rows.Any(r => r.EventIds.Count > 0);
        choices = choices with { LeaveOutEvents = choices.LeaveOutEvents && hasEvents };
        List<LedgerPart> parts = [.. spent.Where(p => (!choices.LeaveOutEvents || p.EventId is null) && IsOf(data, p, what))];

        var byMonth = parts.ToLookup(p => p.Row.Month);
        decimal Sum(YearMonth month) => -byMonth[month].Sum(p => p.Amount);
        var totals = over.Select(m => (Month: m, Total: Sum(m))).ToList();
        HistoryMonth? Month((YearMonth Month, decimal Total) of) => totals.Count == 0 ? null : new(TransactionsPage.Key(of.Month), Text(of.Total));
        // Every month between, also one that nothing was imported for.
        var months = new List<YearMonth>();
        for (var month = from; month.CompareTo(to) <= 0; month = month.Add(1))
            months.Add(month);
        var isByYear = months.Count > MostMonths;
        var periods = isByYear ? [.. months.GroupBy(m => m.Year).Select(g => (Id: $"{g.Key}", Months: g.ToList()))] : months.Select(m => (Id: TransactionsPage.Key(m), Months: new List<YearMonth> { m })).ToList();

        HistoryRow Row(string id, string name, string icon, IEnumerable<LedgerPart> of)
        {
            var own = of.ToList();
            var sums = own.ToLookup(p => p.Row.Month, p => -p.Amount);
            var bars = periods.Select(p => p.Months.Sum(m => sums[m].Sum())).ToList();
            return new(id, name, icon, Text(-own.Sum(p => p.Amount)), over.Count == 0 ? null : Text(over.Sum(m => sums[m].Sum()) / over.Count), Payments(own), [.. bars.Select(b => SummaryPage.Share(b, bars.Max()))]);
        }
        IEnumerable<HistoryRow> Categories(string under) => data.Tree.ShownChildren(under).Select(node =>
        {
            var leaves = data.Tree.LeavesUnder(node.Id).Select(l => l.Id).Append(node.Id).ToHashSet();
            return (node, Of: parts.Where(p => leaves.Contains(p.CategoryId!)).ToList());
        }).Where(c => c.Of.Count > 0).OrderByDescending(c => -c.Of.Sum(p => p.Amount)).Select(c => Row($"category {c.node.Id}", c.node.Name, TransactionsPage.IconName(CategoryIcons.Of(data.Tree, c.node.Id)), c.Of));

        var category = what?.StartsWith("category ", StringComparison.Ordinal) == true ? what[9..] : null;
        List<HistoryRow> lines = category is null ? [.. Categories(CategoryTree.Spending)] : data.Tree.Leaf(category) is null ? [.. Categories(category)] : [];
        List<HistoryRow> accounts = what is not null ? [] : [.. parts.Where(p => p.Row.Added is null).GroupBy(p => p.Row.Tx.Account).OrderByDescending(g => -g.Sum(p => p.Amount)).Select(g => Row($"account {g.Key}", g.Key, "", g)),
            .. parts.Where(p => p.Row.Added is not null).ToList() is { Count: > 0 } theirs ? new[] { Row("partner", data.Sharing.Partner, "", theirs) } : []];
        var split = SpendingSplit.Of(parts);
        var open0 = data.Rows.Where(r => IsIn(r.Month) && r.Parts.Any(p => p.CategoryId is null)).ToList();
        return new(range, ranges, data.BaseCurrency, choices, data.SharesCosts, data.Sharing.HasRatio, SummaryPage.OneRatio(data, parts, new(from.Year, from.Month, 1), StatementCoverage.LastDay(to)), hasEvents, SummaryPage.ForPartnerAlone(parts),
            TransactionsPage.Key(from), TransactionsPage.Key(to), covered.Count, Payments(parts), Text(split.Total), totals.Count == 0 ? null : Text(totals.Average(t => t.Total)),
            Month(totals.OrderByDescending(t => t.Total).FirstOrDefault()), Month(totals.OrderBy(t => t.Total).FirstOrDefault()), open is { } unfinished && IsIn(unfinished) ? TransactionsPage.Key(unfinished) : null,
            [.. periods.Select(p => SpendingSplit.Of(p.Months.SelectMany(m => byMonth[m])) is var s ? new HistoryPeriodBar(p.Id, Text(s.Total), Text(s.Shared), Text(s.Private), Text(s.Untagged), p.Months.Any(covered.Contains), open is { } last && p.Months.Contains(last)) : null!)],
            Text(split.Shared), Text(split.Private), Text(split.Untagged), lines, accounts,
            what is not null ? [] : [.. events.Events.Select(e => new EventAmount(e.EventId, data.Events.Find(e.EventId)?.Name ?? "", Text(e.Amount)))], Text(events.Total), open0.Count, open0.Count == 0 ? null : TransactionsPage.Key(open0.Max(r => r.Month)),
            category is not null ? data.Tree.Find(category)?.Name ?? "" : what is null || what == "partner" ? data.Sharing.Partner : what[8..]);
    }

    /// <summary>Whether a part of a payment is in what a line of the page stands for.</summary>
    internal static bool IsOf(Workspace data, LedgerPart part, string? what) => what is null || (what.Split(' ', 2) switch
    {
        ["category", var id] => part.CategoryId is { } own && data.Tree.SelfAndAncestors(own).Any(n => n.Id == id),
        ["account", var name] => part.Row.Added is null && part.Row.Tx.Account == name,
        ["partner"] => part.Row.Added is not null,
        _ => throw new ArgumentException($"Nobody knows '{what}'."),
    });

    private static int Payments(IEnumerable<LedgerPart> parts) => parts.Select(p => p.Row.Id).Distinct().Count();

    private static string Text(decimal amount) => TransactionsPage.Amount(Math.Round(amount, 2, MidpointRounding.AwayFromZero));
}
