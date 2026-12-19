using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Importing;

/// <param name="Account">The account that has the payments already, as it is called in the app.</param>
/// <param name="Rows">How many rows of the file it has.</param>
public sealed record RepeatedStatement(string Account, int Rows)
{
    private const int FewestRows = 3;
    private const decimal MostOfIt = 0.8m;

    /// <summary>
    /// Finds a file whose payments came in before from another kind of statement, such as the bank's XML after its CSV. Where
    /// the two give a payment different references, or the account another name, nothing else tells that it is the same one, and
    /// it would count twice. Dates and amounts of a whole month don't agree by chance.
    /// </summary>
    /// <param name="rows">The file's rows, with their ids.</param>
    public static RepeatedStatement? Find(IReadOnlyList<Transaction> rows, IReadOnlyCollection<Transaction> stored)
    {
        var (ids, known) = (rows.Select(r => r.Id).ToHashSet(), stored.Select(t => t.Id).ToHashSet());
        var others = stored.Where(t => !ids.Contains(t.Id)).GroupBy(t => (t.Account, t.Currency)).ToList();
        foreach (var account in rows.Where(r => !known.Contains(r.Id)).GroupBy(r => (r.Account, r.Currency)))
        {
            foreach (var other in others.Where(o => o.Key.Currency == account.Key.Currency && !ArePaired(account.First(), o.First()) && !AreOtherAccounts(account, o)))
            {
                var (from, to) = (other.Min(t => t.Date), other.Max(t => t.Date));
                var fresh = account.Where(r => r.Date >= from && r.Date <= to).ToList();
                var left = other.GroupBy(t => (t.Date, t.Amount)).ToDictionary(g => g.Key, g => g.Count());
                var same = fresh.Count(r => left.GetValueOrDefault((r.Date, r.Amount)) > 0 && left[(r.Date, r.Amount)]-- > 0);
                if (same >= FewestRows && same >= fresh.Count * MostOfIt)
                    return new RepeatedStatement(other.Key.Account, same);
            }
        }
        return null;
    }

    // Revolut's two CSV layouts have the same rows on purpose, and only one of them counts (RevolutAccounts.Pair). Its XML has no part in that.
    private static bool ArePaired(Transaction a, Transaction b) =>
        new[] { a, b }.All(t => t.Bank == RevolutAccounts.Bank && !t.RawLine.StartsWith('<'));

    // Two accounts can get the same amounts on the same days, but not under one number.
    private static bool AreOtherAccounts(IEnumerable<Transaction> a, IEnumerable<Transaction> b)
    {
        var numbers = new[] { a, b }.Select(rows => rows.Select(t => t.AccountIban).Where(n => n != "").ToHashSet()).ToList();
        return numbers.All(n => n.Count > 0) && !numbers[0].Overlaps(numbers[1]);
    }
}
