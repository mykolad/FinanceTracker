using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Excel;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>What the page counts. Kept on this device for the next month and the next start; no step for Undo.</summary>
/// <param name="Tag">"Shared", "Private" or null for both.</param>
/// <param name="Mine">Shared costs count for the user's share only.</param>
/// <param name="View">"table", "calendar" or "flow".</param>
public sealed record SummaryChoices(string? Tag, bool Mine, bool LeaveOutEvents, string? View = null);

/// <summary>A month or a year. The screen draws it and works nothing out itself.</summary>
/// <param name="Choices">As they count here: nothing that the data has no use for.</param>
/// <param name="HasTags">Whether spending can be Shared.</param>
/// <param name="HasRatio">Whether shared costs are divided.</param>
/// <param name="Ratio">The user's share, such as "3/5", where one is all there is to say.</param>
/// <param name="ForPartner">What was bought for the partner alone, in full.</param>
/// <param name="IsSoFar">More is to come of it.</param>
/// <param name="From">The first and the last day with a payment.</param>
/// <param name="Transfers">Not among <paramref name="Transactions"/>. One whose two sides were imported counts once, as in Transactions.</param>
/// <param name="ByPartner">How many payments the partner made.</param>
/// <param name="Before">What <paramref name="IncomeBefore"/> and <paramref name="SpendingBefore"/> are of: "2026-10", or "2025".</param>
/// <param name="SpendingBefore">Null where the two can't be compared.</param>
/// <param name="OtherSpending">Counted the other way: the user's share, or the whole cost. Null where the two are one.</param>
/// <param name="Net">Always after the user's share of all spending, whatever is chosen.</param>
/// <param name="Owed">Today, above zero when the partner owes the user. Null while nobody counts.</param>
/// <param name="UncategorizedMonth">The newest month that has such payments.</param>
/// <param name="Checks">What else isn't as it should be: otherCurrency, cardTwice, noTag, oneSided.</param>
public sealed record SummaryAnswer(string Period, bool IsYear, string Currency, bool HasData, SummaryChoices Choices, bool HasTags, bool HasRatio, string? Ratio, bool HasEvents, string? ForPartner,
    bool IsSoFar, string? From, string? To, int Transactions, int Transfers, int ByPartner, int Months, string Income, string Spending, string Invested, string Net, string? Before, string? IncomeBefore, string? SpendingBefore,
    string? OtherSpending, string? InvestedOutside, IReadOnlyList<EventAmount> Events, string? Owed, int Uncategorized, string UncategorizedAmount, string? UncategorizedMonth, IReadOnlyList<SummaryCheck> Checks,
    string Shared, string Private, string Untagged, IReadOnlyList<SummaryLine> Lines, SummaryCalendar Calendar, SummaryFlow Flow, SummaryFacts? Facts, IReadOnlyList<InOutMonth> InOut, SummaryInvesting Investing);

public sealed record EventAmount(string Id, string Name, string Amount);

public sealed record SummaryCheck(string Kind, int Count);

/// <param name="Percent">Of all spending that is shown.</param>
/// <param name="Part">How long its bar is against the longest, 0 to 1. Its shared part is <paramref name="SharedPart"/>.</param>
public sealed record SummaryLine(string Id, string Name, string Icon, string Total, int Percent, double Part, double SharedPart, int Payments, IReadOnlyList<SummaryLine> Children);

/// <param name="Limits">Up to where the first three shades go.</param>
/// <param name="Before">Empty places before the first day, when weeks begin on Monday.</param>
public sealed record SummaryCalendar(IReadOnlyList<string> Limits, int Before, IReadOnlyList<CalendarCell> Cells);

/// <param name="Id">"2026-11-14", or "2026-11" in a year.</param>
/// <param name="Level">0 for nothing, 1 to 4.</param>
/// <param name="IsKnown">False after the last statement, which isn't the same as nothing spent.</param>
public sealed record CalendarCell(string Id, string Spent, int Level, bool IsKnown);

