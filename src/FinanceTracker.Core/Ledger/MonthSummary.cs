using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>An amount of spending, positive, split by whose it is.</summary>
public sealed record SpendingLine(string Id, string Name, decimal Shared, decimal Private, decimal Untagged,
    IReadOnlyList<SpendingLine> Children, IReadOnlyList<LedgerPart> Parts)
{
    public decimal Total => Shared + Private + Untagged;

    /// <summary>What is shared in full, where <see cref="Shared"/> is only the user's share.</summary>
    public decimal WholeShared => -Parts.Where(p => p.Tag == Tags.Shared).Sum(p => p.Whole);

    /// <summary>What came back from shops, which the amounts here already have taken off.</summary>
    public decimal Refunded => Parts.Where(p => p.Amount > 0).Sum(p => p.Amount);
}

/// <summary>
/// One month's figures, or those of a year's months together. Transfers are left out of everything. So are rows nobody has categorised and
/// rows in another currency that there is no exchange rate for: adding either would make a total that looks
/// right and isn't, so they are counted and shown instead.
/// </summary>
public sealed class MonthSummary
{
    /// <summary>The month, or the first one of a year that has data.</summary>
    public YearMonth Month => Covers[0];

    /// <summary>The months that are added up, oldest first. Those of a year without a statement aren't among them, as each alone has no summary either.</summary>
    public required IReadOnlyList<YearMonth> Covers { get; init; }
    public bool IsYear { get; init; }

    /// <summary>"November 2026" or "2026".</summary>
    public string Label => IsYear ? $"{Month.Year}" : Month.Label;
    public string Name => IsYear ? Label : Month.Name;
    public required string Currency { get; init; }
    public required int Transactions { get; init; }
    public required decimal Income { get; init; }

    /// <summary>Negative, as money out.</summary>
    public required decimal Spending { get; init; }
    public required decimal Investments { get; init; }

    /// <summary>What was put aside, positive. Negative when more was taken out than put in.</summary>
    public decimal Invested => -Investments;
    public decimal Net => Income + Spending + Investments;

    public required SpendingLine SpendingByCategory { get; init; }

    /// <summary>Everything that has a category and counts, whatever the tag, without events where those are left out.</summary>
    public required IReadOnlyList<LedgerPart> Counted { get; init; }

    /// <summary>What a section's figure is made of. For spending that is only what has the tag that was chosen.</summary>
    public IReadOnlyList<LedgerPart> Behind(string sectionId) => sectionId == CategoryTree.Spending ? SpendingByCategory.Parts : Counted.Where(p => p.SectionId == sectionId).ToList();

    /// <summary>How much of the spending shown belongs to events.</summary>
    public EventShare Events => EventShare.Of(SpendingByCategory.Parts);

    /// <summary>What events had of the month's spending, also when that is left out.</summary>
    public required EventShare AllEvents { get; init; }

    /// <summary>Every event with something in the month, also one that only has income there. The ones with the most spending first.</summary>
    public required IReadOnlyList<string> EventIds { get; init; }

    /// <summary>Only the spending tagged so is in <see cref="SpendingByCategory"/>. Income and investing have no tag, so the totals stay those of everything.</summary>
    public required string? Tag { get; init; }
    public required bool IsWithoutEvents { get; init; }

    /// <summary>Shared costs count for the user's share only. Otherwise in full.</summary>
    public bool IsMine { get; init; }

    public required IReadOnlyList<LedgerRow> OneSidedTransfers { get; init; }
    /// <summary>Repayments of a credit card filed as spending although the card's own payments count too.</summary>
    public required IReadOnlyList<LedgerRow> CardCountedTwice { get; init; }
    /// <summary>In another currency and without a rate to convert them at, so in no total.</summary>
    public required IReadOnlyList<LedgerRow> OtherCurrency { get; init; }

    /// <summary>In another currency and counted all the same.</summary>
    public required IReadOnlyList<LedgerRow> Converted { get; init; }
    public required IReadOnlyList<LedgerRow> LostCategory { get; init; }
    /// <summary>What the partner paid and the user typed in. It counts too, and is in no statement.</summary>
    public required IReadOnlyList<LedgerRow> Added { get; init; }
    public required IReadOnlyList<LedgerRow> Uncategorized { get; init; }
    public required decimal UncategorizedAmount { get; init; }
    public required IReadOnlyList<LedgerRow> UntaggedSpending { get; init; }
    public required IReadOnlyList<AcceptedDifferenceIn> AcceptedDifferences { get; init; }

