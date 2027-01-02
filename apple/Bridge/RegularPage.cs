using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

/// <param name="Until">Up to when <paramref name="Expected"/> payments should come, 30 days after the newest statement.</param>
/// <param name="Others">In other currencies, which the sums have none of.</param>
/// <param name="IsTooEarly">Fewer than three months are here, so nothing can be told yet.</param>
public sealed record RegularAnswer(string Currency, bool HasTags, bool IsTooEarly, int Count, int Others, string PerMonth, string PerYear, string Until, int Expected, string ExpectedTotal, IReadOnlyList<RegularGroup> Groups,
    IReadOnlyList<RegularNews> News, IReadOnlyList<MaybeYearly> MaybeYearly, IReadOnlyList<RegularLine> Ended, IReadOnlyList<RegularLine> TurnedDown);

/// <param name="Every">Weekly, Monthly, Quarterly or Yearly.</param>
public sealed record RegularGroup(string Every, string Total, IReadOnlyList<RegularLine> Payments);

/// <param name="Id">Of its latest payment.</param>
/// <param name="When">"next", "expected" once the day has come, "late" when it didn't, or "ended".</param>
/// <param name="Varies">The amount is a typical one.</param>
public sealed record RegularLine(string Id, string Name, string Every, string Category, string Icon, string? Tag, string? TagName, string Amount, string Currency, bool Varies, string PerYear, string When, string Date, bool IsNew);

/// <param name="Kind">"notSeen", "new", "price", "maybe" for one other amount so far, "ended", or "join" for two names that look like one.</param>
/// <param name="Before">The price before, or the older name.</param>
/// <param name="PerYear">What a new price comes to in a year, above zero for more.</param>
/// <param name="Other">Of "join": the run with the older name.</param>
public sealed record RegularNews(string Kind, string Id, string Name, string Date, string Amount, string Currency, string? Before, string? PerYear, string? Other);

public sealed record MaybeYearly(string Id, string Name, string Icon, string Date, string Amount, string Currency);

/// <param name="Day">The day of the month it usually comes on.</param>
/// <param name="Paid">Oldest first.</param>
/// <param name="Prices">The newest first. None where the amount varies.</param>
/// <param name="OtherNames">How many names were joined with it.</param>
public sealed record RegularDetail(RegularLine Line, int Day, bool IsEnded, bool IsTurnedDown, string Since, string Total, IReadOnlyList<RegularBar> Paid, IReadOnlyList<RegularPrice> Prices, int OtherNames);

/// <param name="IsOld">At an earlier price.</param>
public sealed record RegularBar(string Date, string Amount, double Part, bool IsOld);

public sealed record RegularPrice(string Amount, string Since, int Payments);

/// <summary>What the sheet that marks a payment begins with.</summary>
/// <param name="Every">What its dates say, to change.</param>
/// <param name="Regular">It is one already: the payment to open it by.</param>
public sealed record RegularGuess(string Id, string Name, int Payments, string Since, string Every, bool Varies, string Amount, string Currency, string? Regular);

public sealed record RegularChoices(IReadOnlyList<RegularGuess> Choices);

public sealed record RegularNames(string Name, IReadOnlyList<RegularName> Names);

/// <param name="IsLikely">Looks the same and costs about the same.</param>
public sealed record RegularName(string Key, string Name, int Payments, string First, string Last, bool IsJoined, bool IsLikely);

/// <summary>What repeats. Nothing but what the user said about it is stored, so all of it is worked out each time.</summary>
public static class RegularPage
{
    private const int MostChoices = 60;

