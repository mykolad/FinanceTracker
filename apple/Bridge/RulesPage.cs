using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

/// <param name="Rules">In the order they are checked in.</param>
/// <param name="TagRules">Those that say Shared or Private and no category, as the Windows app can make. They can only be removed here.</param>
public sealed record RulesAnswer(IReadOnlyList<RuleLine> Rules, IReadOnlyList<RuleLine> TagRules);

/// <param name="Number">Its place in the order, from 1.</param>
/// <param name="Section">What the list is put together by, such as "Spending".</param>
/// <param name="Rank">Its place in the list by category.</param>
/// <param name="Extra">Such as an amount: "up to 10.00". <paramref name="From"/> and <paramref name="To"/> are what it is made of.</param>
/// <param name="Payments">That it files, unless the user filed them by hand.</param>
/// <param name="State"><c>used</c>, <c>unused</c> when nothing fitted so far, <c>never</c> when a rule above it takes everything, <c>newer</c> when only a newer version of the app can check it.</param>
/// <param name="BlockedBy">The number of the rule above that takes most of what it fits.</param>
public sealed record RuleLine(string Id, int Number, string Name, string Section, int Rank, string Category, string Icon, string? Direction, string? From, string? To, string? Tag, int Payments, string State, int? BlockedBy);

/// <summary>What the sheet of a rule starts with.</summary>
/// <param name="Match"><c>is</c>, <c>contains</c> or <c>starts</c>.</param>
/// <param name="Name">Several are separated by commas.</param>
/// <param name="Others">Conditions that the sheet can take away and not change.</param>
public sealed record RuleSheet(string? Id, string Match, string Name, string? Direction, string? From, string? To, CategoryChoice? Category, string? Tag, IReadOnlyList<RuleOther> Others, bool CanSave);

public sealed record RuleOther(string Id, string Text);

/// <param name="Without">The <see cref="RuleOther.Id"/>s that were taken away.</param>
/// <param name="FromRow">The payment that a new one is made from.</param>
/// <param name="Moves">Whether payments that something else filed go along.</param>
public sealed record RuleWish(string? Id, string Match, string Name, string? Direction, string? From, string? To, string? Category, string? Tag, IReadOnlyList<string>? Without = null, bool Moves = true);

/// <param name="Fits">Payments that it is true of.</param>
/// <param name="Taken">Those of them that a rule above it files.</param>
/// <param name="TakenBy">The name of the one that takes most.</param>
/// <param name="Yours">Those of them that the user filed somewhere else by hand. They stay.</param>
/// <param name="Moving">Where those are now that would go somewhere else.</param>
/// <param name="CanLeave">Whether they can also stay where they are.</param>
/// <param name="IsAnyPayment">It goes by a bank's word for any payment and would take money out of spending.</param>
/// <param name="Problem">Why it can't be saved, or null.</param>
public sealed record RuleTry(int Fits, int Taken, string? TakenBy, int Yours, int ToMove, int ToRetag, IReadOnlyList<PlaceCount> Moving, bool CanLeave, string? UsualTag, bool IsAnyPayment, string? Problem);

/// <param name="Name">Empty for those without a category.</param>
public sealed record PlaceCount(string Name, int Count);

public sealed record RulesImported(int Rules, int TagRules, int Categories, IReadOnlyList<string> Problems);

/// <summary>
/// Which rules there are and what a new one would do. A rule here is one about a category. A tag beside it is kept as a rule of its own, as in
/// the Windows app, that is only about payments in that category.
/// </summary>
public static class RulesPage
{
    private const string TagSuffix = "-tag";

