using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceTracker.Models;

namespace FinanceTracker.Categorization;

/// <summary>
/// Conditions shared by category rules and tag rules. A rule matches when every
/// condition it specifies holds; conditions left null are ignored.
/// </summary>
public abstract class RuleBase
{
    public string Name { get; set; } = "";
    public List<string>? Any { get; set; }
    public List<string>? All { get; set; }
    public string? Regex { get; set; }
    public string? Bank { get; set; }
    public string? Account { get; set; }
    public string? Direction { get; set; }
    public decimal? AmountMin { get; set; }
    public decimal? AmountMax { get; set; }

    /// <summary>Conditions on one field each, as the app's rule editor writes them. All must hold.</summary>
    public List<RuleCondition>? Conditions { get; set; }

    /// <summary>Extra conditions a subclass adds. Base implementation matches everything.</summary>
    protected internal virtual bool MatchesExtra(Transaction tx) => true;

    /// <summary>Whether the subclass contributed any condition of its own.</summary>
    protected internal virtual bool HasExtraCondition => false;
}

/// <summary>"description contains any of X, Y". Fields and operators are the names in <see cref="RuleFields"/> and <see cref="RuleOps"/>.</summary>
public sealed record RuleCondition
{
    public string Field { get; set; } = RuleFields.Text;
    public string Op { get; set; } = RuleOps.ContainsAny;
    public List<string> Values { get; set; } = [];

    /// <summary>What a newer version of the app added to the condition. Kept, so it isn't lost here.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}

public static class RuleFields
{
    /// <summary>Description, counterparty and the bank's category together: what "any" searches.</summary>
    public const string Text = "text";
    public const string Description = "description";
    public const string Counterparty = "counterparty";
    public const string Account = "account";
    public const string Reference = "reference";
    public const string Bank = "bank";

    /// <summary>The category just assigned. The app's tag rules only; values are category ids.</summary>
    public const string Category = "category";
}

public static class RuleOps
{
    public const string ContainsAny = "containsAny";
    public const string Contains = "contains";
    public const string Is = "is";
    public const string StartsWith = "startsWith";
}

/// <summary>Assigns a category and subcategory. See config/rules.json.</summary>
public sealed class Rule : RuleBase
{
    public string Category { get; set; } = "";
    public string Subcategory { get; set; } = "";
}

/// <summary>
/// Assigns a tag - the second, independent axis (Shared vs Private).
///
/// Tagging runs after categorisation, so a tag rule can key off the category
/// that was just assigned. That is what "whenCategory": "Home" is for: it tags a
/// whole branch of the tree in one line instead of re-listing every merchant.
/// The condition is deliberately named whenCategory, not category, because on a
/// category Rule "category" is the output - reusing the name would make
/// rules.json and tags.json look alike while meaning opposite things.
/// </summary>
public sealed class TagRule : RuleBase
{
    public string? WhenCategory { get; set; }
    public string? WhenSubcategory { get; set; }
    public string Tag { get; set; } = "";

    protected internal override bool MatchesExtra(Transaction tx) =>
        (WhenCategory is null || tx.Category.Equals(WhenCategory, StringComparison.OrdinalIgnoreCase))
        && (WhenSubcategory is null || tx.Subcategory.Equals(WhenSubcategory, StringComparison.OrdinalIgnoreCase));

    protected internal override bool HasExtraCondition =>
        WhenCategory is not null || WhenSubcategory is not null;
}

public sealed class RulesConfig
{
    public List<Rule> Rules { get; set; } = [];
}

/// <summary>
/// The category tree, nested section > category > subcategories.
///
/// Nested rather than a flat list plus a separate section map: a category then
/// belongs to exactly one section by construction, so it cannot be orphaned out
/// of the report or counted under two sections.
/// </summary>
public sealed class CategoriesConfig
{
    public Dictionary<string, Dictionary<string, List<string>>> Categories { get; set; } = [];

    public IEnumerable<string> Sections => Categories.Keys;

    /// <summary>Category -> subcategories, flattened across all sections.</summary>
    public Dictionary<string, List<string>> FlatCategories =>
        Categories.SelectMany(section => section.Value)
            .ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Category -> the section it lives in.</summary>
    public Dictionary<string, string> SectionOfCategory =>
        Categories.SelectMany(section => section.Value.Keys.Select(c => (Category: c, Section: section.Key)))
            .ToDictionary(x => x.Category, x => x.Section, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<(string Section, string Category, List<string> Subcategories)> Flatten() =>
        Categories.SelectMany(section =>
            section.Value.Select(c => (section.Key, c.Key, c.Value)));
}

public sealed class TagsConfig
{
    /// <summary>The tags offered in the dropdown, in order.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Applied when no tag rule matches.</summary>
    public string DefaultTag { get; set; } = Tagger.Untagged;

    public List<TagRule> Rules { get; set; } = [];
}

/// <summary>Shared JSON options: camelCase-insensitive, tolerant of the "$comment" keys in the config files.</summary>
public static class ConfigJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        TypeInfoResolver = Storage.CoreJson.Default,
    };
}
