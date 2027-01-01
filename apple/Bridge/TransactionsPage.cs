using System.Globalization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

public sealed record ShownAt(string Id, string Month, string Tab);

/// <summary>What the page shows of a month or a year: its tab, and whether only what waits for the user.</summary>
/// <param name="Month">0 for the whole year.</param>
/// <param name="Tab"><see cref="TransactionsPage.Money"/> or <see cref="TransactionsPage.Transfers"/>.</param>
/// <param name="GroupBy">A <see cref="FinanceTracker.Ledger.GroupBy"/> in small letters, or null for the days.</param>
/// <param name="Category">Only payments in it: the id of a section, a category or a subcategory.</param>
/// <param name="Tag">Only payments with it: the id of a <see cref="TagChoice"/>.</param>
public sealed record TransactionsQuery(int Year, int Month, string Tab, bool OnlyReview, string? GroupBy = null, string? Category = null, string? Tag = null);

/// <summary>The whole page. The screen draws it and works nothing out itself, so what is counted is tested here.</summary>
/// <param name="Transactions">In both tabs, a transfer with two sides once.</param>
/// <param name="LastDay">Of the payments of that time, or null when there are none.</param>
/// <param name="ToReview">Suggested and for the user to decide in this tab: the number on "Needs review".</param>
/// <param name="PossibleTransfers">Named on their own, as they are asked about.</param>
/// <param name="ToConfirm">The rows that the main button settles: suggestions it confirms, and what is done.</param>
public sealed record TransactionsAnswer(int Transactions, string? LastDay, int ToReview, int Done, int Suggested, int ToDecide, int PossibleTransfers, IReadOnlyList<string> ToConfirm, IReadOnlyList<DayOfPayments> Days);

/// <param name="Title">Of a group that is no day, which has no date.</param>
public sealed record DayOfPayments(string Date, IReadOnlyList<PaymentRow> Rows, string? Title = null);

/// <param name="Asks">What the row asks: <c>category</c>, <c>transfer</c>, <c>payingBack</c>, or null for nothing.</param>
/// <param name="How">How it was sorted, where that helps: <c>suggested</c>, <c>you</c> or <c>confirmed</c>.</param>
/// <param name="Strength">Of a suggestion, 1 to 3.</param>
/// <param name="PartnerPart">What the partner owes of it, or null.</param>
/// <param name="Whole">All of a split payment where the list shows only some of its lines, as <paramref name="Amount"/> and <paramref name="PartnerPart"/> are about those. Otherwise null.</param>
/// <param name="WholePartnerPart">What the partner owes of all of it then.</param>
/// <param name="Repeats">"yes" for a regular payment, "can" where the user can say that it is one.</param>
/// <param name="ToAccount">For a transfer whose two sides are known, where the money arrived.</param>
public sealed record PaymentRow(string Id, string Date, string Title, string Second, string Amount, string Currency, string Group, string Category, string? CategoryId, string Icon, string? Tag, string? TagName,
    bool HasTag, string? How, int Strength, string? Event, string Account, string? ToAccount, string? PartnerPart, string? Asks, int Lines, bool IsPayingBack, bool IsByHand, string Why, IReadOnlyList<CategoryChoice> Guesses, string? Repeats = null, string? Whole = null, string? WholePartnerPart = null);

/// <param name="Icon">The name of a drawing in <see cref="CategoryIcons.Library"/>, or an emoji.</param>
/// <param name="FullPath">With the section too, which is what it is found by.</param>
public sealed record CategoryChoice(string Id, string Group, string Name, string Icon, string FullPath, int Strength = 0);

public sealed record CategoryGroup(string Id, string Name, string Section, string Icon, IReadOnlyList<CategoryChoice> Categories);

/// <param name="Groups">The section that fits the payment first.</param>
public sealed record CategoriesAnswer(IReadOnlyList<CategoryChoice> Guesses, IReadOnlyList<CategoryChoice> Recent, IReadOnlyList<CategoryGroup> Groups);