    public static MonthSummary For(Workspace workspace, YearMonth month, string? tag = null, bool leaveOutEvents = false, bool mine = false) =>
        Of(workspace, [month], false, tag, leaveOutEvents, mine);

    /// <summary>All of a year's months that have data, or null where none has.</summary>
    /// <param name="only">Of these months of the year only, such as to compare it with another one that isn't over.</param>
    public static MonthSummary? ForYear(Workspace workspace, int year, string? tag = null, bool leaveOutEvents = false, bool mine = false, IReadOnlyList<int>? only = null) =>
        workspace.Months.Where(m => m.Year == year && (only is null || only.Contains(m.Month))).Order().ToList() is { Count: > 0 } months ? Of(workspace, months, true, tag, leaveOutEvents, mine) : null;

    private static MonthSummary Of(Workspace workspace, IReadOnlyList<YearMonth> months, bool isYear, string? tag, bool leaveOutEvents, bool mine) =>
        For(workspace.RowsAs(mine), workspace.Tree, months, isYear, workspace.BaseCurrency,
            workspace.Imports.Where(i => months.Any(month => string.CompareOrdinal(i.From[..7], month.ToString()) <= 0 && string.CompareOrdinal(i.To[..7], month.ToString()) >= 0))
                .SelectMany(i => i.Differences.Select(d => new AcceptedDifferenceIn(i.FileName, d.Account, d.Currency, d.Amount, d.HasUnreadRows, d.IsUnclear))).ToList(), tag, leaveOutEvents, mine && workspace.Sharing.HasRatio);

    public static MonthSummary For(IEnumerable<LedgerRow> allRows, CategoryTree tree, YearMonth month, string currency,
        IReadOnlyList<AcceptedDifferenceIn>? differences = null, string? tag = null, bool leaveOutEvents = false, bool mine = false) =>
        For(allRows, tree, [month], false, currency, differences, tag, leaveOutEvents, mine);

    private static MonthSummary For(IEnumerable<LedgerRow> allRows, CategoryTree tree, IReadOnlyList<YearMonth> months, bool isYear, string currency,
        IReadOnlyList<AcceptedDifferenceIn>? differences, string? tag, bool leaveOutEvents, bool mine)
    {
        var rows = allRows.Where(r => months.Contains(r.Month)).ToList();
        var counted = rows.Where(r => r.Currency == currency).ToList();
        var all = counted.SelectMany(r => r.Parts).Where(p => p.Currency == currency).ToList();
        var parts = leaveOutEvents ? all.Where(p => p.EventId is null).ToList() : all;
        decimal Section(string id) => parts.Where(p => p.SectionId == id).Sum(p => p.Amount);
        var open = parts.Where(p => p.CategoryId is null).ToList();

        return new MonthSummary
        {
            Covers = months,
            IsYear = isYear,
            Currency = currency,
            Transactions = rows.Count(r => r.Added is null),
            Added = rows.Where(r => r.Added is not null).ToList(),
            Tag = tag,
            IsWithoutEvents = leaveOutEvents,
            IsMine = mine,
            AllEvents = EventShare.Of(all),
            EventIds = EventShare.Of(all).Events.Select(e => e.EventId).Concat(all.Select(p => p.EventId).OfType<string>()).Distinct().ToList(),
            Income = Section(CategoryTree.Income),
            Spending = Section(CategoryTree.Spending),
            Investments = Section(CategoryTree.Investments),
            Counted = parts.Where(p => p.CategoryId is not null).ToList(),
            SpendingByCategory = Line(tree, tree.Find(CategoryTree.Spending)!, parts.Where(p => p.SectionId == CategoryTree.Spending && (tag is null || p.Tag == tag)).ToList()),
            OneSidedTransfers = rows.Where(r => r.IsSideMissing).ToList(),
            CardCountedTwice = counted.Where(r => leaveOutEvents ? r.CountsCardTwiceWithoutEvents : r.CountsCardTwice).ToList(),
            OtherCurrency = rows.Where(r => r.Currency != currency && r.IsInTotals).ToList(),
            // Only those in the totals as they are shown. Income and investing have no tag.
            Converted = rows.Where(r => r.Parts.Any(p => p.Converted is not null && p.CategoryId is not null && !(leaveOutEvents && p.EventId is not null)
                && (tag is null || p.Tag == tag || p.SectionId != CategoryTree.Spending))).ToList(),
            LostCategory = rows.Where(r => r.LostCategory && !r.IsPayingBack).ToList(),
            Uncategorized = open.Select(p => p.Row).Distinct().ToList(),
            UncategorizedAmount = open.Sum(p => Math.Abs(p.Whole)),
            UntaggedSpending = parts.Where(p => p.SectionId == CategoryTree.Spending && p.Tag is null).Select(p => p.Row).Distinct().ToList(),
            AcceptedDifferences = differences ?? [],
        };
    }