/// <summary>Where the money came from and went. The two sides add up to the same.</summary>
public sealed record SummaryFlow(IReadOnlyList<FlowEnd> Sources, IReadOnlyList<FlowEnd> Targets);

/// <param name="Kind">Of a source: income, partner, you, refunds, investments, earlier. Of a target: category, invested, left, events, returned.</param>
/// <param name="IsShared">Drawn as shared.</param>
/// <param name="Bands">Of a target, how much of it comes from each source, in their order.</param>
public sealed record FlowEnd(string Kind, string? Id, string Name, string Amount, bool IsShared, IReadOnlyList<double> Bands);

/// <param name="IsWhole">The page counts the user's share, and these don't.</param>
/// <param name="Behind">Accounts whose statements stop earlier. Only where that is why a month isn't compared.</param>
public sealed record SummaryFacts(IReadOnlyList<SummaryFact> Facts, bool IsWhole, bool IsWaiting, IReadOnlyList<AccountEnd> Behind);

/// <param name="Kind">average, lowest, highest, new, price, missing or expected.</param>
/// <param name="Before">The average, or the price before.</param>
/// <param name="Percent">How far it is from the average.</param>
/// <param name="Date">Since when, or when it should have come.</param>
/// <param name="Opens">What <c>summaryPayments</c> takes to show its payments, or null.</param>
public sealed record SummaryFact(string Kind, string Name, string Amount, string? Before, int Percent, string? Date, int Count, string? Opens);

public sealed record AccountEnd(string Account, string Date);

/// <param name="Out">Spent at whole cost, and invested.</param>
public sealed record InOutMonth(string Month, string Income, string Out, bool HasData);

/// <param name="Goal">The amount to reach, or null without a goal or where it can't be told.</param>
/// <param name="Percent">Where the goal is a share of income.</param>
public sealed record SummaryInvesting(string? Goal, int? Percent, string Missing, double Reached, string Total, string Since);

/// <summary>The payments behind a figure.</summary>
/// <param name="Kind">What the title is made of: income, spending, invested, category, day, event, regular, or a check's.</param>
/// <param name="Sum">Null where the payments are in several currencies, as those don't add up.</param>
public sealed record SummaryPayments(string Kind, string Name, string? Sum, string Currency, IReadOnlyList<SummaryPayment> Payments);

/// <param name="Yours">The user's share, where the page counts that and it isn't all.</param>
/// <param name="Effect">What it does to who owes whom, on the page about the two.</param>
public sealed record SummaryPayment(string Id, string Title, string Category, string Amount, string Currency, string Date, bool IsByPartner, string? Yours, string? Effect = null);

public sealed record ExportWish(string From, string To, bool Mine);

/// <summary>
/// The Summary page: the same figures as on Windows, put together as the iPad's design has them. Income, what was invested and Net don't change with
/// what is chosen, and the facts always go by whole costs.
/// </summary>
public static class SummaryPage
{
    private const string Kept = "summaryChoices";

