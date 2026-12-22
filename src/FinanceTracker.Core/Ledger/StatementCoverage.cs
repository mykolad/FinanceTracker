namespace FinanceTracker.Ledger;

/// <summary>How far the statements go, account by account. A month is only complete once every account in use has all of it.</summary>
public sealed class StatementCoverage
{
    // An account with fewer rows than this has days without any, so how far its statement goes doesn't show.
    private const int InUse = 8;

    // The last day or two can be quiet.
    private const int QuietDays = 2;

    private readonly List<(Dictionary<YearMonth, int> Rows, DateOnly End)> _accounts;
    private readonly HashSet<YearMonth> _months;

    public StatementCoverage(IReadOnlyList<LedgerRow> rows)
    {
        // Where there is nothing else, what was typed in is the newest there is, but still no statement of anything.
        End = rows.Count == 0 ? default : rows.Max(r => r.Tx.Date);
        // Cash typed in today doesn't mean the statements go up to today.
        rows = rows.Where(r => !r.Tx.IsByHand).ToList();
        _months = rows.Select(r => r.Month).ToHashSet();
        _accounts = rows.GroupBy(r => (r.Tx.Bank, r.Tx.Account)).Select(g => (g.GroupBy(r => r.Month).ToDictionary(m => m.Key, m => m.Count()), g.Max(r => r.Tx.Date))).ToList();
        if (rows.Count > 0)
            End = rows.Max(r => r.Tx.Date);
    }

    /// <summary>The newest date of any statement. While there is none, that of what was typed in.</summary>
    public DateOnly End { get; }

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
        // An account that was closed would keep its last month waiting for ever.
        var isLongAgo = End >= last.AddDays(45);
        var ends = isLongAgo ? [] : _accounts.Where(a => a.Rows.GetValueOrDefault(month) >= InUse || a.Rows.GetValueOrDefault(month.Add(-1)) >= InUse).Select(a => a.End);
        var known = ends.Append(End).Min();
        return known >= last.AddDays(-QuietDays) ? last : known;
    }
}
