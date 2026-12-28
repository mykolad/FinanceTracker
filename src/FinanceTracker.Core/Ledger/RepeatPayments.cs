using System.Globalization;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

public enum RepeatInterval { Weekly, Monthly, Quarterly, Yearly }

/// <summary>NotSeen: one payment didn't come, which can be a late one. Ended: two didn't, or the user said so.</summary>
public enum RepeatState { Active, New, NotSeen, Ended }

public static class RepeatIntervals
{
    /// <summary>The date so many intervals later, or earlier, by the calendar.</summary>
    public static DateOnly From(this RepeatInterval every, DateOnly date, int count) => every switch
    {
        RepeatInterval.Weekly => date.AddDays(7 * count),
        RepeatInterval.Monthly => date.AddMonths(count),
        RepeatInterval.Quarterly => date.AddMonths(3 * count),
        _ => date.AddYears(count),
    };
}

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

    /// <summary>When the next one should come, or should have come where it didn't.</summary>
    public required DateOnly Next { get; init; }

    /// <summary>The usual dates after the latest payment, without end.</summary>
    public required Func<int, DateOnly> Due { get; init; }

    /// <summary>What its merchant goes by, after joining names that are one service.</summary>
    public required string Key { get; init; }

    /// <summary>Whether it was first paid in a month the app has the one before of, so it began then.</summary>
    public bool HasBegun { get; init; }

    public bool IsEndedByUser { get; init; }

    /// <summary>When it was clear that it ended by itself: a week or so after the second one that didn't come.</summary>
    public DateOnly? EndedOn { get; init; }

    /// <summary>A loan, a lease, insurance or a bill, rather than something one can cancel. By its category, unless the user said.</summary>
    public bool IsCommitment { get; init; }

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
    /// <summary>What the latest one went on: more than one category when it is split, as with the principal and the interest of a loan, or when two were paid that day.</summary>
    public IReadOnlyList<LedgerPart> Parts => Latest.Rows.SelectMany(PartsOf).ToList();

    public string? Tag => Parts.Select(p => p.Tag).Distinct().ToList() is [var only] ? only : null;
    public IEnumerable<LedgerRow> Rows => Paid.SelectMany(p => p.Rows);

    /// <summary>What comes in regularly, such as a salary.</summary>
    public bool IsIncome { get; init; }

    /// <summary>What of a payment is tagged so, or isn't for an event. Positive, unless that part is money the other way.</summary>
    public decimal Own(RepeatDay day, string? tag, bool leaveOutEvents = false) => (IsIncome ? 1 : -1) * day.Rows.SelectMany(PartsOf)
        .Where(p => (tag is null || p.Tag == tag) && (!leaveOutEvents || p.EventId is null)).Sum(p => p.Amount);

    private IEnumerable<LedgerPart> PartsOf(LedgerRow row) => IsIncome ? row.Parts.Where(p => p.SectionId == CategoryTree.Income) : RepeatPayments.Costs(row);

    /// <summary>
    /// The part of it that is tagged so, or isn't for an event, with its amount as of the latest one: what to expect. Null when
    /// there is none. A split one can be part shared and part private, and then each has its own share of the price.
    /// </summary>
    public RepeatPayment? For(string? tag, bool leaveOutEvents = false)
    {
        if (tag is null && !leaveOutEvents)
            return this;
        var (whole, own) = (Own(Latest, null), Own(Latest, tag, leaveOutEvents));
        return whole <= 0 || own <= 0 ? null : own == whole ? this : this with { Amount = Expecting(tag, leaveOutEvents, null, default), PriceChanges = [], MaybeChange = null };
    }

    /// <summary>The same with only the user's share of what is shared in it, at the ratio of a day.</summary>
    public RepeatPayment? Mine(Sharing sharing, string? tag, bool leaveOutEvents, DateOnly date) =>
        For(tag, leaveOutEvents) is { } own ? own with { Amount = Expecting(tag, leaveOutEvents, sharing, date) } : null;

    // The whole price over the parts of the latest payment first, with what rounding leaves in the last, and only then the parts
    // asked for and the share of each. So what is Shared and what is Private add up to all of it.
    private decimal Expecting(string? tag, bool leaveOutEvents, Sharing? sharing, DateOnly date)
    {
        var parts = Parts;
        var whole = parts.Sum(p => p.Amount);
        if (whole == 0)
            return Amount;
        var (left, sum) = (Amount, 0m);
        foreach (var (part, i) in parts.Select((p, i) => (p, i)))
        {
            var expected = i == parts.Count - 1 ? left : Math.Round(Amount * part.Amount / whole, 2);
            left -= expected;
            if ((tag is null || part.Tag == tag) && (!leaveOutEvents || part.EventId is null))
                sum += sharing is null || part.KindId is null ? expected : sharing.Mine(expected, part.KindId, date);
        }
        return sum;
    }

    /// <summary>The day it usually comes on, such as the 14th.</summary>
    public int UsualDay => Due(1).Day;

    /// <summary>The usual dates from one day to another that it wasn't paid for yet, without those the user knows of. None of one that ended.</summary>
    public IEnumerable<DateOnly> Expected(DateOnly from, DateOnly to) =>
        State == RepeatState.Ended ? [] : Enumerable.Range(1, int.MaxValue).Select(Due).TakeWhile(d => d <= to).Where(d => d >= from && d >= Next);
}

