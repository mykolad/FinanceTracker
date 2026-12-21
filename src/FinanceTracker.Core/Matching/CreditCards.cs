using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Matching;

/// <param name="Month">The month whose card payments it pays for.</param>
/// <param name="IsProven">It is all that was paid with the cards that month, to the cent.</param>
public sealed record CardRepayment(Transaction Payment, YearMonth Month, bool IsProven);

/// <summary>
/// A credit card whose own statement was imported. Its payments are the spending, so what the current account pays for the card
/// a month later must not count as well. The card's statement doesn't have that repayment, so there is no other side to pair it with.
/// </summary>
public static partial class CreditCards
{
    /// <summary>
    /// What was paid for the cards in months of which their statement has rows. The bank takes a calendar month's total, fees
    /// included, early in the next one. The wording alone proves nothing, as the statement can lack a card or a few days: only
    /// the exact total does.
    /// </summary>
    public static IReadOnlyList<CardRepayment> Repayments(IReadOnlyCollection<Transaction> transactions)
    {
        var months = transactions.Where(t => t.IsCard).GroupBy(t => (Month: YearMonth.Of(t.Date), t.Currency))
            .ToDictionary(g => g.Key, g => g.GroupBy(t => t.Account).Select(a => -a.Sum(t => t.Amount)).ToList());
        if (months.Count == 0)
            return [];
        var found = new List<CardRepayment>();
        foreach (var group in transactions.Where(IsRepayment).GroupBy(t => (Month: YearMonth.Of(t.Date).Add(-1), t.Currency)))
        {
            if (!months.TryGetValue(group.Key, out var cards))
                continue;
            // Cards under one agreement are paid together, those under two each on their own.
            var payments = group.ToList();
            var isAll = payments.Sum(p => -p.Amount) == cards.Sum();
            var left = cards.ToList();
            found.AddRange(payments.Select(p => new CardRepayment(p, group.Key.Month, isAll || left.Remove(-p.Amount))));
        }
        return found;
    }

    /// <summary>
    /// Money put on the user's own Revolut account with a credit card, with the row there. The card's statement says only that it
    /// went to Revolut, where it could be a friend's account too, so the same amount has to have come in with a card.
    /// </summary>
    public static IReadOnlyList<(Transaction Card, Transaction Arrived)> TopUps(IEnumerable<Transaction> transactions) =>
        new TransferMatcher().Pair(transactions.Where(t => t.Amount < 0
            ? t.IsCard && RevolutOnCard().IsMatch(t.Counterparty)
            : t.Bank == RevolutAccounts.Bank && CardTopUp().IsMatch(t.Description)).ToList());

    private static bool IsRepayment(Transaction tx) =>
        tx is { Bank: SebCsvParser.Name, IsCard: false, Amount: < 0 } && tx.Description.Contains("Krediitkaardi leping", StringComparison.OrdinalIgnoreCase);

    // "Revolut**1234*"
    [GeneratedRegex(@"^Revolut\*+\d{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RevolutOnCard();

    // "Apple Pay top-up by *1234"
    [GeneratedRegex(@"\btop-up by \*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CardTopUp();
}
