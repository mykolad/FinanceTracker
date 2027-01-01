using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <param name="GoTo">What isn't a payment and has the words in its name.</param>
/// <param name="Sum">Of the payments in <paramref name="Currency"/>, the others left out.</param>
/// <param name="Others">Payments in other currencies, which the sum has none of.</param>
public sealed record SearchAnswer(IReadOnlyList<FoundPlace> GoTo, int Count, string Sum, string Currency, int Others, IReadOnlyList<FoundPayment> Payments);

/// <param name="Kind"><c>event</c>, <c>category</c>, <c>rule</c> or <c>regular</c>.</param>
/// <param name="Id">Of a regular payment, that of its latest one.</param>
/// <param name="Group">Of a category, what it is in. Of a rule, what it files under.</param>
public sealed record FoundPlace(string Kind, string Id, string Name, string Group, string Icon);

/// <param name="TagName">Null where there is nothing to say.</param>
public sealed record FoundPayment(string Id, string Date, string Title, string Category, string Icon, string? Tag, string? TagName, string Amount, string Currency, bool IsByPartner);

/// <summary>Everything that has the words, of all months.</summary>
public static class SearchPage
{
    /// <summary>So many are sent, unless the user asks for all.</summary>
    public const int First = 60;

    private const int MostPlaces = 6, MostRecent = 6;
    private const string RecentKey = "recentSearches";

    public static SearchAnswer Answer(Workspace data, string text, bool isAll = false)
    {
        var words = RowSearch.Words(text);
        if (words.Length == 0)
            return new([], 0, "0.00", data.BaseCurrency, 0, []);
        // What the partner paid too. Amounts stay what the bank says.
        var rows = data.Rows.Concat(data.RowsAs(false).Where(r => r.Added is not null)).OrderByDescending(r => r.Tx.Date).ToList();
        return Listed(data, rows.Where(r => Has(data, r, words)).ToList(), isAll) with { GoTo = Places(data, words) };
    }

    /// <summary>The payments behind something on another page.</summary>
    /// <param name="what">"category Id", "rule Id", "event Id" or "regular RowId".</param>
    public static SearchAnswer Behind(Workspace data, string what, bool isAll = false)
    {
        var (kind, id) = what.Split(' ', 2) is [var k, var i] ? (k, i) : throw new ArgumentException(what);
        IEnumerable<LedgerRow> rows = kind switch
        {
            "category" => data.RowsUnder(id),
            "rule" => RulesPage.FiledBy(data, id),
            "event" => data.Rows.Where(r => r.EventIds.Contains(id)),
            "regular" => data.Rows.FirstOrDefault(r => r.Id == id) is { } row && data.Repeats.Of(row) is { } run ? run.Rows : [],
            _ => throw new ArgumentException($"Nobody knows '{what}'."),
        };
        // Of a split payment only the lines that are in it.
        var filter = kind switch { "category" => new RowFilter(id), "event" => new RowFilter(EventId: id), _ => RowFilter.Everything };
        return Listed(data, rows.OrderByDescending(r => r.Tx.Date).ToList(), isAll, filter);
    }

    internal static SearchAnswer Listed(Workspace data, IReadOnlyList<LedgerRow> rows, bool isAll, RowFilter? filter = null)
    {
        decimal Of(LedgerRow row) => (filter ?? RowFilter.Everything).AmountOf(row, data.Tree);
        var counted = rows.Where(r => r.Tx.Currency == data.BaseCurrency).ToList();
        return new([], rows.Count, TransactionsPage.Amount(counted.Sum(Of)), data.BaseCurrency, rows.Count - counted.Count, [.. rows.Take(isAll ? int.MaxValue : First).Select(r => Found(data, r) with { Amount = TransactionsPage.Amount(Of(r)) })]);
    }