public enum RepeatChangeKind { NotSeen, Price, New, Ended }

/// <param name="Price">For a change of the price.</param>
public sealed record RepeatChange(RepeatChangeKind Kind, RepeatPayment Payment, DateOnly Date, PriceChange? Price = null);

/// <summary>Two names that look like one service: the second began when the first stopped.</summary>
public sealed record SameServiceHint(RepeatPayment Old, RepeatPayment New);

/// <summary>
/// Finds the payments that come regularly: the same merchant, at a regular interval, for the same or a similar amount.
/// Worked out afresh from the rows each time. All that is stored is the user saying of a payment that it is one, or isn't,
/// and that counts for the whole run the payment is in, however long it gets.
/// </summary>
public sealed class RepeatPayments
{
    /// <summary>
    /// What <see cref="Assignment.Repeats"/> begins with when the user said it is not one, before the interval it was shown with.
    /// Otherwise it holds the interval, and <see cref="Varying"/> after it where each bill is another amount.
    /// </summary>
    public const string No = "no";
    public const string Varying = "varies";

    // What Assignment.RepeatEnds holds on the latest payment: that was the last one, or the date up to which one that didn't come says nothing.
    internal const string Ended = "ended";

    private static bool IsNo(string? repeats) => repeats?.StartsWith(No, StringComparison.Ordinal) == true;

    private static Shape? ShapeOf(string? repeats) => repeats is null ? null : Shapes.FirstOrDefault(s => repeats.Split(' ').Contains(s.Every.ToString()));

    // How many days off an interval may be, also for bills paid by hand, and how many payments it takes: of one price, or of
    // varying amounts. Fewer do when the category says what it is, more when the merchant gets other payments as well: in a
    // shop one goes to often, some equal amounts are a month or a year apart by chance.
    private sealed record Shape(RepeatInterval Every, double Off, double OffVarying, int Least, int LeastVarying, int LeastKnown, int LeastAmongOthers)
    {
        public DateOnly From(DateOnly date, int count) => Every.From(date, count);
    }

    private sealed record Run(Shape Shape, List<RepeatDay> Days, bool IsMarked = false, bool? Varies = null);

    private static readonly Shape[] Shapes =
    [
        new(RepeatInterval.Weekly, 1.5, 1.5, 6, 6, 4, 10),
        new(RepeatInterval.Monthly, 6.5, 11.5, 3, 5, 2, 6),
        new(RepeatInterval.Quarterly, 12, 17, 3, 4, 2, 6),
        new(RepeatInterval.Yearly, 15, 25, 2, 3, 2, 8),
    ];

