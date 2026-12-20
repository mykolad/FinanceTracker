using System.Text.Json;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Rules;

/// <param name="Problems">What was left out or changed besides the rules, and why, for the user.</param>
public sealed record JsonImport(int CategoriesAdded, int CategoryRules, int TagRules, IReadOnlyList<string> Problems, UndoStep? Undo);

/// <summary>
/// Rules and categories as the console app's three JSON files, both ways. The app's own
/// conditions that the older fields can't express go into "conditions", which both read.
/// </summary>
public static class RuleJson
{
    public static AppRule ToAppRule(Rule rule, string id, double order, string? categoryId) =>
        Common(rule, id, order) with { Kind = RuleKind.Category, CategoryId = categoryId };

    private static AppRule Common(RuleBase rule, string id, double order)
    {
        var conditions = new List<RuleCondition>();
        if (rule.Any is { Count: > 0 })
            conditions.Add(new RuleCondition { Field = RuleFields.Text, Op = RuleOps.ContainsAny, Values = [.. rule.Any] });
        foreach (var word in rule.All ?? [])
            conditions.Add(new RuleCondition { Field = RuleFields.Text, Op = RuleOps.Contains, Values = [word] });
        if (!string.IsNullOrEmpty(rule.Bank))
            conditions.Add(new RuleCondition { Field = RuleFields.Bank, Op = RuleOps.Is, Values = [rule.Bank] });
        if (!string.IsNullOrEmpty(rule.Account))
            conditions.Add(new RuleCondition { Field = RuleFields.Account, Op = RuleOps.Contains, Values = [rule.Account] });
        conditions.AddRange(rule.Conditions ?? []);
        return new AppRule
        {
            Id = id,
            Name = rule.Name,
            Order = order,
            Conditions = conditions,
            Regex = string.IsNullOrEmpty(rule.Regex) ? null : rule.Regex,
            Direction = rule.Direction?.ToLowerInvariant() is "in" or "out" ? rule.Direction.ToLowerInvariant() : null,
            AmountMin = rule.AmountMin,
            AmountMax = rule.AmountMax,
        };
    }

    /// <summary>
    /// Reads any of rules.json, tags.json and categories.json. Categories are added to the tree;
    /// rules replace the ones of their kind.
    /// </summary>
    public static JsonImport Import(Workspace workspace, IEnumerable<string> paths)
    {
        JsonImport result;
        workspace.IsRemembering = false;
        try
        {
            result = ImportFiles(workspace, paths);
        }
        finally
        {
            workspace.IsRemembering = true;
        }
        if (result.Undo is { } undo)
            workspace.Remember(undo);
        return result;
    }

