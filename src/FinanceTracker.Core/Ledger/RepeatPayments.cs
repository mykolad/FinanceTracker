using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

public enum RepeatInterval { Weekly, Monthly, Quarterly, Yearly }

public enum RepeatState { Active, New, Stopped }

/// <summary>A new price that stayed. Both amounts are positive.</summary>
public sealed record PriceChange(DateOnly Since, decimal From, decimal To);

/// <summary>What a merchant got on one day.</summary>
/// <param name="Amount">Positive.</param>
public sealed record RepeatDay(DateOnly Date, decimal Amount, IReadOnlyList<LedgerRow> Rows);

/// <summary>A payment that comes again and again, such as a subscription, a rent or an electricity bill.</summary>
public sealed record RepeatPayment
{
    public required string Merchant { get; init; }
    public required string Currency { get; init; }
    public required RepeatInterval Every { get; init; }
    public required RepeatState State { get; init; }

    /// <summary>Oldest first.</summary>
    public required IReadOnlyList<RepeatDay> Paid { get; init; }

    /// <summary>Whether every bill is another amount, as with electricity.</summary>
    public required bool Varies { get; init; }

    /// <summary>What one costs: the latest price, or the average of the last year where it varies.</summary>
    public required decimal Amount { get; init; }

    /// <summary>When the next one should come, or should have come where they stopped.</summary>
    public required DateOnly Next { get; init; }

    /// <summary>Oldest first. None where the amount varies.</summary>
    public IReadOnlyList<PriceChange> PriceChanges { get; init; } = [];

    /// <summary>The user said it is one.</summary>
    public bool IsMarked { get; init; }

    public DateOnly Since => Paid[0].Date;
    public RepeatDay Latest => Paid[^1];
    public string? CategoryId => Latest.Rows[0].CategoryId;
    public decimal PerYear => Amount * Every switch { RepeatInterval.Weekly => 52, RepeatInterval.Monthly => 12, RepeatInterval.Quarterly => 4, _ => 1 };
    public decimal PerMonth => PerYear / 12;
    public IEnumerable<LedgerRow> Rows => Paid.SelectMany(p => p.Rows);
}

/// <summary>
/// Finds the payments that come regularly: the same merchant, at a regular interval, for the same or a similar amount.
/// Worked out afresh from the rows each time. All that is stored is the user saying of a payment that it is one, or isn't,
/// and that counts for the whole run the payment is in, however long it gets.
/// </summary>
public sealed class RepeatPayments
{
    /// <summary>What <see cref="Assignment.Repeats"/> holds when the user said it is not one. Otherwise it holds the interval.</summary>
    public const string No = "no";

    // How many days off an interval may be, also for bills paid by hand, and how many payments it takes: of one price, or of
    // varying amounts. Fewer do when the category says what it is, more when the merchant gets other payments as well: in a
    // shop one goes to often, some equal amounts are a month or a year apart by chance.
    private sealed record Shape(RepeatInterval Every, double Days, double Off, double OffVarying, int Least, int LeastVarying, int LeastKnown, int LeastAmongOthers);

    private static readonly Shape[] Shapes =
    [
        new(RepeatInterval.Weekly, 7, 1.5, 1.5, 6, 6, 4, 10),
        new(RepeatInterval.Monthly, 30.44, 6.5, 11.5, 3, 5, 2, 6),
        new(RepeatInterval.Quarterly, 91.3, 12, 17, 3, 4, 2, 6),
        new(RepeatInterval.Yearly, 365.25, 15, 25, 2, 3, 2, 8),
    ];

    // Going to the same shop once a month isn't a bill, unless it takes the same amount each time.
    private static readonly HashSet<string> Visits = [.. new[] { "Groceries", "Eating out", "Health & Beauty", "Shopping", "Travel", "Leisure", "Gifts", "Cash" }.Select(c => CategoryTree.SeedId("Spending", c)),
        CategoryTree.SeedId("Spending", "Transport", "Fuel"), CategoryTree.SeedId("Spending", "Transport", "Parking"), CategoryTree.SeedId("Spending", "Transport", "Public transport")];