    // Going to the same shop once a month isn't a bill, unless it takes the same amount each time.
    private static readonly HashSet<string> Visits = [.. new[] { "Groceries", "Eating out", "Shopping", "Travel", "Leisure", "Hobbies", "Gifts", "Cash" }.Select(c => CategoryTree.SeedId("Spending", c)),
        .. new[] { "Pharmacy", "Doctor", "Beauty" }.Select(c => CategoryTree.SeedId("Spending", "Health & Beauty", c)),
        CategoryTree.SeedId("Spending", "Transport", "Fuel"), CategoryTree.SeedId("Spending", "Transport", "Parking"), CategoryTree.SeedId("Spending", "Transport", "Public transport")];

    private static readonly string Taxi = CategoryTree.SeedId("Spending", "Transport", "Taxi");

    private static readonly HashSet<string> Bills = [CategoryTree.SeedId("Spending", "Home loan & rent"), CategoryTree.SeedId("Spending", "Utilities"), CategoryTree.SeedId("Spending", "Home", "Security"), CategoryTree.SeedId("Spending", "Subscriptions"), CategoryTree.SeedId("Spending", "Taxes"), CategoryTree.SeedId("Spending", "Transport", "Car insurance"), CategoryTree.SeedId("Spending", "Transport", "Car lease"),
        CategoryTree.SeedId("Spending", "Transport", "Road tax"), CategoryTree.SeedId("Spending", "Home", "Property tax"),
        .. new[] { "Other insurance", "Life insurance", "Loan principal", "Loan interest" }.Select(c => CategoryTree.SeedId("Spending", "Financial", c)), CategoryTree.SeedId("Spending", "Home", "Home insurance"), CategoryTree.SeedId("Spending", "Travel", "Travel insurance")];

    // What isn't cancelled with a click. Anything else is a subscription, also what isn't sorted yet.
    private static readonly HashSet<string> Commitments = [.. new[] { "Home loan & rent", "Utilities", "Home", "Transport", "Financial", "Taxes", "Kids" }.Select(c => CategoryTree.SeedId("Spending", c)), CategoryTree.SeedId("Spending", "Private", "Private debt"), CategoryTree.SeedId("Spending", "Travel", "Travel insurance")];

    // Paid once a year often enough to ask after the first time.
    private static readonly HashSet<string> Yearly = [CategoryTree.SeedId("Spending", "Subscriptions"), CategoryTree.SeedId("Spending", "Transport", "Car insurance"), CategoryTree.SeedId("Spending", "Financial", "Other insurance"), CategoryTree.SeedId("Spending", "Home", "Home insurance"),
        CategoryTree.SeedId("Spending", "Home", "Property tax"), CategoryTree.SeedId("Spending", "Transport", "Road tax"), CategoryTree.SeedId("Spending", "Financial", "Life insurance"), CategoryTree.SeedId("Spending", "Travel", "Travel insurance")];

    private readonly CategoryTree _tree;
    private readonly IReadOnlyDictionary<string, string> _sameService;
    private readonly HashSet<(string Account, YearMonth Month)> _months;
    private readonly Dictionary<string, (DateOnly Start, DateOnly End)> _known;
    private readonly DateOnly _end;
    private readonly bool _isIncome;
    private readonly Dictionary<string, RepeatPayment> _byRow = [];

