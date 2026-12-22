using FinanceTracker.Models;

namespace FinanceTracker.Ledger;

/// <summary>How far the statements go, account by account. A month is only complete once every account in use has all of it.</summary>
public sealed class StatementCoverage
{
    // An account with fewer rows than this has days without any, so how far its statement goes doesn't show.
    private const int InUse = 8;

    // The last day or two can be quiet. An account that is seldom used can be for longer, as long as it was before.
    private const int QuietDays = 2, MostQuietDays = 7, DaysLookedAt = 92;

    private sealed record AccountRows(string Bank, string Account, Dictionary<YearMonth, int> Rows, DateOnly End, int Quiet, bool IsSaid);

    private readonly List<AccountRows> _accounts;
    private readonly HashSet<YearMonth> _months;
    private readonly DateOnly _today;

    /// <param name="transactions">Those that were left out too: the statement has them.</param>
    /// <param name="today">Before a month is over its last days can't be called quiet.</param>
    /// <param name="until">Up to which day the statements themselves say that they have everything, by bank and account.</param>
    public StatementCoverage(IReadOnlyList<Transaction> transactions, IReadOnlyDictionary<(string Bank, string Account), DateOnly>? until = null, DateOnly? today = null)
    {
        _today = today ?? DateOnly.MaxValue;
        // Where there is nothing else, what was typed in is the newest there is, but still no statement of anything.
        End = transactions.Count == 0 ? default : transactions.Max(t => t.Date);
        // Cash typed in today doesn't mean the statements go up to today.
        transactions = transactions.Where(t => !t.IsByHand).ToList();
        _months = transactions.Select(t => YearMonth.Of(t.Date)).ToHashSet();
        _accounts = transactions.GroupBy(t => (t.Bank, t.Account)).Select(g =>
        {
            var end = g.Max(t => t.Date);
            // The day a statement was made on isn't over, so it can have a payment of the day after the last full one.
            DateOnly said = default;
            var isSaid = until is not null && until.TryGetValue(g.Key, out said) && said >= end.AddDays(-1);
            return new AccountRows(g.Key.Bank, g.Key.Account, g.GroupBy(t => YearMonth.Of(t.Date)).ToDictionary(m => m.Key, m => m.Count()), isSaid ? said : end, isSaid ? 0 : QuietOf(g, end), isSaid);
        }).ToList();
        if (_accounts.Count > 0)
        {
            var newest = _accounts.Max(a => a.End);
            End = transactions.Max(t => t.Date) is var latest && latest > newest ? latest : newest;
        }
    }

    private static int QuietOf(IEnumerable<Transaction> rows, DateOnly end)
    {
        var days = rows.Select(t => t.Date).Where(d => d > end.AddDays(-DaysLookedAt)).Distinct().Order().ToList();
        return Math.Clamp(days.Zip(days.Skip(1), (a, b) => b.DayNumber - a.DayNumber - 1).DefaultIfEmpty(0).Max(), QuietDays, MostQuietDays);
    }

    /// <summary>The newest date of any statement. While there is none, that of what was typed in.</summary>
    public DateOnly End { get; }

    /// <summary>Up to which day the statements of one account go, or null without any.</summary>
    public DateOnly? EndOf(Transaction tx) => _accounts.FirstOrDefault(a => a.Bank == tx.Bank && a.Account == tx.Account)?.End;

    /// <summary>Whether no statement was imported yet, also when something was typed in.</summary>
    public bool IsEmpty => _months.Count == 0;

    /// <summary>Whether any statement has something of a month, and not only what was typed in.</summary>
    public bool Has(YearMonth month) => _months.Contains(month);

    public static DateOnly LastDay(YearMonth month) => new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1);

    /// <summary>Up to which day everything is known of a month: its last one when it is complete.</summary>
    public DateOnly KnownUntil(YearMonth month)
    {
        var last = LastDay(month);
        var before = new DateOnly(month.Year, month.Month, 1).AddDays(-1);
        if (!Has(month))
            return End < before ? End : before;
        if (Behind(month) is { Count: > 0 } behind)
            return behind.Min(b => b.End);
        return _accounts.Any(a => IsInUse(a, month)) || End >= (_today > last ? last.AddDays(-QuietDays) : last) ? last : End;
    }

    /// <summary>The accounts whose statements stop before the month does, and where.</summary>
    public IReadOnlyList<(string Account, DateOnly End)> Behind(YearMonth month)
    {
        var last = LastDay(month);
        // An account that was closed would keep its last month waiting for ever.
        return End >= last.AddDays(45) ? [] : _accounts.Where(a => (IsInUse(a, month) || (a.IsSaid && a.Rows.ContainsKey(month))) && (_today > last ? a.End.AddDays(a.Quiet) : a.End) < last).OrderBy(a => a.End).Select(a => (a.Account, a.End)).ToList();
    }

    private static bool IsInUse(AccountRows account, YearMonth month) => account.Rows.GetValueOrDefault(month) >= InUse || account.Rows.GetValueOrDefault(month.Add(-1)) >= InUse;
}
