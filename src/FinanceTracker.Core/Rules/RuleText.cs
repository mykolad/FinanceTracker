using System.Text;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;

namespace FinanceTracker.Rules;

/// <summary>A piece of a rule's sentence. The parts the user chose are shown as tokens.</summary>
public readonly record struct SentencePart(string Text, bool IsToken);

/// <summary>Rules as the plain sentences the editor shows: "When description contains any of X and money goes out → file as Y".</summary>
public static class RuleText
{
    public static readonly IReadOnlyList<(string Field, string Label)> Fields =
    [
        (RuleFields.Text, "description or counterparty"), (RuleFields.Description, "description"), (RuleFields.Counterparty, "counterparty"),
        (RuleFields.Account, "account"), (RuleFields.Reference, "reference"), (RuleFields.Bank, "bank"),
    ];

    public static readonly IReadOnlyList<(string Op, string Label)> Ops =
    [
        (RuleOps.ContainsAny, "contains any of"), (RuleOps.Contains, "contains"), (RuleOps.Is, "is"), (RuleOps.StartsWith, "starts with"),
    ];

    public static readonly IReadOnlyList<(string? Direction, string Label)> Directions =
        [("out", "money goes out"), ("in", "money comes in"), (null, "either way")];

    public static IReadOnlyList<SentencePart> Sentence(AppRule rule, CategoryTree tree, Func<decimal, string> money)
    {
        var parts = new List<SentencePart> { new("When ", false) };
        var needsAnd = false;
        void And()
        {
            if (needsAnd)
                parts.Add(new(" and ", false));
            needsAnd = true;
        }
        void Token(string text) => parts.Add(new(text, true));
        void Plain(string text) => parts.Add(new(text, false));

        foreach (var condition in rule.Conditions)
        {
            And();
            if (condition.Field == RuleFields.Category)
            {
                Plain("category is ");
                Token(string.Join(" or ", condition.Values.Select(v => tree.Find(v) is null ? "a deleted category" : tree.Path(v))));
                continue;
            }
            Token(Fields.FirstOrDefault(f => f.Field == condition.Field).Label ?? condition.Field);
            Plain($" {Ops.FirstOrDefault(o => o.Op == condition.Op).Label ?? condition.Op} ");
            Token(FormatWords(condition.Values));
        }
        if (!string.IsNullOrEmpty(rule.Regex))
        {
            And();
            Plain("text matches ");
            Token(rule.Regex);
        }
        if (rule.Direction is not null)
        {
            And();
            Token(Directions.FirstOrDefault(d => d.Direction == rule.Direction).Label ?? rule.Direction);
        }
        if (rule.AmountMin is not null || rule.AmountMax is not null)
        {
            And();
            Plain("amount is ");
            Token((rule.AmountMin, rule.AmountMax) switch
            {
                ({ } min, { } max) => $"{money(min)} to {money(max)}",
                ({ } min, null) => $"{money(min)} or more",
                _ => $"{money(rule.AmountMax!.Value)} or less",
            });
        }
        if (!needsAnd)
            Plain("…");
        if (rule.Kind == RuleKind.Tag)
        {
            Plain(rule.Tag is null ? " → leave " : " → tag ");
            Token(rule.Tag ?? "untagged");
        }
        else if (tree.Leaf(rule.CategoryId) is { } leaf)
        {
            Plain(" → file as ");
            Token(tree.Path(leaf.Id));
        }
        else
        {
            Plain(" → leave ");
            Token(Categorizer.UncategorizedCategory);
        }
        return parts;
    }

    /// <summary>Only what a rule looks for: "description contains X and money goes out".</summary>
    public static string Condition(AppRule rule, CategoryTree tree, Func<decimal, string> money) =>
        string.Concat(Sentence(rule, tree, money).Skip(1).TakeWhile(p => p.IsToken || !p.Text.StartsWith(" → ", StringComparison.Ordinal)).Select(p => p.Text));

    /// <summary>Words for a text box, separated by commas. One with a comma or outer spaces in it is put in quotes.</summary>
    public static string FormatWords(IEnumerable<string> words) =>
        string.Join(", ", words.Select(w => w.Contains(',') || w.Contains('"') || w != w.Trim() ? $"\"{w.Replace("\"", "\"\"")}\"" : w));

    public static List<string> ParseWords(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var inQuotes = false;
        var wasQuoted = false;
        void End()
        {
            var value = wasQuoted ? word.ToString() : word.ToString().Trim();
            if (value != "")
                words.Add(value);
            word.Clear();
            wasQuoted = false;
        }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes && c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                word.Append(text[i++]);
            else if (inQuotes && c == '"')
                inQuotes = false;
            else if (inQuotes)
                word.Append(c);
            // A quote opens only at the start of a word; inside one it is just a character.
            else if (c == '"' && string.IsNullOrWhiteSpace(word.ToString()) && !wasQuoted)
                (inQuotes, wasQuoted) = (true, word.Clear() is not null);
            else if (c == ',')
                End();
            else if (!wasQuoted || !char.IsWhiteSpace(c))
                word.Append(c);
        }
        End();
        return words.Distinct().ToList();
    }
}
