using System.Text.Json;
using FinanceTracker.Models;

namespace FinanceTracker.Categorization;

public sealed class Categorizer
{
    public const string UncategorizedCategory = "Uncategorized";
    public const string UncategorizedSubcategory = "Uncategorized";

    /// <summary>
    /// Money moved between the user's own accounts. The only category the
    /// TransferMatcher will pair, and the sole member of the Transfers section,
    /// which is excluded from Net. Rules in config/rules.json must use this exact
    /// spelling for both to work.
    /// </summary>
    public const string TransferCategory = "Transfer";

    /// <summary>The section holding <see cref="TransferCategory"/>; excluded from Net.</summary>
    public const string TransfersSection = "Transfers";

    /// <summary>The section the family budget is about.</summary>
    public const string SpendingSection = "Spending";

    private readonly List<Rule> _rules;
    private readonly RuleMatcher _matcher = new();

    public Categorizer(IEnumerable<Rule> rules) => _rules = rules.ToList();

    public static Categorizer FromFile(string path)
    {
        var config = JsonSerializer.Deserialize<RulesConfig>(File.ReadAllText(path), ConfigJson.Options)
                     ?? throw new InvalidOperationException($"Could not read rules from {path}");
        return new Categorizer(config.Rules);
    }

    public void Apply(IEnumerable<Transaction> transactions)
    {
        foreach (var tx in transactions)
        {
            var rule = _rules.FirstOrDefault(r => _matcher.Matches(r, tx));
            tx.Category = rule?.Category ?? UncategorizedCategory;
            tx.Subcategory = rule?.Subcategory ?? UncategorizedSubcategory;
            tx.MatchedRule = rule?.Name ?? "";
            tx.HasMatchedRule = rule is not null;
        }
    }
}
