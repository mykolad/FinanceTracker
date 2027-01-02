using System.Text.Json;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

/// <param name="Ids">The merchant's payments that the answer is for.</param>
/// <param name="About">What each of them says now, where the user can change that, and otherwise empty. It comes back with the answer.</param>
/// <param name="Left">Merchants still to look at, this one included.</param>
/// <param name="Choices">What the answer's category has to be one of.</param>
public sealed record SuggestQuestion(IReadOnlyList<string> Ids, IReadOnlyList<string> About, int Left, string Instructions, string Prompt, IReadOnlyList<string> Choices);

/// <param name="Next">Null when nothing is left.</param>
/// <param name="HasNews">Payments got a suggestion from the user's own history, so the lists have to be read again, also with nothing left to ask.</param>
public sealed record SuggestStep(SuggestQuestion? Next, bool HasNews);

/// <param name="Filed">What the user filed it as. More than one for a merchant that goes different ways.</param>
/// <param name="Windows">What the model of the Windows app suggested for it at the time, or null when it wasn't asked or had no answer.</param>
public sealed record MeasureQuestion(string Id, string Title, string Prompt, IReadOnlyList<string> Filed, Measured? Windows);

public sealed record MeasureAnswer(string Instructions, IReadOnlyList<string> Choices, IReadOnlyList<MeasureQuestion> Questions);

/// <param name="Category">What was answered, or null when it is none of the categories.</param>
/// <param name="IsNear">Not right, but in the same group, such as another kind of Groceries.</param>
public sealed record Measured(string? Category, bool IsRight, bool IsNear);

/// <summary>
/// Categories from Apple's model on the device, for what nothing else covers. Asking it is Swift's part. What is asked, how the answer is checked and
/// what comes first are as in the Windows app: the user's own history, then the model, merchant by merchant (<see cref="ModelTurn"/>).
/// </summary>
public static class SuggestPage
{
    private const string AskedAbout = "askedAppleModel";
    private const int Examples = 24, FewExamples = 6, Measures = 100;

    /// <summary>The merchant to ask about next, the one with the most payments first.</summary>
    /// <param name="isShort">With few examples, for a model that said the question is too long.</param>
    public static SuggestStep Step(Workspace data, bool isShort = false)
    {
        var asked = Asked(data);
        var history = new HistorySuggester(data.Tree, data.Rows);
        var open = data.Rows.Where(r => r.LacksSuggestion && !asked.Contains(r.Id)).GroupBy(r => ModelSubject.Of(r.Tx)).OrderByDescending(g => g.Count())
            .Select(g => (Rows: g.ToList(), Own: g.Select(r => (r.Id, Suggestion: history.SuggestSame(r.Tx)?.MadeFor(r.Tx))).ToList())).ToList();
        bool IsToAsk((List<LedgerRow> Rows, List<(string, Suggestion? Suggestion)> Own) group) =>
            ModelTurn.MayAsk(group.Rows[0].Tx) && group.Own.Any(o => o.Suggestion is not { Confidence: Confidence.High });
        var known = open.Where(g => !IsToAsk(g)).SelectMany(g => g.Own).Where(o => o.Suggestion is not null).Select(o => (o.Id, o.Suggestion!)).ToList();
        var toAsk = open.Where(IsToAsk).Select(g => g.Rows).ToList();
        SuggestQuestion? next = null;
        if (toAsk.Count > 0)
        {
            var tx = toAsk[0][0].Tx;
            next = new([.. toAsk[0].Select(r => r.Id)], [.. toAsk[0].Select(r => AboutOf(r))], toAsk.Count, ModelPrompt.System(data.Tree), ModelPrompt.User(tx, data.Tree, history.Examples(tx, isShort ? FewExamples : Examples)), ChoicesOf(data.Tree));
        }
        if (known.Count > 0)
            data.SetSuggestions(known);
        return new(next, known.Count > 0);
    }

