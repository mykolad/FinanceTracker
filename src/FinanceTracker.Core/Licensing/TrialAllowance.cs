using FinanceTracker.Ledger;

namespace FinanceTracker.Licensing;

/// <summary>
/// What the trial may do. It may export one month, as often as the user likes: the first month ever
/// exported becomes that month, on whichever of the user's PCs that was, and nothing moves it afterwards.
/// History goes back twelve months. The summary of any single month is free.
/// </summary>
public static class TrialAllowance
{
    /// <param name="firstExports">The first month each PC exported, stamped with when it did.</param>
    public static YearMonth? FreeMonth(IEnumerable<(YearMonth Month, string Stamp)> firstExports) =>
        firstExports.OrderBy(e => e.Stamp, StringComparer.Ordinal).Select(e => (YearMonth?)e.Month).FirstOrDefault();

    public static bool MayExport(YearMonth month, YearMonth? freeMonth, bool isFullVersion) =>
        isFullVersion || freeMonth is null || freeMonth == month;

    /// <summary>Also some days of the free month, but nothing that goes beyond one month.</summary>
    public static bool MayExport(Period period, YearMonth? freeMonth, bool isFullVersion) =>
        isFullVersion || (period.Month is { } month && MayExport(month, freeMonth, isFullVersion));

    /// <summary>The workbook for two people holds any number of months, so it isn't among what the trial may export.</summary>
    public static bool MayExportShared(bool isFullVersion) => isFullVersion;

    /// <param name="from">The oldest month the history would show or compare with.</param>
    /// <param name="newest">The newest month there is data for.</param>
    public static bool MayShowHistory(YearMonth from, YearMonth newest, bool isFullVersion) =>
        isFullVersion || from.CompareTo(newest.Add(-11)) >= 0;
}