    /// <param name="isIncome">Looks at what comes in regularly instead, such as a salary. The user says nothing about those.</param>
    public RepeatPayments(Workspace workspace, bool isIncome = false)
    {
        _isIncome = isIncome;
        (_tree, _sameService) = (workspace.Tree, workspace.SameService);
        var rows = workspace.Rows;
        // By account: what another one's statements say nothing about is whether this one paid.
        // What was left out says how far a statement goes, too. But cash the user didn't type in doesn't mean that it wasn't paid.
        var imported = workspace.Imported;
        _months = imported.Where(t => !t.IsByHand).Select(t => (Account(t), YearMonth.Of(t.Date))).ToHashSet();
        _known = imported.GroupBy(Account).ToDictionary(g => g.Key, g => (g.Min(t => t.Date), g.Max(t => workspace.Coverage.EndOf(t) is { } end && end > t.Date ? end : t.Date)));
        _end = workspace.Coverage.End;
        // What is moved between the user's accounts, or put aside, isn't a cost.
        // One that names nobody is on its own, and only here when the user said something about it.
        var merchants = rows.Where(r => Cost(r) > 0 && (Merchant.IsNamed(r.Tx) || r.Repeats is not null)).GroupBy(r => (Key: KeyOf(r), r.Tx.Currency)).Select(g => (g.Key.Key, Rows: g.ToList())).ToList();
        var found = merchants.SelectMany(m => Of(m.Rows, m.Key))
            .OrderByDescending(p => p.PerYear).ThenBy(p => p.Merchant, StringComparer.Ordinal).ToList();
        foreach (var payment in found)
            foreach (var row in payment.Rows)
                _byRow[row.Id] = payment;
        All = found.Where(p => !IsTurnedDown(p)).ToList();
        TurnedDown = found.Where(IsTurnedDown).ToList();
        // Only where the statements go on long enough that another one would have come had it been monthly.
        Waiting = merchants.Where(m => m.Rows is [{ Repeats: null } only] && only.CategoryId is { } id && _tree.SelfAndAncestors(id).Any(n => Yearly.Contains(n.Id))
            && only.Tx.Date.AddMonths(3) < _known[Account(only.Tx)].End && only.Tx.Date.AddYears(1).AddDays(25) > _known[Account(only.Tx)].End)
            .Select(m => m.Rows[0]).OrderBy(r => r.Tx.Date).ToList();
    }

    /// <summary>The costliest first, whatever the currency. Ones that stopped are among them.</summary>
    public IReadOnlyList<RepeatPayment> All { get; }

    /// <summary>The ones the user said aren't one.</summary>
    public IReadOnlyList<RepeatPayment> TurnedDown { get; }

    /// <summary>Insurance and the like, paid once so far. Whether it is yearly shows when it comes again.</summary>
    public IReadOnlyList<LedgerRow> Waiting { get; }

    /// <summary>What was due so many days before the newest statement, and isn't in it, can be in the next one.</summary>
    internal const int RecentDays = 7;

    /// <summary>The newest date of any statement.</summary>
    public DateOnly End => _end;

    /// <summary>
    /// What one should cost in so many days after the newest statement, each time it is due. Also what was due in the week
    /// before and can be in the next statement. Not what an account whose statements are behind would have paid since.
    /// </summary>
    public IReadOnlyList<DateOnly> Upcoming(RepeatPayment payment, int days) =>
        // The one that wasn't seen isn't waited for any more, only what comes after it.
        payment.Expected(new[] { payment.State == RepeatState.NotSeen ? payment.Next.AddDays(1) : payment.Next, _end.AddDays(1 - RecentDays) }.Max(), _end.AddDays(days)).ToList();

    /// <summary>
    /// The dates in a month that one should have come on and didn't, each with the payment before it. Also those it came again
    /// after, so that what a month says stays true. Not in a month its account has no statement of, nor where the user knew.
    /// </summary>
    public IEnumerable<(DateOnly Date, RepeatDay Before)> MissedIn(RepeatPayment payment, YearMonth month)
    {
        foreach (var (before, after) in payment.Paid.Zip(payment.Paid.Skip(1)))
        {
            var known = before.Rows.Select(r => r.RepeatEnds).FirstOrDefault(e => e is not null);
            for (var count = 1; known != Ended; count++)
            {
                var due = payment.Every.From(before.Date, count);
                // The one that came is nearer to this date than to the one after it.
                if (after.Date.DayNumber - due.DayNumber <= (payment.Every.From(before.Date, count + 1).DayNumber - due.DayNumber) / 2)
                    break;
                if (!IsKnown(Account(before), due) || !IsKnown(Account(after), due) || string.CompareOrdinal(known, due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) >= 0)
                    continue;
                // Of a pause only the first: the months after it have nothing new to say.
                if (YearMonth.Of(due) == month)
                    yield return (due, before);
                break;
            }
        }
        if (payment is { IsEndedByUser: false, State: RepeatState.NotSeen or RepeatState.Ended } && YearMonth.Of(payment.Next) == month)
            yield return (payment.Next, payment.Latest);
    }