    /// <summary>Costs by category, as spending is shown. What has no category yet is a line of its own, at the end.</summary>
    internal static SpendingLine ByCategory(CategoryTree tree, IReadOnlyList<LedgerPart> costs)
    {
        return WithOpen(Line(tree, tree.Find(CategoryTree.Spending)!, costs.Where(p => p.SectionId == CategoryTree.Spending).ToList()), costs);
    }

    /// <summary>The same with the categories of the other sections among them. What came in there takes away from the total.</summary>
    internal static SpendingLine ByCategoryInEverySection(CategoryTree tree, IReadOnlyList<LedgerPart> parts)
    {
        var sections = new[] { CategoryTree.Spending, CategoryTree.Income, CategoryTree.Investments }.Select(id => Line(tree, tree.Find(id)!, parts.Where(p => p.SectionId == id).ToList())).ToList();
        return WithOpen(sections[0] with
        {
            Shared = sections.Sum(s => s.Shared), Private = sections.Sum(s => s.Private), Untagged = sections.Sum(s => s.Untagged),
            Children = sections.SelectMany(s => s.Children).OrderByDescending(c => c.Total).ToList(), Parts = sections.SelectMany(s => s.Parts).ToList(),
        }, parts);
    }

    private static SpendingLine WithOpen(SpendingLine all, IReadOnlyList<LedgerPart> costs)
    {
        if (costs.Where(p => p.SectionId is null).OrderByDescending(p => p.Row.Tx.Date).ToList() is not { Count: > 0 } open)
            return all;
        decimal Sum(string? tag) => -open.Where(p => p.Tag == tag).Sum(p => p.Amount);
        var line = new SpendingLine(RowFilter.None, "No category yet", Sum(Tags.Shared), Sum(Tags.Private), Sum(null), [], open);
        return all with
        {
            Shared = all.Shared + line.Shared, Private = all.Private + line.Private, Untagged = all.Untagged + line.Untagged,
            Parts = [.. all.Parts, .. open], Children = [.. all.Children, line],
        };
    }

    private static SpendingLine Line(CategoryTree tree, CategoryNode node, List<LedgerPart> parts)
    {
        // Spending is shown as a positive amount; a refund takes away from it.
        decimal Sum(string? tag) => -parts.Where(p => p.Tag == tag).Sum(p => p.Amount);
        var children = tree.Children(node.Id)
            .Select(c =>
            {
                var leaves = tree.LeavesUnder(c.Id).Select(l => l.Id).ToHashSet();
                return Line(tree, c, parts.Where(p => leaves.Contains(p.CategoryId!)).ToList());
            })
            .Where(c => c.Parts.Count > 0)
            .OrderByDescending(c => c.Total).ToList();
        return new SpendingLine(node.Id, node.Name, Sum(Tags.Shared), Sum(Tags.Private), Sum(null), children,
            parts.OrderByDescending(p => p.Row.Tx.Date).ToList());
    }
}

/// <summary>A file imported although its balances don't add up.</summary>
public sealed record AcceptedDifferenceIn(string FileName, string Account, string Currency, decimal Amount, bool HasUnreadRows = false, bool IsUnclear = false);