    private static readonly HashSet<string> Known = [CategoryTree.SeedId("Spending", "Subscriptions"), CategoryTree.SeedId("Spending", "Transport", "Car insurance"), CategoryTree.SeedId("Spending", "Transport", "Car lease"),
        .. new[] { "Insurance", "Loan principal", "Loan interest" }.Select(c => CategoryTree.SeedId("Spending", "Financial", c)),
        .. new[] { "Rent", "Electricity", "Gas", "Water", "Waste", "Security", "Internet & TV" }.Select(c => CategoryTree.SeedId("Spending", "Home", c))];

    private readonly CategoryTree _tree;
    private readonly HashSet<YearMonth> _months;
    private readonly Dictionary<string, DateOnly> _accountEnd;
    private readonly DateOnly _start, _end;
    private readonly bool _hasEveryMonth;
    private readonly Dictionary<string, RepeatPayment> _byRow = [];

    public RepeatPayments(Workspace workspace)
    {
        _tree = workspace.Tree;
        var rows = workspace.Rows;
        _months = rows.Select(r => r.Month).ToHashSet();
        _accountEnd = rows.GroupBy(r => Account(r.Tx)).ToDictionary(g => g.Key, g => g.Max(r => r.Tx.Date));
        (_start, _end) = rows.Count == 0 ? default : (rows.Min(r => r.Tx.Date), rows.Max(r => r.Tx.Date));
        _hasEveryMonth = _months.Count == 0 || _months.Count == (_end.Year - _start.Year) * 12 + _end.Month - _start.Month + 1;
        // What is moved between the user's accounts, or put aside, isn't a cost.
        var found = rows.Where(r => r.Tx.Amount < 0 && !r.IsTransfer && r.SectionId != CategoryTree.Investments && Merchant.IsNamed(r.Tx))
            .GroupBy(r => (Merchant.Key(r.Tx), r.Tx.Currency)).SelectMany(g => Of(g.ToList()))
            .OrderByDescending(p => p.PerYear).ThenBy(p => p.Merchant, StringComparer.Ordinal).ToList();
        foreach (var payment in found)
            foreach (var row in payment.Rows)
                _byRow[row.Id] = payment;
        All = found.Where(p => !IsTurnedDown(p)).ToList();
        TurnedDown = found.Where(IsTurnedDown).ToList();
    }

    /// <summary>The costliest first, whatever the currency. Ones that stopped are among them.</summary>
    public IReadOnlyList<RepeatPayment> All { get; }

    /// <summary>The ones the user said aren't one.</summary>
    public IReadOnlyList<RepeatPayment> TurnedDown { get; }

    /// <summary>The one a row belongs to, also when the user turned it down.</summary>
    public RepeatPayment? Of(LedgerRow row) => _byRow.GetValueOrDefault(row.Id);

    // Where two PCs said opposite things about two payments of a run, it is shown rather than hidden.
    private static bool IsTurnedDown(RepeatPayment payment) => !payment.IsMarked && payment.Rows.Any(r => r.Repeats == No);

    private static string Account(Models.Transaction tx) => $"{tx.Bank} {tx.Account}";

    // ------------------------------------------------------------------ finding them

