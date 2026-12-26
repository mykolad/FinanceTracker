using FinanceTracker.Models;

namespace FinanceTracker.Matching;

/// <summary>
/// The accounts whose statements were imported, by number. A payment to or from one of them stayed with the user. Unlike the
/// bank's wording or an equal amount, that is certain: the statement names the account.
/// </summary>
public sealed class OwnAccounts
{
    private readonly Dictionary<string, string> _labels = [];
    private readonly Dictionary<(string Bank, string Account), string> _numbers = [];

    public OwnAccounts(IEnumerable<Transaction> transactions)
    {
        foreach (var tx in transactions.Where(t => t.AccountIban != ""))
        {
            _labels.TryAdd(tx.AccountIban, tx.Account);
            // Two accounts whose numbers end the same have one name, which then says nothing. Another bank's can be called the same too.
            var name = (tx.Bank, tx.Account);
            if (!_numbers.TryAdd(name, tx.AccountIban) && _numbers[name] != tx.AccountIban)
                _numbers[name] = "";
        }
    }

    /// <summary>The user's account on the other side, by its name in the app, or null when it isn't one.</summary>
    public string? OtherSide(Transaction tx) => tx.CounterpartyIban != NumberOf(tx) ? _labels.GetValueOrDefault(tx.CounterpartyIban) : null;

    /// <summary>An account's number, also for a row from a statement that leaves it out.</summary>
    public string NumberOf(Transaction tx) => tx.AccountIban != "" ? tx.AccountIban : _numbers.GetValueOrDefault((tx.Bank, tx.Account), "");

    /// <summary>
    /// Whether one of the rows names another account of the user than the other row's, so they can't be one transfer. A number
    /// that isn't the user's says nothing: some banks send money on through an account of their own.
    /// </summary>
    public bool Contradict(Transaction a, Transaction b) => IsElsewhere(a, b) || IsElsewhere(b, a);

    /// <summary>Whether one of them names the other's account.</summary>
    public bool Names(Transaction a, Transaction b) => NumberOf(b) is { Length: > 0 } number && a.CounterpartyIban == number;

    private bool IsElsewhere(Transaction tx, Transaction other) => _labels.ContainsKey(tx.CounterpartyIban) && NumberOf(other) is { Length: > 0 } number && tx.CounterpartyIban != number;
}
