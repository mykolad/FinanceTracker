using FinanceTracker.Ledger;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Payments that came in twice and count once: in Revolut's two layouts, in SEB's list of a debit card and that of the account it
/// pays from, and in Spiir's export and the bank's own statement. Both rows stay stored, so it doesn't matter which came first or on which PC.
/// </summary>
public static class StatementPairs
{
    /// <summary>How many payments two accounts need to have in common, and which part of them, to be the same account.</summary>
    internal const int FewestRows = 3;
    internal const decimal MostOfIt = 0.8m;

    /// <summary>
    /// Every row that another one stands for, once, as <see cref="StatementPair.Brief"/>. A row of Revolut's consolidated statement can
    /// stand for two, and so can one of an account at SEB: Spiir's pairs come last.
    /// </summary>
    public static List<StatementPair> Find(IReadOnlyCollection<Transaction> transactions)
    {
        var pairs = RevolutAccounts.Pair(transactions);
        pairs.AddRange(OfDebitCards(transactions));
        if (!transactions.Any(t => t.Bank == SpiirCsvParser.Name))
            return pairs;
        var covered = pairs.Select(p => p.Brief.Id).ToHashSet();
        return [.. pairs, .. OfSpiir(transactions.Where(t => !covered.Contains(t.Id)))];
    }

    /// <summary>Which of these rows are additions once the incoming ones are in, and don't only take the place of a stored one.</summary>
    public static List<string> Added(IReadOnlyCollection<Transaction> existing, IReadOnlyCollection<Transaction> incoming)
    {
        var added = RevolutAccounts.Added(existing, incoming);
        if (!existing.Concat(incoming).Any(t => t.IsCard || t.Bank == SpiirCsvParser.Name))
            return added;
        var known = existing.Select(t => t.Id).ToHashSet();
        var pairs = Find([.. existing, .. incoming.Where(t => !known.Contains(t.Id))]).Where(p => p.Brief.IsCard || p.Brief.Bank == SpiirCsvParser.Name).ToList();
        var others = pairs.Select(p => p.Brief.Id).Concat(pairs.Where(p => known.Contains(p.Brief.Id)).Select(p => p.Full.Id)).ToHashSet();
        return added.Where(id => !others.Contains(id)).ToList();
    }

    /// <summary>
    /// The payments of SEB's debit cards, which its statement can list both under the card and under the account they are paid from, with
    /// the same reference. A card's number doesn't say which kind it is, but a credit card's payments are in no account. The account's row
    /// counts, as that is where the money left.
    /// </summary>
    private static IEnumerable<StatementPair> OfDebitCards(IReadOnlyCollection<Transaction> transactions)
    {
        static (string, DateOnly, decimal, string) Key(Transaction t) => (t.Reference, t.Date, t.Amount, t.Currency);
        var cards = transactions.Where(t => t.IsCard && t.Reference != "").ToList();
        return cards.Count == 0 ? [] : RevolutAccounts.Match(cards.GroupBy(Key), transactions.Where(t => t.Bank == SebCsvParser.Name && !t.IsCard && t.Reference != "").ToLookup(Key));
    }

    // Spiir called an account what the user did, so nothing but its payments says which one of the bank it is. One day and amount can be
    // the same by chance, those of whole months can't. What finds no partner stays: twice on screen is better than a payment gone unseen.
    private static IEnumerable<StatementPair> OfSpiir(IEnumerable<Transaction> transactions)
    {
        var isSpiir = transactions.ToLookup(t => t.Bank == SpiirCsvParser.Name);
        var banks = isSpiir[false].GroupBy(t => (t.Bank, t.Account, t.Currency)).ToList();
        var candidates = isSpiir[true].GroupBy(t => (t.Bank, t.Account, t.Currency))
            .SelectMany(s => banks.Where(b => b.Key.Currency == s.Key.Currency).Select(b => (Spiir: s.Key, Bank: b.Key, Pairs: Match(s, b))))
            .Where(c => c.Pairs.Count > 0)
            // By name after that, so every PC pairs them alike.
            .OrderByDescending(c => c.Pairs.Count).ThenBy(c => c.Spiir.Account, StringComparer.Ordinal).ThenBy(c => c.Bank.Bank, StringComparer.Ordinal).ThenBy(c => c.Bank.Account, StringComparer.Ordinal).ToList();
        var taken = new HashSet<(string, string, string)>();
        foreach (var (spiir, bank, pairs) in candidates)
        {
            if (taken.Contains(spiir) || taken.Contains(bank))
                continue;
            taken.UnionWith([spiir, bank]);
            // Another account fits as well: the payments still count once, but what was said of them may be about the other one.
            var isSure = !candidates.Any(c => c.Pairs.Count == pairs.Count && (c.Spiir == spiir) != (c.Bank == bank));
            foreach (var pair in pairs)
                yield return isSure ? pair : pair with { IsSure = false };
        }
    }

    // Nothing unless they are the same account. Only the time that both have is compared, and no month the bank's statement is missing for.
    private static List<StatementPair> Match(IEnumerable<Transaction> spiir, IEnumerable<Transaction> bank)
    {
        var (from, to) = (bank.Min(t => t.Date), bank.Max(t => t.Date));
        var months = bank.Select(t => YearMonth.Of(t.Date)).ToHashSet();
        var both = spiir.Where(t => t.Date >= from && t.Date <= to && months.Contains(YearMonth.Of(t.Date))).ToList();
        if (both.Count < FewestRows)
            return [];
        var byDay = bank.ToLookup(t => (t.Date, t.Amount));
        var pairs = both.GroupBy(t => (t.Date, t.Amount)).SelectMany(g =>
        {
            var (briefs, fulls) = (g.OrderBy(t => t.Id, StringComparer.Ordinal).ToList(), byDay[g.Key].OrderBy(t => t.Id, StringComparer.Ordinal).ToList());
            return briefs.Zip(fulls, (b, f) => new StatementPair(b, f, IsSure: briefs.Count == 1 && fulls.Count == 1));
        }).ToList();
        return pairs.Count >= FewestRows && pairs.Count >= both.Count * MostOfIt ? pairs : [];
    }
}