    private IEnumerable<RepeatPayment> Of(List<LedgerRow> rows)
    {
        // Two phones paid on the same day are one bill, but only where they cost the same: a merchant can have two
        // subscriptions on one day.
        var prices = new List<List<RepeatDay>>();
        foreach (var day in Days(rows.GroupBy(r => (r.Tx.Date, r.Tx.Amount))).OrderBy(d => d.Amount).ThenBy(d => d.Date))
            if (prices.Count > 0 && IsSame(prices[^1][^1].Amount, day.Amount))
                prices[^1].Add(day);
            else
                prices.Add([day]);

        var left = prices.SelectMany(p => p).ToHashSet();
        var runs = new List<(Shape Shape, List<RepeatDay> Days, string? Marked)>();
        void Take(Shape shape, List<RepeatDay> days, string? marked = null)
        {
            runs.Add((shape, days, marked));
            left.ExceptWith(days);
        }

        // What the user marked comes first, so nothing else claims its payments.
        foreach (var row in rows.Where(r => r.Repeats is not (null or No)).OrderByDescending(r => r.Tx.Date))
            if (left.FirstOrDefault(d => d.Rows.Contains(row)) is { } marked && Shapes.FirstOrDefault(s => s.Every.ToString() == row.Repeats) is { } shape)
                Take(shape, Grown(shape, [marked], left, 0.5m, 2m), row.Repeats);

        // A price that comes back regularly, with the payments around it that were the same thing at another price.
        foreach (var price in prices.OrderByDescending(p => p.Count))
            if (Best(price.Where(left.Contains).OrderBy(d => d.Date).ToList(), rows.Count, varying: false) is var (shape, days))
                // In a shop with many other payments there is always one that would fit.
                Take(shape, Grown(shape, days, left, 0.75m, 1.4m) is var grown && IsFixed(grown) ? grown : days);

        // Or amounts that are always different, where that is all the merchant gets.
        var whole = Days(left.SelectMany(d => d.Rows).GroupBy(r => (r.Tx.Date, 0m))).OrderBy(d => d.Date).ToList();
        if (prices.Where(p => p.Count(left.Contains) > 1).Sum(p => p.Count) * 2 >= whole.Count && Best(whole, whole.Count, varying: false) is var (fixedShape, fixedDays))
            Take(fixedShape, fixedDays);
        else if (Best(whole, whole.Count, varying: true) is var (varyingShape, varyingDays))
            Take(varyingShape, varyingDays);

        return Joined(runs).Select(r => Describe(r.Shape, r.Days, r.Marked is not null));
    }

    private static IEnumerable<RepeatDay> Days(IEnumerable<IGrouping<(DateOnly Date, decimal), LedgerRow>> groups) =>
        groups.Select(g => new RepeatDay(g.Key.Date, -g.Sum(r => r.Tx.Amount), g.ToList()));

    private static bool IsSame(decimal a, decimal b) => Math.Abs(a - b) <= 0.005m * Math.Max(a, b);

    /// <summary>The longest regular run among these days, when there is enough of it and little beside it.</summary>
    private (Shape, List<RepeatDay>)? Best(List<RepeatDay> days, int merchantRows, bool varying)
    {
        if (days.Count < 2 || (varying && (IsVisit(days[^1]) || days.Max(d => d.Amount) > 4 * days.Min(d => d.Amount))))
            return null;
        // Something different every week is going to a shop.
        foreach (var shape in Shapes.Where(s => !varying || s.Every != RepeatInterval.Weekly))
        {
            var run = Longest(days, shape, varying);
            var isAlone = run.Count * 4 >= merchantRows * 3;
            var least = IsKnown(run[^1]) ? shape.LeastKnown + (varying ? 1 : 0) + (isAlone ? 0 : 1)
                : !isAlone ? shape.LeastAmongOthers : varying ? shape.LeastVarying : shape.Least;
            var between = days.Count(d => d.Date >= run[0].Date && d.Date <= run[^1].Date);
            if (run.Count >= least && run.Count * 4 >= between * 3 && (varying || IsFixed(run)))
                return (shape, run);
        }
        return null;
    }

    private static bool IsFixed(List<RepeatDay> run) => run.Zip(run.Skip(1)).Count(p => IsSame(p.First.Amount, p.Second.Amount)) * 2 >= run.Count - 1;

