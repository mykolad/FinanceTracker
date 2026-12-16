using System.Text.Json;
using FinanceTracker.Models;

namespace FinanceTracker.Categorization;

/// <summary>
/// The second, independent axis: Shared vs Private, for splitting the family
/// budget out of everything else.
///
/// Must run AFTER the Categorizer - tag rules can match on the category that was
/// just assigned ("whenCategory": "Home"), which is what keeps tags.json short.
/// </summary>
public sealed class Tagger
{
    public const string Untagged = "Untagged";

    private readonly List<TagRule> _rules;
    private readonly RuleMatcher _matcher = new();

    public string DefaultTag { get; }

    public Tagger(IEnumerable<TagRule> rules, string defaultTag)
    {
        _rules = rules.ToList();
        DefaultTag = string.IsNullOrWhiteSpace(defaultTag) ? Untagged : defaultTag;
    }

    public static TagsConfig ReadConfig(string path) =>
        JsonSerializer.Deserialize<TagsConfig>(File.ReadAllText(path), ConfigJson.Options)
        ?? throw new InvalidOperationException($"Could not read tags from {path}");

    public void Apply(IEnumerable<Transaction> transactions)
    {
        foreach (var tx in transactions)
        {
            var rule = _rules.FirstOrDefault(r => _matcher.Matches(r, tx));
            tx.Tag = rule?.Tag ?? DefaultTag;
            tx.MatchedTagRule = rule?.Name ?? "";
        }
    }
}