    public static RegularAnswer Answer(Workspace data)
    {
        var found = data.Repeats;
        var active = found.Active.ToList();
        var counted = active.Where(p => p.Currency == data.BaseCurrency).ToList();
        // One that is overdue may come any day or never, so it isn't added to what will.
        var expected = counted.SelectMany(p => found.Upcoming(p, 30).Where(d => d >= found.End).Select(_ => p.Amount)).ToList();
        List<RegularGroup> groups = [.. Enum.GetValues<RepeatInterval>().OrderBy(e => e == RepeatInterval.Weekly ? 1 : e == RepeatInterval.Monthly ? 0 : 2 + (int)e)
            .Select(e => new RegularGroup($"{e}", Text(counted.Where(p => p.Every == e).Sum(p => p.Amount)), [.. active.Where(p => p.Every == e).OrderByDescending(p => p.Currency == data.BaseCurrency).ThenByDescending(p => p.Amount).Select(p => Line(data, p))])).Where(g => g.Payments.Count > 0)];
        var news = found.Changes.Select(c => new RegularNews(Kind(c), Id(c.Payment), c.Payment.Merchant, Day(c.Date), Text(c.Price?.To ?? c.Payment.Amount), c.Payment.Currency, c.Price is { } price ? Text(price.From) : null,
            c.Price is { } change ? Text((change.To - change.From) * (c.Payment.PerYear / c.Payment.Amount)) : null, null))
            // Whether one other amount is the new price, the next one tells.
            .Concat(active.Where(p => p.MaybeChange is not null).Select(p => new RegularNews("maybe", Id(p), p.Merchant, Day(p.MaybeChange!.Since), Text(p.MaybeChange.To), p.Currency, Text(p.MaybeChange.From), null, null)))
            .OrderBy(n => n.Kind switch { "notSeen" => 0, "new" => 1, _ => 2 }).ThenByDescending(n => n.Date, StringComparer.Ordinal).ToList();
        var joins = found.Hints(data).Select(h => new RegularNews("join", Id(h.New), h.New.Merchant, Day(h.New.Since), Text(h.New.Amount), h.New.Currency, h.Old.Merchant, null, Id(h.Old)));
        return new(data.BaseCurrency, data.SharesCosts, active.Count == 0 && data.Months.Count < 3, active.Count, active.Count - counted.Count, Text(counted.Sum(p => p.PerMonth)), Text(counted.Sum(p => p.PerYear)),
            Day((data.Rows.Count == 0 ? DateOnly.FromDateTime(DateTime.Today) : found.End).AddDays(30)), expected.Count, Text(expected.Sum()), groups,
            [.. news.Where(n => n.Kind == "notSeen"), .. joins, .. news.Where(n => n.Kind != "notSeen")],
            [.. found.Waiting.Select(r => new MaybeYearly(r.Id, Name(r), Icon(data, r.CategoryId), Day(r.Tx.Date), Text(-r.Tx.Amount), r.Tx.Currency))],
            [.. found.All.Where(p => p.State == RepeatState.Ended).OrderByDescending(p => p.Latest.Date).Select(p => Line(data, p))], [.. found.TurnedDown.Select(p => Line(data, p))]);
    }

    private static string Kind(RepeatChange change) => change.Kind switch { RepeatChangeKind.NotSeen => "notSeen", RepeatChangeKind.New => "new", RepeatChangeKind.Price => "price", _ => "ended" };

    private static RegularLine Line(Workspace data, RepeatPayment payment)
    {
        var parts = payment.Parts;
        var kinds = parts.Select(p => TransactionsPage.TagId(data, p.Tag, p.KindId)).Distinct().ToList();
        var tag = data.SharesCosts && kinds is [{ } only] ? only : null;
        var category = parts.Select(p => p.CategoryId).Distinct().ToList() is [var one] ? one : null;
        var (when, date) = payment.State switch
        {
            RepeatState.Ended => ("ended", payment.Latest.Date),
            RepeatState.NotSeen => ("late", payment.Next),
            _ => (payment.Next <= data.Repeats.End ? "expected" : "next", payment.Next),
        };
        return new(Id(payment), payment.Merchant, $"{payment.Every}", category is null ? parts.Count > 1 ? $"Split into {parts.Count}" : "No category yet" : data.Tree.PathInSection(category), Icon(data, category),
            tag, tag is null ? null : TransactionsPage.TagName(data, tag), Text(payment.Amount), payment.Currency, payment.Varies, Text(payment.PerYear), when, Day(date), payment.State == RepeatState.New);
    }

