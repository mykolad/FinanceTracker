using FinanceTracker.Categorization;
using FinanceTracker.Ledger;

namespace FinanceTracker.Rules;

/// <summary>A merchant a rule is about, or the whole rule when it says more than a name.</summary>
/// <param name="Word">The word of the rule it stands for, or null for the whole rule.</param>
public sealed record RuleChip(string RuleId, string? Word, string Label)
{
    public static IReadOnlyList<RuleChip> Of(AppRule rule, CategoryTree tree, Func<decimal, string> money) =>
        IsAboutNames(rule) ? rule.Conditions[0].Values.Select(v => new RuleChip(rule.Id, v, v)).ToList()
            : [new RuleChip(rule.Id, null, RuleText.Condition(rule, tree, money))];

    /// <summary>The rule with only this chip's word, to count what the word is good for.</summary>
    public AppRule Only(AppRule rule) => Word is null ? rule : rule with { Conditions = [rule.Conditions[0] with { Values = [Word] }] };

    /// <summary>What is left of the rule without this chip, or null when that is nothing.</summary>
    public AppRule? Without(AppRule rule) =>
        Word is null || rule.Conditions[0].Values.Where(v => v != Word).ToList() is not { Count: > 0 } rest ? null
            : rule with { Conditions = [rule.Conditions[0] with { Values = rest }] };

    /// <summary>A rule for a merchant the user typed.</summary>
    public static AppRule RuleFor(string merchant, string? categoryId, CategoryTree tree, double order) => new()
    {
        Id = AppRule.NewId(),
        Name = merchant,
        Order = order,
        CategoryId = categoryId,
        Conditions = [new RuleCondition { Field = RuleFields.Text, Op = RuleOps.Contains, Values = [merchant] }],
        Direction = categoryId is null ? null : tree.SectionOf(categoryId) switch { CategoryTree.Spending => "out", CategoryTree.Income => "in", _ => null },
    };

    private static bool IsAboutNames(AppRule rule) =>
        !rule.NeedsNewerApp && rule is { Conditions: [{ Field: RuleFields.Text or RuleFields.Description or RuleFields.Counterparty, Values.Count: > 0 }], AmountMin: null, AmountMax: null }
        && string.IsNullOrEmpty(rule.Regex);
}
