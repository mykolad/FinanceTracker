using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>A transaction the user typed in because no statement has it, such as cash they were given or paid with.</summary>
/// <param name="Amount">Negative for money out.</param>
public sealed record TransactionByHand(string Id, DateOnly Date, string What, decimal Amount, string Currency)
{
    /// <summary>
    /// The account all of them are in. Never one of a bank: what moved there would no longer be what the bank says.
    /// </summary>
    public const string Account = "Cash";

    public static TransactionByHand Of(Transaction tx) => new(tx.Id, tx.Date, tx.Description, tx.Amount, tx.Currency);

    internal Transaction ToTransaction() => new() { Id = Id, Date = Date, Bank = "", Account = Account, Description = What, Amount = Amount, Currency = Currency, IsByHand = true };
}
