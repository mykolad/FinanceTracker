using System.Text.Json;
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

    /// <summary>
    /// What a newer version of the app, on another PC, put in the rule that this one doesn't know. Kept and
    /// written back, so the rule is whole again after an update.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    /// <summary>
    /// The rule asks for something this version can't check. Run without that, it would match more than the
    /// user meant, so it is left out until the app is updated.
    /// </summary>
    [JsonIgnore]
    public bool NeedsNewerApp => Unknown is { Count: > 0 } || !Enum.IsDefined(Kind) || Direction is not (null or "in" or "out")
        || Conditions.Any(c => c.Unknown is { Count: > 0 } || !RuleText.Ops.Any(o => o.Op == c.Op)
            || (c.Field != RuleFields.Category && !RuleText.Fields.Any(f => f.Field == c.Field)));

    /// <summary>The <see cref="ChangedAt"/> of a rule being tried out: later than anything stored.</summary>
    public const string JustNow = "~";

    /// <summary>When it was last saved, in the store's clock: a choice the user made before then is no argument against the rule.</summary>
    [JsonIgnore]
    public string ChangedAt { get; init; } = "";

    /// <summary>Whether two rules say the same. Records compare their lists by reference, which is no use here.</summary>
    public bool SameAs(AppRule other) =>
        this == other with { Conditions = Conditions, ChangedAt = ChangedAt, Unknown = Unknown }
        && Conditions.Count == other.Conditions.Count
        && Conditions.Zip(other.Conditions).All(p => p.First.Field == p.Second.Field && p.First.Op == p.Second.Op && p.First.Values.SequenceEqual(p.Second.Values)
            && HasSame(p.First.Unknown, p.Second.Unknown))
        && HasSame(Unknown, other.Unknown);

    private static bool HasSame(Dictionary<string, JsonElement>? a, Dictionary<string, JsonElement>? b) =>
        (a?.Count ?? 0) == (b?.Count ?? 0) && (a is null || a.All(x => b!.TryGetValue(x.Key, out var y) && JsonElement.DeepEquals(x.Value, y)));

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
        _isUsable = !rule.NeedsNewerApp && rule.HasConditions && AppRule.RegexProblem(rule.Regex) is null;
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

    /// <summary>
    /// Whether this is money back from a merchant the rule is about: it would match if it had gone out. Only for
    /// a rule that names somebody. "MOBILE PAYMENT" coming in can be from anyone.
    /// </summary>
    public bool MatchesRefund(RuleMatcher matcher, Transaction tx, CategoryTree tree, string? leafId) =>
        (Rule.Kind != RuleKind.Category || (tree.Leaf(Rule.CategoryId) is { } leaf && tree.SectionOf(leaf.Id) == CategoryTree.Spending))
        && MatchesTurnedAround(matcher, tx, tree, leafId);

    /// <summary>The same wherever the rule files, for one that hasn't been given its category yet.</summary>
    internal bool MatchesTurnedAround(RuleMatcher matcher, Transaction tx, CategoryTree tree, string? leafId)
    {
        if (!_isUsable || tx.Amount <= 0 || Rule.Direction != "out" || !NamesMerchant(Rule))
            return false;
        Direction = null;
        try
        {
            return Matches(matcher, tx, tree, leafId);
        }
        finally
        {
            Direction = Rule.Direction;
        }
    }

    private static bool NamesMerchant(AppRule rule) =>
        rule.Conditions.Where(c => c.Field is RuleFields.Text or RuleFields.Description or RuleFields.Counterparty).ToList() is { Count: > 0 } named
        && named.Any(c => c.Values.Count > 0 && !c.Values.Any(Suggestions.BankWording.IsGeneric));

    protected internal override bool MatchesExtra(Transaction tx) => _categories.All(c => _path.Any(c.Contains));

    protected internal override bool HasExtraCondition => _categories.Count > 0;
}
