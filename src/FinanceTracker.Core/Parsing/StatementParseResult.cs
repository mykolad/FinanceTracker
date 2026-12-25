using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>What one statement file held: its rows, the rows that couldn't be read, and the balance checks.</summary>
public sealed record StatementParseResult(
    IReadOnlyList<Transaction> Transactions,
    IReadOnlyList<RowProblem> Problems,
    IReadOnlyList<BalanceCheck> BalanceChecks)
{
    /// <summary>The card payments that couldn't be read (<see cref="Matching.CardGaps"/>), when there is no row in the statement to carry them.</summary>
    public string Unread { get; init; } = "";

    /// <summary>Up to which day the statement says it has everything, by account. Not in every format.</summary>
    public IReadOnlyDictionary<string, DateOnly> Until { get; init; } = new Dictionary<string, DateOnly>();

    /// <summary>Set when the statement is whole and says that nothing was paid.</summary>
    public EmptyStatement? Empty { get; init; }

    /// <summary>The end of its period. The day it was made on isn't over yet, and the period can go on after that.</summary>
    internal static DateOnly LastFullDay(DateOnly end, DateOnly? made) =>
        (made ?? DateOnly.FromDateTime(DateTime.Today)).AddDays(-1) is var full && full < end ? full : end;

    public IEnumerable<BalanceCheck> FailedChecks => BalanceChecks.Where(c => !c.Passed);
}

/// <summary>Whose statement it is that has no payments. Without any row nothing else says so.</summary>
public sealed record EmptyStatement(string Bank, string Account);

/// <summary>A row that couldn't be read and was skipped.</summary>
/// <param name="Line">1-based line in the file.</param>
/// <param name="BadValue">The text that couldn't be read, to underline in <paramref name="RawLine"/>.</param>
/// <param name="Hint">What was expected, or empty.</param>
public sealed record RowProblem(int Line, string Field, string BadValue, string RawLine, string Hint = "")
{
    /// <summary>What <paramref name="Line"/> counts. In XML a payment has no line of its own.</summary>
    public string Unit { get; init; } = "Line";

    public string Place => $"{Unit} {Line}";

    public string Message => $"{Place}: {Field} '{BadValue}' could not be read, row skipped.";

    public static RowProblem BadDate(int line, string value, string raw, string expected)
    {
        var hint = $"Expected {expected}.";
        // The commonest mangling, worth naming: a day and month swapped, or a month that doesn't exist.
        var parts = value.Split('.', '/', '-');
        if (expected == "day.month.year" && parts.Length == 3 && int.TryParse(parts[1], out var month) && month > 12)
            hint = $"Expected day.month.year – there is no month {month}.";
        return new RowProblem(line, "date", value, raw, hint);
    }
}

/// <summary>
/// One account's opening balance plus its rows against the closing balance the bank states.
/// A difference means a row is missing or was misread.
/// </summary>
public sealed record BalanceCheck(string Account, string Currency, decimal Opening, decimal Closing, decimal RowSum)
{
    public decimal StatedChange => Closing - Opening;

    /// <summary>What the rows are short of: stated change minus the rows.</summary>
    public decimal Difference => StatedChange - RowSum;

    /// <summary>The running balance jumps somewhere. Missing payments in and out can cancel in the total and still be missing.</summary>
    public bool HasGap { get; init; }

    /// <summary>The rows in the order they were checked in, where that can differ from the file's.</summary>
    public IReadOnlyList<Transaction>? Rows { get; init; }

    /// <summary>A row of the account couldn't be read. The others may add up without it, and it is still missing.</summary>
    public bool HasUnreadRows { get; init; }

    /// <summary>With <see cref="HasGap"/>: nothing is known to be missing, but balances are, and they can't be worked out for sure.</summary>
    public bool IsUnclear { get; init; }

    public bool Passed => Difference == 0m && !HasGap && !HasUnreadRows;
}

/// <summary>Where a running balance stops adding up, to show the rows around a gap.</summary>
public static class BalanceGap
{
    /// <summary>
    /// The index of the first row whose balance doesn't follow from the row before it, with the
    /// amount missing there; null when every step adds up. Statements run oldest first or newest
    /// first, so the direction that fits more steps is used.
    /// </summary>
    /// <param name="isOldestFirst">The rows are known to run that way, however badly it fits.</param>
    public static (int Index, decimal Missing)? Find(IReadOnlyList<Transaction> rows, bool isOldestFirst = false)
    {
        var steps = Steps(rows, isOldestFirst);
        var index = steps.FindIndex(s => s != 0);
        return index < 0 ? null : (index + 1, steps[index]);
    }

    /// <summary>What is missing over all the gaps together.</summary>
    public static decimal TotalMissing(IReadOnlyList<Transaction> rows) => Steps(rows, isOldestFirst: false).Sum();

    // How far each balance is from following the one before it. Empty when there are no balances to go by.
    private static List<decimal> Steps(IReadOnlyList<Transaction> rows, bool isOldestFirst)
    {
        if (rows.Count < 2 || rows.Any(r => r.BalanceAfter is null))
            return [];
        var oldestFirst = Steps(rows, (previous, row) => row.BalanceAfter!.Value - previous.BalanceAfter!.Value - row.Amount);
        var newestFirst = Steps(rows, (previous, row) => previous.BalanceAfter!.Value - row.BalanceAfter!.Value - previous.Amount);
        var (oldest, newest) = (oldestFirst.Count(s => s == 0), newestFirst.Count(s => s == 0));
        // With few rows both can fit equally badly; the dates then say which way it runs.
        return isOldestFirst || oldest > newest || (oldest == newest && rows[0].Date <= rows[^1].Date) ? oldestFirst : newestFirst;
    }

    private static List<decimal> Steps(IReadOnlyList<Transaction> rows, Func<Transaction, Transaction, decimal> gap) =>
        Enumerable.Range(1, rows.Count - 1).Select(i => gap(rows[i - 1], rows[i])).ToList();
}
