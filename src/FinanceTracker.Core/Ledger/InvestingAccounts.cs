using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>What the user said of an account that is for investing.</summary>
/// <param name="CategoryId">Where the money put into it counts.</param>
/// <param name="MarkedAt">When. A transfer the user accepted before that is an investment since.</param>
public sealed record InvestingAccount(string CategoryId, string MarkedAt)
{
    /// <summary>What a newer version of the app, on another PC, put in it that this one doesn't know. Kept and written back.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; init; }
}

/// <summary>What an account is for: the user's own money, both partners', or investing.</summary>
public enum AccountRole { Mine, Joint, Investing }

/// <summary>An account of the user's, by its number, whether or not its statement was imported.</summary>
/// <param name="Name">What the app calls it, or "" when only the number is known.</param>
/// <param name="Example">What the latest payment to or from it says.</param>
/// <param name="Payments">How many payments of the user's other accounts name it.</param>
/// <param name="CategoryId">Where money put into it counts, or null when it isn't for investing.</param>
public sealed record AccountSeen(string Number, string Name, string Example, int Payments, string? CategoryId)
{
    /// <summary>Numbers that several accounts have, such as Revolut's pockets. They don't say which of them it is.</summary>
    internal static HashSet<string> SharedNumbers(IEnumerable<Transaction> imported) =>
        imported.Where(t => t.AccountIban != "").Select(t => (t.AccountIban, t.Account)).Distinct().GroupBy(a => a.AccountIban).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

    /// <summary>
    /// The number of the account that may be for investing, going by one row, or null. For a transfer or an investment it is the other side. Anything
    /// else, such as buying shares, can stand in the statement of such an account: one that gets most of its money from the user's other accounts, which a rule can call an investment.
    /// </summary>
    public static string? NumberFor(LedgerRow row, IReadOnlyList<LedgerRow> rows)
    {
        if ((row.IsTransfer || row.SectionId == CategoryTree.Investments) && row.Tx.CounterpartyIban != "")
            return row.Tx.CounterpartyIban;
        if (row.Tx.AccountIban is not "" and var number && !row.Tx.IsCard && rows.Where(r => r.Tx.AccountIban == number).ToList() is var its && its.All(r => r.Tx.Account == row.Tx.Account))
        {
            var moneyIn = its.Where(r => r.Tx.Amount > 0).ToList();
            return moneyIn.Where(r => r.IsTransfer || r.SectionId == CategoryTree.Investments).Sum(r => r.Tx.Amount) * 2 > moneyIn.Sum(r => r.Tx.Amount) ? number : null;
        }
        return null;
    }

    /// <summary>Every account that could be for investing: those with a statement, and those that transfers and investments go to.</summary>
    /// <param name="shared">Numbers that several accounts have, also where the rows show only one of them because the others' payments are left out.</param>
    public static IReadOnlyList<AccountSeen> All(IReadOnlyList<LedgerRow> rows, IReadOnlyDictionary<string, InvestingAccount> marked, IReadOnlySet<string>? shared = null)
    {
        var names = rows.Where(r => r.Tx.AccountIban != "" && !r.Tx.IsCard).GroupBy(r => r.Tx.AccountIban).ToDictionary(g => g.Key, g => g.Select(r => r.Tx.Account).Distinct().ToList());
        var named = rows.Where(r => r.Tx.CounterpartyIban != "" && r.Tx.CounterpartyIban != r.Tx.AccountIban)
            .Where(r => (r.IsTransfer && !r.IsInsideInvesting) || r.SectionId == CategoryTree.Investments || marked.ContainsKey(r.Tx.CounterpartyIban)).ToLookup(r => r.Tx.CounterpartyIban);
        return names.Keys.Concat(named.Select(g => g.Key)).Concat(marked.Keys).Distinct()
            .Where(n => marked.ContainsKey(n) || !names.TryGetValue(n, out var several) || (several.Count == 1 && shared?.Contains(n) != true))
            .Select(n => new AccountSeen(n, names.TryGetValue(n, out var own) ? own[0] : "", named[n].MaxBy(r => r.Tx.Date)?.Tx.Description.Trim() ?? "", named[n].Count(), marked.GetValueOrDefault(n)?.CategoryId))
            .OrderBy(a => a.CategoryId is null).ThenBy(a => a.Name != "").ThenByDescending(a => a.Payments).ThenBy(a => a.Number, StringComparer.Ordinal).ToList();
    }
}
