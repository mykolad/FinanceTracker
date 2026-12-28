using System.Globalization;

namespace FinanceTracker.Ledger;

/// <summary>From one day to another, both of them included.</summary>
public readonly record struct Period(DateOnly First, DateOnly Last)
{
    public static Period Of(YearMonth month) => new(new(month.Year, month.Month, 1), StatementCoverage.LastDay(month));

    public static Period OfYear(int year) => new(new(year, 1, 1), new(year, 12, 31));

    public bool Contains(DateOnly day) => day >= First && day <= Last;

    /// <summary>The month all of it is in, if there is one.</summary>
    public YearMonth? Month => YearMonth.Of(First) is var month && month == YearMonth.Of(Last) ? month : null;

    /// <summary>"November 2026", "2026", "March 2026 to May 2026", or the days when it isn't whole months.</summary>
    public string Label
    {
        get
        {
            var (from, to) = (YearMonth.Of(First), YearMonth.Of(Last));
            if (this == Of(from))
                return from.Label;
            if (this == OfYear(First.Year))
                return $"{First.Year}";
            if (First.Day == 1 && Last == StatementCoverage.LastDay(to))
                return $"{from.Label} to {to.Label}";
            static string Day(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            return First == Last ? Day(First) : $"{Day(First)} to {Day(Last)}";
        }
    }
}
