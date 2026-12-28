using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Rules;

/// <param name="Matches">Rows the rule's conditions hold for.</param>
/// <param name="Applies">Rows it decides: those no rule above it took first.</param>
/// <param name="BlockedBy">For a rule that never applies, the rule above that takes most of its rows.</param>
public sealed record RuleStats(int Matches, int Applies, string? BlockedBy)
{
    public bool NeverApplies => Matches > 0 && Applies == 0;
}

/// <summary>What an edited rule does: the rows it matches, and every row the edit changes.</summary>
/// <param name="Matches">The rule's rows before and after the edit, newest first.</param>
/// <param name="Changes">How many rows change, by where they were: "Uncategorized" 12, "Eating out" 2.</param>
public sealed record RulePreview(RuleStats Stats, IReadOnlyList<(LedgerRow Before, LedgerRow After)> Matches,
    int ChangedRows, IReadOnlyList<(string From, int Rows)> Changes);

public static class RuleAnalysis
{
    /// <summary>How every rule of a kind fares over all rows, whether or not the user has overridden some by hand.</summary>
    public static Dictionary<string, RuleStats> Analyse(IReadOnlyList<LedgerRow> rows, CategoryTree tree, IEnumerable<AppRule> rules, RuleKind kind)
    {
        var compiled = LedgerBuilder.Compile(rules, kind);
        var matches = new int[compiled.Count];
        var applies = new int[compiled.Count];
        var takenBy = compiled.Select(_ => new Dictionary<int, int>()).ToArray();
        var matcher = new RuleMatcher();
        foreach (var row in rows)
        {
            if (kind == RuleKind.Tag && !CategoryTree.HasTags(row.SectionId))
                continue;
            var winner = -1;
            // As when filing: money back is asked of the rules once none matches it as it is.
            var isRefund = row.Tx.Amount > 0 && (kind == RuleKind.Category || row.SectionId == CategoryTree.Spending)
                && !compiled.Any(c => c.Matches(matcher, row.Tx, tree, row.CategoryId));
            for (var i = 0; i < compiled.Count; i++)
            {
                if (!(isRefund ? compiled[i].MatchesRefund(matcher, row.Tx, tree, row.CategoryId) : compiled[i].Matches(matcher, row.Tx, tree, row.CategoryId)))
                    continue;
                matches[i]++;
                if (winner < 0)
                {
                    winner = i;
                    applies[i]++;
                }
                else
                {
                    takenBy[i][winner] = takenBy[i].GetValueOrDefault(winner) + 1;
                }
            }
        }
        return compiled.Select((c, i) => (c.Rule.Id, Stats: new RuleStats(matches[i], applies[i],
                matches[i] > 0 && applies[i] == 0 ? compiled[takenBy[i].MaxBy(t => t.Value).Key].Rule.Id : null)))
            .ToDictionary(x => x.Id, x => x.Stats);
    }

    /// <summary>Tries out a set of rules in which <paramref name="editedId"/> is new or changed. Nothing is saved.</summary>
    public static RulePreview Preview(LedgerInput input, IReadOnlyList<LedgerRow> before, IReadOnlyList<AppRule> rules, string editedId)
    {
        var edited = rules.Single(r => r.Id == editedId);
        // Saving it makes it the user's latest word, over earlier choices too, so the preview has to as well.
        if (input.Rules.FirstOrDefault(r => r.Id == editedId) is not { } saved || !saved.SameAs(edited))
        {
            edited = edited with { ChangedAt = AppRule.JustNow };
            rules = rules.Select(r => r.Id == editedId ? edited : r).ToList();
        }
        // Built from the same input, so the rows line up.
        var after = LedgerBuilder.Build(input with { Rules = rules });
        var stats = Analyse(after, input.Tree, rules, edited.Kind)[editedId];
        var rule = new CompiledRule(edited);
        var all = LedgerBuilder.Compile(rules, edited.Kind);
        var matcher = new RuleMatcher();
        var matches = new List<(LedgerRow, LedgerRow)>();
        var changes = new Dictionary<string, int>();
        for (var i = 0; i < after.Count; i++)
        {
            var row = after[i];
            // The same rows as Analyse counts: money back is asked of the rules once none matches it as it is.
            if ((edited.Kind == RuleKind.Category || CategoryTree.HasTags(row.SectionId)) && (rule.Matches(matcher, row.Tx, input.Tree, row.CategoryId)
                || ((edited.Kind == RuleKind.Category || row.SectionId == CategoryTree.Spending) && rule.MatchesRefund(matcher, row.Tx, input.Tree, row.CategoryId)
                    && !all.Any(r => r.Matches(matcher, row.Tx, input.Tree, row.CategoryId)))))
                matches.Add((before[i], after[i]));
            var isChanged = edited.Kind == RuleKind.Category ? before[i].CategoryId != after[i].CategoryId : before[i].Tag != after[i].Tag;
            isChanged |= !before[i].Split.SequenceEqual(after[i].Split);
            if (!isChanged)
                continue;
            var from = before[i].IsSplit ? "Split" : edited.Kind == RuleKind.Tag ? before[i].Tag ?? "untagged" : CategoryName(input.Tree, before[i].CategoryId);
            changes[from] = changes.GetValueOrDefault(from) + 1;
        }
        return new RulePreview(stats, matches, changes.Values.Sum(),
            changes.OrderByDescending(c => c.Value).Select(c => (c.Key, c.Value)).ToList());
    }

