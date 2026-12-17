using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Rules;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

public sealed record LedgerInput(
    IReadOnlyList<Transaction> Transactions,
    CategoryTree Tree,
    IReadOnlyList<AppRule> Rules,
    IReadOnlyDictionary<string, Assignment> Assignments);

/// <summary>
/// Works out every row from the bank's data, the rules and what the user has said. Nothing it
/// decides is stored, which is what keeps the order of precedence safe: the user's own choice,
/// then the rules, then a suggestion. Re-running the rules can't overwrite a choice, and a
/// rule can be tried out by building the ledger with it.
/// </summary>
public static class LedgerBuilder
{
    public static List<LedgerRow> Build(LedgerInput input)
    {
        var matcher = new RuleMatcher();
        var categoryRules = Compile(input.Rules, RuleKind.Category);
        var tagRules = Compile(input.Rules, RuleKind.Tag);
        var rows = input.Transactions
            .Select(tx => Classify(tx, input, matcher, categoryRules, tagRules))
            .ToList();
        PairTransfers(rows);
        FindLikelyTransfers(rows, input);
        return rows;
    }

    internal static List<CompiledRule> Compile(IEnumerable<AppRule> rules, RuleKind kind) =>
        InOrder(rules, kind).Select(r => new CompiledRule(r)).ToList();

    public static IEnumerable<AppRule> InOrder(IEnumerable<AppRule> rules, RuleKind kind) =>
        rules.Where(r => r.Kind == kind).OrderBy(r => r.Order).ThenBy(r => r.Id, StringComparer.Ordinal);

    private static LedgerRow Classify(Transaction tx, LedgerInput input, RuleMatcher matcher,
        List<CompiledRule> categoryRules, List<CompiledRule> tagRules)
    {
        var tree = input.Tree;
        var assignment = input.Assignments.GetValueOrDefault(tx.Id, Assignment.None);
        var categoryId = tree.Leaf(assignment.Category)?.Id;
        var userChose = categoryId is not null;
        // A choice still stands when its category is gone, or when it was to leave the row
        // Uncategorized: a rule filling in would replace the user's decision without a word.
        var isLeftOpen = assignment.Category is not null && !userChose;
        var isLost = isLeftOpen && assignment.Category != Assignment.Uncategorized;
        var source = userChose ? RowSource.You : RowSource.None;
        var reason = userChose ? "You chose this category." : isLost ? "The category you chose was deleted." : "";
        var ruleName = "";
        var confidence = Confidence.High;

        if (!userChose && !isLeftOpen)
        {
            if (categoryRules.FirstOrDefault(r => r.Matches(matcher, tx, tree, null))?.Rule is { } rule)
            {
                // A rule with no category leaves the row Uncategorized on purpose, so that also
                // keeps a suggestion out: the user asked to decide these by hand.
                categoryId = tree.Leaf(rule.CategoryId)?.Id;
                ruleName = rule.Name;
                reason = $"{(rule.Learned ? "Learned rule" : "Rule")} '{rule.Name}'";
                if (categoryId is not null)
                    source = rule.Learned ? RowSource.Learned : RowSource.Rule;
            }
            else if (assignment.Suggestion is { } suggestion && !suggestion.IsOnlyAHint(tree))
            {
                (categoryId, source, confidence, reason) =
                    (suggestion.CategoryId, RowSource.Suggested, suggestion.Confidence, suggestion.Reason);
            }
        }

        var sectionId = categoryId is null ? null : tree.SectionOf(categoryId);
        var split = assignment.Split is { Count: > 1 } lines && lines.Sum(l => l.Amount) == tx.Amount ? lines : [];
        var (tag, tagRuleName) = TagFor(tx, assignment, tree, matcher, tagRules, categoryId, sectionId);

        var row = new LedgerRow
        {
            Tx = tx,
            CategoryId = categoryId,
            SectionId = sectionId,
            Tag = tag,
            Source = split.Count > 0 ? RowSource.You : source,
            Confidence = confidence,
            Reason = split.Count > 0 ? "You split this transaction." : reason,
            RuleName = ruleName,
            TagRuleName = tagRuleName,
            IsUserCategory = userChose,
            IsUserTag = assignment.Tag is not null && sectionId != CategoryTree.Transfers,
            IsReviewed = assignment.Reviewed,
            Suggestion = assignment.Suggestion,
            Split = split,
            LostCategory = split.Count > 0 ? split.Any(l => l.CategoryId is not null && tree.Leaf(l.CategoryId) is null) : isLost,
            IsLeftOpen = isLeftOpen,
        };
        row.Parts = split.Count == 0
            ? [new LedgerPart(row, categoryId, sectionId, tag, tx.Amount)]
            : split.Select(l => Part(row, l, tree)).ToList();
        return row;
    }