    public static RulesAnswer Answer(Workspace data)
    {
        var tree = data.Tree;
        var rules = LedgerBuilder.InOrder(data.Rules, RuleKind.Category);
        var numbers = rules.Select((r, i) => (r.Id, Number: i + 1)).ToDictionary(r => r.Id, r => r.Number);
        var stats = RuleAnalysis.Analyse(data.Rows, tree, rules, RuleKind.Category);
        var ranks = tree.Sections.SelectMany(s => tree.ShownChildren(s.Id)).SelectMany(c => tree.LeavesUnder(c.Id)).Select((l, i) => (l.Id, i)).ToDictionary(l => l.Id, l => l.i);
        var tags = data.Rules.Where(r => r.Kind == RuleKind.Tag).ToDictionary(r => r.Id);
        RuleLine Line(AppRule rule, int number, RuleStats? its) => new(rule.Id, number, NameOf(rule, tree), tree.Leaf(rule.CategoryId) is { } leaf ? tree.Find(tree.SectionOf(leaf.Id))!.Name : "", ranks.GetValueOrDefault(rule.CategoryId ?? "", int.MaxValue),
            rule.Kind == RuleKind.Tag ? $"Always {rule.Tag ?? "without a tag"}" : tree.Leaf(rule.CategoryId) is { } to ? tree.PathInSection(to.Id) : "Left for you to decide", TransactionsPage.IconName(CategoryIcons.Of(tree, rule.CategoryId)),
            rule.Direction, Said(rule.AmountMin), Said(rule.AmountMax), tags.GetValueOrDefault(rule.Id + TagSuffix)?.Tag, its?.Applies ?? 0,
            rule.NeedsNewerApp ? "newer" : its is null or { Matches: 0 } ? "unused" : its.NeverApplies ? "never" : "used", its?.BlockedBy is { } by && numbers.TryGetValue(by, out var above) ? above : null);
        var tagRules = LedgerBuilder.InOrder(data.Rules, RuleKind.Tag).Where(r => !IsBeside(r, numbers.Keys)).ToList();
        var tagStats = RuleAnalysis.Analyse(data.Rows, tree, data.Rules, RuleKind.Tag);
        return new([.. rules.Select(r => Line(r, numbers[r.Id], stats.GetValueOrDefault(r.Id)))], [.. tagRules.Select((r, i) => Line(r, i + 1, tagStats.GetValueOrDefault(r.Id)))]);
    }

    private static bool IsBeside(AppRule rule, ICollection<string> rules) => rule.Id.EndsWith(TagSuffix, StringComparison.Ordinal) && rules.Contains(rule.Id[..^TagSuffix.Length]);

    /// <summary>"FRESHMART", "Contains MARKET", or what it looks for where that is something else.</summary>
    /// <param name="words">Of several names, the one that has these is said first.</param>
    internal static string NameOf(AppRule rule, CategoryTree tree, string[]? words = null)
    {
        if (rule.NeedsNewerApp)
            return rule.Name == "" ? "Made by a newer version" : rule.Name;
        if (NameIn(rule) is not { } name)
            return RuleText.Condition(rule, tree, TransactionsPage.Amount) is { Length: > 0 } said ? char.ToUpperInvariant(said[0]) + said[1..] : rule.Name;
        var values = name.Values.OrderByDescending(v => words is not null && words.All(w => string.Join(' ', RowSearch.Words(v)).Contains(w, StringComparison.Ordinal))).ToList();
        var text = string.Join(", ", values.Take(3)) + (values.Count > 3 ? $" and {values.Count - 3} more" : "");
        return name.Op switch { RuleOps.Is => text, RuleOps.StartsWith => $"Starts with {text}", _ => $"Contains {text}" };
    }

    // The condition that the sheet shows as the merchant.
    private static RuleCondition? NameIn(AppRule rule) => rule.Conditions.FirstOrDefault(c => c is { Field: RuleFields.Text or RuleFields.Description or RuleFields.Counterparty, Values.Count: > 0 });

    /// <summary>What a rule files today, whichever way else it could have been filed.</summary>
    internal static IEnumerable<LedgerRow> FiledBy(Workspace data, string ruleId) => data.Rows.Where(r => r.RuleId == ruleId && !r.IsUserCategory);

    public static RuleSheet Open(Workspace data, string ruleId) => Sheet(data, Find(data, ruleId));

    private static AppRule Find(Workspace data, string ruleId) => data.Rules.FirstOrDefault(r => r.Id == ruleId) ?? throw new RefusedException("This rule isn’t there any more.");

