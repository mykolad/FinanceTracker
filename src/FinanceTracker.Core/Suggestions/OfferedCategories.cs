using FinanceTracker.Ledger;

namespace FinanceTracker.Suggestions;

/// <summary>A category to offer for a row, with what speaks for it.</summary>
public sealed record OfferedCategory(string Id, Confidence Confidence, string Reason);

/// <summary>
/// What is offered first for a row: what the user did with the merchant before, then what is suggested, then what payments to people usually
/// were for. Every one has a reason in the user's own rows or in what the payment says, so there can be none. It files nothing by itself.
/// </summary>
public static class OfferedCategories
{
    public const int Most = 3;

    /// <param name="history">Of the same rows and the same tree.</param>
    public static IReadOnlyList<OfferedCategory> For(LedgerRow row, HistorySuggester history, CategoryTree tree, Sharing sharing)
    {
        var suggestion = row.Suggestion ?? history.Suggest(row.Tx);
        var before = row.PastChoices.Where(c => !c.IsSplit && c.CategoryId is not null).Select(c => new OfferedCategory(c.CategoryId!, Confidence.Medium, "You chose this for the same merchant before."));
        var guessed = suggestion is null ? [] : suggestion.Alternatives.Select(a => new OfferedCategory(a, Confidence.Low, "Similar payments are filed here too."))
            .Prepend(new OfferedCategory(suggestion.CategoryId, suggestion.Confidence, suggestion.Reason));
        // Money from the partner is paying back or a payment, and the partner's account isn't the user's own.
        var isPartner = sharing.IsLikelyPartner(row.Tx);
        var toPeople = isPartner ? [] : history.ForPeople(row.Tx).Select(p => new OfferedCategory(p.CategoryId, Confidence.Low, $"You filed payments {(row.Tx.Amount < 0 ? "to" : "from")} {p.People} other people here."));
        return before.Concat(guessed).Concat(toPeople).Where(o => tree.Leaf(o.Id) is { } leaf && !(isPartner && tree.SectionOf(leaf.Id) == CategoryTree.Transfers))
            .DistinctBy(o => o.Id).Take(Most).ToList();
    }
}