/// <param name="Id">What <c>setTag</c> takes.</param>
public sealed record TagChoice(string Id, string Name, string Kind);

/// <param name="Months">With statements, the oldest first, as "2026-12".</param>
/// <param name="Undo">What Undo would take back, or null.</param>
public sealed record AppState(IReadOnlyList<string> Months, string? Undo, string? Partner, IReadOnlyList<TagChoice> Tags, int ToReview, IReadOnlyList<EventChoice> Events);

public sealed record EventChoice(string Id, string Name);

/// <summary>
/// The Transactions page, by the same rules as the Windows app: which rows wait, what the main button confirms, and that finished rows stay in the
/// list until then.
/// </summary>
public static class TransactionsPage
{
    public const string Money = "money", Transfers = "transfers";

    public static AppState State(Workspace data, string period)
    {
        var sharing = data.Sharing;
        IReadOnlyList<TagChoice> tags = !data.SharesCosts ? [] : [.. sharing.HasKinds ? sharing.Kinds.Select(k => new TagChoice(k.Id, k.Name, "shared")) : [new(Tags.Shared, Tags.Shared, "shared")], new(Tags.Private, Tags.Private, "private"),
            .. sharing.Choices.Where(k => k.Id == Sharing.ForPartner).Select(k => new TagChoice(k.Id, k.Name, "partner"))];
        return new([.. data.Months.Reverse().Select(Key)], data.LastChange is { } last ? last.Text ?? "" : null, sharing.Kinds.Count > 0 ? sharing.Partner != "" ? sharing.Partner : "Partner" : null, tags,
            InTab(data, int.Parse(period.AsSpan(0, 4), CultureInfo.InvariantCulture), period.Length > 4 ? int.Parse(period.AsSpan(5), CultureInfo.InvariantCulture) : 0, Money).Count(r => Waits(data, r)), [.. data.Events.All.Select(e => new EventChoice(e.Id, e.Name))]);
    }

    public static TransactionsAnswer Answer(Workspace data, TransactionsQuery query)
    {
        var isTransfers = query.Tab == Transfers;
        var tab = InTab(data, query.Year, query.Month, query.Tab);
        // What waits is kept in the list once it is filed, until the main button.
        data.KeepInReview(tab.Where(r => IsOpen(data, r)).Select(r => r.Id));
        var filter = new RowFilter(query.Category, query.Tag is null or Tags.Private or Tags.Shared ? query.Tag : RowFilter.OfKind(query.Tag));
        // With one kind of shared, "Shared" doesn't include what is for the partner alone, as the rows say something else.
        if (query.Tag == Tags.Shared && data.Sharing.Usual is { } usual)
            filter = filter with { Tag = RowFilter.OfKind(usual.Id) };
        tab = tab.Where(r => filter.Has(r, data.Tree)).ToList();
        var listed = query.OnlyReview ? tab.Where(r => Waits(data, r) || data.InReview.Contains(r.Id)).ToList() : tab;
        var guesses = isTransfers ? [] : listed.Where(r => r.IsGuessToAccept && !data.AsksPayingBack(r)).ToList();
        var open = listed.Where(r => IsOpen(data, r)).ToList();
        var done = listed.Where(r => !IsOpen(data, r) && !r.IsGuessToAccept && data.InReview.Contains(r.Id)).ToList();
        var transfers = open.Count(IsPossibleTransfer);
        var history = new HistorySuggester(data.Tree, data.Rows);
        var all = data.Rows.Where(r => IsIn(r, query.Year, query.Month)).ToList();
        return new(TransferSides.Once(all).Count, all.Count == 0 ? null : Day(all.Max(r => r.Tx.Date)), tab.Count(r => Waits(data, r) && !IsPossibleTransfer(r)), done.Count, guesses.Count,
            open.Count(r => !guesses.Contains(r)) - transfers, transfers, [.. done.Concat(guesses).Select(r => r.Id)],
            Enum.TryParse<GroupBy>(query.GroupBy, true, out var by) && by != GroupBy.None
                ? [.. RowGroups.Of(listed, by, data.Tree, data.Sharing).Select(g => new DayOfPayments("", [.. g.Rows.Select(r => Row(data, r, history, filter))], TitleOf(data, by, g.Key, g.Rows[0])))]
                : [.. listed.GroupBy(r => r.Tx.Date).OrderByDescending(g => g.Key).Select(g => new DayOfPayments(Day(g.Key), [.. g.Select(r => Row(data, r, history, filter))]))]);
    }

