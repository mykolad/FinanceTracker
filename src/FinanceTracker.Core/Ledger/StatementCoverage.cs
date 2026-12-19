namespace FinanceTracker.Ledger;

/// <summary>How far the statements go, account by account. A month is only complete once every account in use has all of it.</summary>
public sealed class StatementCoverage
{
    // An account with fewer rows than this has days without any, so how far its statement goes doesn't show.
    private const int InUse = 8;

    // The last day or two can be quiet.
    private const int QuietDays = 2;

    private readonly List<(Dictionary<YearMonth, int> Rows, DateOnly End)> _accounts;

    public StatementCoverage(IReadOnlyList<LedgerRow> rows)
    {
        _accounts = rows.GroupBy(r => (r.Tx.Bank, r.Tx.Account)).Select(g => (g.GroupBy(r => r.Month).ToDictionary(m => m.Key, m => m.Count()), g.Max(r => r.Tx.Date))).ToList();
        End = rows.Count == 0 ? default : rows.Max(r => r.Tx.Date);
    }

    /// <summary>The newest date of any statement.</summary>
    public DateOnly End { get; }

    public static DateOnly LastDay(YearMonth month) => new DateOnly(month.Year, month.Month, 1).AddMonths(1).AddDays(-1);

    /// <summary>Up to which day everything is known of a month: its last one when it is complete.</summary>
    public DateOnly KnownUntil(YearMonth month)
    {
        var last = LastDay(month);
        // An account that was closed would keep its last month waiting for ever.
        var isLongAgo = End >= last.AddDays(45);
        var ends = isLongAgo ? [] : _accounts.Where(a => a.Rows.GetValueOrDefault(month) >= InUse || a.Rows.GetValueOrDefault(month.Add(-1)) >= InUse).Select(a => a.End);
        var known = ends.Append(End).Min();
        return known >= last.AddDays(-QuietDays) ? last : known;
    }
}
