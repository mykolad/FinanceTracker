using FinanceTracker.Ledger;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

/// <summary>A merchant with rows nobody has settled yet, in any month. Money in and money out are two.</summary>
/// <param name="Rows">Its open rows, newest first.</param>
/// <param name="Choices">Up to three ways to file them in one go: what the user did before, or else the suggestion.</param>
public sealed record OpenMerchant(string Key, string Name, bool IsOut, IReadOnlyList<LedgerRow> Rows, IReadOnlyList<PastChoice> Choices);

/// <summary>Finds what one decision can settle, so the app is taught a merchant at a time rather than a row at a time.</summary>
public static class Teaching
{
    // The same as for what is learned from amounts: up to half as much again is alike.
    private const decimal AlikeRatio = 1.5m;

    /// <summary>Merchants with open rows, those with the most rows first.</summary>
    public static IReadOnlyList<OpenMerchant> Open(IReadOnlyList<LedgerRow> rows) =>
        rows.Where(IsOpen).GroupBy(r => (Key: Merchant.Key(r.Tx), IsOut: r.Tx.Amount < 0))
            .Select(g => new OpenMerchant(g.Key.Key, Merchant.Stem(Merchant.Text(g.First().Tx)), g.Key.IsOut, g.OrderByDescending(r => r.Tx.Date).ToList(), Choices(g)))
            .OrderByDescending(m => m.Rows.Count).ThenByDescending(m => m.Rows.Sum(r => Math.Abs(r.Tx.Amount))).ThenBy(m => m.Key, StringComparer.Ordinal).ToList();

    /// <summary>Whether a row waits for a decision that can be made for its merchant. Transfers have questions of their own.</summary>
    public static bool IsOpen(LedgerRow row) =>
        row.NeedsReview && Merchant.IsNamed(row.Tx) && row is { IsTransfer: false, LikelyTransfer: null, IsSplit: false, LostCategory: false };

    /// <summary>
    /// Rows like one the user just filed, in any month, that are filed otherwise and not by the user's own hand.
    /// </summary>
    /// <param name="isMixed">The merchant goes different ways, so only amounts like this one are alike.</param>
    public static IReadOnlyList<LedgerRow> Similar(IReadOnlyList<LedgerRow> rows, LedgerRow filed, bool isMixed)
    {
        if (!Merchant.IsNamed(filed.Tx))
            return [];
        var key = Merchant.Key(filed.Tx);
        return rows.Where(r => r.Id != filed.Id && r.Tx.Amount < 0 == filed.Tx.Amount < 0 && Merchant.Key(r.Tx) == key
            && r is { IsUserCategory: false, IsUserTag: false, IsTransfer: false } && (!r.IsSplit || r.IsFromPastChoices)
            && (r.IsSplit || r.CategoryId != filed.CategoryId || r.Tag != filed.Tag)
            && (!isMixed || (r.Tx.Currency == filed.Tx.Currency && IsAlike(r.Tx.Amount, filed.Tx.Amount)))).ToList();
    }

    /// <summary>
    /// Other open merchants whose name starts with the same word, such as another branch of a shop. Not likely
    /// the same when the user's other merchants with that word are filed elsewhere: "TALLINNA" is a theatre and a bus.
    /// </summary>
    public static IReadOnlyList<(OpenMerchant Merchant, bool IsLikely)> Related(IReadOnlyList<LedgerRow> rows, string key, bool isOut, string? categoryId)
    {
        if (FirstWord(key) is not { } word)
            return [];
        var isLikely = rows.Where(r => r is { CategoryId: not null, NeedsReview: false } && r.Tx.Amount < 0 == isOut)
            .Where(r => Merchant.Key(r.Tx) != key && FirstWord(Merchant.Key(r.Tx)) == word).All(r => r.CategoryId == categoryId);
        return Open(rows).Where(m => m.Key != key && m.IsOut == isOut && FirstWord(m.Key) == word).Select(m => (m, isLikely)).ToList();
    }

    private static string? FirstWord(string key)
    {
        var word = key.Split([' ', '.', ',', '/', '*', '-', '_', ':', ';', '('], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return word is { Length: >= 4 } ? word : null;
    }

    private static bool IsAlike(decimal a, decimal b)
    {
        var (small, large) = (Math.Min(Math.Abs(a), Math.Abs(b)), Math.Max(Math.Abs(a), Math.Abs(b)));
        return large <= small * AlikeRatio;
    }

    private static List<PastChoice> Choices(IEnumerable<LedgerRow> rows)
    {
        var all = rows.ToList();
        var before = all.SelectMany(r => r.PastChoices).Where(c => !c.IsSplit && c.CategoryId is not null).GroupBy(c => (c.CategoryId, c.Tag)).Select(g => g.MaxBy(c => c.Times)!)
            .OrderByDescending(c => c.Times).ToList();
        return (before.Count > 0 ? before
            : all.Where(r => r is { Source: RowSource.Suggested, CategoryId: not null }).GroupBy(r => (r.CategoryId, r.Tag)).OrderByDescending(g => g.Count())
                .Select(g => new PastChoice(g.Key.CategoryId, g.Key.Tag, [], 0))).Take(3).ToList();
    }
}
