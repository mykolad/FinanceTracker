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

    /// <summary>The latest one cost something else. Whether that is the new price or a one-off, the next one tells.</summary>
    public PriceChange? MaybeChange { get; init; }

    /// <summary>How far the statements of the account that pays it go. Whether it was paid after that isn't known.</summary>
    public required DateOnly KnownUntil { get; init; }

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
    private sealed record Shape(RepeatInterval Every, double Off, double OffVarying, int Least, int LeastVarying, int LeastKnown, int LeastAmongOthers)
    {
        /// <summary>The date so many intervals later, or earlier, by the calendar.</summary>
        public DateOnly From(DateOnly date, int count) => Every switch
        {
            RepeatInterval.Weekly => date.AddDays(7 * count),
            RepeatInterval.Monthly => date.AddMonths(count),
            RepeatInterval.Quarterly => date.AddMonths(3 * count),
            _ => date.AddYears(count),
        };
    }

    private sealed record Run(Shape Shape, List<RepeatDay> Days, bool IsMarked = false);

    private static readonly Shape[] Shapes =
    [
        new(RepeatInterval.Weekly, 1.5, 1.5, 6, 6, 4, 10),
        new(RepeatInterval.Monthly, 6.5, 11.5, 3, 5, 2, 6),
        new(RepeatInterval.Quarterly, 12, 17, 3, 4, 2, 6),
        new(RepeatInterval.Yearly, 15, 25, 2, 3, 2, 8),
    ];

    // Going to the same shop once a month isn't a bill, unless it takes the same amount each time.
    private static readonly HashSet<string> Visits = [.. new[] { "Groceries", "Eating out", "Shopping", "Travel", "Leisure", "Gifts", "Cash" }.Select(c => CategoryTree.SeedId("Spending", c)),
        .. new[] { "Pharmacy", "Doctor", "Beauty" }.Select(c => CategoryTree.SeedId("Spending", "Health & Beauty", c)),
        CategoryTree.SeedId("Spending", "Transport", "Fuel"), CategoryTree.SeedId("Spending", "Transport", "Parking"), CategoryTree.SeedId("Spending", "Transport", "Public transport")];

    private static readonly HashSet<string> Bills = [CategoryTree.SeedId("Spending", "Subscriptions"), CategoryTree.SeedId("Spending", "Transport", "Car insurance"), CategoryTree.SeedId("Spending", "Transport", "Car lease"),
        .. new[] { "Insurance", "Loan principal", "Loan interest" }.Select(c => CategoryTree.SeedId("Spending", "Financial", c)),
        .. new[] { "Rent", "Electricity", "Gas", "Water", "Waste", "Security", "Internet & TV" }.Select(c => CategoryTree.SeedId("Spending", "Home", c))];

    private readonly CategoryTree _tree;
    private readonly HashSet<(string Account, YearMonth Month)> _months;
    private readonly Dictionary<string, (DateOnly Start, DateOnly End)> _known;
    private readonly DateOnly _end;
    private readonly Dictionary<string, RepeatPayment> _byRow = [];

    public RepeatPayments(Workspace workspace)
    {
        _tree = workspace.Tree;
        var rows = workspace.Rows;
        // By account: what another one's statements say nothing about is whether this one paid.
        _months = rows.Select(r => (Account(r.Tx), r.Month)).ToHashSet();
        _known = rows.GroupBy(r => Account(r.Tx)).ToDictionary(g => g.Key, g => (g.Min(r => r.Tx.Date), g.Max(r => r.Tx.Date)));
        _end = rows.Count == 0 ? default : rows.Max(r => r.Tx.Date);
        // What is moved between the user's accounts, or put aside, isn't a cost.
        var found = rows.Where(r => Cost(r) > 0 && (Merchant.IsNamed(r.Tx) || r.Repeats is not null))
            // One that names nobody is on its own, and only here when the user said something about it.
            .GroupBy(r => (Merchant.GroupKey(r.Tx), r.Tx.Currency)).SelectMany(g => Of(g.ToList()))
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

    // Of a split payment, only the lines that are a cost.
    private static decimal Cost(LedgerRow row) => -row.Parts.Where(p => p.SectionId is not (CategoryTree.Transfers or CategoryTree.Investments)).Sum(p => p.Amount);

    // Where two PCs said opposite things about two payments of a run, it is shown rather than hidden.
    private static bool IsTurnedDown(RepeatPayment payment) => !payment.IsMarked && payment.Rows.Any(r => r.Repeats == No);

    private static string Account(Models.Transaction tx) => $"{tx.Bank} {tx.Account}";

    private static string Account(RepeatDay day) => Account(day.Rows[0].Tx);

    private bool IsKnown(string account, DateOnly date) => _months.Contains((account, YearMonth.Of(date))) && date >= _known[account].Start && date <= _known[account].End;

    // ------------------------------------------------------------------ finding them

    private IEnumerable<RepeatPayment> Of(List<LedgerRow> rows)
    {
        // Two phones paid on the same day are one bill, but only where they cost the same: a merchant can have two
        // subscriptions on one day.
        var prices = new List<List<RepeatDay>>();
        foreach (var day in Days(rows.GroupBy(r => (r.Tx.Date, Cost(r)))).OrderBy(d => d.Amount).ThenBy(d => d.Date))
            if (prices.Count > 0 && IsSame(prices[^1][^1].Amount, day.Amount))
                prices[^1].Add(day);
            else
                prices.Add([day]);

        var all = Days(rows.GroupBy(r => (r.Tx.Date, 0m))).OrderBy(d => d.Date).ToList();
        // Prices that come back regularly. All are found before any is added to, so that two subscriptions running side by side
        // don't take each other's payments, while one that ends where the next begins is the same thing at a new price.
        var runs = Joined(prices.SelectMany(p => AtOnePrice(p.OrderBy(d => d.Date).ToList(), rows.Count)), all);
        var left = prices.SelectMany(p => p).Except(runs.SelectMany(r => r.Days)).ToHashSet();
        Run Grow(Run run, decimal least, decimal most, bool isAnyAmount)
        {
            // In a shop with many other payments there is always one that would fit.
            var grown = run with { Days = Grown(run.Shape, run.Days, left, least, most) };
            if (!isAnyAmount && !IsFixed(grown.Days))
                return run;
            left.ExceptWith(grown.Days);
            return grown;
        }
        runs = runs.Select(r => Grow(r, 0.75m, 1.4m, isAnyAmount: false)).ToList();

        // A bill that changes most of the time can have the same amount now and then, which looks like something rarer. When it
        // is regular as a whole and prices alone explain little of it, the whole is what it is.
        // Not where there are two payments on most days: that is two things.
        if (runs.Count > 0 && rows.Count * 5 <= all.Count * 6 && runs.Sum(r => r.Days.Sum(d => d.Rows.Count)) * 4 < rows.Count * 3 && Whole(all) is { } bill && bill.Days.Count * 20 >= all.Count * 17)
        {
            left = prices.SelectMany(p => p).ToHashSet();
            runs = [];
        }

        // Or amounts that are always different, where that is all the merchant gets.
        var whole = Days(left.SelectMany(d => d.Rows).GroupBy(r => (r.Tx.Date, 0m))).OrderBy(d => d.Date).ToList();
        if (Whole(whole) is { } rest)
        {
            runs = Joined(runs.Append(rest), all);
            left.RemoveWhere(d => rest.Days.Any(r => r.Rows.Intersect(d.Rows).Any()));
        }

        // The user's word is about the run the payment is in. Where it is in none, or comes at another interval, one is made from it.
        foreach (var row in rows.Where(r => r.Repeats is not (null or No)).OrderByDescending(r => r.Tx.Date))
        {
            var at = runs.FindIndex(r => r.Days.Any(d => d.Rows.Contains(row)));
            if (Shapes.FirstOrDefault(s => s.Every.ToString() == row.Repeats) is not { } shape || (at >= 0 && runs[at].IsMarked))
                continue;
            if (at >= 0 && runs[at].Shape == shape)
            {
                runs[at] = runs[at] with { IsMarked = true };
                continue;
            }
            if (at >= 0)
            {
                left.UnionWith(runs[at].Days);
                runs.RemoveAt(at);
            }
            runs.Add(Grow(new Run(shape, [left.First(d => d.Rows.Contains(row))], IsMarked: true), 0.5m, 2m, isAnyAmount: true));
        }
        return runs.Select(Describe);
    }

    private static IEnumerable<RepeatDay> Days(IEnumerable<IGrouping<(DateOnly Date, decimal), LedgerRow>> groups) =>
        groups.Select(g => new RepeatDay(g.Key.Date, g.Sum(Cost), g.ToList()));

    private Run? Whole(List<RepeatDay> days) => Best(days, days.Count, varying: false) ?? Best(days, days.Count, varying: true) ?? Best(days, days.Count, varying: true, anyAmount: true);

    private static bool IsSame(decimal a, decimal b) => Math.Abs(a - b) <= 0.005m * Math.Max(a, b);

    private IEnumerable<Run> AtOnePrice(List<RepeatDay> days, int merchantRows)
    {
        if (Best(days, merchantRows, varying: false) is { } one)
            return [one];
        // Or a few side by side, such as two phones paid on different days. Any two or three visits a month would pass for
        // that, so each has to be close to its day.
        foreach (var strict in Shapes.Select(s => s with { Off = s.Every == RepeatInterval.Weekly ? 0 : 3 }))
        {
            var (found, rest) = (new List<List<RepeatDay>>(), days);
            while (found.Count < 3 && rest.Count >= strict.LeastAmongOthers && Longest(rest, strict, varying: false) is var run && run.Count >= strict.LeastAmongOthers && IsDirect(run, strict))
            {
                found.Add(run);
                rest = rest.Except(run).ToList();
            }
            if (found.Count > 1 && found.All(f => rest.Count(d => d.Date >= f[0].Date && d.Date <= f[^1].Date) * 10 <= f.Count))
                return found.Select(f => new Run(Shapes.First(s => s.Every == strict.Every), f));
        }
        return [];
    }

    // Two payments far apart, with nothing imported between, fit every interval that goes into that. It takes ones that follow
    // each other to tell which it is.
    private static bool IsDirect(List<RepeatDay> run, Shape shape) =>
        run.Zip(run.Skip(1)).Count(p => Math.Abs(shape.From(p.First.Date, 1).DayNumber - p.Second.Date.DayNumber) <= Math.Max(shape.Off, shape.OffVarying)) * 2 >= run.Count - 1;

    /// <summary>The longest regular run among these days, when there is enough of it and little beside it.</summary>
    /// <param name="anyAmount">However different the amounts are, as with gas in winter and summer, when the dates keep to it instead.</param>
    private Run? Best(List<RepeatDay> days, int merchantRows, bool varying, bool anyAmount = false)
    {
        if (days.Count < 2 || (varying && (IsVisit(days[^1]) || (!anyAmount && !IsBill(days[^1]) && days.Max(d => d.Amount) > 4 * days.Min(d => d.Amount)))))
            return null;
        // Something different every week is going to a shop.
        foreach (var usual in Shapes.Where(s => !varying || s.Every != RepeatInterval.Weekly))
        {
            var shape = anyAmount ? usual with { OffVarying = usual.Off, LeastVarying = usual.LeastAmongOthers } : usual;
            var run = Longest(days, shape, varying);
            var isAlone = run.Count * 4 >= merchantRows * 3;
            var least = IsBill(run[^1]) ? shape.LeastKnown + (varying ? 1 : 0) + (isAlone ? 0 : 1)
                // The same price at the hairdresser's every few months is a habit, not a bill.
                : !isAlone || (IsVisit(run[^1]) && shape.Every is RepeatInterval.Quarterly or RepeatInterval.Yearly) ? shape.LeastAmongOthers : varying ? shape.LeastVarying : shape.Least;
            var between = days.Count(d => d.Date >= run[0].Date && d.Date <= run[^1].Date);
            if (run.Count >= least && IsDirect(run, shape) && run.Count * 4 >= between * 3 && (varying ? isAlone : shape.Every == RepeatInterval.Weekly ? IsSteady(run) : IsFixed(run)))
                return new Run(usual, run);
        }
        return null;
    }

    // As often the same as the time before, or one amount most of the time.
    private static bool IsFixed(List<RepeatDay> run) => IsSteady(run) || run.Any(d => run.Count(o => IsSame(o.Amount, d.Amount)) * 2 > run.Count);

    private static bool IsSteady(List<RepeatDay> run) => run.Zip(run.Skip(1)).Count(p => IsSame(p.First.Amount, p.Second.Amount)) * 2 >= run.Count - 1;

    private List<RepeatDay> Longest(List<RepeatDay> days, Shape shape, bool varying)
    {
        var (length, before, missed) = (new int[days.Count], new int[days.Count], new int[days.Count]);
        var accounts = days.Select(Account).Distinct().ToList();
        var dates = days.Select(d => d.Date).ToList();
        var off = (int)Math.Ceiling(varying ? shape.OffVarying : shape.Off);
        var best = 0;
        for (var i = 0; i < days.Count; i++)
        {
            (length[i], before[i]) = (1, -1);
            // Only looks at the dates an earlier one can have. More than one payment missing in a row ends a run, so it stops
            // there. One slot is to spare, as counting back can end up in another month than counting on from the earlier date.
            for (int count = 1, gone = 0; gone < 3; count++)
            {
                // Three days more, for the same reason: the end of January comes back from February as the 28th.
                var due = shape.From(days[i].Date, -count);
                if (due.AddDays(off + 3) < dates[0])
                    break;
                var first = dates.BinarySearch(due.AddDays(-off - 3));
                for (var j = first < 0 ? ~first : first; j < i && dates[j] <= due.AddDays(off + 3); j++)
                    if (length[j] + 1 > length[i] && Missed(days[j], days[i], count, shape, varying) is { } gaps && (missed[j] + gaps) * 4 <= length[j] + 1)
                        (length[i], before[i], missed[i]) = (length[j] + 1, j, missed[j] + gaps);
                gone += accounts.All(a => IsKnown(a, due)) ? 1 : 0;
            }
            if (length[i] >= length[best])
                best = i;
        }
        var run = new List<RepeatDay>();
        for (var i = best; i >= 0; i = before[i])
            run.Insert(0, days[i]);
        return run;
    }

    /// <summary>
    /// How many payments are missing between two that are so many intervals apart, none or one, or null when they don't follow
    /// each other. One that would be in a month without a statement of the account isn't missing: there is no telling.
    /// </summary>
    private int? Missed(RepeatDay from, RepeatDay to, int count, Shape shape, bool varying)
    {
        if (Math.Abs(shape.From(from.Date, count).DayNumber - to.Date.DayNumber) > (varying ? shape.OffVarying : shape.Off))
            return null;
        var missed = Enumerable.Range(1, count - 1).Select(i => shape.From(from.Date, i)).Count(d => IsKnown(Account(from), d) && IsKnown(Account(to), d));
        return missed < 2 ? missed : null;
    }

    /// <summary>Adds the payments of the same merchant that come where the run's next, previous or a missing one would.</summary>
    private List<RepeatDay> Grown(Shape shape, List<RepeatDay> run, HashSet<RepeatDay> left, decimal least, decimal most)
    {
        run = [.. run];
        var free = left.Except(run).ToHashSet();
        bool Add(RepeatDay near, int way, int at)
        {
            // Further off than that, it takes a second one that goes on from it at the same price.
            bool IsNewPrice(RepeatDay day) => day.Amount <= 3 * near.Amount && near.Amount <= 3 * day.Amount
                && free.Any(d => IsSame(d.Amount, day.Amount) && Math.Abs(d.Date.DayNumber - shape.From(day.Date, way).DayNumber) <= shape.Off);
            // Past months without a statement of the account, as far as there are payments left.
            for (var count = way; free.Count > 0; count += way)
            {
                var due = shape.From(near.Date, count);
                var day = free.Where(d => Math.Abs(d.Date.DayNumber - due.DayNumber) <= shape.Off && ((d.Amount >= least * near.Amount && d.Amount <= most * near.Amount) || IsNewPrice(d)))
                    .OrderBy(d => Math.Abs(d.Amount - near.Amount)).ThenBy(d => Math.Abs(d.Date.DayNumber - due.DayNumber)).FirstOrDefault();
                if (day is not null)
                {
                    free.Remove(day);
                    run.Insert(at, day);
                    return true;
                }
                if (IsKnown(Account(near), due) || due < free.Min(d => d.Date).AddDays(-31) || due > free.Max(d => d.Date).AddDays(31))
                    return false;
            }
            return false;
        }
        while (Add(run[^1], 1, run.Count)) { }
        while (Add(run[0], -1, 0)) { }
        for (var i = 1; i < run.Count; i++)
        {
            var due = shape.From(run[i - 1].Date, 1);
            if (run[i].Date.DayNumber - due.DayNumber > shape.Off && free.Any(d => d.Date < run[i].Date && Math.Abs(d.Date.DayNumber - due.DayNumber) <= shape.Off))
                Add(run[i - 1], 1, i);
        }
        return run;
    }

    /// <summary>
    /// Makes one of two runs where the second begins when the first one's next payment was due, as the price jumped, or within
    /// half a year, as a gym is off in summer. Listed twice, the first would look like something that was cancelled.
    /// </summary>
    private List<Run> Joined(IEnumerable<Run> runs, IReadOnlyCollection<RepeatDay> others)
    {
        var joined = new List<Run>();
        foreach (var run in runs.OrderBy(r => r.Days[0].Date))
        {
            var (first, shape) = (run.Days[0], run.Shape);
            // A bill can change to any amount, but after a pause only when the merchant was paid in between as well.
            bool IsAlike(Run e) => first.Amount <= 3 * e.Days[^1].Amount && e.Days[^1].Amount <= 3 * first.Amount;
            bool IsPaidBetween(Run e) => others.Any(d => d.Date > e.Days[^1].Date && d.Date < first.Date);
            bool Follows(RepeatDay last)
            {
                for (var count = 1; shape.From(last.Date, count).AddDays(-(int)shape.Off) <= first.Date; count++)
                    if (Missed(last, first, count, shape, varying: false) == 0)
                        return true;
                return false;
            }
            var before = joined.Where(e => e.Shape == shape && e.Days[^1].Date < first.Date 
                && (Follows(e.Days[^1]) ? IsAlike(e) || IsBill(first) : first.Date <= e.Days[^1].Date.AddMonths(6) && (IsAlike(e) || (IsBill(first) && IsPaidBetween(e)))))
                .OrderBy(e => Follows(e.Days[^1]) ? 0 : 1).ThenBy(e => Math.Abs(e.Days[^1].Amount - first.Amount)).FirstOrDefault();
            if (before is null)
                joined.Add(run);
            else
                joined[joined.IndexOf(before)] = before with { Days = [.. before.Days, .. run.Days] };
        }
        return joined;
    }

    private bool IsVisit(RepeatDay day) => IsUnder(day, Visits);

    private bool IsBill(RepeatDay day) => IsUnder(day, Bills);

    private bool IsUnder(RepeatDay day, HashSet<string> categories) => day.Rows[0].CategoryId is { } id && _tree.SelfAndAncestors(id).Any(n => categories.Contains(n.Id));

    // ------------------------------------------------------------------ what there is to say about them

    private RepeatPayment Describe(Run run)
    {
        var (shape, days) = (run.Shape, run.Days);
        // Also when it was one price and the last few were all different.
        var varies = !IsFixed(days) || (days.Count > 3 && days.TakeLast(4).Zip(days.TakeLast(3)).All(p => !IsSame(p.First.Amount, p.Second.Amount)));
        var lastYear = days.Where(d => d.Date > days[^1].Date.AddYears(-1)).ToList();
        var (changes, maybe) = varies ? ([], null) : PriceChanges(days, shape);
        var (next, isOverdue) = Next(shape, days[^1], (int)(varies ? shape.OffVarying : shape.Off) + 5);
        // In the newest three months, and not just because the account's statements begin there, or begin again.
        var isNew = shape.Every is RepeatInterval.Weekly or RepeatInterval.Monthly && days[0].Date > _end.AddDays(-100)
            && shape.From(days[0].Date, -1) is var before && before.AddDays(-(int)shape.Off) > _known[Account(days[0])].Start && IsKnown(Account(days[0]), before);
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
            MaybeChange = maybe,
            KnownUntil = _known[Account(days[^1])].End,
            IsMarked = run.IsMarked,
        };
    }

    // A single odd bill among equal ones isn't the price.
    private static decimal Price(List<RepeatDay> days, IReadOnlyList<PriceChange> changes) => changes.Count > 0 ? changes[^1].To : days[0].Amount;

    private static (List<PriceChange> Changes, PriceChange? Maybe) PriceChanges(List<RepeatDay> days, Shape shape)
    {
        var changes = new List<PriceChange>();
        var price = days[0].Amount;
        for (var i = 1; i < days.Count; i++)
        {
            if (IsSame(days[i].Amount, price))
                continue;
            var change = new PriceChange(days[i].Date, price, days[i].Amount);
            // It takes a second one at the new price: a single one can be a one-off, such as calls from abroad. A yearly one
            // is all that is paid for that year.
            if (i == days.Count - 1 && shape.Every != RepeatInterval.Yearly)
                return (changes, change);
            if (i < days.Count - 1 && !IsSame(days[i + 1].Amount, days[i].Amount) && (shape.Every != RepeatInterval.Yearly || IsSame(days[i + 1].Amount, price)))
                continue;
            changes.Add(change);
            price = change.To;
        }
        return (changes, null);
    }

    /// <summary>The next date, and whether it has passed without a payment in a month the account has a statement of.</summary>
    private (DateOnly Next, bool IsOverdue) Next(Shape shape, RepeatDay last, int wait)
    {
        var account = Account(last);
        for (var i = 1; ; i++)
        {
            var due = shape.From(last.Date, i);
            if (due.AddDays(wait) >= _known[account].End)
                return (due, false);
            if (IsKnown(account, due))
                return (due, true);
        }
    }
}
