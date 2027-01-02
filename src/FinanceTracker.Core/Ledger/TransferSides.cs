using System.Text.Json;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>One side of a transfer: an account, or what is known of it.</summary>
/// <param name="Bank">"" for an account that is only known by its number, as none of its statements were imported.</param>
/// <param name="Account">Its name. "" where only the bank is known, as the number is that of several, or where there is no statement.</param>
/// <param name="Number">Tells two accounts of one name apart. "" where the statement doesn't say it. Several accounts can have one, such as Revolut's pockets.</param>
public sealed record TransferSide(string Bank, string Account, string Number = "")
{
    /// <summary>The other side of a transfer that nothing says anything about.</summary>
    public static readonly TransferSide NotKnown = new("", "");

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOnlyNumber => Bank == "" && Account == "" && Number != "";
}

/// <summary>
/// The accounts whose transfers the user doesn't want to see, on the side the money left and on the one it went to. Those are kept and not the
/// ones to show, so an account that is new is seen.
/// </summary>
public sealed record HiddenSides(IReadOnlyList<TransferSide> From, IReadOnlyList<TransferSide> To)
{
    public static readonly HiddenSides None = new([], []);

    public bool IsNone => From.Count + To.Count == 0;

    public string? Write() => IsNone ? null : JsonSerializer.Serialize(this, Storage.CoreJson.Default.HiddenSides);

    /// <summary>What can't be read hides nothing.</summary>
    public static HiddenSides Read(string? stored)
    {
        try
        {
            return stored is not null && JsonSerializer.Deserialize(stored, Storage.CoreJson.Default.HiddenSides) is { From: { } from, To: { } to } ? new([.. from.OfType<TransferSide>()], [.. to.OfType<TransferSide>()]) : None;
        }
        catch (JsonException)
        {
            return None;
        }
    }
}

/// <summary>Which accounts a transfer is between. Both sides of a pair are found, and one whose other side is only named by the statement.</summary>
public sealed class TransferSides
{
    private readonly Dictionary<string, TransferSide> _byNumber;

    private readonly ILookup<(string, string), TransferSide> _byName;

    private readonly Dictionary<(string, string), string> _numbers;

    private readonly HashSet<string> _investing;

