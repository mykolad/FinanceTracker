using FinanceTracker.Ledger;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

/// <summary>Payments that one answer of a model is for.</summary>
/// <param name="Memo">What a payment to or from a person was for, as one person can be paid for very different things. Empty for a shop.</param>
/// <param name="MayAsk">See <see cref="ModelTurn.MayAsk"/>. Part of it, as a transfer with only a name and a card payment can have the same text.</param>
public readonly record struct ModelSubject(string Merchant, string Memo, bool IsOut, bool MayAsk)
{
    public static ModelSubject Of(Transaction tx) =>
        new(Suggestions.Merchant.GroupKey(tx), Suggestions.Merchant.IsPerson(tx) ? Suggestions.Merchant.Memo(tx).ToUpperInvariant() : "", tx.Amount < 0, ModelTurn.MayAsk(tx));
}

/// <summary>
/// What a model is asked about, and what becomes a suggestion: the same whichever model an app uses. A suggestion is confirmed by "See summary", so what
/// rests on little isn't one. It is still offered on the row (<see cref="OfferedCategories"/>).
/// </summary>
public static class ModelTurn
{
    /// <summary>Whether the payment says enough for a guess. Of one to a person with only the name there, nobody can tell what it was for.</summary>
    public static bool MayAsk(Transaction tx) => !Merchant.IsPerson(tx) || Merchant.Memo(tx) != "";

    /// <param name="own">What the user's own payments of the same merchant say, or of one whose name has the other in it. Not those that only share a word with it: that can be chance.</param>
    /// <param name="answer">What the model said, or null when it wasn't asked or had no answer.</param>
    public static Suggestion? Choose(Suggestion? own, Suggestion? answer) =>
        // Where the user's own rows point two ways, the model doesn't get to settle it.
        own is { Confidence: Confidence.High } or { Alternatives.Count: > 0 } ? own : answer ?? own;
}
