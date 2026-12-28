using FinanceTracker.Categorization;

namespace FinanceTracker.Ledger;

public static class Tags
{
    public const string Shared = "Shared";
    public const string Private = "Private";

    /// <summary>A category's default meaning "ask me": its rows stay untagged until a rule or the user tags them.</summary>
    public const string Depends = "Depends";
}

/// <summary>A section, category or subcategory. Which one follows from its depth in the tree.</summary>
/// <param name="Order">Its place among its siblings in what the AI model is asked. What the user sees goes by name.</param>
/// <param name="Kind">The kind of shared its shared payments usually are, where that isn't the usual one.</param>
/// <param name="Icon">What the user chose. See <see cref="CategoryIcons"/> for what it has without.</param>
public sealed record CategoryNode(string Id, string? ParentId, string Name, double Order, string? DefaultTag = null, string? Kind = null, string? Icon = null);

/// <summary>
/// Section > category > subcategory. Rows, rules and corrections refer to a subcategory by id, so
/// renaming or moving one never touches them.
/// </summary>
public sealed class CategoryTree
{
    public const string Income = "income";
    public const string Spending = "spending";
    public const string Investments = "investments";
    public const string Transfers = "transfers";

    /// <summary>The four fixed sections, in the order they are shown.</summary>
    private static readonly IReadOnlyList<CategoryNode> FixedSections =
    [
        new(Income, null, "Income", 0),
        new(Spending, null, Categorizer.SpendingSection, 1),
        new(Investments, null, "Investments", 2),
        new(Transfers, null, Categorizer.TransfersSection, 3),
    ];

    /// <summary>
    /// Defaults that got another name since, and the id each one keeps: that of its first name. So what was filed there stays there,
    /// and nobody gets a second category beside it.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> Renamed = new Dictionary<string, string>
    {
        ["income/income/tax refund"] = "income/income/refunds",
        ["spending/eating out/everyday meal"] = "spending/eating out/canteen",
        ["spending/home/property tax"] = "spending/taxes/property tax",
        ["spending/transport/road tax"] = "spending/taxes/road tax",
        ["spending/financial/other insurance"] = "spending/financial/insurance",
        ["spending/private"] = "spending/private debt",
        ["spending/private/private debt"] = "spending/private debt/private debt",
    };

    /// <summary>Was a category of its own. Paying off a card is a transfer between own accounts like any other.</summary>
    internal const string OldCardPayment = "transfers/transfer/credit card payment";

    /// <summary>The seeded subcategories the app itself refers to.</summary>
    public static readonly string OwnAccounts = SeedId("Transfers", "Transfer", "Between own accounts");
    public static readonly string Securities = SeedId("Investments", "Investments", "Securities");

    private readonly Dictionary<string, CategoryNode> _nodes;
    private readonly ILookup<string, CategoryNode> _children;
    private readonly ILookup<string, CategoryNode> _asStored;
    private readonly HashSet<string> _leafIds;

    public CategoryTree(IEnumerable<CategoryNode> nodes)
    {
        _nodes = FixedSections.ToDictionary(s => s.Id);
        foreach (var node in nodes)
            _nodes.TryAdd(node.Id, node);
        // A node whose parent is gone (deleted on another PC while this one was added) is left out.
        var placed = _nodes.Values.Where(n => n.ParentId is { } p && _nodes.ContainsKey(p)).ToList();
        _children = placed.OrderBy(n => IsCatchAll(n.Name)).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(n => n.Id, StringComparer.Ordinal)
            .ToLookup(n => n.ParentId!);
        _asStored = placed.OrderBy(n => n.Order).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToLookup(n => n.ParentId!);
        Leaves = FixedSections.SelectMany(s => Children(s.Id)).SelectMany(c => Children(c.Id)).ToList();
        _leafIds = Leaves.Select(l => l.Id).ToHashSet();
    }

    /// <summary>The id of a category that the app ships with, from its names of today.</summary>
    public static string SeedId(params string[] path)
    {
        var id = string.Join('/', path).ToLowerInvariant();
        return Renamed.GetValueOrDefault(id, id);
    }

    public IReadOnlyList<CategoryNode> Sections => FixedSections;

    /// <summary>The subcategories, which are what a row can be filed under, by name within each category.</summary>
    public IReadOnlyList<CategoryNode> Leaves { get; }

    public CategoryNode? Find(string? id) => id is not null && _nodes.TryGetValue(id, out var node) ? node : null;

    public CategoryNode? Leaf(string? id) => id is not null && _leafIds.Contains(id) ? _nodes[id] : null;

    /// <summary>By name, with a catch-all such as "Other shopping" last.</summary>
    public IEnumerable<CategoryNode> Children(string id) => _children[id];

    /// <summary>In the order they were added, for what the AI model is asked: how often it is right was measured with that.</summary>
    public IEnumerable<CategoryNode> ChildrenAsStored(string id) => _asStored[id];

