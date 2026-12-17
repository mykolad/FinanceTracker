using FinanceTracker.Ledger;

namespace FinanceTracker.Licensing;

/// <summary>
/// What the trial may export: one month, as often as the user likes. The first month ever exported
/// becomes that month, on whichever of the user's PCs that was, and nothing moves it afterwards.
/// </summary>
public static class TrialAllowance
{
    /// <param name="firstExports">The first month each PC exported, stamped with when it did.</param>
    public static YearMonth? FreeMonth(IEnumerable<(YearMonth Month, string Stamp)> firstExports) =>
        firstExports.OrderBy(e => e.Stamp, StringComparer.Ordinal).Select(e => (YearMonth?)e.Month).FirstOrDefault();

    public static bool MayExport(YearMonth month, YearMonth? freeMonth, bool isFullVersion) =>
        isFullVersion || freeMonth is null || freeMonth == month;
}