    /// <param name="period">"2026-11", or "2026".</param>
    public static SummaryAnswer Answer(Workspace data, string period)
    {
        var (month, isYear) = Read(period);
        var choices = Choices(data);
        var sharing = data.Sharing;
        var investing = InvestingOf(data, period);
        if (Of(data, period, choices) is not { } shown || Of(data, period, new(null, true, false)) is not { } own)
            return new(period, isYear, data.BaseCurrency, false, choices, data.SharesCosts, sharing.HasRatio, null, false, null, false, null, null, 0, 0, 0, 0, "0.00", "0.00", "0.00", "0.00", null, null, null, null, null, [], OwedToday(data), 0, "0.00", null, [],
                "0.00", "0.00", "0.00", [], new([], 0, []), new([], []), null, [], investing);

        var all = shown.SpendingByCategory;
        var hasEvents = shown.EventIds.Count > 0;
        choices = choices with { LeaveOutEvents = choices.LeaveOutEvents && hasEvents };
        var last = shown.Covers[^1];
        var isSoFar = last.CompareTo(data.Months[0]) == 0 && (isYear && last.Month < 12 || !MonthSentences.IsComplete(data, last));
        var rows = data.Rows.Where(r => shown.Covers.Contains(r.Month)).ToList();
        var (first, end) = (new DateOnly(month.Year, isYear ? 1 : month.Month, 1), StatementCoverage.LastDay(last));
        var before = Before(data, shown, choices);
        // With payments missing in either, a difference would say nothing.
        var isKnown = !isSoFar && before is not null && shown.Covers.Concat(before.Covers).All(m => MonthSentences.IsComplete(data, m));
        // At another ratio the user's share goes up or down while things cost the same.
        var isAlike = isKnown && !(choices.Mine && sharing.Kinds.Any(k => k.Between(new DateOnly(before!.Month.Year, before.Month.Month, 1), end).Count > 1));
        var outside = InvestingProgress.OutsideIn(data, shown);
        var hasOther = sharing.HasRatio && choices.Tag != Tags.Private;
        var other = hasOther ? Of(data, period, choices with { Mine = !choices.Mine })!.SpendingByCategory.Total : 0;
        List<SummaryCheck> checks = [new("otherCurrency", shown.OtherCurrency.Count), new("cardTwice", shown.CardCountedTwice.Count), new("noTag", data.SharesCosts ? shown.UntaggedSpending.Count : 0), new("oneSided", shown.OneSidedTransfers.Count)];
        return new(period, isYear, shown.Currency, true, choices, data.SharesCosts, sharing.HasRatio, OneRatio(data, all.Parts, first, end), hasEvents,
            ForPartnerAlone(all.Parts),
            isSoFar, rows.Count == 0 ? null : TransactionsPage.Day(rows.Min(r => r.Tx.Date)), rows.Count == 0 ? null : TransactionsPage.Day(rows.Max(r => r.Tx.Date)),
            rows.Count(r => !r.IsTransfer), TransferSides.Once(rows.Where(r => r.IsTransfer)).Count, shown.Added.Count, shown.Covers.Count, Text(own.Income), Text(-all.Total), Text(own.Invested + outside), Text(own.Net),
            before is null ? null : isYear ? $"{month.Year - 1}" : TransactionsPage.Key(month.Add(-1)), isKnown ? Text(before!.Income) : null, isAlike ? Text(-before!.SpendingByCategory.Total) : null,
            hasOther && other != all.Total ? Text(other) : null, outside == 0 ? null : Text(outside),
            [.. shown.Events.Events.Select(e => new EventAmount(e.EventId, data.Events.Find(e.EventId)?.Name ?? "", Text(e.Amount)))], OwedToday(data), shown.Uncategorized.Count, Text(shown.UncategorizedAmount), shown.Uncategorized.Count == 0 ? null : TransactionsPage.Key(shown.Uncategorized.Max(r => r.Month)), [.. checks.Where(c => c.Count > 0)],
            Text(all.Shared), Text(all.Private), Text(all.Untagged), Lines(data, all), Calendar(data, shown), Flow(data, period, choices), isYear ? null : Facts(data, month, choices), InOut(data, month, isYear), investing);
    }

    /// <summary>The user's share, where one is all there is to say.</summary>
    internal static string? OneRatio(Workspace data, IEnumerable<LedgerPart> parts, DateOnly first, DateOnly last)
    {
        var used = parts.Select(p => p.KindId).OfType<string>().ToHashSet();
        return data.Sharing.Kinds.Where(k => used.Contains(k.Id)).SelectMany(k => k.Between(first, last)).Select(s => s.Mine).Distinct().ToList() is [var only] ? $"{only}" : null;
    }

    internal static string? ForPartnerAlone(IEnumerable<LedgerPart> parts) => Wholes(parts.Where(p => p.KindId == Sharing.ForPartner)) is not 0 and var amount ? Text(amount) : null;

    public static SummaryChoices Choices(Workspace data)
    {
        var kept = data.GetLocal(Kept)?.Split(' ');
        var tag = kept?[0] is Tags.Shared or Tags.Private && data.SharesCosts ? kept[0] : null;
        return new(tag, kept is [_, "mine", ..] && data.Sharing.HasRatio && tag != Tags.Private, kept is [_, _, "without", ..], kept is [_, _, _, var view] ? view : "table");
    }