    /// <summary>Where the page has a payment: its month and tab. Of a transfer within a month only the side that the money left is listed.</summary>
    public static ShownAt WhereIs(Workspace data, string rowId)
    {
        var row = data.Rows.FirstOrDefault(r => r.Id == rowId) ?? throw new RefusedException("This payment isn’t there any more.");
        if (row is { IsTransfer: true, Tx.Amount: > 0, OtherSide: { } other } && YearMonth.Of(other.Tx.Date) == YearMonth.Of(row.Tx.Date))
            row = data.Rows.First(r => r.Id == other.Id);
        return new(row.Id, Key(YearMonth.Of(row.Tx.Date)), row.IsTransfer ? Transfers : Money);
    }

    public static CategoriesAnswer Categories(Workspace data, string? rowId)
    {
        var tree = data.Tree;
        var row = rowId is null ? null : data.Rows.FirstOrDefault(r => r.Id == rowId);
        var guesses = row is null ? [] : Offered(data, row, new HistorySuggester(tree, data.Rows));
        var recent = data.Rows.Where(r => r is { IsUserCategory: true, IsKept: false, CategoryId: not null }).OrderByDescending(r => r.DecidedAt, StringComparer.Ordinal).Select(r => r.CategoryId!).Distinct()
            .Where(id => tree.Leaf(id) is not null && guesses.All(g => g.Id != id)).Take(3).Select(id => Choice(tree, id)).ToList();
        string[] sections = row?.Tx.Amount > 0 ? [CategoryTree.Income, CategoryTree.Spending, CategoryTree.Investments, CategoryTree.Transfers] : [CategoryTree.Spending, CategoryTree.Income, CategoryTree.Investments, CategoryTree.Transfers];
        return new(guesses, recent, [.. sections.SelectMany(s => tree.Children(s).Select(g => new CategoryGroup(g.Id, g.Name, tree.Find(s)!.Name, IconName(CategoryIcons.Of(tree, g.Id)),
            [.. (tree.Children(g.Id).Any() ? tree.Children(g.Id) : [g]).Select(l => Choice(tree, l.Id))])))]);
    }

    /// <summary>The user is done with the list as it is shown.</summary>
    public static void Confirm(Workspace data, IReadOnlyCollection<string> rowIds)
    {
        var suggested = data.Rows.Count(r => rowIds.Contains(r.Id) && r.IsGuessToAccept);
        data.Describe(data.AcceptReview(rowIds), suggested == 0 ? $"{Count(rowIds.Count, "transaction")} reviewed" : $"{Count(suggested, "suggestion")} confirmed");
    }

    private static string TitleOf(Workspace data, GroupBy by, string key, LedgerRow first) =>
        by == GroupBy.Merchant ? first.Tx.Description
        : by == GroupBy.Account ? first.Tx.Account
        : key switch
        {
            RowGroups.Open => by == GroupBy.Category ? "No category yet" : "No tag yet",
            RowGroups.Split => "Split",
            RowGroups.PaysBack => "Paying back",
            RowGroups.Transfers => "Transfers",
            RowGroups.Invested => "Investments",
            RowGroups.SharedIncome => "Shared income",
            _ => by == GroupBy.Category ? data.Tree.PathInSection(key) : RowGroups.KindOf(key) is { } kind ? data.Sharing.Find(kind)?.Name ?? Tags.Shared : key,
        };

