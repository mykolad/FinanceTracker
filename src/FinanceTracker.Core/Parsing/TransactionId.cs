using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// A stable id per bank row, so the same row in two overlapping exports, or imported on two PCs,
/// is recognised as one.
/// </summary>
public static class TransactionId
{
    /// <summary>
    /// The ids of one file's rows, in order. Two rows that are identical in every field the id is
    /// made of (two equal coffees on one day) are told apart by their count, so both survive and a second
    /// export of the same days still matches them.
    ///
    /// Counting alone isn't enough when exports hold different parts of a day, so where rows have a running
    /// balance that says which is which. Otherwise they are counted from the oldest.
    /// </summary>
    /// <param name="stored">The row that has an id already, or null.</param>
    public static List<string> ForFile(IReadOnlyList<Transaction> rows, Func<string, Transaction?>? stored = null)
    {
        var ids = new string[rows.Count];
        foreach (var account in rows.Select((t, i) => (Tx: t, Index: i)).GroupBy(r => (r.Tx.Account, r.Tx.Currency)))
        {
            var (first, last) = (account.First().Tx.Date, account.Last().Tx.Date);
            foreach (var equal in (first > last ? account.Reverse() : account).GroupBy(r => Key(r.Tx)))
            {
                var open = equal.ToList();
                var known = new List<(string Id, Transaction? Tx)>();
                for (var count = 1; count <= open.Count || known[^1].Tx is not null; count++)
                {
                    var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{equal.Key}|{count}")))[..24].ToLowerInvariant();
                    known.Add((id, stored?.Invoke(id)));
                }
                // On its first and last day a file can have only some of the payments. In between it has them all,
                // so there a stored one with another balance is the same payment, corrected since.
                var date = open[0].Tx.Date;
                var hasWholeDay = date != first && date != last;

                Assign((row, other) => other is not null && row.BalanceAfter is not null && other.BalanceAfter == row.BalanceAfter);
                Assign((row, other) => other is not null && (hasWholeDay || row.BalanceAfter is null || other.BalanceAfter is null));
                Assign((_, other) => other is null);

                void Assign(Func<Transaction, Transaction?, bool> isSame)
                {
                    foreach (var row in open.ToList())
                    {
                        var at = known.FindIndex(k => isSame(row.Tx, k.Tx));
                        if (at < 0)
                            continue;
                        ids[row.Index] = known[at].Id;
                        known.RemoveAt(at);
                        open.Remove(row);
                    }
                }
            }
        }
        return [.. ids];
    }

    private static string Key(Transaction row)
    {
        var key = string.Join('|', row.Bank, row.Account, row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.Amount.ToString("0.00####", CultureInfo.InvariantCulture), row.Currency, row.Reference,
            row.Reference != "" ? "" : row.Counterparty == row.Description ? row.Description : $"{row.Description}|{row.Counterparty}");
        // An id of its own, so neither statement's version of a row ever replaces the other.
        // The moment and the balance tell equal payments of one day apart even when they come in separate files.
        return !row.IsBrief ? key : key + string.Create(CultureInfo.InvariantCulture, $"|brief {row.BookedAt:s} {row.BalanceAfter:0.00####}");
    }
}