    private static JsonImport ImportFiles(Workspace workspace, IEnumerable<string> paths)
    {
        var problems = new List<string>();
        CategoriesConfig? categories = null;
        RulesConfig? rules = null;
        TagsConfig? tags = null;
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                var text = File.ReadAllText(path);
                using var json = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (json.RootElement.TryGetProperty("categories", out _))
                    categories = JsonSerializer.Deserialize<CategoriesConfig>(text, ConfigJson.Options);
                else if (json.RootElement.TryGetProperty("tags", out _) || json.RootElement.TryGetProperty("defaultTag", out _))
                    tags = JsonSerializer.Deserialize<TagsConfig>(text, ConfigJson.Options);
                else if (json.RootElement.TryGetProperty("rules", out _))
                    rules = JsonSerializer.Deserialize<RulesConfig>(text, ConfigJson.Options);
                else
                    problems.Add($"{name} has no rules, tags or categories in it.");
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                problems.Add(ex is JsonException { LineNumber: { } line } ? $"{name} can't be read: check line {line + 1}." : $"{name} can't be read.");
            }
        }

        var undo = new UndoStep();
        var added = categories is null ? 0 : AddCategories(workspace, categories, problems, undo);
        // By name, as the files refer to them.
        var leaves = workspace.Tree.Leaves
            .ToLookup(l => (workspace.Tree.Find(l.ParentId)!.Name.ToUpperInvariant(), l.Name.ToUpperInvariant()), l => l.Id);
        var nodes = workspace.Tree.Sections.SelectMany(s => workspace.Tree.Children(s.Id)).ToLookup(c => c.Name.ToUpperInvariant(), c => c.Id);

        var categoryRules = new List<AppRule>();
        foreach (var rule in rules?.Rules ?? [])
        {
            var target = leaves[(rule.Category.ToUpperInvariant(), rule.Subcategory.ToUpperInvariant())].FirstOrDefault();
            if (target is null && !rule.Category.Equals(Categorizer.UncategorizedCategory, StringComparison.OrdinalIgnoreCase))
                problems.Add($"Rule '{rule.Name}' was left out: there is no category {rule.Category} › {rule.Subcategory}.");
            else if (AppRule.RegexProblem(rule.Regex) is not null)
                problems.Add($"Rule '{rule.Name}' was left out: its regular expression isn't valid.");
            else
                categoryRules.Add(ToAppRule(rule, AppRule.NewId(), categoryRules.Count, target));
        }
        // An empty list means "no rules". A list none of whose rules could be used doesn't.
        if (rules is not null && (categoryRules.Count > 0 || rules.Rules is not { Count: > 0 }))
            Add(undo, workspace.ReplaceRules(RuleKind.Category, categoryRules));

        var tagRules = new List<AppRule>();
        foreach (var rule in tags?.Rules ?? [])
        {
            if (rule.Tag is not (Tags.Shared or Tags.Private or Tagger.Untagged))
            {
                problems.Add($"Rule '{rule.Name}' was left out: '{rule.Tag}' is neither Shared nor Private.");
                continue;
            }
            var app = Common(rule, AppRule.NewId(), tagRules.Count) with { Kind = RuleKind.Tag, Tag = rule.Tag == Tagger.Untagged ? null : rule.Tag };
            if (rule.WhenCategory is not null || rule.WhenSubcategory is not null)
            {
                var category = rule.WhenCategory?.ToUpperInvariant();
                var ids = rule.WhenSubcategory is null ? nodes[category!].ToList()
                    : leaves.Where(g => (category is null || g.Key.Item1 == category) && g.Key.Item2 == rule.WhenSubcategory.ToUpperInvariant())
                        .SelectMany(g => g).ToList();
                if (ids.Count == 0)
                {
                    problems.Add($"Rule '{rule.Name}' was left out: there is no category {rule.WhenCategory}{(rule.WhenSubcategory is null ? "" : $" › {rule.WhenSubcategory}")}.");
                    continue;
                }
                app.Conditions.Insert(0, new RuleCondition { Field = RuleFields.Category, Op = RuleOps.Is, Values = ids });
            }
            tagRules.Add(app);
        }
        if (tags is not null && (tagRules.Count > 0 || tags.Rules is not { Count: > 0 }))
        {
            // What the file says about rows no rule matches replaces what the categories usually are.
            if (tags.DefaultTag is Tags.Shared or Tags.Private)
            {
                tagRules.Add(new AppRule { Id = AppRule.NewId(), Kind = RuleKind.Tag, Name = "Everything else", Order = tagRules.Count, AmountMin = 0, Tag = tags.DefaultTag });
            }
            else
            {
                if (tags.DefaultTag != Tagger.Untagged)
                    problems.Add($"The default tag '{tags.DefaultTag}' is neither Shared nor Private, so rows no rule matches stay untagged.");
                var categoriesNow = workspace.Tree.Sections.SelectMany(s => workspace.Tree.Children(s.Id)).ToList();
                Add(undo, workspace.SetDefaultTags(categoriesNow.Select(c => (c.Id, (string?)Tags.Depends))
                    .Concat(categoriesNow.SelectMany(c => workspace.Tree.Children(c.Id)).Select(c => (c.Id, (string?)null))).ToList()));
            }
            Add(undo, workspace.ReplaceRules(RuleKind.Tag, tagRules));
        }

        return new JsonImport(added, categoryRules.Count, tagRules.Count, problems, undo.IsEmpty ? null : undo);
    }

    private static int AddCategories(Workspace workspace, CategoriesConfig config, List<string> problems, UndoStep undo)
    {
        var added = 0;
        foreach (var (sectionName, categories) in config.Categories)
        {
            var section = workspace.Tree.Sections.FirstOrDefault(s => s.Name.Equals(sectionName, StringComparison.OrdinalIgnoreCase));
            if (section is null)
            {
                problems.Add($"Section '{sectionName}' was left out: the sections are Income, Spending, Investments and Transfers.");
                continue;
            }
            foreach (var (name, subcategories) in categories.Where(c => c.Key != Categorizer.UncategorizedCategory))
            {
                var existing = workspace.Tree.Sections.SelectMany(s => workspace.Tree.Children(s.Id))
                    .Where(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(c => c.ParentId == section.Id).FirstOrDefault();
                var category = existing?.Id;
                if (existing is not null && existing.ParentId != section.Id)
                {
                    // The section decides which total a payment counts in, so the file's has to hold:
                    // its rules were written for it.
                    problems.Add($"{existing.Name} was moved from {workspace.Tree.Path(existing.ParentId!)} to {section.Name}, where the file has it.");
                    Add(undo, workspace.MoveNode(existing.Id, section.Id, int.MaxValue));
                }
                if (category is null)
                {
                    (var step, category) = workspace.AddNode(section.Id, name);
                    Add(undo, step);
                    added++;
                    // It came with a subcategory of its own name, which the file may not have.
                    if (subcategories.Count > 0 && !subcategories.Contains(name, StringComparer.OrdinalIgnoreCase))
                        Add(undo, workspace.RenameNode(workspace.Tree.Children(category).First().Id, subcategories[0]));
                }
                foreach (var subcategory in subcategories.Where(s => workspace.Tree.NameProblem(s, category) is null))
                {
                    Add(undo, workspace.AddNode(category, subcategory).Undo);
                    added++;
                }
            }
        }
        return added;
    }

    // Undoing several steps at once puts back each entry's value from before the first of them.
    private static void Add(UndoStep undo, UndoStep step)
    {
        if (undo.IsEmpty)
            undo.Nodes.UnionWith(step.Nodes);
        foreach (var (entry, _) in step.Previous)
        {
            if (step.Amended.TryGetValue(entry, out var stamp))
                undo.Amended[entry] = stamp;
            else
                undo.Amended.Remove(entry);
            if (step.Written.TryGetValue(entry, out var at))
                undo.Written[entry] = at;
            if (step.Values.TryGetValue(entry, out var value))
                undo.Values[entry] = value;
            if (step.Replaced.TryGetValue(entry, out var before))
                undo.Replaced.TryAdd(entry, before);
        }
        undo.Previous.AddRange(step.Previous.Where(p => undo.Previous.All(u => u.Entry != p.Entry)).ToList());
    }

    /// <summary>Writes rules.json, tags.json and categories.json into a folder.</summary>
    public static void Export(Workspace workspace, string folder)
    {
        var tree = workspace.Tree;
        // The files have no place for a condition this version doesn't know, and without it a rule matches too much.
        var known = workspace.Rules.Where(r => !r.NeedsNewerApp).ToList();
        (string Category, string Subcategory) Names(string leaf) => (tree.Find(tree.Find(leaf)!.ParentId)!.Name, tree.Find(leaf)!.Name);

        var rules = LedgerBuilder.InOrder(known, RuleKind.Category).Select(r =>
        {
            var (category, subcategory) = tree.Leaf(r.CategoryId) is { } leaf ? Names(leaf.Id)
                : (Categorizer.UncategorizedCategory, Categorizer.UncategorizedSubcategory);
            return Fill(new Rule { Category = category, Subcategory = subcategory }, r);
        }).ToList();

        var tagRules = LedgerBuilder.InOrder(known, RuleKind.Tag).SelectMany(r =>
        {
            var when = r.Conditions.FirstOrDefault(c => c.Field == RuleFields.Category);
            if (when is null)
                return new[] { Fill(new TagRule { Tag = r.Tag ?? Tagger.Untagged }, r) };
            // One value per rule in the file, so a rule for several categories becomes several.
            return when.Values.SelectMany(v => CategoryTree.IsSection(v) ? tree.Children(v).Select(c => c.Id) : [v])
                .Where(v => tree.Find(v) is not null).Select(v => Fill(WhenIn(v, r.Tag ?? Tagger.Untagged), r));
        }).ToList();
        // What each category usually is, after the rules, as in the app.
        var nodes = tree.Sections.SelectMany(s => tree.Children(s.Id)).ToList();
        tagRules.AddRange(nodes.SelectMany(c => tree.Children(c.Id)).Concat(nodes)
            .Where(n => n.DefaultTag is not null)
            .Select(n =>
            {
                // "It depends" is written out too: without it a subcategory would fall to its category's tag.
                var rule = WhenIn(n.Id, n.DefaultTag == Tags.Depends ? Tagger.Untagged : n.DefaultTag!);
                rule.Name = n.DefaultTag == Tags.Depends ? $"{tree.ShortPath(n.Id)} depends" : $"{tree.ShortPath(n.Id)} is usually {n.DefaultTag}";
                return rule;
            }));

        TagRule WhenIn(string id, string tag) => tree.Leaf(id) is not null
            ? new TagRule { WhenCategory = Names(id).Category, WhenSubcategory = Names(id).Subcategory, Tag = tag }
            : new TagRule { WhenCategory = tree.Find(id)!.Name, Tag = tag };

        Directory.CreateDirectory(folder);
        Write("rules", new RulesConfig { Rules = rules });
        Write("tags", new TagsConfig { Tags = [Tags.Shared, Tags.Private, Tagger.Untagged], Rules = tagRules });
        Write("categories", tree.ToConfig());

        void Write<T>(string name, T config) =>
            File.WriteAllText(Path.Combine(folder, $"{name}.json"), JsonSerializer.Serialize(config, ExportOptions));
    }

    private static readonly JsonSerializerOptions ExportOptions = new(ConfigJson.Options)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static T Fill<T>(T target, AppRule rule) where T : RuleBase
    {
        target.Name = rule.Name;
        target.Regex = rule.Regex;
        target.Direction = rule.Direction;
        target.AmountMin = rule.AmountMin;
        target.AmountMax = rule.AmountMax;
        foreach (var c in rule.Conditions.Where(c => c.Field != RuleFields.Category))
        {
            switch (c)
            {
                case { Field: RuleFields.Text, Op: RuleOps.ContainsAny } when target.Any is null:
                    target.Any = c.Values;
                    break;
                case { Field: RuleFields.Text, Op: RuleOps.Contains, Values.Count: 1 }:
                    (target.All ??= []).Add(c.Values[0]);
                    break;
                case { Field: RuleFields.Bank, Op: RuleOps.Is, Values.Count: 1 } when target.Bank is null:
                    target.Bank = c.Values[0];
                    break;
                case { Field: RuleFields.Account, Op: RuleOps.Contains, Values.Count: 1 } when target.Account is null:
                    target.Account = c.Values[0];
                    break;
                default:
                    (target.Conditions ??= []).Add(c);
                    break;
            }
        }
        return target;
    }
}