    internal static FoundPayment Found(Workspace data, LedgerRow row)
    {
        var tag = TagOf(data, row);
        return new(row.Added?.Id ?? row.Id, TransactionsPage.Day(row.Tx.Date), row.Tx.Description, row.IsPayingBack ? "Paying back" : row.IsSplit ? $"Split into {row.Split.Count}" : row.CategoryId is { } id ? data.Tree.PathInSection(id) : "No category yet",
            row.IsPayingBack || row.IsSplit ? "" : TransactionsPage.IconName(CategoryIcons.Of(data.Tree, row.CategoryId)), tag, tag is null ? null : TransactionsPage.TagName(data, tag), TransactionsPage.Amount(row.Tx.Amount), row.Tx.Currency, row.Added is not null);
    }

    public static IReadOnlyList<string> Recent(Workspace data) => data.GetLocal(RecentKey)?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Kept on this device only, the latest first.</summary>
    public static void Keep(Workspace data, string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text != "")
            data.SetLocal(RecentKey, string.Join('\n', Recent(data).Where(r => !r.Equals(text, StringComparison.CurrentCultureIgnoreCase)).Prepend(text).Take(MostRecent)));
    }

    public static void Forget(Workspace data) => data.SetLocal(RecentKey, null);

    private static string? TagOf(Workspace data, LedgerRow row) =>
        !data.SharesCosts || row.IsPayingBack || row.IsSplit || !CategoryTree.HasTags(row.SectionId) ? null : TransactionsPage.TagId(data, row.Tag, row.Parts is [{ KindId: { } kind }] ? kind : null);

    // Core's own search has no words for the tag, nor for who paid.
    private static bool Has(Workspace data, LedgerRow row, string[] words)
    {
        var more = new List<string>();
        // Of a split payment the tag of each line.
        IEnumerable<string?> tags = row.IsSplit && data.SharesCosts ? row.Parts.Where(p => CategoryTree.HasTags(p.SectionId)).Select(p => TransactionsPage.TagId(data, p.Tag, p.KindId)).Distinct() : [TagOf(data, row)];
        more.AddRange(tags.OfType<string>().Select(t => Alike(TransactionsPage.TagName(data, t))));
        if (row.Added is not null)
            more.Add(Alike($"{(data.Sharing.Partner is { Length: > 0 } name ? name : "Partner")} paid"));
        return words.All(w => more.Any(m => m.Contains(w, StringComparison.Ordinal)) || RowSearch.HasWords(data, row, [w]));
    }

    private static string Alike(string text) => string.Join(' ', RowSearch.Words(text));

    private static IReadOnlyList<FoundPlace> Places(Workspace data, string[] words)
    {
        bool Fits(string name) => Alike(name) is var alike && words.All(w => alike.Contains(w, StringComparison.Ordinal));
        var tree = data.Tree;
        var events = data.Events.All.Where(e => Fits(e.Name)).Select(e => new FoundPlace("event", e.Id, e.Name, "", ""));
        var categories = tree.Sections.SelectMany(s => tree.ShownChildren(s.Id)).SelectMany(c => tree.Leaf(c.Id) is null ? tree.Children(c.Id).Prepend(c) : [c]).Where(c => Fits(c.Name))
            .Select(c => new FoundPlace("category", c.Id, c.Name, CategoryTree.IsSection(c.ParentId!) || tree.IsRepeat(tree.Find(c.ParentId)!) ? "" : tree.Find(c.ParentId)!.Name, TransactionsPage.IconName(CategoryIcons.Of(tree, c.Id))));
        var rules = LedgerBuilder.InOrder(data.Rules, RuleKind.Category).Where(r => r.Conditions.Any(c => c.Field != RuleFields.Category && c.Values.Any(Fits)))
            .Select(r => new FoundPlace("rule", r.Id, RulesPage.NameOf(r, tree, words), tree.Leaf(r.CategoryId)?.Name ?? "", ""));
        var regular = data.Repeats.Active.Where(r => Fits(r.Merchant)).Select(r => new FoundPlace("regular", r.Latest.Rows[0].Id, r.Merchant, "", ""));
        return [.. events.Concat(categories).Concat(rules).Concat(regular).Take(MostPlaces)];
    }
}