    /// <param name="answer">Null when the model had none. It isn't asked about these payments again.</param>
    public static void Answered(Workspace data, IReadOnlyList<string> rowIds, IReadOnlyList<string> about, string? answer)
    {
        // A cash payment that was changed meanwhile is asked about again.
        var changed = data.Rows.Where(r => rowIds.Select((id, i) => (id, i)).Any(a => a.id == r.Id && about[a.i] != AboutOf(r))).Select(r => r.Id).ToHashSet();
        rowIds = [.. rowIds.Where(id => !changed.Contains(id))];
        // Not for what the user has filed meanwhile.
        var rows = data.Rows.Where(r => rowIds.Contains(r.Id) && r.LacksSuggestion).ToList();
        var history = new HistorySuggester(data.Tree, data.Rows);
        var found = new List<(string, Suggestion)>();
        foreach (var row in rows)
        {
            if (ModelTurn.Choose(history.SuggestSame(row.Tx), ModelPrompt.Parse(answer, row.Tx, data.Tree)) is { } suggestion)
                found.Add((row.Id, suggestion.MadeFor(row.Tx)));
        }
        if (found.Count > 0)
            data.SetSuggestions(found);
        data.SetLocal(AskedAbout, JsonSerializer.Serialize([.. Asked(data).Union(rowIds)], AppleJson.Default.ListString));
    }

    private static string AboutOf(LedgerRow row) => Suggestion.About(row.Tx) ?? "";

    private static HashSet<string> Asked(Workspace data) => data.GetLocal(AskedAbout) is { } kept ? [.. JsonSerializer.Deserialize(kept, AppleJson.Default.ListString)!] : [];

    private static IReadOnlyList<string> ChoicesOf(CategoryTree tree) => [.. ModelPrompt.Choices(tree).Distinct()];

    // MARK: How good it is

    /// <summary>
    /// Merchants that the user filed, the newest first, asked as if they were new: none of the examples is the merchant itself. Only spending, and
    /// not where the name alone says what it is, as the model isn't asked about those.
    /// </summary>
    public static MeasureAnswer ToMeasure(Workspace data)
    {
        var (tree, asked) = (data.Tree, Asked(data));
        var merchants = Filed(data).GroupBy(r => Merchant.Key(r.Tx)).OrderByDescending(g => g.Max(r => r.Tx.Date)).ThenBy(g => g.Key, StringComparer.Ordinal).Take(Measures).ToList();
        return new(ModelPrompt.System(tree), ChoicesOf(tree), [.. merchants.Select(g =>
        {
            var row = g.MaxBy(r => r.Tx.Date)!;
            var others = new HistorySuggester(tree, data.Rows.Where(r => Merchant.Key(r.Tx) != g.Key));
            var windows = data.Rows.Where(r => !asked.Contains(r.Id) && r.Tx.Amount < 0 && Merchant.Key(r.Tx) == g.Key && r.Suggestion is { } s && ModelPrompt.IsGuess(s) && tree.Leaf(s.CategoryId) is not null).Select(r => r.Suggestion!.CategoryId).FirstOrDefault();
            return new MeasureQuestion(row.Id, Merchant.Text(row.Tx), ModelPrompt.User(row.Tx, tree, others.Examples(row.Tx, Examples)), [.. g.Select(r => r.CategoryId!).Distinct().Select(tree.ShortPath)],
                windows is null ? null : Compare(tree, windows, g));
        })]);
    }

    /// <summary>Whether an answer is what the user filed the merchant as.</summary>
    public static Measured Measured(Workspace data, string rowId, string? answer)
    {
        var row = data.Rows.FirstOrDefault(r => r.Id == rowId) ?? throw new RefusedException("This payment isn’t there any more.");
        return ModelPrompt.Parse(answer, row.Tx, data.Tree) is { } said ? Compare(data.Tree, said.CategoryId, Filed(data).Where(r => Merchant.Key(r.Tx) == Merchant.Key(row.Tx))) : new(null, false, false);
    }

    private static IEnumerable<LedgerRow> Filed(Workspace data) => data.Rows.Where(r => r is { CategoryId: not null, IsSplit: false, IsPayingBack: false, IsKept: false } && (r.IsUserCategory || r.IsReviewed) && r.Tx.Amount < 0
        && Merchant.IsNamed(r.Tx) && data.Tree.Leaf(r.CategoryId) is not null && data.Tree.SectionOf(r.CategoryId) == CategoryTree.Spending && PlainWords.Suggest(r.Tx, data.Tree) is null);

    private static Measured Compare(CategoryTree tree, string category, IEnumerable<LedgerRow> filed)
    {
        var right = filed.Select(r => r.CategoryId!).ToHashSet();
        return new(tree.ShortPath(category), right.Contains(category), !right.Contains(category) && right.Any(r => tree.Leaf(r)!.ParentId == tree.Leaf(category)!.ParentId));
    }
}
