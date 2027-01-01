using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Importing;

/// <param name="Account">The account that has the payments already, as it is called in the app.</param>
/// <param name="Rows">How many rows of the file it has.</param>
public sealed record RepeatedStatement(string Account, int Rows)
{
    /// <summary>
    /// Finds a file whose payments came in before from another kind of statement, such as the bank's XML after its CSV. Where
    /// the two give a payment different references, or the account another name, nothing else tells that it is the same one, and
    /// it would count twice. Dates and amounts of a whole month don't agree by chance.
    /// </summary>
    /// <param name="rows">The file's rows, with their ids.</param>
    public static RepeatedStatement? Find(IReadOnlyList<Transaction> rows, IReadOnlyCollection<Transaction> stored)
    {
        var (ids, known) = (rows.Select(r => r.Id).ToHashSet(), stored.Select(t => t.Id).ToHashSet());
        // Of rows that are in both of Revolut's CSV layouts, under a debit card and its account, or in Spiir's export and the bank's own, only
        // one counts, so there is nothing to warn about. The last says nothing about the same payments in two files of the bank.
        var pairs = rows.Any(r => r.IsCard || r.Bank is RevolutAccounts.Bank or SpiirCsvParser.Name) || stored.Any(t => t.IsCard || t.Bank == SpiirCsvParser.Name)
            ? StatementPairs.Find([.. stored.Where(t => !ids.Contains(t.Id)), .. rows]).ToLookup(p => p.Brief.Bank == SpiirCsvParser.Name, p => new[] { p.Full.Id, p.Brief.Id }) : null;
        var (paired, inSpiir) = (pairs?[false].SelectMany(p => p).ToHashSet() ?? [], pairs?[true].SelectMany(p => p).ToHashSet() ?? []);
        var others = stored.Where(t => !ids.Contains(t.Id)).GroupBy(t => (t.Account, t.Currency, t.Bank, t.IsXml, HasNumber: t.AccountIban != "")).ToList();
        foreach (var account in rows.Where(r => !known.Contains(r.Id) && !paired.Contains(r.Id)).GroupBy(r => (r.Account, r.Currency, r.Bank, r.IsXml, HasNumber: r.AccountIban != "")))
        {
            // In files of one kind the ids tell payments apart, also when three equal ones are on one day. Without the account's
            // number it was a file the user described, so another kind.
            foreach (var other in others.Where(o => o.Key.Currency == account.Key.Currency && o.Key != account.Key && !AreOtherAccounts(account, o)))
            {
                var (from, to) = (other.Min(t => t.Date), other.Max(t => t.Date));
                var isWithSpiir = account.Key.Bank == SpiirCsvParser.Name || other.Key.Bank == SpiirCsvParser.Name;
                var fresh = account.Where(r => r.Date >= from && r.Date <= to && !(isWithSpiir && inSpiir.Contains(r.Id))).ToList();
                var left = other.Where(t => !(isWithSpiir && inSpiir.Contains(t.Id))).GroupBy(t => (t.Date, t.Amount)).ToDictionary(g => g.Key, g => g.Count());
                var same = fresh.Count(r => left.GetValueOrDefault((r.Date, r.Amount)) > 0 && left[(r.Date, r.Amount)]-- > 0);
                if (same >= StatementPairs.FewestRows && same >= fresh.Count * StatementPairs.MostOfIt)
                    return new RepeatedStatement(other.Key.Account, same);
            }
        }
        return null;
    }

    // Two accounts can get the same amounts on the same days, but not under one number. A card's name here has the end of its number.
    private static bool AreOtherAccounts(IEnumerable<Transaction> a, IEnumerable<Transaction> b)
    {
        if (a.First() is { IsCard: true } card && b.First() is { IsCard: true } other && card.Account != other.Account)
            return true;
        var numbers = new[] { a, b }.Select(rows => rows.Select(t => t.AccountIban).Where(n => n != "").ToHashSet()).ToList();
        return numbers.All(n => n.Count > 0) && !numbers[0].Overlaps(numbers[1]);
    }
}