    public static void Keep(Workspace data, SummaryChoices choices) => data.SetLocal(Kept, $"{choices.Tag ?? "all"} {(choices.Mine ? "mine" : "whole")} {(choices.LeaveOutEvents ? "without" : "with")} {choices.View ?? "table"}");

    /// <param name="what">
    /// "income", "spending", "invested", "uncategorized", "category Id", "account Name", "partner", "day 2026-11-14", "event Id", "regular RowId", or the kind of a <see cref="SummaryCheck"/>.
    /// </param>
    /// <param name="isFact">What a fact is about: at whole cost and of all spending, whatever the page shows.</param>
    public static SummaryPayments Payments(Workspace data, string period, string what, bool isFact = false)
    {
        var choices = isFact ? new SummaryChoices(null, false, false) : Choices(data);
        var shown = Of(data, period, choices) ?? throw new RefusedException("There is nothing in this month any more.");
        var (kind, id) = what.Split(' ', 2) is [var k, var i] ? (k, i) : (what, "");
        var spending = shown.SpendingByCategory.Parts;
        var (name, parts) = kind switch
        {
            "income" => ("", Of(data, period, new(null, true, false))!.Behind(CategoryTree.Income)),
            "invested" => ("", Of(data, period, new(null, true, false))!.Behind(CategoryTree.Investments)),
            "spending" => ("", spending),
            "uncategorized" => ("", [.. shown.Uncategorized.SelectMany(r => r.Parts).Where(p => p.CategoryId is null)]),
            "category" => (data.Tree.Find(id)?.Name ?? "", [.. spending.Where(p => p.CategoryId == id || data.Tree.LeavesUnder(id).Any(l => l.Id == p.CategoryId))]),
            "account" => (id, [.. spending.Where(p => HistoryPage.IsOf(data, p, what))]),
            "partner" => ("", [.. spending.Where(p => HistoryPage.IsOf(data, p, what))]),
            "day" => (id, [.. spending.Where(p => TransactionsPage.Day(p.Row.Tx.Date) == id)]),
            "event" => (data.Events.Find(id)?.Name ?? "", [.. spending.Where(p => p.EventId == id)]),
            "regular" => data.Repeats.All.FirstOrDefault(r => r.Paid.Any(d => d.Rows.Any(row => row.Id == id))) is { } regular
                ? (regular.Merchant, regular.Paid.SelectMany(d => d.Rows).SelectMany(r => r.Parts).ToList()) : ("", (IReadOnlyList<LedgerPart>)[]),
            _ => ("", PartsOf(kind switch
            {
                "otherCurrency" => shown.OtherCurrency, "cardTwice" => shown.CardCountedTwice, "noTag" => shown.UntaggedSpending, "oneSided" => shown.OneSidedTransfers, _ => throw new ArgumentException($"Nobody knows '{what}'."),
            })),
        };
        var isMine = choices.Mine && kind is not ("income" or "invested");
        var sum = parts.Sum(p => isMine ? p.Amount : p.Whole);
        var currencies = parts.Select(p => p.Currency).Distinct().ToList();
        return new(kind, name, currencies.Count > 1 ? null : Text(sum), currencies is [var only] ? only : shown.Currency, [.. parts.GroupBy(p => p.Row.Id).Select(g => Payment(data, [.. g], isMine)).OrderByDescending(p => p.Date, StringComparer.Ordinal)]);

        static List<LedgerPart> PartsOf(IEnumerable<LedgerRow> rows) => rows.SelectMany(r => r.Parts).ToList();
    }