    private static LedgerPart Part(LedgerRow row, SplitLine line, CategoryTree tree)
    {
        var leaf = tree.Leaf(line.CategoryId)?.Id;
        var section = leaf is null ? null : tree.SectionOf(leaf);
        return new LedgerPart(row, leaf, section, section == CategoryTree.Transfers ? null : line.Tag, line.Amount);
    }

    /// <summary>The user's tag, then the tag rules, then the category's usual tag. Transfers have none.</summary>
    private static (string? Tag, string RuleName) TagFor(Transaction tx, Assignment assignment, CategoryTree tree,
        RuleMatcher matcher, List<CompiledRule> tagRules, string? categoryId, string? sectionId)
    {
        if (sectionId == CategoryTree.Transfers)
            return (null, "");
        if (assignment.Tag is { } chosen)
            return (chosen, "");
        if (tagRules.FirstOrDefault(r => r.Matches(matcher, tx, tree, categoryId))?.Rule is { } rule)
            return (rule.Tag, rule.Name);
        return (categoryId is null ? null : tree.DefaultTag(categoryId), "");
    }

    // Only rows filed as transfers may pair: two unrelated payments of the same round amount are
    // common in a month, and they would match each other.
    private static void PairTransfers(List<LedgerRow> rows)
    {
        var transfers = rows.Where(r => r.IsTransfer).ToDictionary(r => r.Tx);
        var number = 0;
        foreach (var (left, right) in new TransferMatcher().Pair(transfers.Keys.ToList()).OrderBy(p => p.Out.Date))
        {
            var (a, b) = (transfers[left], transfers[right]);
            a.PairId = b.PairId = $"T{++number:D3}";
            (a.OtherSide, b.OtherSide) = (b, a);
        }
    }

    // A row nobody has filed whose exact amount arrived in, or left, another account is only ever
    // offered as a transfer. Filing it would silently take a real payment out of spending.
    private static void FindLikelyTransfers(List<LedgerRow> rows, LedgerInput input)
    {
        var open = rows.Where(r => r is { CategoryId: null, IsSplit: false }
            && !input.Assignments.GetValueOrDefault(r.Id, Assignment.None).NotTransfer).ToList();
        if (open.Count == 0)
            return;
        var matcher = new TransferMatcher();
        var candidates = rows.Where(r => r.IsOneSided).Concat(open).ToLookup(r => Math.Abs(r.Tx.Amount));
        foreach (var row in open)
        {
            var other = candidates[Math.Abs(row.Tx.Amount)].Where(r => matcher.IsOtherSide(row.Tx, r.Tx))
                .MinBy(r => Math.Abs(r.Tx.Date.DayNumber - row.Tx.Date.DayNumber));
            if (other is not null)
            {
                row.LikelyTransfer = string.Create(CultureInfo.InvariantCulture,
                    $"The same amount {(other.Tx.Amount > 0 ? "arrived in" : "left")} {other.Tx.Account} on {other.Tx.Date:d MMM}.");
            }
            else if (row.Suggestion is { } s && input.Tree.Leaf(s.CategoryId) is { } leaf && input.Tree.SectionOf(leaf.Id) == CategoryTree.Transfers)
            {
                row.LikelyTransfer = s.Reason;
            }
        }
    }
}