    /// <summary>The ones that still count.</summary>
    public IEnumerable<RepeatPayment> Active => All.Where(p => p.State != RepeatState.Ended);

    /// <summary>What happened in a year up to the newest statement, newest first.</summary>
    public IReadOnlyList<RepeatChange> Changes
    {
        get
        {
            var from = _end.AddYears(-1);
            return All.SelectMany(p => p.PriceChanges.Select(c => new RepeatChange(RepeatChangeKind.Price, p, c.Since, c))
                    .Concat(p.State switch
                    {
                        RepeatState.NotSeen => [new RepeatChange(RepeatChangeKind.NotSeen, p, p.Next)],
                        // The user knows of the ones they ended.
                        RepeatState.Ended when !p.IsEndedByUser => [new RepeatChange(RepeatChangeKind.Ended, p, p.EndedOn!.Value)],
                        _ => [],
                    })
                    .Concat(p.HasBegun && p.State != RepeatState.Ended ? [new RepeatChange(RepeatChangeKind.New, p, p.Since)] : []))
                .Where(c => c.Date > from).OrderByDescending(c => c.Kind == RepeatChangeKind.NotSeen).ThenByDescending(c => c.Date).ThenBy(c => c.Payment.Merchant, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>Names that could be one service, less those the user wants apart.</summary>
    public IReadOnlyList<SameServiceHint> Hints(Workspace workspace) =>
        (from old in All
         where old.State is RepeatState.Ended or RepeatState.NotSeen && !old.IsEndedByUser
         from now in Active
         where now.Key != old.Key && now.Every == old.Every && now.Currency == old.Currency && now.State != RepeatState.NotSeen && IsAlike(old.Key, now.Key)
             && Math.Abs(now.Paid[0].Amount - old.Amount) <= 0.1m * old.Amount
             && Math.Abs(now.Since.DayNumber - old.Next.DayNumber) <= 20 && !workspace.AreKeptApart(old.Key, now.Key)
         select new SameServiceHint(old, now)).ToList();

    /// <summary>Whether two names begin with the same word, or one with the other.</summary>
    public static bool IsAlike(string a, string b)
    {
        static string First(string key) => new(key.TakeWhile(char.IsLetter).ToArray());
        return First(a) is { Length: >= 4 } first && first == First(b) || (Math.Min(a.Length, b.Length) >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)));
    }

    /// <summary>Whether the user can say that a row repeats: money that came in, or only moved, doesn't count here.</summary>
    public bool CanBeMarked(LedgerRow row) => Cost(row) > 0;

    /// <summary>What a row's merchant goes by here.</summary>
    public string KeyOf(LedgerRow row) => Merchant.GroupKey(row.Tx) is var key && _sameService.TryGetValue(key, out var same) ? same : key;

    /// <summary>The one a row belongs to, also when the user turned it down.</summary>
    public RepeatPayment? Of(LedgerRow row) => _byRow.GetValueOrDefault(row.Id);

    // Of a split payment, only the lines that are a cost.
    private decimal Cost(LedgerRow row) => _isIncome ? row.Parts.Where(p => p.SectionId == CategoryTree.Income).Sum(p => p.Amount) : -Costs(row).Sum(p => p.Amount);

    internal static IEnumerable<LedgerPart> Costs(LedgerRow row) => row.Parts.Where(p => p.SectionId is not (CategoryTree.Transfers or CategoryTree.Investments));

    // Where two PCs said opposite things about two payments of a run, it is shown rather than hidden.
    private static bool IsTurnedDown(RepeatPayment payment) => !payment.IsMarked && payment.Rows.Any(r => IsNo(r.Repeats));

    private static string Account(Models.Transaction tx) => $"{tx.Bank} {tx.Account}";

    private static string Account(RepeatDay day) => Account(day.Rows[0].Tx);

    private bool IsKnown(string account, DateOnly date) => _months.Contains((account, YearMonth.Of(date))) && date >= _known[account].Start && date <= _known[account].End;

    // ------------------------------------------------------------------ finding them

    private IEnumerable<RepeatPayment> Of(List<LedgerRow> rows, string key)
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
            var grown = run with { Days = Grown(run.Varies == true ? run.Shape with { Off = run.Shape.OffVarying } : run.Shape, run.Days, left, least, most) };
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
        foreach (var row in rows.Where(r => r.Repeats is not null).OrderBy(r => IsNo(r.Repeats)).ThenByDescending(r => r.Tx.Date))
        {
            var at = runs.FindIndex(r => r.Days.Any(d => d.Rows.Contains(row)));
            // One that was turned down is still found, as it was shown then, or it couldn't be brought back.
            var isNo = IsNo(row.Repeats);
            if (ShapeOf(row.Repeats) is not { } shape || (at >= 0 && runs[at].IsMarked))
                continue;
            bool? varies = row.Repeats!.Contains(Varying, StringComparison.Ordinal) ? true : isNo ? null : false;
            if (at >= 0 && runs[at].Shape == shape)
            {
                runs[at] = runs[at] with { IsMarked = !isNo, Varies = varies };
                continue;
            }
            if (at >= 0)
            {
                left.UnionWith(runs[at].Days);
                runs.RemoveAt(at);
            }
            runs.Add(Grow(new Run(shape, [left.First(d => d.Rows.Contains(row))], !isNo, varies), 0.5m, 2m, isAnyAmount: true));
        }
        return runs.Select(r => Describe(r, key));
    }