    /// <returns>Where the workbook is.</returns>
    public static string Export(Workspace data, ExportWish wish, string folder)
    {
        if (data.Tree.NameCollision is { } collision)
            throw new RefusedException($"Two categories have the same name: {collision}. Rename one, then export again.");
        var period = new Period(Day(wish.From), Day(wish.To));
        if (period.Last < period.First)
            throw new RefusedException("The first date has to come before the last.");
        var chosen = data.RowsAs(wish.Mine).Where(r => period.Contains(r.Tx.Date)).ToList();
        if (chosen.Count == 0)
            throw new RefusedException("There are no payments on these dates.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, MonthExport.FileName(period));
        MonthExport.Write(path, chosen, data.Tree, period, data.Events, data.Sharing, wish.Mine, data.BaseCurrency, data.NotesOf(chosen));
        return path;
    }

    internal static SummaryPayment Payment(Workspace data, List<LedgerPart> parts, bool isMine)
    {
        var (row, whole, mine) = (parts[0].Row, parts.Sum(p => p.Whole), parts.Sum(p => p.Amount));
        var categories = parts.Select(p => p.CategoryId).OfType<string>().Distinct().ToList();
        return new(row.Id, row.Tx.Description, categories is [var only] ? data.Tree.PathInSection(only) : string.Join(", ", categories.Select(c => data.Tree.Find(c)?.Name)), Text(whole), parts[0].Currency, TransactionsPage.Day(row.Tx.Date),
            row.Added is not null, isMine && mine != whole ? Text(Math.Abs(mine)) : null);
    }

    internal static MonthSummary? Of(Workspace data, string period, SummaryChoices choices)
    {
        var (month, isYear) = Read(period);
        return isYear ? MonthSummary.ForYear(data, month.Year, choices.Tag, choices.LeaveOutEvents, choices.Mine)
            : data.Months.Contains(month) ? MonthSummary.For(data, month, choices.Tag, choices.LeaveOutEvents, choices.Mine) : null;
    }

    // Of a year only the months that this one has, and only when all of them are known.
    private static MonthSummary? Before(Workspace data, MonthSummary shown, SummaryChoices choices)
    {
        if (!shown.IsYear)
            return data.Months.Contains(shown.Month.Add(-1)) ? MonthSummary.For(data, shown.Month.Add(-1), choices.Tag, choices.LeaveOutEvents, choices.Mine) : null;
        var months = shown.Covers.Select(m => m.Add(-12)).ToList();
        return months.All(data.Months.Contains) ? MonthSummary.ForYear(data, shown.Month.Year - 1, choices.Tag, choices.LeaveOutEvents, choices.Mine, [.. months.Select(m => m.Month)]) : null;
    }

    private static string? OwedToday(Workspace data) => Owed.For(data) is { } owed ? Text(owed.Total) : null;

    internal static List<SummaryLine> Lines(Workspace data, SpendingLine all)
    {
        var most = all.Children.Select(c => c.Total).DefaultIfEmpty(0).Max();
        SummaryLine Line(SpendingLine line) => new(line.Id, line.Name, TransactionsPage.IconName(CategoryIcons.Of(data.Tree, line.Id)), Text(line.Total), all.Total > 0 && line.Total > 0 ? (int)Math.Round(100 * line.Total / all.Total) : 0,
            Share(line.Total, most), Share(Math.Max(0, Math.Min(line.Shared, line.Total)), most), line.Parts.Select(p => p.Row.Id).Distinct().Count(), [.. line.Children.Select(Line)]);
        return [.. all.Children.Select(Line)];
    }

    internal static double Share(decimal amount, decimal of) => of <= 0 ? 0 : (double)Math.Clamp(amount / of, 0, 1);

    private static SummaryCalendar Calendar(Workspace data, MonthSummary shown)
    {
        if (!shown.IsYear)
        {
            var month = MonthCalendar.For(data, shown);
            return new([.. month.Limits.Select(Text)], month.Before, [.. month.Days.Select(d => new CalendarCell(TransactionsPage.Day(d.Date), Text(d.Spent), d.Level, d.IsShown))]);
        }
        var spent = shown.SpendingByCategory.Parts.ToLookup(p => p.Row.Month, p => -p.Amount);
        var limits = Limits(shown.Covers.Average(m => spent[m].Sum()));
        return new([.. limits.Select(Text)], 0, [.. Enumerable.Range(1, 12).Select(m => new YearMonth(shown.Month.Year, m)).Select(m => (Month: m, Spent: spent[m].Sum()))
            .Select(m => new CalendarCell(TransactionsPage.Key(m.Month), Text(m.Spent), m.Spent <= 0 ? 0 : 1 + limits.Count(l => m.Spent > l), shown.Covers.Contains(m.Month)))]);
    }

    // Months are much alike, so quarters of them would shade the smallest differences: half of an average month, three quarters and a tenth more, in round amounts.
    private static decimal[] Limits(decimal average)
    {
        var size = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)Math.Max(average, 8) / 8)));
        var step = new[] { 1m, 2.5m, 5m, 10m }.MinBy(s => Math.Abs(s * size - average / 8)) * size;
        return [.. new[] { 0.5m, 0.75m, 1.1m }.Select((part, i) => step * Math.Max(i + 1, Math.Round(part * average / step, MidpointRounding.AwayFromZero)))];
    }

    private static SummaryFlow Flow(Workspace data, string period, SummaryChoices choices)
    {
        // Everything is worked out at whole cost and at the user's share; the difference is the partner's part.
        var (whole, mine) = (Of(data, period, choices with { Mine = false })!, Of(data, period, choices with { Mine = true })!);
        var hasPartner = data.Sharing.HasRatio && !choices.Mine && choices.Tag != Tags.Private;
        var own = mine.SpendingByCategory.Children.ToDictionary(c => c.Id);
        List<(string Kind, string? Id, string Name, bool IsShared, decimal Total, decimal Mine)> costs = [.. whole.SpendingByCategory.Children.Select(c => ("category", (string?)c.Id, c.Name, c.Shared > c.Private, c.Total, own.GetValueOrDefault(c.Id)?.Total ?? 0))];
        var full = Of(data, period, new(null, true, false))!;
        if (choices is { Tag: null, LeaveOutEvents: true } && whole.AllEvents.Total != 0)
            costs.Add(("events", null, "", false, whole.AllEvents.Total, mine.AllEvents.Total));
        if (!hasPartner)
            costs = [.. costs.Select(c => c with { Total = c.Mine })];
        costs = [.. costs.OrderBy(c => c.Kind == "events").ThenByDescending(c => c.Total)];

        var partner = costs.Sum(c => c.Total - c.Mine);
        // What came back is worth as much as money that came in. The partner's part of it is taken off theirs.
        var refunds = -costs.Where(c => c.Total < 0).Sum(c => c.Total) + Math.Min(0, partner);
        partner = Math.Max(0, partner);
        List<(string Kind, decimal Amount)> sources, targets;
        if (choices.Tag is null)
        {
            sources = [("partner", partner), ("income", full.Income), ("refunds", refunds), ("investments", full.Investments), ("earlier", -full.Net)];
            targets = [("invested", full.Invested), ("left", full.Net), ("returned", -full.Income)];
        }
        else
        {
            (sources, targets) = ([("partner", partner), ("you", costs.Sum(c => c.Mine)), ("refunds", refunds)], []);
        }
        (sources, costs) = ([.. sources.Where(s => s.Amount > 0)], [.. costs.Where(c => c.Total > 0)]);
        if (costs.Count == 0)
            return new([], []);
        var theirs = costs.Sum(c => Math.Max(0, c.Total - c.Mine));
        var others = sources.Where(s => s.Kind != "partner").Sum(s => s.Amount);
        List<double> Bands(decimal total, decimal part)
        {
            var fromPartner = theirs == 0 ? 0 : Math.Max(0, part) * partner / theirs;
            return [.. sources.Select(s => (double)(s.Kind == "partner" ? fromPartner : others == 0 ? 0 : (total - fromPartner) * s.Amount / others))];
        }
        return new([.. sources.Select(s => new FlowEnd(s.Kind, null, "", Text(s.Amount), false, []))],
            [.. costs.Select(c => new FlowEnd(c.Kind, c.Id, c.Name, Text(c.Total), c.IsShared, Bands(c.Total, c.Total - c.Mine))), .. targets.Where(t => t.Amount > 0).Select(t => new FlowEnd(t.Kind, null, "", Text(t.Amount), false, Bands(t.Amount, 0)))]);
    }

    private static SummaryFacts Facts(Workspace data, YearMonth month, SummaryChoices choices)
    {
        var said = MonthSentences.For(data, month);
        // The largest difference in euros first: "278% above" can be about very little money.
        var facts = said.Sentences.Select(s => s switch
        {
            AverageSentence a => (By: Math.Abs(a.Spent - a.Average), Fact: new SummaryFact("average", a.Name, Text(a.Spent), Text(a.Average), (int)Math.Round(100 * (a.Spent - a.Average) / a.Average), null, 0, $"category {a.CategoryId}")),
            ExtremeSentence x => (0, new(x.IsLowest ? "lowest" : "highest", x.Name, Text(x.Spent), null, 0, x.Since is { } since ? TransactionsPage.Key(since) : null, x.Months, $"category {x.CategoryId}")),
            NewSentence n => (n.Payment.Amount, new("new", n.Payment.Merchant, Text(n.Payment.Amount), null, 0, TransactionsPage.Day(n.Payment.Since), 0, Regular(n.Payment))),
            PriceSentence p => (Math.Abs(p.Change.To - p.Change.From), new("price", p.Payment.Merchant, Text(p.Change.To), Text(p.Change.From), 0,
                TransactionsPage.Key(YearMonth.Of(p.Payment.Paid.TakeWhile(d => d.Date < p.Change.Since).Last().Date)), 0, Regular(p.Payment))),
            MissingSentence m => (m.Payment.Amount, new("missing", m.Payment.Merchant, Text(m.Payment.Amount), null, 0, TransactionsPage.Day(m.Date), 0, Regular(m.Payment))),
            ExpectedSentence e => (0, new("expected", e.Payments is [var only] ? only.Payment.Merchant : "", Text(e.Out > 0 ? e.Out : e.In), null, 0, TransactionsPage.Day(e.Payments[0].Date), e.Payments.Count, null)),
            _ => throw new InvalidOperationException(s.GetType().Name),
        }).OrderByDescending(f => f.By).Select(f => f.Fact).ToList();
        return new(facts, choices.Mine && data.Sharing.HasRatio, said.IsWaiting, [.. said.Behind.Select(b => new AccountEnd(b.Account, TransactionsPage.Day(b.End)))]);

        static string Regular(RepeatPayment payment) => $"regular {payment.Latest.Rows[0].Id}";
    }

    private static List<InOutMonth> InOut(Workspace data, YearMonth month, bool isYear)
    {
        var months = isYear ? MonthSummary.ForYear(data, month.Year) is { } year ? MonthsInOut.ForYear(year) : null : MonthsInOut.For(data, month);
        return [.. (months?.Months ?? []).Select(m => new InOutMonth(TransactionsPage.Key(m.Month), Text(m.Income), Text(m.Spent + m.Invested), m.HasData))];
    }

    private static SummaryInvesting InvestingOf(Workspace data, string period)
    {
        if (Of(data, period, new(null, true, false)) is not { } own)
            return new(null, null, "0.00", 0, "0.00", "");
        var progress = InvestingProgress.For(data, own);
        var since = progress.Months.FirstOrDefault(m => m.Invested is not null, progress.Months[^1]).Month;
        return new(progress.Goal is { } goal ? Text(goal) : null, progress.Set?.Percent, Text(progress.Missing), (double)progress.Reached, Text(progress.Total), TransactionsPage.Key(since));
    }

    private static decimal Wholes(IEnumerable<LedgerPart> parts) => -parts.Sum(p => p.Whole);
    internal static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Text(decimal amount) => TransactionsPage.Amount(amount);

    internal static (YearMonth Month, bool IsYear) Read(string period) =>
        (new(int.Parse(period[..4], CultureInfo.InvariantCulture), period.Length == 4 ? 1 : int.Parse(period[5..], CultureInfo.InvariantCulture)), period.Length == 4);
}