    /// <param name="input">All there is, of every month and also what was left out, as any of it can say whose account a number is.</param>
    public TransferSides(LedgerInput input)
    {
        var imported = input.Transactions.Concat(input.LeftOut).ToList();
        // A number that several accounts turned out to have marks none of them.
        _investing = [.. input.Investing.Keys.Except(AccountSeen.SharedNumbers(imported))];
        // Only within a bank, and where it is the only one of that name: another bank's account can be called the same.
        _numbers = imported.Where(t => t.AccountIban != "").GroupBy(t => (t.Bank, t.Account)).Select(g => (g.Key, Numbers: g.Select(t => t.AccountIban).Distinct().ToList()))
            .Where(g => g.Numbers.Count == 1).ToDictionary(g => g.Key, g => g.Numbers[0]);
        var accounts = imported.Select(t => (AccountIban: NumberOf(t), Side: Of(t))).Distinct().ToList();
        // A number that several accounts have only says which bank it is.
        _byNumber = accounts.Where(a => a.AccountIban != "").GroupBy(a => a.AccountIban)
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First().Side : g.Select(a => a.Side.Bank).Distinct().Count() == 1 ? new TransferSide(g.First().Side.Bank, "") : new TransferSide("", "", g.Key));
        _byName = accounts.Select(a => a.Side).Distinct().ToLookup(s => (s.Bank, s.Account));
    }

    /// <summary>Whether the user marked it as being for investing.</summary>
    public bool IsForInvesting(TransferSide side) => _investing.Contains(side.Number);

    /// <summary>Where the money left. Several only for what is the total of several credit cards.</summary>
    public IReadOnlyList<TransferSide> From(LedgerRow row) => row.Tx.Amount > 0 ? Others(row) : [Of(row.Tx)];

    /// <summary>Where it went.</summary>
    public IReadOnlyList<TransferSide> To(LedgerRow row) => row.Tx.Amount > 0 ? [Of(row.Tx)] : Others(row);

    /// <summary>All the accounts that transfers came from, bank by bank, and after those without a bank what is only a number and what isn't known.</summary>
    public IReadOnlyList<TransferSide> AllFrom(IEnumerable<LedgerRow> rows) => InOrder(rows.Where(r => r.IsTransfer).SelectMany(From));

    public IReadOnlyList<TransferSide> AllTo(IEnumerable<LedgerRow> rows) => InOrder(rows.Where(r => r.IsTransfer).SelectMany(To));

    private static List<TransferSide> InOrder(IEnumerable<TransferSide> sides) =>
        sides.Distinct().OrderBy(s => s == TransferSide.NotKnown).ThenBy(s => s.IsOnlyNumber).ThenBy(s => s.Bank == "").ThenBy(s => s.Bank, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Account == "").ThenBy(s => s.Account, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Number, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Each transfer once: one whose sides were both imported as the side the money left, where the first of the two stands. Also when only one of
    /// them is among these, such as where the bank booked the other in the next month.
    /// </summary>
    public static List<LedgerRow> Once(IEnumerable<LedgerRow> rows) => rows.Select(r => r is { Tx.Amount: > 0, OtherSide: { } left } ? left : r).Distinct().ToList();

    /// <summary>The same rows, each with the other side of its transfer after it.</summary>
    public static List<LedgerRow> WithOtherSides(IEnumerable<LedgerRow> rows) => rows.SelectMany(r => r.OtherSide is { } other ? new[] { r, other } : [r]).Distinct().ToList();

    /// <summary>The transfers with a side that the user doesn't want to see.</summary>
    public List<LedgerRow> HiddenOf(IEnumerable<LedgerRow> rows, HiddenSides hidden)
    {
        if (hidden.IsNone)
            return [];
        var (from, to) = (Known(hidden.From), Known(hidden.To));
        return rows.Where(r => r.IsTransfer && (From(r).All(from.Contains) || To(r).All(to.Contains))).ToList();
    }

    /// <summary>The accounts that were chosen, as they are known by now.</summary>
    public IReadOnlySet<TransferSide> Known(IEnumerable<TransferSide> sides) => sides.Select(Now).ToHashSet();

    /// <summary>The account that was chosen, as it is known by now: a later statement can be the first to say its number.</summary>
    public TransferSide Now(TransferSide side) =>
        side.IsOnlyNumber ? _byNumber.GetValueOrDefault(side.Number) is { Account: not "" } known ? known : side
        : side.Account == "" || _byName[(side.Bank, side.Account)].ToList() is not [var only] ? side : side.Number == "" ? only : side;

    private TransferSide Of(Transaction tx) => new(tx.Bank, tx.Account, NumberOf(tx));

    private string NumberOf(Transaction tx) => tx.AccountIban != "" ? tx.AccountIban : _numbers.GetValueOrDefault((tx.Bank, tx.Account), "");

    // A card's repayment can be for several cards. One that doesn't add up, or is what two of them come to, could be for any of them, so then only the bank is known.
    private IReadOnlyList<TransferSide> Others(LedgerRow row) =>
        row.OtherSide is { } other ? [Of(other.Tx)]
        : row.RepaysCard is not null ? row.AreRepaidCardsKnown ? [.. row.RepaidCards.Select(c => new TransferSide(row.Tx.Bank, c))] : [new TransferSide(row.Tx.Bank, "")]
        : row.Tx.CounterpartyIban is "" or null || row.Tx.CounterpartyIban == NumberOf(row.Tx) ? [TransferSide.NotKnown]
        : [_byNumber.GetValueOrDefault(row.Tx.CounterpartyIban) ?? new TransferSide("", "", row.Tx.CounterpartyIban)];
}
