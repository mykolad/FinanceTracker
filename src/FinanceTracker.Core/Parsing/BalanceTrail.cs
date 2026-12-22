using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// How the balances of accounts went from one payment to the next. It is what tells whether a payment that has another name in
/// another statement is the same one: the balance it left alone doesn't, as money back can bring another payment to that too.
/// </summary>
internal sealed class BalanceTrail
{
    private readonly ILookup<(string, string, decimal), Transaction> _byBefore, _byAfter;

    public BalanceTrail(IEnumerable<Transaction> rows)
    {
        var withBalance = rows.Where(t => t.BalanceAfter is not null).ToList();
        _byBefore = withBalance.ToLookup(t => (t.Account, t.Currency, Before(t)));
        _byAfter = withBalance.ToLookup(t => (t.Account, t.Currency, t.BalanceAfter!.Value));
    }

    private static decimal Before(Transaction t) => t.BalanceAfter!.Value - t.Amount;

    /// <summary>Whether the balance came back that day to what it was before a payment, going by all of these rows.</summary>
    public static bool ComesBack(Transaction t, params BalanceTrail[] trails)
    {
        var (seen, next) = (new HashSet<decimal>(), new Stack<decimal>([t.BalanceAfter!.Value]));
        while (next.TryPop(out var balance))
        {
            if (balance == Before(t))
                return true;
            if (seen.Add(balance))
                foreach (var step in trails.SelectMany(s => s._byBefore[(t.Account, t.Currency, balance)]).Where(s => s.Date == t.Date))
                    next.Push(step.BalanceAfter!.Value);
        }
        return false;
    }

    /// <summary>
    /// Whether both have the payment right before or right after this one, whatever they call it. Otherwise nothing says that they are
    /// of the same time: each can end where the other hasn't begun. A payment whose balance doesn't add up is no proof of that.
    /// </summary>
    public bool OverlapsAt(Transaction t, BalanceTrail other) => Previous(t).Intersect(other.Previous(t)).Any() || Next(t).Intersect(other.Next(t)).Any();

    private IEnumerable<(DateOnly, decimal)> Previous(Transaction t) => _byAfter[(t.Account, t.Currency, Before(t))].Where(r => !r.IsDoubtful && r.Date <= t.Date)
        .GroupBy(r => r.Date).MaxBy(g => g.Key)?.Select(r => (r.Date, r.Amount)) ?? [];

    private IEnumerable<(DateOnly, decimal)> Next(Transaction t) => _byBefore[(t.Account, t.Currency, t.BalanceAfter!.Value)].Where(r => !r.IsDoubtful && r.Date >= t.Date)
        .GroupBy(r => r.Date).MinBy(g => g.Key)?.Select(r => (r.Date, r.Amount)) ?? [];
}