    private List<RepeatDay> Longest(List<RepeatDay> days, Shape shape, bool varying)
    {
        var (length, before, missed) = (new int[days.Count], new int[days.Count], new int[days.Count]);
        var best = 0;
        // More than one payment missing in a row ends a run, so there is no need to look further back than that.
        var furthest = _hasEveryMonth ? 2 * shape.Days + shape.OffVarying : double.MaxValue;
        for (var i = 0; i < days.Count; i++)
        {
            (length[i], before[i]) = (1, -1);
            for (var j = i - 1; j >= 0 && days[i].Date.DayNumber - days[j].Date.DayNumber <= furthest; j--)
                if (length[j] + 1 > length[i] && Missed(days[j].Date, days[i].Date, shape, varying) is { } gaps && (missed[j] + gaps) * 4 <= length[j] + 1)
                    (length[i], before[i], missed[i]) = (length[j] + 1, j, missed[j] + gaps);
            if (length[i] >= length[best])
                best = i;
        }
        var run = new List<RepeatDay>();
        for (var i = best; i >= 0; i = before[i])
            run.Insert(0, days[i]);
        return run;
    }

    /// <summary>
    /// How many payments are missing between two dates, none or one, or null when they don't follow each other.
    /// Those that would be in a month nothing was imported for aren't missing: there is no telling.
    /// </summary>
    private int? Missed(DateOnly from, DateOnly to, Shape shape, bool varying)
    {
        var gap = to.DayNumber - from.DayNumber;
        var count = (int)Math.Round(gap / shape.Days);
        if (count < 1 || Math.Abs(gap - count * shape.Days) > (varying ? shape.OffVarying : shape.Off))
            return null;
        var missed = 0;
        for (var i = 1; i < count && missed < 2; i++)
            if (_months.Contains(YearMonth.Of(from.AddDays((int)(i * shape.Days)))))
                missed++;
        return missed < 2 ? missed : null;
    }

    /// <summary>Adds the payments of the same merchant that come where the run's next, previous or a missing one would.</summary>
    private static List<RepeatDay> Grown(Shape shape, List<RepeatDay> run, HashSet<RepeatDay> left, decimal least, decimal most)
    {
        run = [.. run];
        var free = left.Except(run).ToHashSet();
        RepeatDay? At(double day, decimal amount) => free.Where(d => Math.Abs(d.Date.DayNumber - day) <= shape.Off && d.Amount >= least * amount && d.Amount <= most * amount)
            .OrderBy(d => Math.Abs(d.Amount - amount)).ThenBy(d => Math.Abs(d.Date.DayNumber - day)).FirstOrDefault();
        bool Add(RepeatDay? day, int at)
        {
            if (day is null)
                return false;
            free.Remove(day);
            run.Insert(at, day);
            return true;
        }
        while (Add(At(run[^1].Date.DayNumber + shape.Days, run[^1].Amount), run.Count)) { }
        while (Add(At(run[0].Date.DayNumber - shape.Days, run[0].Amount), 0)) { }
        for (var i = 1; i < run.Count; i++)
            if (run[i].Date.DayNumber - run[i - 1].Date.DayNumber > shape.Days + shape.Off)
                Add(At(run[i - 1].Date.DayNumber + shape.Days, run[i - 1].Amount), i);
        return run;
    }

    /// <summary>Makes one of two runs where the second begins when the first one's next payment was due: the price jumped.</summary>
    private static List<(Shape Shape, List<RepeatDay> Days, string? Marked)> Joined(List<(Shape Shape, List<RepeatDay> Days, string? Marked)> runs)
    {
        var joined = new List<(Shape Shape, List<RepeatDay> Days, string? Marked)>();
        foreach (var run in runs.OrderBy(r => r.Days[0].Date))
        {
            var at = joined.FindIndex(e => e.Shape == run.Shape && Math.Abs(run.Days[0].Date.DayNumber - e.Days[^1].Date.DayNumber - run.Shape.Days) <= run.Shape.Off
                && run.Days[0].Amount <= 3 * e.Days[^1].Amount && e.Days[^1].Amount <= 3 * run.Days[0].Amount);
            if (at < 0)
                joined.Add(run);
            else
                joined[at] = (run.Shape, [.. joined[at].Days, .. run.Days], joined[at].Marked ?? run.Marked);
        }
        return joined;
    }

