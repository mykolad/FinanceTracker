using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What of one transaction is in an event: all of it, or some of the lines it is split into.</summary>
public sealed record EventPayment(LedgerRow Row, IReadOnlyList<LedgerPart> Parts)
{
    /// <summary>Negative for money out, like the transaction. In <see cref="Currency"/>.</summary>
    public decimal Amount => Parts.Sum(p => p.Amount);

    /// <summary>What it is counted in: the currency of the totals, or its own when there is no rate for it.</summary>
    public string Currency => Parts[0].Currency;

    /// <summary>The amount as the bank has it.</summary>
    public decimal Original => Parts.Sum(p => p.Original);
    public bool IsConverted => Parts[0].Converted is not null;
    public DateOnly Date => Row.Tx.Date;
}

/// <param name="Total">What it cost, positive. Negative when more came back than went out.</param>
public sealed record EventMonth(YearMonth Month, decimal Total, int Payments);

/// <summary>What an event cost under one category.</summary>
public sealed record EventCategory(string Name, SpendingSplit Split, IReadOnlyList<string> Subcategories);

/// <summary>
/// Everything about an event, worked out from its payments. Money that came in is taken off the total, be it a refund
/// or a friend's share. Another currency can't be added to it without a rate, so those payments are counted apart.
/// </summary>
public sealed class EventSummary
{
    public required LedgerEvent Event { get; init; }
    public required string Currency { get; init; }

    /// <summary>Oldest first, in every currency.</summary>
    public required IReadOnlyList<EventPayment> Payments { get; init; }

    /// <summary>Positive, as what it cost.</summary>
    public decimal Total => Split.Total;
    public required SpendingSplit Split { get; init; }
    public required IReadOnlyList<EventCategory> Categories { get; init; }

    /// <summary>From the first payment's month to the last one's, those without any included.</summary>
    public required IReadOnlyList<EventMonth> Months { get; init; }
    public EventMonth? Busiest => Months.Where(m => m.Payments > 0).MaxBy(m => m.Total);

    public DateOnly? First => Payments.Count == 0 ? null : Payments[0].Date;
    public DateOnly? Last => Payments.Count == 0 ? null : Payments[^1].Date;

    public IReadOnlyList<EventPayment> OtherCurrency => Payments.Where(p => p.Currency != Currency).ToList();

    /// <summary>What no category has been chosen for, and so isn't in its month's spending yet.</summary>
    public decimal Uncategorized => Payments.Where(p => p.Currency == Currency).SelectMany(p => p.Parts).Where(p => p.CategoryId is null).Sum(p => -p.Amount);

    /// <summary>How many days a date is from the event's payments: none inside their span.</summary>
    public int DaysFrom(DateOnly date) => First is not { } first || Last is not { } last ? int.MaxValue
        : date < first ? first.DayNumber - date.DayNumber : date > last ? date.DayNumber - last.DayNumber : 0;

    /// <summary>The events, the one with the latest payment first, after those that have none yet.</summary>
    public static IReadOnlyList<EventSummary> All(Workspace workspace)
    {
        var parts = workspace.CountedRows.SelectMany(r => r.Parts).Where(p => p.EventId is not null).ToLookup(p => p.EventId!);
        return workspace.Events.All.Select(e => For(e, parts[e.Id], workspace.Tree, workspace.BaseCurrency))
            .OrderByDescending(s => s.Payments.Count == 0).ThenByDescending(s => s.Last).ThenByDescending(s => s.Event.CreatedAt, StringComparer.Ordinal).ToList();
    }

    public static EventSummary? For(Workspace workspace, string? eventId) => workspace.Events.Find(eventId) is not { } found ? null
        : For(found, workspace.CountedRows.SelectMany(r => r.Parts).Where(p => p.EventId == found.Id), workspace.Tree, workspace.BaseCurrency);

    /// <summary>What an event with just these rows would be, whichever one they are in now. Transfers can't be in it.</summary>
    /// <param name="rows">As they are counted: <see cref="Workspace.Counted"/>.</param>
    /// <param name="addedTo">An event the rows are added to: lines that are in it already add nothing.</param>
    public static EventSummary Of(IEnumerable<LedgerRow> rows, CategoryTree tree, string currency, string? addedTo = null) =>
        For(new LedgerEvent("", ""), rows.SelectMany(r => r.Parts).Where(p => p.SectionId != CategoryTree.Transfers && (addedTo is null || p.EventId != addedTo)), tree, currency);

    public static EventSummary For(LedgerEvent @event, IEnumerable<LedgerPart> parts, CategoryTree tree, string currency)
    {
        var payments = parts.GroupBy(p => p.Row).Select(g => new EventPayment(g.Key, g.ToList()))
            .OrderBy(p => p.Date).ThenBy(p => p.Row.Tx.Account, StringComparer.Ordinal).ThenBy(p => p.Row.Tx.SourceLine).ToList();
        var counted = payments.Where(p => p.Currency == currency).ToList();
        var countedParts = counted.SelectMany(p => p.Parts).ToList();
        var byMonth = payments.ToLookup(p => p.Row.Month);
        return new EventSummary
        {
            Event = @event,
            Currency = currency,
            Payments = payments,
            Split = SpendingSplit.Of(countedParts),
            Categories = countedParts.GroupBy(p => tree.Leaf(p.CategoryId)?.ParentId).Select(g => new EventCategory(tree.Find(g.Key)?.Name ?? Categorization.Categorizer.UncategorizedCategory,
                    SpendingSplit.Of(g), g.GroupBy(p => p.CategoryId).OrderBy(s => s.Sum(p => p.Amount)).Select(s => tree.Find(s.Key)?.Name).OfType<string>().ToList()))
                .OrderByDescending(c => c.Split.Total).ThenBy(c => c.Name, StringComparer.Ordinal).ToList(),
            Months = payments.Count == 0 ? [] : HistorySummary.MonthsBetween(payments[0].Row.Month, payments[^1].Row.Month)
                .Select(m => new EventMonth(m, -byMonth[m].Where(p => p.Currency == currency).Sum(p => p.Amount), byMonth[m].Count())).ToList(),
        };
    }

    /// <summary>The event whose payments are nearest in time to these, or null when there is none with any.</summary>
    public static EventSummary? Closest(IEnumerable<EventSummary> events, IReadOnlyList<LedgerRow> to)
    {
        if (to.Count == 0)
            return null;
        var dates = to.Select(r => r.Tx.Date).Order().ToList();
        var median = dates[dates.Count / 2];
        return events.Where(e => e.Payments.Count > 0).MinBy(e => e.DaysFrom(median));
    }
}
