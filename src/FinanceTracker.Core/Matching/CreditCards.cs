using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Matching;

/// <param name="Month">The month whose card payments it pays for.</param>
/// <param name="IsProven">It is all that was paid with the cards that month, to the cent.</param>
/// <param name="Cards">The accounts of the cards it pays for, or of all it could be for when it isn't proven.</param>
public sealed record CardRepayment(Transaction Payment, YearMonth Month, bool IsProven, IReadOnlySet<string> Cards);

/// <summary>
/// A credit card whose own statement was imported. Its payments are the spending, so what the current account pays for the card
/// a month later must not count as well. The card's statement doesn't have that repayment, so there is no other side to pair it with.
/// </summary>
public static partial class CreditCards
{
    /// <summary>
    /// What was paid for the cards in months of which their statement has rows. The bank takes a calendar month's total, fees
    /// included, early in the next one. The wording alone proves nothing, as the statement can lack a card or a few days: only
    /// the exact total does. The card's statement doesn't say which agreement it is under, so repayments of two agreements are never
    /// added up, and where two of them could be the one, neither is proven.
    /// </summary>
    public static IReadOnlyList<CardRepayment> Repayments(IReadOnlyCollection<Transaction> transactions)
    {
        var months = transactions.Where(t => t.IsCard).GroupBy(t => (Month: YearMonth.Of(t.Date), t.Currency))
            .ToDictionary(g => g.Key, g => g.GroupBy(t => t.Account).Select(a => (Account: a.Key, Total: -a.Sum(t => t.Amount))).ToList());
        if (months.Count == 0)
            return [];
        var found = new List<CardRepayment>();
        foreach (var group in transactions.Where(IsRepayment).GroupBy(t => (Month: YearMonth.Of(t.Date).Add(-1), t.Currency)))
        {
            if (!months.TryGetValue(group.Key, out var cards))
                continue;
            var payments = group.ToList();
            // Cards under one agreement are paid together, those under two each on their own.
            var agreements = payments.GroupBy(p => Agreement().Match(p.Description).Value).ToList();
            var all = agreements.Where(a => a.Sum(p => -p.Amount) == cards.Sum(c => c.Total)).ToList();
            bool IsOneCard(Transaction p) => cards.Count(c => c.Total == -p.Amount) is > 0 and var count && payments.Count(o => o.Amount == p.Amount) <= count;
            var proven = (all.Count switch
            {
                0 => payments.Where(IsOneCard),
                // Another agreement's repayment that is one card's total means that this card isn't among those of the first.
                1 when agreements.Where(a => a != all[0]).All(a => !a.Any(p => cards.Any(c => c.Total == -p.Amount))) => all[0],
                _ => [],
            }).ToHashSet();
            found.AddRange(payments.Select(p => new CardRepayment(p, group.Key.Month, proven.Contains(p),
                cards.Where(c => all.Count > 0 || !proven.Contains(p) || c.Total == -p.Amount).Select(c => c.Account).ToHashSet())));
        }
        return found;
    }

    /// <summary>
    /// Money put on the user's own Revolut account with a credit card, with the row there. The card's statement says only that it
    /// went to Revolut, where it could be a friend's account too, so the same amount has to have come in with a card, on that day
    /// or the one next to it. Neither side names the other, so where more left than arrived, or the other way round, nobody can
    /// tell which are the user's own, and none is taken. Give it every row, also those the user filed otherwise: they still count here.
    /// </summary>
    public static IReadOnlyList<(Transaction Card, Transaction Arrived)> TopUps(IEnumerable<Transaction> transactions)
    {
        var found = new List<(Transaction Card, Transaction Arrived)>();
        foreach (var equal in transactions.Where(t => t.Amount < 0
                     ? t.IsCard && RevolutOnCard().IsMatch(t.Counterparty)
                     : IsArrived(t)).GroupBy(t => (Math.Abs(t.Amount), t.Currency)))
        {
            var near = new List<Transaction>();
            foreach (var tx in equal.OrderBy(t => t.Date))
            {
                if (near.Count > 0 && tx.Date.DayNumber - near[^1].Date.DayNumber > 1)
                    Take(near);
                near.Add(tx);
            }
            Take(near);
        }
        return found;

        void Take(List<Transaction> near)
        {
            // In the order of their dates: the nearest one first could leave the last two too far apart.
            var pairs = near.Where(t => t.Amount < 0).Zip(near.Where(t => t.Amount > 0)).ToList();
            if (pairs.Count * 2 == near.Count && pairs.All(p => Math.Abs(p.First.Date.DayNumber - p.Second.Date.DayNumber) <= 1))
                found.AddRange(pairs);
            near.Clear();
        }
    }

    /// <summary>Whether it came in on Revolut by card, which some rules take for money back from Apple or Google.</summary>
    internal static bool IsArrived(Transaction tx) => tx is { Bank: RevolutAccounts.Bank, Amount: > 0 } && CardTopUp().IsMatch(tx.Description);

    private static bool IsRepayment(Transaction tx) =>
        tx is { Bank: SebCsvParser.Name, IsCard: false, Amount: < 0 } && tx.Description.Contains("Krediitkaardi leping", StringComparison.OrdinalIgnoreCase);

    // "Krediitkaardi leping 1234567890/põhiosa/L123456789"
    [GeneratedRegex(@"Krediitkaardi leping\s*[^/]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Agreement();

    // "Revolut**1234*"
    [GeneratedRegex(@"^Revolut\*+\d{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RevolutOnCard();

    // "Apple Pay top-up by *1234"
    [GeneratedRegex(@"\btop-up by \*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CardTopUp();
}
