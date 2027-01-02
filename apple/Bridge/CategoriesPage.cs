using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

public sealed record TreeAnswer(IReadOnlyList<TreeSection> Sections);

/// <param name="Usually">Whether its categories are usually Shared or Private.</param>
public sealed record TreeSection(string Id, string Name, bool Usually, IReadOnlyList<TreeNode> Categories);

/// <param name="Usual">"Shared", "Private", "Mixed" or null where there is none.</param>
/// <param name="CanChange">Transfers are the app's own.</param>
/// <param name="IsGroup">Holds subcategories, or can.</param>
public sealed record TreeNode(string Id, string Name, string Icon, string? Usual, int Payments, int Rules, bool CanChange, bool IsGroup, IReadOnlyList<TreeNode> Children);

/// <summary>What the sheets for one category offer.</summary>
/// <param name="Homes">Where its payments can go, the likeliest first.</param>
/// <param name="MergeInto">Of the same level.</param>
public sealed record TreeChoices(string Name, int Payments, int Rules, IReadOnlyList<CategoryChoice> Homes, IReadOnlyList<CategoryChoice> MergeInto);

/// <param name="Under">A category, or a section for one of its own.</param>
/// <param name="Usual">Null leaves it to the category it is under.</param>
/// <param name="Icon">A name of <see cref="CategoryIcons.Library"/> or an emoji. Null for the usual one.</param>
public sealed record TreeWish(string Name, string Under, string? Usual, string? Icon);

public static class CategoriesPage
{
    private const string Mixed = "Mixed";

    /// <summary>What a category of its own gets, so that it can be used at once.</summary>
    private const string FirstChild = "Other";