    private static bool IsCatchAll(string name) =>
        name.Equals("Other", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Other ", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the user says Shared or Private there. Transfers have neither. What is put aside is the user's own and never divided, so it
    /// counts as Private wherever only one of the two is asked for.
    /// </summary>
    public static bool HasTags(string? sectionId) => sectionId is not (Transfers or Investments);

    public static bool IsSection(string id) => FixedSections.Any(s => s.Id == id);

    /// <summary>The node and everything above it, from the node up.</summary>
    public IEnumerable<CategoryNode> SelfAndAncestors(string id)
    {
        // The cap is for two moves on two PCs that together make a loop.
        var node = Find(id);
        for (var depth = 0; node is not null && depth < 3; depth++, node = Find(node.ParentId))
            yield return node;
    }

    public string SectionOf(string id) => SelfAndAncestors(id).Last().Id;

    /// <summary>Every subcategory at or under a node.</summary>
    public IEnumerable<CategoryNode> LeavesUnder(string id) =>
        _leafIds.Contains(id) ? [_nodes[id]] : Children(id).SelectMany(c => LeavesUnder(c.Id));

    /// <summary>
    /// The category that only repeats its section, or null: "Investments" under Investments, "Transfer" under Transfers. Rows, rules and the
    /// Excel report need the level, and the user never sees it: what is in it is shown right under the section.
    /// </summary>
    public CategoryNode? RepeatOf(string sectionId) => !IsSection(sectionId) ? null
        : Children(sectionId).FirstOrDefault(c => c.Name.TrimEnd('s').Equals(Find(sectionId)!.Name.TrimEnd('s'), StringComparison.OrdinalIgnoreCase));

    public bool IsRepeat(CategoryNode node) => node.ParentId is { } parent && RepeatOf(parent)?.Id == node.Id;

    /// <summary>What is under a node on screen, by name.</summary>
    public IEnumerable<CategoryNode> ShownChildren(string id) => RepeatOf(id) is not { } repeat ? Children(id)
        : Children(id).Where(c => c.Id != repeat.Id).Concat(Children(repeat.Id)).OrderBy(n => IsCatchAll(n.Name)).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>"Groceries › Supermarket", or "Pension": the path under a heading that names the section.</summary>
    public string PathInSection(string id) => string.Join(" › ", SelfAndAncestors(id).Reverse().Skip(1).Where(n => !IsRepeat(n)).Select(n => n.Name));

    /// <summary>"Spending › Groceries › Supermarket", or "Investments › Pension" where the level between says the same as the section.</summary>
    public string Path(string id) => string.Join(" › ", SelfAndAncestors(id).Reverse().Where(n => !IsRepeat(n)).Select(n => n.Name));

    /// <summary>"Groceries › Supermarket".</summary>
    public string ShortPath(string id) => string.Join(" › ", SelfAndAncestors(id).Reverse().Skip(1).Select(n => n.Name));

    /// <summary>What a node's rows are tagged unless a rule or the user says otherwise: its own default, or its category's.</summary>
    public string? DefaultTag(string id)
    {
        if (SelfAndAncestors(id).LastOrDefault()?.Id == Investments)
            return Tags.Private;
        var tag = SelfAndAncestors(id).Select(n => n.DefaultTag).FirstOrDefault(t => t is not null);
        return tag is Tags.Shared or Tags.Private ? tag : null;
    }

    /// <summary>The kind of shared a node's payments usually are: its own, or its category's. Null, or <see cref="Sharing.AsUsual"/>, for the usual one.</summary>
    public string? DefaultKind(string id) => SelfAndAncestors(id).FirstOrDefault(n => n.Kind is not null)?.Kind;

    /// <summary>
    /// Why a name can't be used, or null. Category names are unique across sections because the
    /// Excel report and the JSON rules name a category without its section.
    /// </summary>
    public string? NameProblem(string name, string parentId, string? exceptId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Enter a name.";
        if (name.Contains('>') || name.Contains('›'))
            return "A name can't contain › or >.";
        if (name.Trim().Equals(Categorizer.UncategorizedCategory, StringComparison.OrdinalIgnoreCase))
            return "This name is used for rows without a category.";
        var rivals = IsSection(parentId) ? FixedSections.SelectMany(s => Children(s.Id)) : Children(parentId);
        return rivals.Any(r => r.Id != exceptId && r.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
            ? $"'{name.Trim()}' already exists." : null;
    }

    /// <summary>
    /// Categories that share a name, which two PCs can each add before they sync. Neither the report
    /// nor the JSON files can tell them apart, so nothing is exported until one is renamed or merged.
    /// </summary>
    public string? NameCollision =>
        FixedSections.SelectMany(s => Children(s.Id)).GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => string.Join(" and ", g.Select(c => Path(c.Id)))).FirstOrDefault();

    /// <summary>The tree in the form the Excel writer and the JSON files use, with Uncategorized added.</summary>
    public CategoriesConfig ToConfig()
    {
        if (NameCollision is { } collision)
            throw new InvalidOperationException($"Two categories have the same name: {collision}.");
        var config = new CategoriesConfig();
        foreach (var section in FixedSections)
        {
            config.Categories[section.Name] = Children(section.Id)
                .ToDictionary(c => c.Name, c => Children(c.Id).Select(s => s.Name).Distinct().ToList());
        }
        config.Categories[Categorizer.SpendingSection][Categorizer.UncategorizedCategory] = [Categorizer.UncategorizedSubcategory];
        return config;
    }
}