    public static RegularDetail Details(Workspace data, string id)
    {
        var payment = Find(data, id);
        var most = payment.Paid.Max(p => p.Amount);
        // Each price from the day it came to the day of the next one.
        var starts = payment.PriceChanges.Select(c => (c.Since, Amount: c.To)).Prepend((payment.Since, Amount: payment.PriceChanges is [var first, ..] ? first.From : payment.Amount)).ToList();
        var prices = starts.Select((s, i) => new RegularPrice(Text(s.Amount), Day(s.Since), payment.Paid.Count(p => p.Date >= s.Since && (i == starts.Count - 1 || p.Date < starts[i + 1].Since)))).Reverse().ToList();
        return new(Line(data, payment), payment.UsualDay, payment.State == RepeatState.Ended, data.Repeats.TurnedDown.Contains(payment), Day(payment.Since), Text(payment.Paid.Sum(p => p.Amount)),
            [.. payment.Paid.Select(p => new RegularBar(Day(p.Date), Text(p.Amount), SummaryPage.Share(p.Amount, most), !payment.Varies && p.Date < starts[^1].Since))],
            payment.Varies ? [] : prices, data.SameService.Count(s => s.Value == payment.Key));
    }

    /// <summary>What the dates and amounts of a merchant's payments say, as on Windows.</summary>
    public static RegularGuess Guess(Workspace data, string id)
    {
        var row = data.Rows.FirstOrDefault(r => r.Id == id) ?? throw new RefusedException("This payment isn’t there any more.");
        if (!data.Repeats.CanBeMarked(row))
            throw new RefusedException("Only what you spend can be a regular payment.");
        var key = data.Repeats.KeyOf(row);
        var same = data.Rows.Where(r => data.Repeats.CanBeMarked(r) && r.Tx.Currency == row.Tx.Currency && data.Repeats.KeyOf(r) == key).OrderBy(r => r.Tx.Date).ToList();
        var gaps = same.Zip(same.Skip(1)).Select(p => p.Second.Tx.Date.DayNumber - p.First.Tx.Date.DayNumber).Where(g => g > 0).Order().ToList();
        var usual = gaps.Count == 0 ? 30 : gaps[gaps.Count / 2];
        var every = usual < 15 ? RepeatInterval.Weekly : usual < 60 ? RepeatInterval.Monthly : usual < 200 ? RepeatInterval.Quarterly : RepeatInterval.Yearly;
        var amount = -row.Tx.Amount;
        var varies = same.Count(r => Math.Abs(-r.Tx.Amount - amount) <= 0.1m * amount) * 2 < same.Count;
        var regular = data.Repeats.Of(row) is { } run && data.Repeats.All.Contains(run) ? Id(run) : null;
        return new(row.Id, Name(row), same.Count, Day(same[0].Tx.Date), $"{every}", varies, Text(amount), row.Tx.Currency, regular);
    }

    /// <summary>The merchants to choose from, the one paid last first, without those that are regular already.</summary>
    public static RegularChoices Choices(Workspace data, string text)
    {
        var words = RowSearch.Words(text);
        var found = data.Repeats;
        return new([.. data.Rows.Where(r => found.CanBeMarked(r) && Merchant.IsNamed(r.Tx)).GroupBy(r => (Key: found.KeyOf(r), r.Tx.Currency))
            .Select(g => (Latest: g.MaxBy(r => r.Tx.Date)!, Rows: g.ToList())).Where(g => (found.Of(g.Latest) is not { } run || !found.All.Contains(run)) && (words.Length == 0 || g.Rows.Any(r => RowSearch.HasWords(data, r, words))))
            .OrderByDescending(g => g.Latest.Tx.Date).ThenBy(g => Name(g.Latest), StringComparer.Ordinal).Take(MostChoices).Select(g => Guess(data, g.Latest.Id))]);
    }

