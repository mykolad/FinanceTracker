using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Matching;

/// <param name="Month">The month whose card payments it pays for.</param>
/// <param name="IsProven">It is all that was paid with the cards that month, to the cent.</param>
/// <param name="Cards">The accounts of the cards it pays for, or of all it could be for when it isn't proven.</param>
public sealed record CardRepayment(Transaction Payment, YearMonth Month, bool IsProven, IReadOnlySet<string> Cards)
{
    /// <summary>It is proven and also for which cards. Where two cards have the same total, or several payments cover several cards, nothing says which was for which. Nor whether it was for a card that comes to nothing.</summary>
    public bool AreCardsKnown { get; init; }
}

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
        // A payment that couldn't be read is in none of the totals.
        var gaps = new CardGaps(transactions);
        var found = new List<CardRepayment>();
        foreach (var group in transactions.Where(IsRepayment).GroupBy(t => (Month: YearMonth.Of(t.Date).Add(-1), t.Currency)))
        {
            if (!months.TryGetValue(group.Key, out var cards))
                continue;
            var payments = group.ToList();
            // Cards under one agreement are paid together, those under two each on their own.
            var agreements = payments.GroupBy(p => Agreement().Match(p.Description).Groups[1].Value.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
            var all = agreements.Where(a => a.Sum(p => -p.Amount) == cards.Sum(c => c.Total)).ToList();
            var some = Sums(cards.Select(c => c.Total));
            bool CanBeSome(IEnumerable<Transaction> others) => some is null || Sums(others.Select(p => -p.Amount)) is not { } sums || sums.Keys.Any(some.ContainsKey);
            // Not when others under one agreement can be for that card too: several that are its total together, or some that are what it and more cards add up to.
            // Nor when it can be for other cards: what several of them add up to, or a part of what some do with others under its agreement.
            // Nor where a card got more back than was paid with it: that can have lowered what another one's repayment was, and nothing says whose.
            bool IsOneCard(Transaction p) => cards.All(c => c.Total >= 0) && cards.Count(c => c.Total == -p.Amount) is > 0 and var count && payments.Count(o => o.Amount == p.Amount) <= count
                && Sums(cards.Except(cards.Where(c => c.Total == -p.Amount).Take(1)).Select(c => c.Total).Where(t => t != 0)) is { } rest && rest.GetValueOrDefault(-p.Amount) < 2
                && agreements.All(a => Sums(a.Where(o => o != p).Select(o => -o.Amount)) is { } others && others.GetValueOrDefault(-p.Amount) < 2
                    && !rest.Keys.Any(s => others.ContainsKey(s - p.Amount) || (a.Contains(p) && others.ContainsKey(s + p.Amount))));
            var proven = (all.Count switch
            {
                _ when gaps.Contains(group.Key.Month) => [],
                0 => payments.Where(IsOneCard),
                // Another agreement's repayments that are what some of the cards add up to can mean that these aren't among those of the first.
                1 when agreements.Where(a => a != all[0]).All(a => !CanBeSome(a)) => all[0],
                _ => [],
            }).ToHashSet();
            found.AddRange(payments.Select(p => new CardRepayment(p, group.Key.Month, proven.Contains(p),
                cards.Where(c => all.Count > 0 || !proven.Contains(p) || c.Total == -p.Amount).Select(c => c.Account).ToHashSet())
            {
                AreCardsKnown = proven.Contains(p) && (all.Count > 0 ? cards.Count == 1 || (all[0].Count() == 1 && some?.ContainsKey(0) == false) : cards.Count(c => c.Total == -p.Amount) == 1),
            }));
        }
        return found;
    }

    /// <summary>What some of the amounts can add up to, each with the most of them it takes, or null when there are too many to try.</summary>
    private static Dictionary<decimal, int>? Sums(IEnumerable<decimal> amounts)
    {
        var sums = new Dictionary<decimal, int>();
        foreach (var amount in amounts)
        {
            foreach (var (sum, count) in sums.Select(s => (s.Key + amount, s.Value + 1)).Append((amount, 1)).ToList())
                sums[sum] = Math.Max(count, sums.GetValueOrDefault(sum));
            if (sums.Count > 10_000)
                return null;
        }
        return sums;
    }

    /// <summary>
    /// Money put on the user's own Revolut account with a credit card, with the row there. The card's statement says only that it
    /// went to Revolut, where it could be a friend's account too, so the same amount has to have come in with a card, on that day
    /// or the one next to it. Neither side names the other, so where more left than arrived, or the other way round, nobody can
    /// tell which are the user's own, and none is taken. Give it every row, also those the user filed otherwise: they still count here.
    /// </summary>
    /// <param name="canBe">Whether a row may be filed as one. When one may not, nobody can tell which of the others it would have gone with, and none is taken.</param>
    public static IReadOnlyList<(Transaction Card, Transaction Arrived)> TopUps(IReadOnlyCollection<Transaction> transactions, Func<Transaction, bool>? canBe = null)
    {
        var found = new List<(Transaction Card, Transaction Arrived)>();
        var gaps = new CardGaps(transactions);
        var accounts = transactions.Where(t => t.IsCard).Select(t => t.Account).ToHashSet();
        // What names a card without a statement here can't have left any of those that have one.
        foreach (var equal in transactions.Where(t => t.Amount < 0
                     ? IsForRevolut(t)
                     : IsArrived(t) && accounts.Any(a => CanBeFrom(t, a))).GroupBy(t => (Math.Abs(t.Amount), t.Currency)))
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
        // A phone's number for a card isn't the card's own, but always of the same one. Where it would be of several, only one that it was
        // seen with more than once can be it: the others can be somebody else's top-up of the same amount.
        var phones = found.Where(p => NumberOnPhone(p.Arrived) != "").GroupBy(p => NumberOnPhone(p.Arrived)).Where(g => g.Select(p => p.Card.Account).Distinct().Count() > 1);
        var unclear = phones.Select(g => g.GroupBy(p => p.Card.Account).ToList())
            .SelectMany(cards => cards.Where(c => c.Count() == 1 || cards.Count(o => o.Count() > 1) > 1).SelectMany(c => c)).ToHashSet();
        return found.Where(p => !unclear.Contains(p)).ToList();

        void Take(List<Transaction> near)
        {
            // Nor where a statement had gaps: the row it lacks could be one of these.
            if (PairAll(near.Where(t => t.Amount < 0).ToList(), near.Where(t => t.Amount > 0).ToList()) is { } pairs && !near.Any(t => t.IsDoubtful || (t.IsCard ? gaps.Contains(YearMonth.Of(t.Date)) : new[] { -1, 0, 1 }.Any(d => gaps.Contains(YearMonth.Of(t.Date.AddDays(d))))) || canBe?.Invoke(t) == false))
                found.AddRange(pairs);
            near.Clear();
        }
    }

    // Gives everything that arrived a card payment of its own, or returns null when that leaves any on either side.
    private static List<(Transaction, Transaction)>? PairAll(List<Transaction> cards, List<Transaction> arrived)
    {
        if (cards.Count != arrived.Count)
            return null;
        static bool Fits(Transaction card, Transaction arrived) => IsNextDay(card, arrived) && CanBeFrom(arrived, card.Account);
        // In the order of their dates: the nearest one first could leave the last two too far apart.
        if (cards.Zip(arrived).All(p => Fits(p.First, p.Second)))
            return cards.Zip(arrived).ToList();
        // Equal ones of one day can be in another order in the other statement. An earlier one moves over where that makes room.
        var takenBy = new Dictionary<Transaction, Transaction>();
        bool Place(Transaction tx, HashSet<Transaction> tried)
        {
            foreach (var card in cards.Where(c => Fits(c, tx)))
                if (tried.Add(card) && (!takenBy.TryGetValue(card, out var other) || Place(other, tried)))
                {
                    takenBy[card] = tx;
                    return true;
                }
            return false;
        }
        return arrived.All(t => Place(t, [])) ? cards.Select(c => (c, takenBy[c])).ToList() : null;
    }

    /// <summary>Whether it came in on Revolut by card, which some rules take for money back from Apple or Google.</summary>
    internal static bool IsArrived(Transaction tx) => tx is { Bank: RevolutAccounts.Bank, Amount: > 0 } && CardTopUp().IsMatch(tx.Description);

    private static bool IsForRevolut(Transaction tx) => tx is { IsCard: true, Amount: < 0 } && RevolutOnCard().IsMatch(tx.Counterparty);

    /// <summary>Whether what came in can be from that card: Revolut names the end of its number, except when it was paid with a phone.</summary>
    private static bool CanBeFrom(Transaction arrived, string account) =>
        CardTopUp().Match(arrived.Description) is var match && (match.Groups["phone"].Success || !match.Groups["end"].Success || account.EndsWith(match.Groups["end"].Value, StringComparison.Ordinal));

    private static string NumberOnPhone(Transaction arrived) => CardTopUp().Match(arrived.Description) is { Success: true } match && match.Groups["phone"].Success ? match.Value : "";

    private static bool IsNextDay(Transaction a, Transaction b) => Math.Abs(a.Date.DayNumber - b.Date.DayNumber) <= 1;

    /// <summary>Whether the two could be one top-up. That is enough to ask, and not to file them.</summary>
    internal static bool CanBeTopUp(Transaction card, Transaction arrived) =>
        IsForRevolut(card) && IsArrived(arrived) && card.Amount == -arrived.Amount && card.Currency == arrived.Currency && IsNextDay(card, arrived) && CanBeFrom(arrived, card.Account);

    private static bool IsRepayment(Transaction tx) =>
        tx is { Bank: SebCsvParser.Name, IsCard: false, Amount: < 0 } && Principal().IsMatch(tx.Description);

    // Only what was paid with the card, "põhiosa". Interest has the same start and is spending of its own.
    [GeneratedRegex(@"Krediitkaardi leping[^/]*/\s*põhiosa\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Principal();

    // "Krediitkaardi leping 1234567890/põhiosa/L123456789"
    [GeneratedRegex(@"Krediitkaardi leping([^/]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Agreement();

    // "Revolut**1234*"
    [GeneratedRegex(@"^Revolut\*+\d{4}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RevolutOnCard();

    // "Apple Pay top-up by *1234", or "Top-up by *1234" with the card itself.
    [GeneratedRegex(@"(?<phone>\bPay )?\btop-up by \*(?<end>\d{4}\b)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CardTopUp();
}
