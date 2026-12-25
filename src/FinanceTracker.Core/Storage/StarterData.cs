using System.Text.Json;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;

namespace FinanceTracker.Storage;

/// <summary>
/// What a new user starts with: the category tree, the rules for common merchants, and which
/// categories are usually Shared. Made from the same public templates the console app uses.
/// The ids come from the names, so two PCs set up separately start from the same entries.
/// </summary>
public static class StarterData
{
    private const string NamePlaceholder = "YOUR NAME";

    internal static IEnumerable<(Entry, string?)> Values()
    {
        var categories = Read<CategoriesConfig>("categories");
        var tags = Read<TagsConfig>("tags");

        // "whenCategory: Home, tag: Shared" says the same as Home being usually Shared.
        string? DefaultTag(string category, string? subcategory) =>
            tags.Rules.FirstOrDefault(r => Same(r.WhenCategory, category) && Same(r.WhenSubcategory, subcategory))?.Tag;

        foreach (var (section, sectionId) in categories.Categories.Values.Zip(
                     [CategoryTree.Income, CategoryTree.Spending, CategoryTree.Investments, CategoryTree.Transfers]))
        {
            var sectionName = categories.Categories.First(c => c.Value == section).Key;
            foreach (var (category, i) in section.Where(c => c.Key != Categorizer.UncategorizedCategory).Select((c, i) => (c, i)))
            {
                var categoryId = CategoryTree.SeedId(sectionName, category.Key);
                foreach (var write in Node(categoryId, sectionId, category.Key, i, DefaultTag(category.Key, null)))
                    yield return write;
                foreach (var (name, j) in category.Value.Select((s, j) => (s, j)))
                {
                    foreach (var write in Node(CategoryTree.SeedId(sectionName, category.Key, name), categoryId, name, j, DefaultTag(category.Key, name)))
                        yield return write;
                }
            }
        }

        foreach (var rule in StarterRules(categories))
        {
            yield return Workspace.Set("rule", rule.Id, "doc", rule);
            yield return Workspace.Set<double?>("rule", rule.Id, "order", rule.Order);
        }
    }

    /// <summary>The names and places of categories that had others in an earlier version. What the user chose stays.</summary>
    internal static IEnumerable<(string Id, string Name, string ParentId)> Moved()
    {
        var values = Values().Where(v => v.Item1 is { Kind: "node", Field: "name" or "parent" } entry && CategoryTree.Renamed.Values.Contains(entry.Id))
            .ToDictionary(v => (v.Item1.Id, v.Item1.Field), v => JsonSerializer.Deserialize<string>(v.Item2!)!);
        return values.Keys.Select(k => k.Id).Distinct().Select(id => (id, values[(id, "name")], values[(id, "parent")]));
    }

    /// <summary>What was usually Shared or Private in another way in an earlier version, and the rule that has less in it now.</summary>
    internal static IEnumerable<(Entry, string?)> Changed()
    {
        string[] nodes = [CategoryTree.SeedId("Spending", "Financial"), CategoryTree.SeedId("Spending", "Taxes")];
        return Values().Where(v => v.Item1 is { Kind: "node", Field: "tag" } node ? nodes.Contains(node.Id) : v.Item1 is { Kind: "rule", Id: "starter-insurance", Field: "doc" });
    }

    /// <summary>What a category and its subcategories usually are before the user says anything.</summary>
    internal static IReadOnlyDictionary<string, string?> UsualTags { get; } =
        Values().Where(v => v.Item1 is { Kind: "node", Field: "tag" }).ToDictionary(v => v.Item1.Id, v => v.Item2 is null ? null : JsonSerializer.Deserialize<string?>(v.Item2));

    private static IEnumerable<AppRule> StarterRules(CategoriesConfig categories)
    {
        var sectionOf = categories.SectionOfCategory;
        string? Target(string category, string subcategory) =>
            category == Categorizer.UncategorizedCategory ? null : CategoryTree.SeedId(sectionOf[category], category, subcategory);

        var number = 0;
        foreach (var rule in Read<RulesConfig>("rules").Rules)
        {
            // The template's placeholders for the user's own name can't match anything real.
            if (rule.Regex is not null)
                continue;
            rule.Any = rule.Any?.Where(v => !v.Contains(NamePlaceholder, StringComparison.Ordinal)).ToList();
            // One that came later goes halfway between two others, so that those keep their numbers and the order is the same for everybody.
            var order = rule.Name == "Life insurance" ? number - 0.5 : number++;
            yield return RuleJson.ToAppRule(rule, $"starter-{CategoryTree.SeedId(rule.Name)}", order, Target(rule.Category, rule.Subcategory));
        }
    }

    private static (Entry, string?)[] Node(string id, string parentId, string name, double order, string? tag) =>
    [
        Workspace.Set("node", id, "name", name), Workspace.Set("node", id, "parent", parentId),
        Workspace.Set<double?>("node", id, "order", order), Workspace.Set("node", id, "tag", tag),
    ];

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static T Read<T>(string name)
    {
        using var stream = typeof(StarterData).Assembly.GetManifestResourceStream($"{name}.example.json")!;
        return JsonSerializer.Deserialize<T>(stream, ConfigJson.Options)!;
    }
}