    /// <summary>The names in the statements that could be this one, or those with the words in them.</summary>
    public static RegularNames Names(Workspace data, string id, string text)
    {
        var payment = Find(data, id);
        var words = text.Trim();
        var joined = data.SameService.Where(s => s.Value == payment.Key).Select(s => s.Key).ToHashSet();
        var names = data.Rows.Where(r => data.Repeats.CanBeMarked(r) && Merchant.IsNamed(r.Tx)).GroupBy(r => Merchant.GroupKey(r.Tx)).Where(g => g.Key != payment.Key).Select(g =>
        {
            var usual = g.Select(r => -r.Tx.Amount).Order().ElementAt(g.Count() / 2);
            var isAlike = RepeatPayments.IsAlike(g.Key, payment.Key);
            return (IsAlike: isAlike, Name: new RegularName(g.Key, Name(g.First()), g.Count(), Day(g.Min(r => r.Tx.Date)), Day(g.Max(r => r.Tx.Date)), joined.Contains(g.Key), isAlike && Math.Abs(usual - payment.Amount) <= 0.15m * payment.Amount));
        });
        return new(payment.Merchant, [.. names.Where(n => n.Name.IsJoined || (words == "" ? n.IsAlike : n.Name.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)))
            .Select(n => n.Name).OrderByDescending(n => n.IsJoined).ThenByDescending(n => n.IsLikely).ThenBy(n => n.Name, StringComparer.CurrentCulture).Take(MostChoices)]);
    }

    // ---------------------------------------------------------------- what the user says

    /// <summary>Marks a payment, says how often a known one comes, or brings one back.</summary>
    public static void Mark(Workspace data, string id, string every, bool? varies)
    {
        var interval = Enum.Parse<RepeatInterval>(every);
        if (data.Rows.FirstOrDefault(r => r.Id == id) is not { } row)
            throw new RefusedException("This payment isn’t there any more.");
        var known = data.Repeats.Of(row);
        data.Describe(data.MarkRepeating(row, interval, varies ?? known?.Varies ?? Guess(data, id).Varies), $"{Name(row)} is a regular payment, {Every(interval)}");
    }

    /// <param name="what">"ended", "active" or "no".</param>
    public static void Say(Workspace data, string id, string what)
    {
        if (what == "no" && data.Repeats.Waiting.FirstOrDefault(r => r.Id == id) is { } once)
        {
            data.Describe(data.TurnDown(once, RepeatInterval.Yearly), $"{Name(once)} isn’t a regular payment");
            return;
        }
        var payment = Find(data, id);
        var (done, words) = what switch
        {
            "ended" => (data.EndRepeats(payment), "ended"),
            "active" => (data.KeepRepeats(payment), "is still active"),
            "no" => (data.TurnDown(payment), "isn’t a regular payment"),
            _ => throw new ArgumentException(what),
        };
        data.Describe(done, $"{payment.Merchant} {words}");
    }

    /// <summary>These names are one service with it, for regular payments only. Names left out stand for themselves again.</summary>
    public static void Join(Workspace data, string id, IReadOnlyCollection<string> keys)
    {
        var payment = Find(data, id);
        data.Describe(data.SetSameService(payment.Key, keys), keys.Count == 0 ? $"{payment.Merchant} stands for itself" : $"{keys.Count + 1} names count as {payment.Merchant}");
    }

    /// <summary>Answers the app's own suggestion that two names are one.</summary>
    public static void AnswerHint(Workspace data, string id, string other, bool isOne)
    {
        if (data.Repeats.Hints(data).FirstOrDefault(h => Id(h.New) == id && Id(h.Old) == other) is not { } hint)
            return;
        if (isOne)
            Join(data, id, [.. data.SameService.Where(s => s.Value == hint.New.Key).Select(s => s.Key), hint.Old.Key]);
        else
            data.Describe(data.KeepApart(hint), $"{hint.Old.Merchant} and {hint.New.Merchant} kept apart");
    }

    private static RepeatPayment Find(Workspace data, string id) =>
        data.Rows.FirstOrDefault(r => r.Id == id) is { } row && data.Repeats.Of(row) is { } found ? found : throw new RefusedException("This isn’t a regular payment any more.");

    private static string Every(RepeatInterval every) => every switch { RepeatInterval.Weekly => "every week", RepeatInterval.Monthly => "every month", RepeatInterval.Quarterly => "every 3 months", _ => "every year" };

    private static string Id(RepeatPayment payment) => payment.Latest.Rows[0].Id;
    private static string Name(LedgerRow row) => Merchant.Stem(Merchant.Text(row.Tx));
    private static string Icon(Workspace data, string? category) => category is null ? "" : TransactionsPage.IconName(CategoryIcons.Of(data.Tree, category));
    private static string Text(decimal amount) => TransactionsPage.Amount(amount);
    private static string Day(DateOnly date) => TransactionsPage.Day(date);
}
