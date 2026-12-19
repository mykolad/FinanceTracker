using FinanceTracker.Models;

namespace FinanceTracker.Matching;

/// <summary>
/// Finds the other side of transfers in a statement that doesn't name accounts itself, such as Revolut's. One side names that
/// very account and the same amount is there within days, so it is the same money, as long as nothing else could be it.
/// </summary>
public static class OtherSides
{
    /// <param name="legs">Transfers, of which those that name another account of the user are looked at.</param>
    /// <param name="rows">Every row that could be the other side of one. Those the user ruled out aren't among them.</param>
    /// <returns>Only what is certain. With one row too many, such as a friend's payment of the same amount, the user has to say which it is.</returns>
    public static List<(Transaction Leg, Transaction Other)> Find(IEnumerable<Transaction> legs, IEnumerable<Transaction> rows, OwnAccounts own)
    {
        var matcher = new TransferMatcher(own: own);
        var byAccount = rows.Where(r => own.NumberOf(r) != "").ToLookup(r => (own.NumberOf(r), r.Amount, r.Currency));
        var found = new List<(Transaction, Transaction)>();
        foreach (var group in legs.Where(l => own.OtherSide(l) is not null).GroupBy(l => (l.CounterpartyIban, -l.Amount, l.Currency)))
        {
            var candidates = byAccount[group.Key].ToList();
            var open = group.ToList();
            while (open.Count > 0)
            {
                // Everything that hangs together: the rows a transfer could go with, the transfers those could go with, and so on.
                var (some, theirs) = (new List<Transaction> { open[0] }, new List<Transaction>());
                for (var grew = true; grew;)
                {
                    var others = candidates.Where(c => !theirs.Contains(c) && some.Any(l => matcher.IsOtherSide(l, c))).ToList();
                    theirs.AddRange(others);
                    var more = open.Where(l => !some.Contains(l) && theirs.Any(c => matcher.IsOtherSide(l, c))).ToList();
                    some.AddRange(more);
                    grew = others.Count + more.Count > 0;
                }
                open.RemoveAll(some.Contains);
                // Which goes with which may be open, but when each row has a transfer of its own, all of them are one.
                if (Assign(theirs, some, matcher) is { } pairs)
                    found.AddRange(pairs);
            }
        }
        return found;
    }

    // Gives every row a transfer of its own, moving earlier ones to another where that makes room, or returns null.
    private static List<(Transaction, Transaction)>? Assign(List<Transaction> rows, List<Transaction> legs, TransferMatcher matcher)
    {
        var taken = new Dictionary<Transaction, Transaction>();
        bool Place(Transaction row, HashSet<Transaction> tried)
        {
            foreach (var leg in legs.Where(l => matcher.IsOtherSide(l, row)).OrderBy(l => Math.Abs(l.Date.DayNumber - row.Date.DayNumber)))
                if (tried.Add(leg) && (!taken.TryGetValue(leg, out var other) || Place(other, tried)))
                {
                    taken[leg] = row;
                    return true;
                }
            return false;
        }
        return rows.Count <= legs.Count && rows.All(r => Place(r, [])) ? taken.Select(p => (p.Key, p.Value)).ToList() : null;
    }
}
