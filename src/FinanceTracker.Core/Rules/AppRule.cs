using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;

namespace FinanceTracker.Rules;

public enum RuleKind { Category, Tag }

/// <summary>A rule as the app stores and edits it: conditions, and either a subcategory or a tag to give.</summary>
public sealed record AppRule
{
    public required string Id { get; init; }
    public RuleKind Kind { get; init; }
    public string Name { get; init; } = "";
    public double Order { get; init; }

    /// <summary>Made from a correction in Review.</summary>
    public bool Learned { get; init; }

    public List<RuleCondition> Conditions { get; init; } = [];
    public string? Regex { get; init; }

    /// <summary>"out", "in", or null for either.</summary>
    public string? Direction { get; init; }
    public decimal? AmountMin { get; init; }
    public decimal? AmountMax { get; init; }

    /// <summary>The subcategory a category rule files under; null leaves the row Uncategorized on purpose.</summary>
    public string? CategoryId { get; init; }

    public string? Tag { get; init; }

    /// <summary>The <see cref="ChangedAt"/> of a rule being tried out: later than anything stored.</summary>
    public const string JustNow = "~";

    /// <summary>When it was last saved, in the store's clock: a choice the user made before then is no argument against the rule.</summary>
    [JsonIgnore]
    public string ChangedAt { get; init; } = "";

    /// <summary>Whether two rules say the same. Records compare their lists by reference, which is no use here.</summary>
    public bool SameAs(AppRule other) =>
        this == other with { Conditions = Conditions, ChangedAt = ChangedAt }
        && Conditions.Count == other.Conditions.Count
        && Conditions.Zip(other.Conditions).All(p => p.First.Field == p.Second.Field && p.First.Op == p.Second.Op && p.First.Values.SequenceEqual(p.Second.Values));

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public bool HasConditions =>
        Conditions.Any(c => c.Values.Any(v => v != "")) || !string.IsNullOrEmpty(Regex)
        || Direction is not null || AmountMin is not null || AmountMax is not null;

    public static string? RegexProblem(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
            return null;
        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase);
            return null;
        }
        catch (ArgumentException)
        {
            return "This regular expression isn't valid.";
        }
    }
}

/// <summary>An <see cref="AppRule"/> made ready to run against many rows.</summary>
public sealed class CompiledRule : RuleBase
{
    private readonly bool _isUsable;
    private readonly List<HashSet<string>> _categories;
    private string[] _path = [];

    public AppRule Rule { get; }

    public CompiledRule(AppRule rule)
    {
        Rule = rule;
        Name = rule.Name;
        Conditions = rule.Conditions.Where(c => c.Field != RuleFields.Category).ToList();
        Regex = rule.Regex;
        Direction = rule.Direction;
        AmountMin = rule.AmountMin;
        AmountMax = rule.AmountMax;
        _categories = rule.Conditions.Where(c => c.Field == RuleFields.Category).Select(c => c.Values.ToHashSet()).ToList();
        // A rule that can't run must not match everything or stop the rest from running.
        _isUsable = rule.HasConditions && AppRule.RegexProblem(rule.Regex) is null;
    }

    /// <param name="leafId">The subcategory the row was filed under, for tag rules.</param>
    public bool Matches(RuleMatcher matcher, Transaction tx, CategoryTree tree, string? leafId)
    {
        if (!_isUsable)
            return false;
        if (_categories.Count > 0)
            _path = leafId is null ? [] : tree.SelfAndAncestors(leafId).Select(n => n.Id).ToArray();
        return matcher.Matches(this, tx);
    }

    protected internal override bool MatchesExtra(Transaction tx) => _categories.All(c => _path.Any(c.Contains));

    protected internal override bool HasExtraCondition => _categories.Count > 0;
}