    /// <summary>Every row that would be filed otherwise with these rules, newest first. Nothing is saved.</summary>
    public static IReadOnlyList<(LedgerRow Before, LedgerRow After)> Changes(LedgerInput input, IReadOnlyList<LedgerRow> before, IReadOnlyList<AppRule> rules) =>
        before.Zip(LedgerBuilder.Build(input with { Rules = rules }))
            // One that stays where it is can still go back to being a guess for the user to confirm.
            .Where(p => !p.First.IsFiledLike(p.Second) || p.First.NeedsReview != p.Second.NeedsReview).ToList();

    private static string CategoryName(CategoryTree tree, string? leafId) =>
        leafId is null ? Categorizer.UncategorizedCategory : tree.SelfAndAncestors(leafId).ElementAt(1).Name;

    /// <summary>
    /// A rule that files into Transfers or Investments on wording banks use for any payment. It would
    /// take payments to other people out of spending, so it also has to say who the money went to.
    /// </summary>
    public static bool NeedsOwnName(AppRule rule, CategoryTree tree) =>
        rule.Kind == RuleKind.Category && tree.Leaf(rule.CategoryId) is { } leaf
        && tree.SectionOf(leaf.Id) is CategoryTree.Transfers or CategoryTree.Investments
        && string.IsNullOrEmpty(rule.Regex)
        && !rule.Conditions.Any(c => c.Field == RuleFields.Counterparty && !c.Values.All(BankWording.IsGeneric))
        && rule.Conditions.Any(c => c.Field is RuleFields.Text or RuleFields.Description && c.Values.Any(BankWording.IsGeneric));

    /// <summary>The condition "Add your name" adds. Banks write a name either way round.</summary>
    public static RuleCondition OwnNameCondition(IEnumerable<string> names)
    {
        static string[] BothWays(string name)
        {
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return words.Length < 2 ? [name.Trim()] : [string.Join(' ', words), $"{words[^1]} {string.Join(' ', words[..^1])}"];
        }
        return new RuleCondition
        {
            Field = RuleFields.Counterparty,
            Op = RuleOps.ContainsAny,
            Values = names.SelectMany(BothWays).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    /// <summary>
    /// The rule that files every row like this one the same way: keyed on the counterparty, or on the
    /// description when there is none. Null when the text is only a bank's wording for any payment.
    /// </summary>
    /// <summary>The rule for only those payments that have this description too.</summary>
    public static AppRule WithDescription(AppRule rule, Models.Transaction tx)
    {
        var text = tx.Description.Trim();
        var stem = Merchant.Stem(text);
        return rule with
        {
            Name = stem,
            Conditions = [.. rule.Conditions, new RuleCondition { Field = RuleFields.Description, Op = stem == text ? RuleOps.Is : RuleOps.StartsWith, Values = [stem] }],
        };
    }

    public static AppRule? FromRow(LedgerRow row, double order, bool learned)
    {
        var text = Merchant.Text(row.Tx);
        if (!Merchant.IsNamed(row.Tx))
            return null;
        var stem = Merchant.Stem(text);
        return new AppRule
        {
            Id = AppRule.NewId(),
            Name = stem,
            Order = order,
            Learned = learned,
            Conditions =
            [
                new RuleCondition
                {
                    Field = Merchant.IsCounterparty(row.Tx) ? RuleFields.Counterparty : RuleFields.Description,
                    Op = stem == text ? RuleOps.Is : RuleOps.StartsWith,
                    Values = [stem],
                },
            ],
            Direction = row.Tx.Amount < 0 ? "out" : "in",
            CategoryId = row.CategoryId,
        };
    }
}