    public static void SetCategory(Workspace data, string rowId, string categoryId)
    {
        var row = data.Rows.First(r => r.Id == rowId);
        // Both sides of a transfer, as one alone would leave the other open. Any other category is about the side it was chosen for.
        string[] ids = row.OtherSide is { } other && data.Tree.SectionOf(categoryId) == CategoryTree.Transfers ? [rowId, other.Id] : [rowId];
        data.Describe(data.SetCategory(ids, categoryId), $"{row.Tx.Description} filed as {data.Tree.Path(categoryId)}");
    }

    /// <param name="tag">The id of a <see cref="TagChoice"/>.</param>
    public static void SetTag(Workspace data, string rowId, string tag)
    {
        var (stored, kind) = Stored(tag);
        data.Describe(data.SetTag([rowId], stored, kind), $"{data.Rows.First(r => r.Id == rowId).Tx.Description} tagged {TagName(data, tag)}");
    }

    /// <summary>The answer to "Looks like a transfer".</summary>
    public static void SayTransfer(Workspace data, string rowId, bool isTransfer)
    {
        if (isTransfer)
            SetCategory(data, rowId, CategoryTree.OwnAccounts);
        else
            data.Describe(data.SetNotTransfer(rowId), "Not a transfer");
    }

    /// <summary>The answer to whether the two who share paid each other back.</summary>
    /// <param name="isAlways">From now on money from and to that name is paying back without a question.</param>
    public static void SayPayingBack(Workspace data, string rowId, bool isPayingBack, bool isAlways = false)
    {
        // The first answer says what the partner is called at the bank.
        var name = isPayingBack ? PartnerPage.PayeeOf(data, data.Rows.First(r => r.Id == rowId)) : null;
        data.Describe(data.SetPayingBack([rowId], isPayingBack, name, isAlways), isPayingBack ? "Paying back" : "Not paying back");
    }

    public static void LeaveOut(Workspace data, string rowId)
    {
        var name = data.Rows.First(r => r.Id == rowId).Tx.Description;
        data.Describe(data.SetLeftOut([rowId], true), $"{name} left out");
    }

    /// <summary>What is stored for the id of a <see cref="TagChoice"/>.</summary>
    internal static (string Tag, string? Kind) Stored(string tag) => tag is Tags.Shared or Tags.Private ? (tag, null) : (Tags.Shared, tag);

    /// <summary>The id of a <see cref="TagChoice"/> for what a payment or a line has.</summary>
    internal static string? TagId(Workspace data, string? tag, string? kind) =>
        tag == Tags.Shared && data.Sharing.HasRatio && (kind == Sharing.ForPartner || data.Sharing.HasKinds) ? kind ?? data.Sharing.Usual!.Id : tag;

    internal static string TagName(Workspace data, string tag) => Stored(tag).Kind is { } kind ? data.Sharing.Find(kind)?.Name ?? Tags.Shared : tag;

    private static List<LedgerRow> InTab(Workspace data, int year, int month, string tab)
    {
        var rows = data.Rows.Where(r => IsIn(r, year, month) && r.IsTransfer == (tab == Transfers)).OrderByDescending(r => r.Tx.Date).ThenBy(r => r.Tx.SourceLine).ToList();
        return tab == Transfers ? TransferSides.Once(rows) : rows;
    }

    // Month 0 is the whole year.
    private static bool IsIn(LedgerRow row, int year, int month) => row.Tx.Date.Year == year && (month == 0 || row.Tx.Date.Month == month);

    internal static bool IsOpen(Workspace data, LedgerRow row) => row.NeedsReview || data.AsksPayingBack(row);
    private static bool Waits(Workspace data, LedgerRow row) => IsOpen(data, row) || (row.IsGuessToAccept && data.InReview.Contains(row.Id));
    private static bool IsPossibleTransfer(LedgerRow row) => row.LikelyTransfer is not null && row.NeedsReview;

