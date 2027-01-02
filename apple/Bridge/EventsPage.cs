using FinanceTracker.Excel;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

public sealed record EventsAnswer(string Currency, bool HasTags, IReadOnlyList<EventLine> Events);

/// <param name="First">Null while it has no payments.</param>
/// <param name="Part">How long its bar is against the longest, 0 to 1. Its shared part is <paramref name="SharedPart"/>.</param>
/// <param name="Others">Payments in a currency that the sum can't have.</param>
public sealed record EventLine(string Id, string Name, int Count, string? First, string? Last, string Total, double Part, double SharedPart, int Others);

/// <param name="Mine">The user's share alone, or null where that is all of it.</param>
/// <param name="Busiest">The month with the most spent.</param>
/// <param name="Untagged">Neither Shared nor Private.</param>
/// <param name="MergeInto">The other events.</param>
public sealed record EventDetail(string Id, string Name, string Currency, bool HasTags, int Count, int Others, string Total, string? Mine, FoundPayment? First, FoundPayment? Last, EventMonthLine? Busiest,
    IReadOnlyList<EventMonthLine> Months, IReadOnlyList<SummaryLine> Categories, string Shared, string Private, string Untagged, int Uncategorized, IReadOnlyList<EventChoice> MergeInto);

/// <param name="Payments">Oldest first. None in a month between two others.</param>
public sealed record EventMonthLine(string Month, string Total, int Count, IReadOnlyList<FoundPayment> Payments);

/// <summary>What the sheet for a new event, or for more payments, asks about.</summary>
/// <param name="Text">Goes over every month. Empty for the payments between the two days.</param>
/// <param name="From">Null for the days that are likeliest.</param>
/// <param name="Event">The event they are added to, or null for a new one.</param>
/// <param name="First">Payments that stay on top.</param>
/// <param name="Chosen">The ticked ones.</param>
public sealed record EventSearch(string Text, string? From, string? To, string? Event, IReadOnlyList<string> First, IReadOnlyList<string> Chosen);

/// <param name="Count">How many fit, also those that aren't sent.</param>
/// <param name="Total">What the ticked ones come to.</param>
public sealed record EventFound(string From, string To, int Count, IReadOnlyList<EventCandidate> Payments, int Chosen, string Total, string Currency, string? FirstDay, string? LastDay, string? NameProblem);

/// <param name="Now">The event it is in already.</param>
public sealed record EventCandidate(FoundPayment Payment, bool IsRegular, string? Now);

/// <summary>Events, one of them, and the sheet that puts payments in one. An event changes no category and no month.</summary>
public static class EventsPage
{
    public const int Most = 100;

    public static EventsAnswer Answer(Workspace data)
    {
        var all = EventSummary.All(data);
        var most = all.Select(e => e.Total).DefaultIfEmpty(0).Max();
        return new(data.BaseCurrency, data.SharesCosts, [.. all.Select(e => new EventLine(e.Event.Id, e.Event.Name, e.Payments.Count, Day(e.First), Day(e.Last), Text(e.Total),
            SummaryPage.Share(e.Total, most), SummaryPage.Share(Math.Clamp(e.Split.Shared, 0, Math.Max(0, e.Total)), most), e.Payments.Count(p => p.Currency != data.BaseCurrency)))]);
    }

