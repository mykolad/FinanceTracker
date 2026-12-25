using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Rules;

namespace FinanceTracker.Suggestions;

/// <summary>Rows of another merchant whose name starts with the same word.</summary>
/// <param name="IsLikely">False when the user files other merchants with that word elsewhere.</param>
public sealed record RelatedMerchant(string Name, IReadOnlyList<LedgerRow> Rows, bool IsLikely);

/// <summary>Finds what else a change the user just made could settle: the merchant's other rows, in every month.</summary>
public static class Teaching
{
    // The same as for what is learned from amounts: up to half as much again is alike.
    private const decimal AlikeRatio = 1.5m;

    /// <summary>
    /// Whether the user files this merchant in more than one way, going by the rows they decided about. One way
    /// for all of it would then be wrong.
    /// </summary>
    /// <param name="tag">Null when the tag isn't part of the choice.</param>
    /// <param name="chosen">The rows being filed, which say nothing about the others.</param>
    /// <param name="byText">Only the merchant's rows with the same description, as for the user's own name: see <see cref="Workspace.GoesByText"/>.</param>
    public static bool IsMixed(IReadOnlyList<LedgerRow> rows, Transaction of, string? categoryId, string? tag, IReadOnlySet<string> chosen, bool byText = false) =>
        rows.Any(r => !chosen.Contains(r.Id) && IsSame(r.Tx, of, byText) && Habits.IsDecided(r)
            && (r.IsSplit ? !r.IsFromPastChoices : (categoryId is not null && r.CategoryId != categoryId) || (tag is not null && r.SectionId != CategoryTree.Transfers && r.Tag != tag)));

    /// <summary>
    /// The merchant's rows that aren't among the ones being filed and that a rule for all of it would change.
    /// </summary>
    /// <param name="categoryId">Null when the category isn't part of the choice, and the same for the tag.</param>
    public static IReadOnlyList<LedgerRow> Others(IReadOnlyList<LedgerRow> rows, Transaction of, string? categoryId, string? tag, IReadOnlySet<string> chosen, CategoryTree tree, bool byText = false) =>
        rows.Where(r => !chosen.Contains(r.Id) && !r.IsPayingBack && (!r.IsSplit || r.IsFromPastChoices) && (!byText || IsSameText(r.Tx, of)) && IsChanged(r, of, categoryId, tag, tree)).ToList();

    // The category and the tag each get a rule, and money back goes by either of them.
    private static bool IsChanged(LedgerRow row, Transaction of, string? categoryId, string? tag, CategoryTree tree)
    {
        var isSame = IsSameMerchant(row.Tx, of);
        var isRefiled = isSame || (tree.Leaf(categoryId) is { } leaf && tree.SectionOf(leaf.Id) == CategoryTree.Spending && IsOpenRefund(row, of));
        var isRetagged = isSame || (IsRefund(row.Tx, of) && (isRefiled || row.SectionId == CategoryTree.Spending));
        return (categoryId is not null && isRefiled && !row.IsUserCategory && !row.IsLeftOpen && row.CategoryId != categoryId)
            // A transfer never has a tag.
            || (tag is not null && isRetagged && !row.IsUserTag && row.SectionId != CategoryTree.Transfers && row.Tag != tag);
    }

    /// <summary>
    /// Rows like one the user just filed, in any month, that are filed otherwise and not by the user's own hand.
    /// </summary>
    /// <param name="isMixed">The merchant goes different ways, so only amounts like this one are alike.</param>
    /// <param name="isTagOnly">Only the tag was chosen, so rows of any category are alike that have another one.</param>
    public static IReadOnlyList<LedgerRow> Similar(IReadOnlyList<LedgerRow> rows, LedgerRow filed, bool isMixed, bool isTagOnly = false, bool byText = false) =>
        !Merchant.IsNamed(filed.Tx) ? [] : rows.Where(r => r.Id != filed.Id && !r.IsPayingBack && (!byText || IsSameText(r.Tx, filed.Tx))
            && (IsSameMerchant(r.Tx, filed.Tx) || (!isMixed && (isTagOnly ? r.SectionId == CategoryTree.Spending && IsRefund(r.Tx, filed.Tx)
                : filed.SectionId == CategoryTree.Spending && IsOpenRefund(r, filed.Tx))))
            && r is { IsUserTag: false, IsTransfer: false } && (isTagOnly || !r.IsUserCategory) && (!r.IsLeftOpen || r.LostCategory) && (!r.IsSplit || r.IsFromPastChoices)
            && (isTagOnly ? !r.IsSplit && r.Tag != filed.Tag : r.IsSplit || r.NeedsReview || r.CategoryId != filed.CategoryId || r.Tag != filed.Tag)
            && (!isMixed || (r.Tx.Currency == filed.Tx.Currency && IsAlike(r.Tx.Amount, filed.Tx.Amount)))).ToList();