    private IEnumerable<RepeatDay> Days(IEnumerable<IGrouping<(DateOnly Date, decimal), LedgerRow>> groups) =>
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
            var least = IsBill(run[^1]) ? shape.LeastKnown + (varying && !(shape.Every == RepeatInterval.Yearly && IsGradual(run)) ? 1 : 0) + (isAlone ? 0 : 1)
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

    // Insurance goes up a little every year. That is a new price each time, not a bill of any amount.
    private static bool IsGradual(List<RepeatDay> run) => run.Zip(run.Skip(1)).All(p => Math.Abs(p.First.Amount - p.Second.Amount) <= 0.3m * p.First.Amount);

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

    // Travel insurance is a bill, unlike the rest of Travel.
    private bool IsVisit(RepeatDay day) => IsUnder(day, _visits ??= [.. Visits, PlainWords.Find(Taxi, _tree)?.Id ?? Taxi]) && !IsBill(day);

    // With a "Taxi" that the user made themself, which has another id.
    private HashSet<string>? _visits;

    private bool IsBill(RepeatDay day) => IsUnder(day, Bills);

    private bool IsUnder(RepeatDay day, HashSet<string> categories) => day.Rows.SelectMany(Costs).ToList() is { Count: > 0 } parts
        && parts.All(p => p.CategoryId is { } id && _tree.SelfAndAncestors(id).Any(n => categories.Contains(n.Id)));

    // ------------------------------------------------------------------ what there is to say about them