    public static EventDetail Details(Workspace data, string id)
    {
        var shown = EventSummary.For(data, id) ?? throw new RefusedException("This event isn’t there any more.");
        var mine = -data.RowsAs(true).SelectMany(r => r.Parts).Where(p => p.EventId == shown.Event.Id && p.Currency == shown.Currency).Sum(p => p.Amount);
        var byMonth = shown.Payments.ToLookup(p => p.Row.Month);
        List<EventMonthLine> months = [.. shown.Months.Select(m => new EventMonthLine(TransactionsPage.Key(m.Month), Text(m.Total), m.Payments, [.. byMonth[m.Month].Select(p => Payment(data, p))]))];
        return new(shown.Event.Id, shown.Event.Name, shown.Currency, data.SharesCosts, shown.Payments.Count, shown.Payments.Count(p => p.Currency != shown.Currency), Text(shown.Total), data.Sharing.HasRatio && mine != shown.Total ? Text(mine) : null,
            shown.Payments.Count == 0 ? null : Payment(data, shown.Payments[0]), shown.Payments.Count == 0 ? null : Payment(data, shown.Payments[^1]),
            shown.Busiest is { } busiest ? months.First(m => m.Month == TransactionsPage.Key(busiest.Month)) with { Payments = [] } : null, months,
            SummaryPage.Lines(data, shown.ByCategory), Text(shown.Split.Shared), Text(shown.Split.Private), Text(shown.Split.Untagged), shown.Payments.Count(p => p.Parts.Any(part => part.CategoryId is null)),
            [.. data.Events.All.Where(e => e.Id != shown.Event.Id).Select(e => new EventChoice(e.Id, e.Name))]);
    }

    // Only what of it is in the event: a split payment can be for two.
    private static FoundPayment Payment(Workspace data, EventPayment payment) =>
        SearchPage.Found(data, payment.Row) with { Amount = Text(payment.Amount), Currency = payment.Currency };

    public static EventFound Find(Workspace data, EventSearch search, string? name = null)
    {
        var existing = search.Event is null ? null : EventSummary.For(data, search.Event);
        var end = data.Rows.Count == 0 ? DateOnly.FromDateTime(DateTime.Today) : data.Rows.Max(r => r.Tx.Date);
        var top = data.Rows.Where(r => search.First.Contains(r.Id) && r.CanBeInEvent).ToList();
        var (first, last) = existing is { First: { } start, Last: { } stop } ? (start, stop) : top.Count > 0 ? (top.Min(r => r.Tx.Date), top.Max(r => r.Tx.Date)) : (end.AddDays(-5), end.AddDays(-3));
        var from = search.From is null ? first.AddDays(-3) : SummaryPage.Day(search.From);
        var to = search.To is null ? last.AddDays(3) is var later && later > end ? end : later : SummaryPage.Day(search.To);
        var words = RowSearch.Words(search.Text);
        // What is in the event already isn't offered again.
        var fits = data.Rows.Where(r => r.CanBeInEvent && (existing is null || r.Parts.Any(p => p.SectionId != CategoryTree.Transfers && p.EventId != existing.Event.Id)));
        fits = words.Length > 0 ? fits.Where(r => RowSearch.HasWords(data, r, words)).OrderByDescending(r => r.Tx.Date) : fits.Where(r => r.Tx.Date >= from && r.Tx.Date <= to).OrderBy(r => r.Tx.Date);
        var found = fits.ToList();
        // They stay where they are looked for, and a search still goes over everything.
        List<LedgerRow> shown = [.. (words.Length > 0 ? top.Where(found.Contains) : top).OrderBy(r => r.Tx.Date), .. found.Where(r => !top.Contains(r))];
        var chosen = EventSummary.Of(data.Rows.Where(r => search.Chosen.Contains(r.Id)).Select(data.Counted), data.Tree, data.BaseCurrency, existing?.Event.Id);
        return new(TransactionsPage.Day(from), TransactionsPage.Day(to), shown.Count, [.. shown.Take(Most).Select(r => new EventCandidate(SearchPage.Found(data, r), data.Repeats.Of(r) is { State: not RepeatState.Ended } regular && data.Repeats.All.Contains(regular), NameOf(data, r)))],
            chosen.Payments.Count, Text(chosen.Total), data.BaseCurrency, Day(chosen.First), Day(chosen.Last), name is null ? null : Problem(data, name));
    }

    private static string? NameOf(Workspace data, LedgerRow row) => row.EventIds.Count == 0 ? null : string.Join(", ", row.EventIds.Select(e => data.Events.Find(e)?.Name).OfType<string>());

    private static string? Problem(Workspace data, string name, string? id = null) => data.Events.NameProblem(name, id)?.Replace('\'', '’');

