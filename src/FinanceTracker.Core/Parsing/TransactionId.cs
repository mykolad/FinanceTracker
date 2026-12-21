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
    /// <param name="stored">The rows that have an id already.</param>
    public static List<string> ForFile(IReadOnlyList<Transaction> rows, IReadOnlyCollection<Transaction>? stored = null)
    {
        var storedById = (stored ?? []).ToDictionary(t => t.Id);
        var accounts = rows.Select(t => t.Account).ToHashSet();
        var storedByKey = (stored ?? []).Where(t => accounts.Contains(t.Account)).ToLookup(Key);
        // A brief row's key has the balance in it, so where one of the two balances can be wrong it is looked up
        // without it, unless a row of this file has that very balance.
        var keys = rows.Where(t => t.IsBrief).Select(Key).ToHashSet();
        var withoutBalance = (stored ?? []).Where(t => t is { IsBrief: true, BookedAt: not null } && accounts.Contains(t.Account) && !keys.Contains(Key(t))).ToLookup(KeyWithoutBalance);
        // Revolut can give a merchant another name in a later export. A stored row whose own name is in this file isn't that.
        var names = rows.Select(NameKey).ToHashSet();
        var renamed = (stored ?? []).Where(t => accounts.Contains(t.Account) && RevolutAccounts.NamelessKey(t) is not null && !names.Contains(NameKey(t))).ToLookup(RenamedKey);
        var corrected = new HashSet<string>();
        var ids = new string[rows.Count];
        foreach (var account in rows.Select((t, i) => (Tx: t, Index: i)).GroupBy(r => (r.Tx.Account, r.Tx.Currency)))
        {
            var (first, last) = (account.First().Tx.Date, account.Last().Tx.Date);
            foreach (var equal in (first > last ? account.Reverse() : account).GroupBy(r => Key(r.Tx)))
            {
                var open = equal.ToList();
                var known = new List<(string Id, Transaction? Tx)>();
                // As many free ones as there are rows, whatever is stored already.
                for (int count = 1, free = 0; free < open.Count; count++)
                {
                    var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{equal.Key}|{count}")))[..24].ToLowerInvariant();
                    var taken = storedById.GetValueOrDefault(id);
                    // A brief row whose balance was put right keeps its id, and isn't the one the id was made from any more.
                    if (taken is null || !taken.IsBrief || taken.BookedAt is null || Key(taken) == equal.Key)
                        known.Add((id, taken));
                    free += taken is null ? 1 : 0;
                }
                // Those behind a gap, where the import of one before them was undone.
                known.AddRange(storedByKey[equal.Key].Where(t => known.All(k => k.Id != t.Id)).Select(t => (t.Id, (Transaction?)t)));
                // And those from before the app knew the bank, when the user described its file and the number wasn't kept. The
                // import adds it to them, so another account whose number ends the same doesn't find them after that.
                if (open[0].Tx.AccountIban != "")
                    known.AddRange(storedByKey[Key(open[0].Tx.WithIbans("", ""))].Where(t => t.AccountIban == "" && !corrected.Contains(t.Id) && known.All(k => k.Id != t.Id)).Select(t => (t.Id, (Transaction?)t)));
                if (open[0].Tx.IsBrief)
                    known.AddRange(withoutBalance[KeyWithoutBalance(open[0].Tx)].Where(t => (t.IsDoubtful || open[0].Tx.IsDoubtful) && !corrected.Contains(t.Id) && known.All(k => k.Id != t.Id)).Select(t => (t.Id, (Transaction?)t)));
                // On its first and last day a file can have only some of the payments. In between it has them all,
                // so there a stored one with another balance is the same payment, corrected since. So is one where
                // either account didn't add up: the last day begins with the same payments in every file.
                var date = open[0].Tx.Date;
                var hasWholeDay = date != first && date != last;

                Assign((row, other) => other is not null && row.BalanceAfter is not null && other.BalanceAfter == row.BalanceAfter);
                foreach (var row in open.Where(r => RevolutAccounts.NamelessKey(r.Tx) is not null).ToList())
                {
                    if (renamed[RenamedKey(row.Tx)].FirstOrDefault(t => !corrected.Contains(t.Id)) is not { } other)
                        continue;
                    ids[row.Index] = other.Id;
                    corrected.Add(other.Id);
                    open.Remove(row);
                }
                Assign((row, other) => other is not null && (hasWholeDay || row.BalanceAfter is null || other.BalanceAfter is null || other.IsDoubtful || row.IsDoubtful));
                Assign((_, other) => other is null);

                void Assign(Func<Transaction, Transaction?, bool> isSame)
                {
                    foreach (var row in open.ToList())
                    {
                        var at = known.FindIndex(k => isSame(row.Tx, k.Tx));
                        if (at < 0)
                            continue;
                        ids[row.Index] = known[at].Id;
                        corrected.Add(known[at].Id);
                        known.RemoveAt(at);
                        open.Remove(row);
                    }
                }
            }
        }
        return [.. ids];
    }

    private const int LongReference = 32;

    private static string Key(Transaction row)
    {
        var key = string.Join('|', row.Bank, row.Account, row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.Amount.ToString("0.00####", CultureInfo.InvariantCulture), row.Currency, row.Reference,
            row.Reference != "" ? "" : row.Counterparty == row.Description ? row.Description : $"{row.Description}|{row.Counterparty}");
        // The account's name has only the end of its number, which two accounts can share, and a bank can number the payments
        // of each from one. LHV's long references are the bank's only ones, and then the number stays out: a row from
        // a file the user described doesn't have it, and has to get the same id on every PC. Rows of SEB and Revolut had ids
        // before the app kept the number.
        if (row is { AccountIban: not "", Bank: not (SebCsvParser.Name or RevolutAccounts.Bank) } and not { Bank: LhvCsvParser.Name, Reference.Length: >= LongReference })
            key += "|" + row.AccountIban;
        // An id of its own, so neither statement's version of a row ever replaces the other.
        // The moment and the balance tell equal payments of one day apart even when they come in separate files.
        return !row.IsBrief ? key : key + string.Create(CultureInfo.InvariantCulture, $"|brief {row.BookedAt:s} {row.BalanceAfter:0.00####}");
    }

    private static (DateOnly, decimal, string, string, string, decimal?) NameKey(Transaction row) => (row.Date, row.Amount, row.Currency, row.Account, row.Description, row.BalanceAfter);

    // Only within one layout: a row of the other one has an id of its own.
    private static (bool, DateTime?, (DateOnly, decimal, string, string, decimal)?) RenamedKey(Transaction row) => (row.IsBrief, row.BookedAt, RevolutAccounts.NamelessKey(row));

    private static (string, DateTime?, decimal, string, string) KeyWithoutBalance(Transaction row) => (row.Account, row.BookedAt, row.Amount, row.Currency, row.Description);
}