    public static TreeAnswer Answer(Workspace data)
    {
        var tree = data.Tree;
        var payments = data.Rows.SelectMany(r => r.Parts.Select(p => p.CategoryId).OfType<string>().Distinct()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var rules = data.Rules.Where(r => r is { Kind: Rules.RuleKind.Category, CategoryId: not null }).GroupBy(r => r.CategoryId!).ToDictionary(g => g.Key, g => g.Count());
        TreeNode Node(CategoryNode node, string section)
        {
            var isLeaf = tree.Leaf(node.Id) is not null;
            var leaves = tree.LeavesUnder(node.Id).ToList();
            // One that is split over two subcategories is one payment.
            var count = leaves.Count > 1 ? data.RowsUnder(node.Id).Count() : leaves.Sum(l => payments.GetValueOrDefault(l.Id));
            return new(node.Id, node.Name, TransactionsPage.IconName(CategoryIcons.Of(tree, node.Id)), UsualOf(data, node.Id), count, leaves.Sum(l => rules.GetValueOrDefault(l.Id)), section != CategoryTree.Transfers, !isLeaf,
                isLeaf ? [] : [.. tree.Children(node.Id).Select(c => Node(c, section))]);
        }
        return new([.. new[] { CategoryTree.Income, CategoryTree.Spending, CategoryTree.Investments, CategoryTree.Transfers }.Select(s =>
            new TreeSection(s, tree.Find(s)!.Name, data.SharesCosts && CategoryTree.HasTags(s), [.. tree.ShownChildren(s).Select(c => Node(c, s))]))]);
    }

    private static string? UsualOf(Workspace data, string id)
    {
        var tree = data.Tree;
        if (!data.SharesCosts || !CategoryTree.HasTags(tree.SectionOf(id)))
            return null;
        return tree.LeavesUnder(id).Select(l => tree.DefaultTag(l.Id)).Distinct().ToList() switch { [] => tree.DefaultTag(id), [var only] => only, _ => Mixed };
    }

    public static TreeChoices Choices(Workspace data, string id)
    {
        var (tree, node) = (data.Tree, Find(data, id));
        var gone = tree.LeavesUnder(id).Select(l => l.Id).ToHashSet();
        var isLeaf = tree.Leaf(id) is not null;
        var section = tree.SectionOf(id);
        var homes = tree.Leaves.Where(l => !gone.Contains(l.Id)).OrderByDescending(l => isLeaf && l.ParentId == node.ParentId).ThenByDescending(l => tree.SectionOf(l.Id) == section).Select(l => TransactionsPage.Choice(tree, l.Id));
        var others = isLeaf ? homes : tree.Sections.SelectMany(s => tree.Children(s.Id)).Where(c => c.Id != id && !tree.IsRepeat(c)).OrderByDescending(c => tree.SectionOf(c.Id) == section).Select(c => TransactionsPage.Choice(tree, c.Id));
        return new(node.Name, PaymentsUnder(data, id), data.RulesUnder(id).Count(), [.. homes], [.. others]);
    }

    private static int PaymentsUnder(Workspace data, string id) => data.RowsUnder(id).Count() + data.PartnerPaymentsUnder(id);

    private static CategoryNode Find(Workspace data, string id) => data.Tree.Find(id) ?? throw new RefusedException("This category isn’t there any more.");

    /// <summary>Why a name can't be used, or null.</summary>
    public static string? NameProblem(Workspace data, string name, string under, string? id) => data.Tree.NameProblem(name, Place(data.Tree, under), id)?.Replace('\'', '’');

    // Under a section whose own category isn't shown, a subcategory goes in that one.
    private static string Place(CategoryTree tree, string under) => tree.Leaf(under)?.ParentId ?? under;

    /// <summary>Returns the subcategory that a payment can be filed under.</summary>
    public static string Add(Workspace data, TreeWish wish)
    {
        var under = Place(data.Tree, wish.Under);
        if (data.Tree.NameProblem(wish.Name, under) is { } problem)
            throw new RefusedException(problem);
        data.Gather();
        var icon = wish.Icon is null ? null : CategoryIcons.Library.FirstOrDefault(i => i.Name == wish.Icon) is { Glyph: { } glyph } ? glyph : wish.Icon;
        var (_, id) = data.AddNode(under, wish.Name, icon: icon);
        var leaf = data.Tree.LeavesUnder(id).First().Id;
        if (leaf != id)
            data.RenameNode(leaf, FirstChild);
        if (wish.Usual is not null && CategoryTree.HasTags(data.Tree.SectionOf(id)) && data.Tree.DefaultTag(id) != wish.Usual)
            data.SetDefaultTag(id, wish.Usual);
        if (data.KeepGathered() is { } done)
            data.Describe(done, $"{data.Tree.PathInSection(id)} added");
        return leaf;
    }

    public static void Rename(Workspace data, string id, string name)
    {
        var node = Find(data, id);
        if (data.Tree.NameProblem(name, node.ParentId!, id) is { } problem)
            throw new RefusedException(problem);
        if (name.Trim() != node.Name)
            data.Describe(data.RenameNode(id, name), $"{node.Name} renamed to {name.Trim()}");
    }

    public static void SetIcon(Workspace data, string id, string? icon) =>
        data.Describe(data.SetIcon(id, icon is null ? null : CategoryIcons.Library.FirstOrDefault(i => i.Name == icon) is { Glyph: { } glyph } ? glyph : icon), $"Icon of {Find(data, id).Name} changed");

    /// <summary>For earlier payments too, except those that the user tagged. A category takes its subcategories along.</summary>
    public static void SetUsual(Workspace data, string id, string tag)
    {
        var node = Find(data, id);
        data.Describe(data.Tree.Leaf(id) is null ? data.SetUsualTag(id, tag, alsoExisting: true) : data.SetDefaultTag(id, tag), $"{node.Name} is usually {tag} now");
    }

    public static void Merge(Workspace data, string id, string targetId)
    {
        var (node, target) = (Find(data, id), data.Tree.PathInSection(targetId));
        data.Describe(data.MergeInto(id, targetId), $"{node.Name} merged into {target}");
    }

    /// <param name="homeId">Null sends its payments back to review.</param>
    public static void Delete(Workspace data, string id, string? homeId, bool keepsRules)
    {
        var node = Find(data, id);
        // Without a place to file into, a rule would only say that nothing is known.
        data.Describe(data.DeleteNode(id, homeId, keepsRules && homeId is not null), $"{node.Name} deleted");
    }
}