    /// <summary>Makes a new event of these payments, or adds them to one. A payment that is in another event moves. Returns the event.</summary>
    public static string Save(Workspace data, string? id, string? name, IReadOnlyCollection<string> rowIds)
    {
        var rows = data.Rows.Where(r => rowIds.Contains(r.Id) && r.CanBeInEvent).Select(r => r.Id).ToList();
        if (id is not null)
        {
            var known = data.Events.Find(id) ?? throw new RefusedException("This event isn’t there any more.");
            if (rows.Count > 0)
                data.Describe(data.SetEvent(rows, known.Id), $"{TransactionsPage.Count(rows.Count, "payment")} added to {known.Name}");
            return known.Id;
        }
        if (Problem(data, name ?? "") is { } problem)
            throw new RefusedException(problem);
        data.Gather();
        var (_, made) = data.AddEvent(name!.Trim());
        if (rows.Count > 0)
            data.SetEvent(rows, made);
        if (data.KeepGathered() is { } done)
            data.Describe(done, $"{name.Trim()} made");
        return made;
    }

    public static void Rename(Workspace data, string id, string name)
    {
        var known = data.Events.Find(id) ?? throw new RefusedException("This event isn’t there any more.");
        if (Problem(data, name, known.Id) is { } problem)
            throw new RefusedException(problem);
        if (name.Trim() != known.Name)
            data.Describe(data.RenameEvent(known.Id, name), $"{known.Name} renamed to {name.Trim()}");
    }

    public static void Merge(Workspace data, string id, string into)
    {
        var (known, target) = (data.Events.Find(id), data.Events.Find(into));
        if (known is null || target is null)
            throw new RefusedException("This event isn’t there any more.");
        data.Describe(data.MergeEvent(known.Id, target.Id), $"{known.Name} merged into {target.Name}");
    }

    /// <summary>Its payments stay as they are.</summary>
    public static void Delete(Workspace data, string id)
    {
        if (data.Events.Find(id) is { } known)
            data.Describe(data.DeleteEvent(known.Id), $"{known.Name} deleted");
    }

    public static void TakeOut(Workspace data, string id, IReadOnlyCollection<string> rowIds)
    {
        var known = data.Events.Find(id) ?? throw new RefusedException("This event isn’t there any more.");
        var rows = data.Rows.Where(r => rowIds.Contains(r.Id)).ToList();
        if (rows.Count > 0)
            data.Describe(data.TakeOut(rows.Select(r => r.Id), known.Id), $"{(rows.Count == 1 ? rows[0].Tx.Description : TransactionsPage.Count(rows.Count, "payment"))} taken out of {known.Name}");
    }

    /// <summary>The report with only the event's payments. Returns where it is.</summary>
    public static string Export(Workspace data, string id, bool mine, string folder)
    {
        var shown = EventSummary.For(data, id) ?? throw new RefusedException("This event isn’t there any more.");
        if (data.Tree.NameCollision is { } collision)
            throw new RefusedException($"Two categories have the same name: {collision}. Rename one, then export again.");
        if (shown is not { First: { } first, Last: { } last })
            throw new RefusedException("This event has no payments yet.");
        var rows = data.RowsAs(mine).Where(r => r.EventIds.Contains(shown.Event.Id)).Select(r => r.With(p => p.EventId == shown.Event.Id)).ToList();
        Directory.CreateDirectory(folder);
        var name = string.Concat(shown.Event.Name.Select(c => "/\\:*?\"<>|".Contains(c) || char.IsControl(c) ? '-' : c));
        var path = Path.Combine(folder, $"Offworld Budget {name}.xlsx");
        MonthExport.Write(path, rows, data.Tree, new Period(first, last), data.Events, data.Sharing, mine, data.BaseCurrency, data.NotesOf(rows));
        return path;
    }

    private static string Text(decimal amount) => TransactionsPage.Amount(amount);
    private static string? Day(DateOnly? date) => date is { } day ? TransactionsPage.Day(day) : null;
}
