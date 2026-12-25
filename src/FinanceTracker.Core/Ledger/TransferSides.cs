using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>One side of a transfer: an account, or a whole bank.</summary>
/// <param name="Bank">"" for an account that is only known by its number, as none of its statements were imported.</param>
/// <param name="Account">Its name. "" for any account of the bank, where the number is that of several, or where there is no statement.</param>
/// <param name="Number">Tells two accounts of one name apart. "" where the statement doesn't say it. Several accounts can have one, such as Revolut's pockets.</param>
public sealed record TransferSide(string Bank, string Account, string Number = "")
{
    // One chosen before its statement was imported is still the same account.
    public bool Holds(TransferSide side) => Bank == "" ? Number == side.Number : Bank == side.Bank && (Account == "" || (Account == side.Account && Number == side.Number));
}

/// <summary>Which accounts a transfer is between. Both sides of a pair are found, and one whose other side is only named by the statement.</summary>
public sealed class TransferSides
{
    private readonly Dictionary<string, TransferSide> _byNumber;

    private readonly ILookup<(string, string), TransferSide> _byName;

    private readonly OwnAccounts _own;

    /// <param name="input">All there is, of every month and also what was left out, as any of it can say whose account a number is.</param>
    public TransferSides(LedgerInput input)
    {
        var imported = input.Transactions.Concat(input.LeftOut).ToList();
        _own = new OwnAccounts(imported);
        var accounts = imported.Select(t => (t.AccountIban, Side: Of(t))).Distinct().ToList();
        // A number that several accounts have only says which bank it is.
        _byNumber = accounts.Where(a => a.AccountIban != "").GroupBy(a => a.AccountIban)
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First().Side : new TransferSide(g.Select(a => a.Side.Bank).Distinct().Count() == 1 ? g.First().Side.Bank : "", "", g.Key));
        _byName = accounts.Select(a => a.Side).Distinct().ToLookup(s => (s.Bank, s.Account));
    }

    /// <summary>Every side the transfers have, each bank before its accounts, those without a statement last.</summary>
    public IReadOnlyList<TransferSide> In(IEnumerable<LedgerRow> rows) =>
        rows.Where(r => r.IsTransfer).SelectMany(r => Others(r).Prepend(Of(r.Tx)))
            .SelectMany(s => s.Bank == "" ? [s] : s.Account == "" ? [new(s.Bank, "")] : new TransferSide[] { new(s.Bank, ""), s }).Distinct()
            .OrderBy(s => s.Bank == "").ThenBy(s => s.Bank, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Account, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Number, StringComparer.Ordinal).ToList();

    /// <summary>The account that was chosen, as it is known by now: a later statement can be the first to say its number.</summary>
    public TransferSide? Now(TransferSide? side) =>
        side is not { Bank: not "", Account: not "" } || _byName[(side.Bank, side.Account)].ToList() is not [var only] ? side : side.Number == "" ? only : side;

    /// <summary>Whether money moved between the two, whichever way it went. Null is any account.</summary>
    public bool IsBetween(LedgerRow row, TransferSide? one, TransferSide? two)
    {
        (one, two) = (Now(one), Now(two));
        if (one is null || two is null)
            return (one ?? two) is not { } only || only.Holds(Of(row.Tx)) || Others(row).Any(only.Holds);
        var here = Of(row.Tx);
        return Others(row).Any(there => (one.Holds(here) && two.Holds(there)) || (two.Holds(here) && one.Holds(there)));
    }

    private TransferSide Of(Transaction tx) => new(tx.Bank, tx.Account, _own.NumberOf(tx));

    // A card's repayment can be for several cards.
    private IEnumerable<TransferSide> Others(LedgerRow row) =>
        row.OtherSide is { } other ? [Of(other.Tx)]
        : row.RepaysCard is not null ? row.RepaidCards.Select(c => new TransferSide(row.Tx.Bank, c))
        : row.Tx.CounterpartyIban is "" or null || row.Tx.CounterpartyIban == row.Tx.AccountIban ? []
        : [_byNumber.GetValueOrDefault(row.Tx.CounterpartyIban) ?? new TransferSide("", "", row.Tx.CounterpartyIban)];
}