    /// <summary>
    /// Other merchants waiting for review whose name starts with the same word, such as another branch of a shop.
    /// The word can also mean nothing: "TALLINNA" is a theatre and a bus.
    /// </summary>
    public static IReadOnlyList<RelatedMerchant> Related(IReadOnlyList<LedgerRow> rows, LedgerRow filed)
    {
        var key = Merchant.Key(filed.Tx);
        if (!Merchant.IsNamed(filed.Tx) || FirstWord(key) is not { } word)
            return [];
        var others = rows.Where(r => r.Tx.Amount < 0 == filed.Tx.Amount < 0 && Merchant.IsNamed(r.Tx) && Merchant.Key(r.Tx) != key && FirstWord(Merchant.Key(r.Tx)) == word).ToList();
        var isLikely = others.Where(r => r is { CategoryId: not null, NeedsReview: false }).All(r => r.CategoryId == filed.CategoryId);
        return others.Where(r => r is { NeedsReview: true, IsTransfer: false, LikelyTransfer: null, IsSplit: false }).GroupBy(r => Merchant.Key(r.Tx))
            .Select(g => new RelatedMerchant(Merchant.Stem(Merchant.Text(g.First().Tx)), g.ToList(), isLikely))
            .OrderByDescending(m => m.Rows.Count).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// A learned rule that matches all rows of this merchant and nothing else there is, or null. "QUIBBLE 1" would
    /// make one for everything that starts with QUIBBLE, and that can be somebody else.
    /// </summary>
    internal static AppRule? ExactRule(IReadOnlyList<LedgerRow> rows, Transaction of, CategoryTree tree, bool byText = false)
    {
        // What a bank writes for any payment says nothing about this one.
        if (byText && BankWording.IsGeneric(Merchant.Stem(of.Description.Trim())))
            return null;
        var own = rows.Where(r => IsSame(r.Tx, of, byText)).ToList();
        var ids = own.Select(r => r.Id).ToHashSet();
        var matcher = new RuleMatcher();
        // The same merchant can come with or without a counterparty, so each way it is written is tried. So can a description have a number or none.
        foreach (var row in own.DistinctBy(r => (Merchant.Text(r.Tx), Merchant.IsCounterparty(r.Tx), byText && Merchant.Stem(r.Tx.Description.Trim()) == r.Tx.Description.Trim())).Take(10))
        {
            if (RuleAnalysis.FromRow(row, 0, learned: true) is not { } rule)
                return null;
            if (byText)
                rule = RuleAnalysis.WithDescription(rule, row.Tx);
            var compiled = new CompiledRule(rule);
            // Money back goes by the rule too, so that has to be from the same merchant.
            if (rows.All(r => compiled.Matches(matcher, r.Tx, tree, null) == ids.Contains(r.Id)
                && (!compiled.MatchesTurnedAround(matcher, r.Tx, tree, null) || (Merchant.IsNamed(r.Tx) && Merchant.Key(r.Tx) == Merchant.Key(of) && (!byText || IsSameText(r.Tx, of))))))
                return rule;
        }
        return null;
    }

    // One that the user, or a rule about incoming money, has an answer for stays as it is. A rule for the payments
    // that filed it until now gives way to the new one.
    private static bool IsOpenRefund(LedgerRow row, Transaction of) =>
        row is { IsUserCategory: false, IsLeftOpen: false } && (row.RuleName == "" || row.IsRefundByRule) && IsRefund(row.Tx, of);

    private static bool IsRefund(Transaction tx, Transaction of) => tx.Amount > 0 && of.Amount < 0 && Merchant.IsNamed(tx) && Merchant.Key(tx) == Merchant.Key(of);

    internal static bool IsSameMerchant(Transaction a, Transaction b) => a.Amount < 0 == b.Amount < 0 && Merchant.IsNamed(a) && Merchant.Key(a) == Merchant.Key(b);

    /// <summary>Whether this merchant's payments have more than one description, so that one of them can be told from the rest.</summary>
    public static bool HasOtherTexts(IReadOnlyList<LedgerRow> rows, Transaction of) =>
        Merchant.IsCounterparty(of) && rows.Any(r => IsSameMerchant(r.Tx, of) && !IsSameText(r.Tx, of));

    internal static bool IsSame(Transaction a, Transaction b, bool byText) => IsSameMerchant(a, b) && (!byText || IsSameText(a, b));

    private static bool IsSameText(Transaction a, Transaction b) =>
        Merchant.IsCounterparty(a) == Merchant.IsCounterparty(b) && string.Equals(Merchant.Stem(a.Description.Trim()), Merchant.Stem(b.Description.Trim()), StringComparison.OrdinalIgnoreCase);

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
}