    private bool IsVisit(RepeatDay day) => IsUnder(day, Visits);

    private bool IsKnown(RepeatDay day) => IsUnder(day, Known);

    private bool IsUnder(RepeatDay day, HashSet<string> categories) => day.Rows[0].CategoryId is { } id && _tree.SelfAndAncestors(id).Any(n => categories.Contains(n.Id));

    // ------------------------------------------------------------------ what there is to say about them

    private RepeatPayment Describe(Shape shape, List<RepeatDay> days, bool isMarked)
    {
        var varies = !IsFixed(days);
        var lastYear = days.Where(d => d.Date > days[^1].Date.AddYears(-1)).ToList();
        var changes = varies ? [] : PriceChanges(days);
        var (next, isOverdue) = Next(shape, days);
        // In the newest three months, and not just because that is where the data begins.
        var isNew = shape.Every is RepeatInterval.Weekly or RepeatInterval.Monthly && days[0].Date > _end.AddDays(-100) && days[0].Date > _start.AddDays((int)(shape.Days + shape.Off));
        var latest = days[^1].Rows[0];
        return new RepeatPayment
        {
            Merchant = Merchant.Stem(Merchant.Text(latest.Tx)),
            Currency = latest.Tx.Currency,
            Every = shape.Every,
            State = isOverdue ? RepeatState.Stopped : isNew ? RepeatState.New : RepeatState.Active,
            Paid = days,
            Varies = varies,
            Amount = varies ? Math.Round(lastYear.Average(d => d.Amount), 2) : Price(days, changes),
            Next = next,
            PriceChanges = changes,
            IsMarked = isMarked,
        };
    }

    // A single odd bill among equal ones isn't the price.
    private static decimal Price(List<RepeatDay> days, IReadOnlyList<PriceChange> changes) => changes.Count > 0 ? changes[^1].To : days[0].Amount;

    private static List<PriceChange> PriceChanges(List<RepeatDay> days)
    {
        var changes = new List<PriceChange>();
        var price = days[0].Amount;
        for (var i = 1; i < days.Count; i++)
            // One that goes straight back was a one-off, such as calls from abroad. Of the latest there is no telling yet.
            if (!IsSame(days[i].Amount, price) && (i == days.Count - 1 || !IsSame(days[i + 1].Amount, price)))
            {
                changes.Add(new PriceChange(days[i].Date, price, days[i].Amount));
                price = days[i].Amount;
            }
        return changes;
    }

    /// <summary>The next date, and whether it has passed without a payment in a month whose statements are there.</summary>
    private (DateOnly Next, bool IsOverdue) Next(Shape shape, List<RepeatDay> days)
    {
        var last = days[^1];
        var accountEnd = _accountEnd[Account(last.Rows[0].Tx)];
        var wait = (int)(shape.Off + 5);
        for (var i = 1; ; i++)
        {
            var due = shape.Every switch
            {
                RepeatInterval.Weekly => last.Date.AddDays(7 * i),
                RepeatInterval.Monthly => last.Date.AddMonths(i),
                RepeatInterval.Quarterly => last.Date.AddMonths(3 * i),
                _ => last.Date.AddYears(i),
            };
            // Another account's statement can be ahead of this one's, so that alone takes an interval longer to tell.
            var late = due.AddDays(wait);
            if (late >= _end)
                return (due, false);
            if (_months.Contains(YearMonth.Of(due)) && (late < accountEnd || late.AddDays((int)shape.Days) < _end))
                return (due, true);
            if (_months.Contains(YearMonth.Of(due)))
                return (due, false);
        }
    }
}