    /// <summary>A rule that would file more payments like this one.</summary>
    public static RuleSheet FromRow(Workspace data, string rowId)
    {
        var row = data.Rows.First(r => r.Id == rowId);
        var start = RuleAnalysis.FromRow(row, 0, learned: false);
        // What is learned of a person goes by what the payment says too.
        if (start is not null && data.GoesByText(row))
            start = RuleAnalysis.WithDescription(start, row.Tx);
        start ??= new AppRule
        {
            Id = "", CategoryId = row.CategoryId, Direction = row.Tx.Amount < 0 ? "out" : "in", Conditions = [new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Is, Values = [row.Tx.Description] }],
        };
        return Sheet(data, start) with { Id = null };
    }

    private static RuleSheet Sheet(Workspace data, AppRule rule)
    {
        var name = NameIn(rule);
        return new(rule.Id, name?.Op switch { RuleOps.Is => "is", RuleOps.StartsWith => "starts", _ => "contains" }, name is null ? "" : RuleText.FormatWords(name.Values), rule.Direction, Said(rule.AmountMin), Said(rule.AmountMax),
            data.Tree.Leaf(rule.CategoryId) is { } leaf ? TransactionsPage.Choice(data.Tree, leaf.Id) : null, data.Rules.FirstOrDefault(r => r.Id == rule.Id + TagSuffix)?.Tag, Others(data, rule), !rule.NeedsNewerApp && rule.Kind == RuleKind.Category);
    }

    private static List<RuleOther> Others(Workspace data, AppRule rule)
    {
        var name = NameIn(rule);
        List<RuleOther> others = [.. rule.Conditions.Select((c, i) => (c, i)).Where(c => c.c != name).Select(c => new RuleOther($"{c.i}", Capital(RuleText.Condition(new AppRule { Id = "", Conditions = [c.c] }, data.Tree, TransactionsPage.Amount))))];
        if (!string.IsNullOrEmpty(rule.Regex))
            others.Add(new("regex", $"Text matches {rule.Regex}"));
        return others;
    }

    private static string Capital(string text) => text == "" ? "" : char.ToUpperInvariant(text[0]) + text[1..];
    private static string? Said(decimal? amount) => amount is { } a ? TransactionsPage.Amount(a) : null;

    /// <summary>What it would do. Nothing is saved.</summary>
    public static RuleTry Try(Workspace data, RuleWish wish)
    {
        var usual = data.SharesCosts && data.Tree.Leaf(wish.Category) is { } leaf && data.Tree.SectionOf(leaf.Id) is CategoryTree.Income or CategoryTree.Spending ? data.Tree.DefaultTag(wish.Category!) : null;
        if (ProblemOf(data, wish) is { } problem)
            return new(0, 0, null, 0, 0, 0, [], false, usual, false, problem);
        var rule = Read(data, wish);
        // Under its own id until it has one: the preview takes one that isn't saved for the user's latest word.
        var (rules, _) = WithTag(data, wish, rule);
        // The one for the tag is as new as the other, if anything about it is.
        var all = data.Rules.Where(r => r.Id != rule.Id && r.Id != rule.Id + TagSuffix).Append(rule)
            .Concat(rules.Skip(1).Select(t => data.Rules.FirstOrDefault(r => r.Id == t.Id) is { } saved && saved.SameAs(t) ? saved : t with { ChangedAt = AppRule.JustNow })).ToList();
        var preview = RuleAnalysis.Preview(data.Input, data.Rows, all, rule.Id);
        var moving = preview.Matches.Where(m => m.Before.CategoryId != m.After.CategoryId || m.Before.IsSplit != m.After.IsSplit).ToList();
        var retagged = preview.Matches.Except(moving).Count(m => m.Before.CategoryId is not null && !m.Before.IsSplit && m.Before.Tag is not null && m.Before.Tag != m.After.Tag);
        return new(preview.Stats.Matches, preview.Stats.Matches - preview.Stats.Applies, preview.Stats.BlockedBy is { } by ? NameOf(all.First(r => r.Id == by), data.Tree) : null,
            preview.Matches.Count(m => (m.Before.IsUserCategory || m.Before.IsSplit) && m.After.CategoryId != rule.CategoryId), moving.Count, retagged,
            [.. moving.GroupBy(m => m.Before.CategoryId).OrderByDescending(g => g.Count()).Select(g => new PlaceCount(g.Key is { } id ? data.Tree.PathInSection(id) : "", g.Count()))],
            data.Tree.SectionOf(rule.CategoryId!) != CategoryTree.Transfers && (retagged > 0 || moving.Any(m => m.Before.CategoryId is not null)), usual, RuleAnalysis.NeedsOwnName(rule, data.Tree), null);
    }

    // The rule, with the one for its tag when it has one, and the one that is saved for the tag so far.
    private static (List<AppRule> Rules, AppRule? Beside) WithTag(Workspace data, RuleWish wish, AppRule rule)
    {
        List<AppRule> rules = [rule];
        var beside = data.Rules.FirstOrDefault(r => r.Id == rule.Id + TagSuffix);
        if (wish.Tag is not null)
            rules.Add(rule with { Id = rule.Id + TagSuffix, Kind = RuleKind.Tag, Tag = wish.Tag, CategoryId = null, Order = beside?.Order ?? data.TopOrder(RuleKind.Tag), Conditions = [.. rule.Conditions, new RuleCondition { Field = RuleFields.Category, Op = RuleOps.Is, Values = [rule.CategoryId!] }] });
        return (rules, beside);
    }

    public static string Save(Workspace data, RuleWish wish)
    {
        if (ProblemOf(data, wish) is { } problem)
            throw new RefusedException(problem);
        var isNew = wish.Id is null;
        var rule = Read(data, wish);
        var (rules, beside) = WithTag(data, wish, rule);
        data.Gather();
        if (wish.Moves)
            data.SaveRules(rules);
        else
            data.SaveRulesForLater(rules, wish.Tag is null && beside is not null ? [beside.Id] : []);
        if (wish is { Moves: true, Tag: null } && beside is not null)
            data.DeleteRule(beside.Id);
        if (data.KeepGathered() is { } done)
            data.Describe(done, $"Rule for {NameOf(rule, data.Tree)} {(isNew ? "added" : "changed")}");
        return rule.Id;
    }

    public static void Delete(Workspace data, string ruleId)
    {
        var rule = Find(data, ruleId);
        data.Gather();
        data.DeleteRule(ruleId);
        if (data.Rules.Any(r => r.Id == ruleId + TagSuffix))
            data.DeleteRule(ruleId + TagSuffix);
        if (data.KeepGathered() is { } done)
            data.Describe(done, $"Rule for {NameOf(rule, data.Tree)} deleted");
    }

    /// <param name="ruleIds">All rules about categories, the first one first.</param>
    public static void Reorder(Workspace data, IReadOnlyList<string> ruleIds)
    {
        // One that arrived from another device meanwhile stays where it is among the others.
        var known = LedgerBuilder.InOrder(data.Rules, RuleKind.Category).Select(r => r.Id).ToList();
        var order = ruleIds.Where(known.Contains).ToList();
        foreach (var (id, i) in known.Select((id, i) => (id, i)).Where(k => !order.Contains(k.id)))
            order.Insert(Math.Min(i, order.Count), id);
        if (!order.SequenceEqual(known))
            data.Describe(data.Reorder(order), "Order of the rules changed");
    }

    /// <summary>The files of the Windows app, in a folder of their own.</summary>
    public static IReadOnlyList<string> Export(Workspace data, string folder)
    {
        if (data.Tree.NameCollision is { } collision)
            throw new RefusedException($"Two categories have the same name: {collision}. Rename one of them first.");
        Directory.CreateDirectory(folder);
        RuleJson.Export(data, folder);
        return [.. new[] { "rules.json", "tags.json", "categories.json" }.Select(n => Path.Combine(folder, n)).Where(File.Exists)];
    }

    public static RulesImported Import(Workspace data, IReadOnlyList<string> paths)
    {
        var done = RuleJson.Import(data, paths);
        if (done is { CategoryRules: 0, TagRules: 0, CategoriesAdded: 0 })
            throw new RefusedException(done.Problems.Count > 0 ? string.Join("\n", done.Problems) : "There are no rules in this file. Choose rules.json, tags.json or categories.json that Offworld Budget exported.");
        if (done.Undo is { } undo)
            data.Describe(undo, "Rules imported");
        return new(done.CategoryRules, done.TagRules, done.CategoriesAdded, done.Problems);
    }

    private static string? ProblemOf(Workspace data, RuleWish wish)
    {
        var saved = wish.Id is null ? null : data.Rules.FirstOrDefault(r => r.Id == wish.Id);
        if (wish.Id is not null && saved is null)
            return "This rule isn’t there any more.";
        var isAboutElse = saved is not null && Others(data, saved).Any(o => wish.Without?.Contains(o.Id) != true);
        if (RuleText.ParseWords(wish.Name).Count == 0 && !isAboutElse)
            return "Type a merchant, or a part of its name.";
        if (data.Tree.Leaf(wish.Category) is null)
            return "Choose a category.";
        return Amount(wish.From) is { } from && Amount(wish.To) is { } to && from > to ? "The amount from is more than the amount to." : null;
    }

    private static decimal? Amount(string? text) => string.IsNullOrWhiteSpace(text) ? null : Math.Abs(decimal.Parse(text, CultureInfo.InvariantCulture));

    private static AppRule Read(Workspace data, RuleWish wish)
    {
        var saved = wish.Id is null ? null : data.Rules.First(r => r.Id == wish.Id);
        var words = RuleText.ParseWords(wish.Name);
        var name = saved is null ? null : NameIn(saved);
        var op = wish.Match switch { "is" => RuleOps.Is, "starts" => RuleOps.StartsWith, _ => words.Count > 1 ? RuleOps.ContainsAny : RuleOps.Contains };
        // As it was: another way to say the same isn't a change.
        if (name?.Op is RuleOps.ContainsAny or RuleOps.Contains && wish.Match == "contains")
            op = name.Op == RuleOps.ContainsAny || words.Count > 1 ? RuleOps.ContainsAny : name.Op;
        var isSame = name is not null && name.Op == op && name.Values.SequenceEqual(words);
        var conditions = saved?.Conditions.Select((c, i) => (c, i)).Where(c => c.c != name && wish.Without?.Contains($"{c.i}") != true).Select(c => c.c).ToList() ?? [];
        if (words.Count > 0)
        {
            // Where it was, so that what the sheet knows of the others stays true.
            conditions.Insert(name is null ? 0 : Math.Min(saved!.Conditions.IndexOf(name), conditions.Count), isSame ? name! : new RuleCondition { Field = FieldOf(data, op, words, name), Op = op, Values = words });
        }
        return (saved ?? new AppRule { Id = AppRule.NewId(), Order = data.TopOrder(RuleKind.Category) }) with
        {
            Name = words.Count == 0 ? saved?.Name ?? "" : isSame ? saved!.Name : words[0], Conditions = conditions, Regex = wish.Without?.Contains("regex") == true ? null : saved?.Regex, Direction = wish.Direction,
            AmountMin = Amount(wish.From), AmountMax = Amount(wish.To), CategoryId = wish.Category,
        };
    }

    // A whole name is in one of the two places that banks have for it. A part of one is looked for in both.
    private static string FieldOf(Workspace data, string op, List<string> words, RuleCondition? before)
    {
        if (op is RuleOps.Contains or RuleOps.ContainsAny)
            return before is { Op: RuleOps.Contains or RuleOps.ContainsAny } ? before.Field : RuleFields.Text;
        bool Fits(string text) => words.Any(w => op == RuleOps.Is ? text.Trim().Equals(w, StringComparison.OrdinalIgnoreCase) : text.StartsWith(w, StringComparison.OrdinalIgnoreCase));
        var inDescription = data.Rows.Count(r => Fits(r.Tx.Description));
        var inCounterparty = data.Rows.Count(r => Fits(r.Tx.Counterparty));
        return inDescription == inCounterparty && before is { Field: not RuleFields.Text } ? before.Field : inCounterparty > inDescription ? RuleFields.Counterparty : RuleFields.Description;
    }
}
