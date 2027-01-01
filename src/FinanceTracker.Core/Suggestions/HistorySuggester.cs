using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

/// <summary>
/// Suggests from the user's own past rows: the same merchant first, then merchants that share
/// words with it. Needs no model, and says which rows it went by.
/// </summary>
public sealed class HistorySuggester
{
    private readonly CategoryTree _tree;
    private readonly ILookup<string, LedgerRow> _byMerchant;
    private readonly ILookup<string, LedgerRow> _byWord;
    private readonly Lazy<List<(IReadOnlyList<string> Name, List<LedgerRow> Rows)>> _companies;
    private readonly Lazy<List<LedgerRow>> _typical;
    private readonly Lazy<List<LedgerRow>> _people;

    public HistorySuggester(CategoryTree tree, IEnumerable<LedgerRow> rows)
    {
        _tree = tree;
        // Filed by the user or by the user's rules. A suggestion never backs up another suggestion, and what
        // the two who share pay each other back is in no category, although the row keeps the one it had.
        var filed = rows.Where(r => r is { CategoryId: not null, IsSplit: false, IsPayingBack: false, Source: RowSource.Rule or RowSource.Learned or RowSource.You }
            && Merchant.IsNamed(r.Tx)).ToList();
        _byMerchant = filed.ToLookup(r => Merchant.Key(r.Tx));
        _byWord = filed.SelectMany(r => Words(r.Tx).Select(w => (Word: w, Row: r))).ToLookup(x => x.Word, x => x.Row);
        _companies = new(() => _byMerchant.Select(g => (Merchant.NameWords(g.First().Tx), g.Where(r => !Merchant.IsPerson(r.Tx)).ToList())).ToList());
        // For each category, the merchant the user files there most: by hand or with a rule of their own.
        // The rules the app comes with say nothing about this user. Transfers are left out: the model
        // can't file them, and they would only tempt it to.
        _typical = new(() => filed.Where(r => (r.IsUserCategory || r.IsReviewed || r.RuleChangedAt != "") && tree.SectionOf(r.CategoryId!) != CategoryTree.Transfers)
            .GroupBy(r => (r.CategoryId, Merchant: Merchant.Key(r.Tx))).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(r => r.Tx.Date))
            .DistinctBy(g => g.Key.CategoryId).Select(g => g.MaxBy(r => r.Tx.Date)!).ToList());
        // Only what the user said: a rule for one person says nothing about another. Nor does a move to the user's own account, or a row that only got a tag. A suggestion counts once the user confirmed it.
        _people = new(() => rows.Where(r => r is { CategoryId: not null, IsSplit: false, IsPayingBack: false, IsKept: false } && (r.IsUserCategory || r.IsReviewed) && Merchant.IsNamed(r.Tx) && Merchant.IsPerson(r.Tx) && tree.SectionOf(r.CategoryId!) is CategoryTree.Income or CategoryTree.Spending).ToList());
    }

    /// <summary>
    /// For a payment to or from a person, what those of other people were for, the most people first. Only what holds for two of them or more, as
    /// one says something about that person alone.
    /// </summary>
    public IReadOnlyList<(string CategoryId, int People)> ForPeople(Transaction tx) => !Merchant.IsPerson(tx) ? []
        : _people.Value.Where(r => r.Tx.Amount < 0 == tx.Amount < 0 && Person(r.Tx) != Person(tx)).GroupBy(r => r.CategoryId!)
            .Select(g => (Category: g.Key, People: g.Select(r => Person(r.Tx)).Distinct().Count(), Latest: g.Max(r => r.Tx.Date)))
            .Where(g => g.People > 1).OrderByDescending(g => g.People).ThenByDescending(g => g.Latest).Select(g => (g.Category, g.People)).ToList();

    // The same for "Sam Willow" and "To SAM WILLOW", as banks write one person.
    private static string Person(Transaction tx) => OwnName.Key(OwnName.WithoutLead(Merchant.Text(tx)));

    /// <summary>
    /// What the model is shown of the user's own filing: rows like this one first, then one from each other
    /// category, so a merchant that resembles nothing yet still comes with a picture of how this user files things.
    /// </summary>
    public IReadOnlyList<LedgerRow> Examples(Transaction tx, int count)
    {
        var similar = Similar(tx, count / 2);
        var categories = similar.Select(r => r.CategoryId).ToHashSet();
        return similar.Concat(_typical.Value.Where(r => r.Id != tx.Id && !categories.Contains(r.CategoryId))).Take(count).ToList();
    }

    /// <summary>The past rows most like this one.</summary>
    public IReadOnlyList<LedgerRow> Similar(Transaction tx, int count)
    {
        var same = _byMerchant[Merchant.Key(tx)].OrderByDescending(r => r.Tx.Date);
        var related = Words(tx).SelectMany(w => _byWord[w])
            .GroupBy(r => r).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key.Tx.Date).Select(g => g.Key);
        return same.Concat(related).Where(r => r.Id != tx.Id)
            // One example per merchant and category says as much as ten of them.
            .DistinctBy(r => (Merchant.Key(r.Tx), r.CategoryId)).Take(count).ToList();
    }

    /// <summary>From the same merchant, or else from those that share words with it.</summary>
    public Suggestion? Suggest(Transaction tx)
    {
        if (SuggestSame(tx) is { } same)
            return same;
        var words = Words(tx);
        var related = words.SelectMany(w => _byWord[w]).Where(r => IsComparable(r, tx))
            .GroupBy(r => r).Where(g => g.Count() * 2 >= words.Count).Select(g => g.Key).ToList();
        return related.Count == 0 ? null : Make(Rank(related), Confidence.Low);
    }

    /// <summary>From the same merchant, or else from one whose name has this one in it or the other way round, as the same shop is written in more than one way.</summary>
    public Suggestion? SuggestSame(Transaction tx)
    {
        var rows = _byMerchant[Merchant.Key(tx)].Where(r => IsComparable(r, tx)).ToList();
        if (rows.Count == 0)
            return SuggestByName(tx);
        var ranked = Rank(rows);
        // A merchant filed two ways is ambiguous: always up to the user.
        return Make(ranked, ranked.Count > 1 ? Confidence.Low : rows.Count > 1 ? Confidence.High : Confidence.Medium);
    }

    /// <summary>Never for people, who can share a name, and only where all such merchants are filed alike: a brand can sell different things.</summary>
    private Suggestion? SuggestByName(Transaction tx)
    {
        if (!Merchant.IsNamed(tx) || Merchant.IsPerson(tx))
            return null;
        var name = Merchant.NameWords(tx);
        var ranked = Rank(_companies.Value.Where(c => Merchant.IsOneInTheOther(name, c.Name)).SelectMany(c => c.Rows).Where(r => IsComparable(r, tx)));
        // Low, so that an answer of the model comes first.
        return ranked.Count == 1 ? Make(ranked, Confidence.Low) : null;
    }

    private static bool IsComparable(LedgerRow row, Transaction tx) => row.Id != tx.Id && row.Tx.Amount < 0 == tx.Amount < 0;

    private static List<IGrouping<string, LedgerRow>> Rank(IEnumerable<LedgerRow> rows) =>
        rows.GroupBy(r => r.CategoryId!).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(r => r.Tx.Date)).ToList();

    private Suggestion Make(List<IGrouping<string, LedgerRow>> ranked, Confidence confidence)
    {
        var best = ranked[0];
        var count = best.Count();
        var latest = YearMonth.Of(best.Max(r => r.Tx.Date));
        var category = _tree.SelfAndAncestors(best.Key).ElementAt(1).Name;
        return new Suggestion(best.Key, confidence,
            $"Similar to {count} {(count == 1 ? "row" : "rows")} filed as {category}, last in {latest.Name}.",
            ranked.Skip(1).Take(2).Select(g => g.Key).ToList());
    }

    private static HashSet<string> Words(Transaction tx) =>
        Merchant.Text(tx).ToUpperInvariant()
            .Split([' ', '.', ',', '/', '*', '-', '_', ':', ';', '(', ')', '&', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4 && w.All(char.IsLetter)).ToHashSet();
}
