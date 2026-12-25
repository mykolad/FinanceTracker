using FinanceTracker.Categorization;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Matching;

/// <summary>
/// Pairs up the two legs of an internal transfer - money leaving SEB and the same
/// money arriving in Revolut, or a move between two SEB accounts.
///
/// Both legs are kept, never collapsed into one row: each account must still
/// reconcile against its own statement. Matching only labels them, so that a leg
/// with no counterpart becomes visible instead of quietly sitting inside the
/// Internal total.
///
/// An unmatched leg is not automatically a bug. It usually means the other
/// account simply is not in the export (savings deposit, investment account, a
/// card top-up from outside). But it is exactly what a missing statement or a
/// broken parser would look like, which is why it is worth surfacing.
/// </summary>
public sealed class TransferMatcher
{
    public const string Unmatched = "unmatched";

    /// <summary>
    /// How far apart the two legs may be dated. Banks book the same transfer on
    /// different days: in the June 2026 data SEB settles a transfer a day after
    /// Revolut credits it. Kept deliberately small - a wide window mostly buys
    /// false pairings between unrelated round amounts.
    /// </summary>
    private readonly int _windowDays;
    private readonly OwnAccounts _own;

    /// <param name="own">The user's accounts by number, for statements that say which account is on the other side.</param>
    public TransferMatcher(int windowDays = 5, OwnAccounts? own = null) => (_windowDays, _own) = (windowDays, own ?? new OwnAccounts([]));

    /// <param name="settled">Transfers known to have no other side in the data, such as a card's repayment.</param>
    /// <param name="known">Pairs that are settled already, such as a top-up by card.</param>
    public MatchResult Match(IReadOnlyList<Transaction> transactions, IReadOnlySet<Transaction>? settled = null, IReadOnlyCollection<(Transaction Out, Transaction In)>? known = null)
    {
        // Only internal transfers can pair. This restriction is load-bearing: in
        // the June data a €2,220.00 savings withdrawal would otherwise "match" an
        // unrelated €2,220.00 camper van rental.
        var legs = transactions
            .Where(t => t.Category.Equals(Categorizer.TransferCategory, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var leg in legs)
            leg.Transfer = Unmatched;

        var found = Pair(settled is null ? legs : legs.Where(l => !settled.Contains(l)).ToList(), known);
        for (var i = 0; i < found.Count; i++)
            found[i].Out.Transfer = found[i].In.Transfer = $"T{i + 1:D3}";

        var unmatched = legs.Where(t => t.Transfer == Unmatched).ToList();
        return new MatchResult(found.Count, found.Sum(p => p.In.Amount), unmatched);
    }

    /// <summary>
    /// Pairs legs already known to be transfers, without labelling them: each outgoing leg with
    /// the closest-dated incoming leg of the same amount and currency from a different account.
    /// </summary>
    /// <param name="known">Pairs that are settled already. Neither side is given to another row.</param>
    public List<(Transaction Out, Transaction In)> Pair(IReadOnlyList<Transaction> legs, IReadOnlyCollection<(Transaction Out, Transaction In)>? known = null)
    {
        var all = legs.ToHashSet();
        var pairs = (known ?? []).Where(p => all.Contains(p.Out) && all.Contains(p.In)).ToList();
        var taken = pairs.SelectMany(p => new[] { p.Out, p.In }).ToHashSet();
        foreach (var group in legs.GroupBy(t => (Amount: Math.Abs(t.Amount), t.Currency)))
        {
            var outgoing = group.Where(t => t.Amount < 0).OrderBy(t => t.Date).ToList();
            var incoming = group.Where(t => t.Amount > 0).OrderBy(t => t.Date).ToList();

            // Those that name each other's account first, so none of them loses its other side to one that only has the same amount.
            foreach (var isNamed in (bool[])[true, false])
            {
                foreach (var left in outgoing)
                {
                    var candidate = taken.Contains(left) ? null : incoming
                        .Where(r => !taken.Contains(r) && IsOtherSide(left, r) && (!isNamed || _own.Names(left, r) || _own.Names(r, left)))
                        .OrderBy(r => Math.Abs(r.Date.DayNumber - left.Date.DayNumber))
                        .FirstOrDefault();

                    if (candidate is null)
                        continue;

                    taken.Add(left);
                    taken.Add(candidate);
                    pairs.Add((left, candidate));
                }
            }
        }
        return pairs;
    }

    /// <summary>Whether two rows could be the two sides of one transfer.</summary>
    public bool IsOtherSide(Transaction a, Transaction b) =>
        a.Amount == -b.Amount && !IsCashFund(a) && !IsCashFund(b) && !WiseStatement.IsConversion(a) && !WiseStatement.IsConversion(b) && a.Currency == b.Currency && AreTwoAccounts(a, b)
        && Math.Abs(a.Date.DayNumber - b.Date.DayNumber) <= _windowDays && !_own.Contradict(a, b)
        // What was sent to an account by its number doesn't arrive by card.
        && !IsOfAnotherCard(a, b) && !IsOfAnotherCard(b, a);

    /// <summary>Revolut's fund for spare cash. Its own statement isn't read, so the other side is never in the data.</summary>
    internal static bool IsCashFund(Transaction tx) => tx.Bank == RevolutAccounts.Bank && tx.Description.Trim() is var text
        && (text.StartsWith("To ", StringComparison.OrdinalIgnoreCase) || text.StartsWith("From ", StringComparison.OrdinalIgnoreCase)) && text.EndsWith(" Flexible Cash Funds", StringComparison.OrdinalIgnoreCase);

    // Nor from a credit card other than the one it names.
    private static bool IsOfAnotherCard(Transaction arrived, Transaction other) =>
        CreditCards.IsArrived(arrived) && (other.CounterpartyIban != "" || (other.IsCard && !CreditCards.CanBeTopUp(other, arrived)));

    // By name, as Revolut's pockets have the number of the account they are in, or by number, as two names can be the same.
    private static bool AreTwoAccounts(Transaction a, Transaction b) =>
        a.Account != b.Account || (a.AccountIban != "" && b.AccountIban != "" && a.AccountIban != b.AccountIban);
}

public sealed record MatchResult(int Pairs, decimal MatchedTotal, IReadOnlyList<Transaction> Unmatched)
{
    /// <summary>What the unmatched legs add up to - i.e. why Internal does not net to zero.</summary>
    public decimal UnmatchedNet => Unmatched.Sum(t => t.Amount);
}