    private RepeatPayment Describe(Run run, string key)
    {
        var (shape, days) = (run.Shape, run.Days);
        // Also when it was one price and the last few were all different.
        var varies = run.Varies ?? (shape.Every != RepeatInterval.Yearly || !IsGradual(days)) && (!IsFixed(days) || (days.Count > 3 && days.TakeLast(4).Zip(days.TakeLast(3)).All(p => !IsSame(p.First.Amount, p.Second.Amount))));
        var lastYear = days.Where(d => d.Date > days[^1].Date.AddYears(-1)).ToList();
        var (changes, maybe) = varies ? ([], null) : PriceChanges(days, shape);
        var latest = days[^1].Rows[0];
        var (due, late) = Usual(shape, days);
        var known = _known[Account(days[^1])].End;
        var ends = days[^1].Rows.Select(r => r.RepeatEnds).FirstOrDefault(e => e is not null);
        var (next, missing, endedOn) = Next(due, late, Account(days[^1]), DateOnly.TryParseExact(ends, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var kept) ? kept : null);
        // Not just because the account's statements begin there, or begin again.
        var hasBegun = shape.From(days[0].Date, -1) is var before && before.AddDays(-(int)shape.Off) > _known[Account(days[0])].Start && IsKnown(Account(days[0]), before);
        var isNew = hasBegun && shape.Every is RepeatInterval.Weekly or RepeatInterval.Monthly && days[0].Date > _end.AddDays(-100);
        var kind = days.SelectMany(d => d.Rows).Select(r => r.RepeatKind).LastOrDefault(k => k is not null);
        // Of several names that are one service, the one the others were joined to.
        var name = days.AsEnumerable().Reverse().SelectMany(d => d.Rows).FirstOrDefault(r => Merchant.GroupKey(r.Tx) == key) ?? latest;
        return new RepeatPayment
        {
            Merchant = Merchant.Stem(Merchant.Text(name.Tx)),
            Key = key,
            Currency = latest.Tx.Currency,
            Every = shape.Every,
            State = ends == Ended || missing > 1 ? RepeatState.Ended : missing == 1 ? RepeatState.NotSeen : isNew ? RepeatState.New : RepeatState.Active,
            Paid = days,
            Varies = varies,
            Amount = varies ? Math.Round(lastYear.Average(d => d.Amount), 2) : Price(days, changes),
            Next = next,
            Due = due,
            HasBegun = hasBegun,
            IsEndedByUser = ends == Ended,
            EndedOn = ends == Ended || missing < 2 ? null : endedOn,
            IsCommitment = kind is null ? IsUnder(days[^1], Commitments) : kind == CommitmentKind,
            PriceChanges = changes,
            MaybeChange = maybe,
            KnownUntil = known,
            IsMarked = run.IsMarked,
            IsIncome = _isIncome,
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

    internal const string CommitmentKind = "commitment", SubscriptionKind = "subscription";

    /// <summary>The dates the next ones are due, by the day they usually come on, and how many days late one has been.</summary>
    private static (Func<int, DateOnly> Due, int Late) Usual(Shape shape, List<RepeatDay> days)
    {
        var dates = days.TakeLast(6).Select(d => d.Date).ToList();
        // Counted from the one latest in its month: from the 31st every month has its last day, while from 28 February none has.
        var from = dates.MaxBy(d => d.Day);
        // Where each is in the calendar counted from that, and how far off that date.
        var places = dates.Select(d =>
        {
            var about = (int)Math.Round((d.DayNumber - from.DayNumber) / (shape.From(from, 1).DayNumber - from.DayNumber + 0.0));
            var count = Enumerable.Range(about - 3, 7).MinBy(c => Math.Abs(shape.From(from, c).DayNumber - d.DayNumber));
            return (Count: count, Off: d.DayNumber - shape.From(from, count).DayNumber);
        }).ToList();
        var usual = places.Select(p => p.Off).Order().ElementAt((places.Count - 1) / 2);
        var late = Math.Max(0, places.Max(p => p.Off) - usual);
        // A weekly one that moved to another day stays there.
        return shape.Every == RepeatInterval.Weekly ? (i => shape.From(dates[^1], i), late) : (i => shape.From(from, places[^1].Count + i).AddDays(usual), late);
    }

    /// <summary>The next date, or the first one that passed without a payment, and how many did.</summary>
    /// <param name="kept">The user said it still goes on, knowing of those up to then.</param>
    private (DateOnly Next, int Missing, DateOnly EndedOn) Next(Func<int, DateOnly> due, int late, string account, DateOnly? kept)
    {
        // A week at least, as a statement can end early and a bank holiday moves a payment, or as late as it has been before.
        var (wait, missing, first, second) = (Math.Max(7, late + 1), 0, default(DateOnly), default(DateOnly));
        for (var i = 1; ; i++)
        {
            var date = due(i);
            if (date <= kept)
                continue;
            if (date.AddDays(wait) > _known[account].End)
                return (missing == 0 ? date : first, missing, second.AddDays(wait));
            if (!IsKnown(account, date))
                continue;
            if (++missing == 1)
                first = date;
            else if (missing == 2)
                second = date;
        }
    }
}