    private static PaymentRow Row(Workspace data, LedgerRow row, HistorySuggester history, RowFilter filter)
    {
        var (shown, isPart) = (filter.PartsOf(row, data.Tree), filter.PartsOf(row, data.Tree).Count < row.Parts.Count);
        var (tree, sharing, tx) = (data.Tree, data.Sharing, row.Tx);
        var asks = data.AsksPayingBack(row) ? "payingBack" : IsPossibleTransfer(row) ? "transfer" : row is { CategoryId: null, IsSplit: false, IsPayingBack: false } ? "category" : null;
        var kind = row.Parts is [{ KindId: { } id }] ? sharing.Find(id) : null;
        var hasTag = data.SharesCosts && CategoryTree.HasTags(row.SectionId) && !row.IsSplit && !row.IsPayingBack;
        var isOwed = sharing.Start is { } start && tx.Date >= start.From && tx.Currency == start.Currency && !sharing.IsJoint(tx) && row.Parts.Any(p => p.KindId is not null);
        var (group, name) = row.IsPayingBack ? ("", "Paying back") : row.IsSplit ? ("", $"Split into {row.Split.Count}") : row.CategoryId is { } category ? Names(tree, category) : ("", "");
        return new(row.Id, Day(tx.Date), tx.Description, tx.Counterparty == tx.Description ? "" : tx.Counterparty, Amount(isPart ? filter.AmountOf(row, tree) : tx.Amount), tx.Currency, group, name, row.CategoryId,
            row.IsPayingBack || row.IsSplit ? "" : IconName(CategoryIcons.Of(tree, row.CategoryId)), !hasTag ? null : kind is null ? row.Tag : TagId(data, row.Tag, kind.Id),
            !hasTag || row.Tag is null ? null : kind is not null && kind != sharing.Usual ? kind.Name : row.Tag, hasTag,
            row.Source == RowSource.Suggested && !row.IsReviewed ? "suggested" : !data.InReview.Contains(row.Id) ? null : row.IsUserCategory ? "you" : row.IsReviewed ? "confirmed" : null, (int)row.Confidence,
            row.EventIds.Count == 0 ? null : string.Join(", ", row.EventIds.Select(e => data.Events.Find(e)?.Name).OfType<string>()), tx.Account, row.IsTransfer ? row.OtherSide?.Tx.Account : null,
            isOwed && shown.Any(p => p.KindId is not null) ? Amount(shown.Sum(sharing.Owes)) : null, asks, row.Split.Count, row.IsPayingBack, tx.IsByHand, row.LikelyTransfer is { } likely && asks == "transfer" ? likely : row.Reason,
            asks == "category" && row.NeedsReview ? Offered(data, row, history) : [], data.Repeats.Of(row) is { } regular && data.Repeats.All.Contains(regular) ? "yes" : data.Repeats.CanBeMarked(row) ? "can" : null,
            isPart ? Amount(tx.Amount) : null, isPart && isOwed ? Amount(row.Parts.Sum(sharing.Owes)) : null);
    }

    private static List<CategoryChoice> Offered(Workspace data, LedgerRow row, HistorySuggester history) =>
        OfferedCategories.For(row, history, data.Tree, data.Sharing).Select(o => Choice(data.Tree, o.Id) with { Strength = (int)o.Confidence }).ToList();

    internal static CategoryChoice Choice(CategoryTree tree, string id) => Names(tree, id) is var (group, name) ? new(id, group, name, IconName(CategoryIcons.Of(tree, id)), tree.Path(id)) : null!;

    // "Groceries" and "Supermarket". One that only repeats its section isn't said.
    private static (string Group, string Name) Names(CategoryTree tree, string id)
    {
        var path = tree.PathInSection(id).Split(" › ");
        return (string.Join(" › ", path[..^1]), path[^1]);
    }

    private static readonly Dictionary<string, string> IconNames = CategoryIcons.Library.ToDictionary(i => i.Glyph, i => i.Name);
    internal static string IconName(string icon) => IconNames.GetValueOrDefault(icon, icon);

    internal static string Count(int count, string what) => count == 1 ? $"1 {what}" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} {what}s");
    internal static string Key(YearMonth month) => string.Create(CultureInfo.InvariantCulture, $"{month.Year}-{month.Month:00}");
    internal static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    internal static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
