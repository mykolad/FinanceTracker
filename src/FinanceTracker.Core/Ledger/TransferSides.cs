using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>One side of a transfer: an account, or a whole bank.</summary>
/// <param name="Bank">"" for an account that is only known by its number, as none of its statements were imported.</param>
/// <param name="Account">Its name, or the number where there is no statement. "" for any account of the bank.</param>
public sealed record TransferSide(string Bank, string Account)
{
    public bool Holds(TransferSide side) => Bank == side.Bank && (Account == "" || Account == side.Account);
}

/// <summary>Which accounts a transfer is between. Both sides of a pair are found, and one whose other side is only named by the statement.</summary>
public sealed class TransferSides
{
    private readonly Dictionary<string, TransferSide> _byNumber = [];

    /// <param name="rows">All there are, of every month, as any of them can say whose account a number is.</param>
    public TransferSides(IEnumerable<LedgerRow> rows)
    {
        foreach (var row in rows.Where(r => r.Tx.AccountIban != ""))
            _byNumber.TryAdd(row.Tx.AccountIban, Of(row.Tx));
    }

    /// <summary>Every side the transfers have, by bank and name, those without a statement last.</summary>
    public IReadOnlyList<TransferSide> In(IEnumerable<LedgerRow> rows) =>
        rows.Where(r => r.IsTransfer).SelectMany(r => Others(r).Prepend(Of(r.Tx))).Distinct()
            .OrderBy(s => s.Bank == "").ThenBy(s => s.Bank, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Account, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Whether money moved between the two, whichever way it went. Null is any account.</summary>
    public bool IsBetween(LedgerRow row, TransferSide? one, TransferSide? two)
    {
        if (one is null || two is null)
            return (one ?? two) is not { } only || only.Holds(Of(row.Tx)) || Others(row).Any(only.Holds);
        var here = Of(row.Tx);
        return Others(row).Any(there => (one.Holds(here) && two.Holds(there)) || (two.Holds(here) && one.Holds(there)));
    }

    private static TransferSide Of(Transaction tx) => new(tx.Bank, tx.Account);

    // A card's repayment can be for several cards.
    private IEnumerable<TransferSide> Others(LedgerRow row) =>
        row.OtherSide is { } other ? [Of(other.Tx)]
        : row.RepaysCard is not null ? row.RepaidCards.Select(c => new TransferSide(row.Tx.Bank, c))
        : row.Tx.CounterpartyIban is "" or null || row.Tx.CounterpartyIban == row.Tx.AccountIban ? []
        : [_byNumber.GetValueOrDefault(row.Tx.CounterpartyIban) ?? new TransferSide("", row.Tx.CounterpartyIban)];
}
