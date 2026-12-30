using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Apple;

/// <summary>The page about the two. Amounts are signed as the balance is: above zero the partner owes the user.</summary>
/// <param name="State">"counted"; "before" for a time before the count; "off" while nobody counts; "alone" while no costs are shared at all.</param>
/// <param name="CountedFrom">Where the count starts, and what was owed then.</param>
/// <param name="Now">What is owed today, whatever time is shown.</param>
/// <param name="End">What was owed at the end of the time shown.</param>
/// <param name="IsNow">The time shown goes up to today.</param>
/// <param name="LastPayment">How far the statements go.</param>
/// <param name="SettledOn">When the two settled up, while nothing came after it.</param>
/// <param name="Joint">Shared costs paid from joint accounts, for which nobody owes anything.</param>
/// <param name="OtherCurrency">How many shared payments are left out as they are in another currency.</param>
/// <param name="Spending">Shared costs in full, whoever paid.</param>
/// <param name="Kinds">What a payment of the partner can be for.</param>
/// <param name="StartsOn">The day to suggest for a count that has yet to start.</param>
public sealed record PartnerAnswer(string Period, bool IsYear, string State, string Currency, string? CountedFrom, string StartOwed, string Now, string End, bool IsNow, string? From, string? To, string? LastPayment,
    string? SettledOn, IReadOnlyList<PartnerLine> Lines, string? Joint, int OtherCurrency, int Unsorted, string UnsortedAmount, string? UnsortedMonth, IReadOnlyList<PartnerAsk> Asks, string Spending,
    IReadOnlyList<SummaryLine> Categories, IReadOnlyList<PartnerMade> Made, IReadOnlyList<PartnerMonth> Months, IReadOnlyList<PartnerKind> Kinds, string StartsOn);

/// <param name="Kind">start, both, partner, made, paidBack, paidPartner or settled.</param>
/// <param name="Whole">What the payments cost together.</param>
/// <param name="Ratio">The user's share, where one is all there is to say.</param>
/// <param name="Account">Where money that was paid back came in, or left, when it is one account.</param>
/// <param name="Date">Of the start, and of settling up when it was once.</param>
public sealed record PartnerLine(string Kind, string Amount, string? Whole, int Count, string? Ratio, string? Account, string? Date);

/// <summary>Money from or to the partner that may be paying back.</summary>
public sealed record PartnerAsk(string Id, string Name, string Amount, string Currency, string Date);

/// <summary>Something the partner paid, as the user typed it in.</summary>
/// <param name="Yours">The user's share of it, or null when its kind became Private.</param>
/// <param name="Kind">The id of a <see cref="PartnerKind"/>, or null for one that isn't there any more.</param>
public sealed record PartnerMade(string Id, string What, string Date, string Amount, string Currency, string? Yours, string? Kind, CategoryChoice? Category);

/// <param name="PaidBack">Less what the user paid the partner.</param>
public sealed record PartnerMonth(string Month, string End, string PaidBack, bool IsSettled);

/// <param name="Mine">The user's share on the day it is about, and <paramref name="Theirs"/> the partner's.</param>
/// <param name="IsForUser">All of it is the user's, whatever the ratio is.</param>
public sealed record PartnerKind(string Id, string Name, string Mine, string Theirs, bool IsForUser);

/// <param name="Id">The one to change, or null for a new one.</param>
/// <param name="Kind">Null for the usual kind of its category.</param>
public sealed record PartnerWish(string? Id, string Date, string What, string Amount, string? Kind, string? Category);

/// <summary>What a payment would come to, before it is saved.</summary>
/// <param name="Kind">The one it gets.</param>
/// <param name="Then">What is owed with it. Null where it doesn't count between the two, which <paramref name="Why"/> says: before, currency or private.</param>
public sealed record PartnerTry(string? Yours, string? Kind, string? Then, string? Why, IReadOnlyList<PartnerKind> Kinds);

/// <summary>You and the partner: who owes whom, how it comes about, and what the partner paid. The app never imports the partner's statements.</summary>
public static class PartnerPage
{
    public static PartnerAnswer Answer(Workspace data, string period)
    {
        var (month, isYear) = SummaryPage.Read(period);
        var sharing = data.Sharing;
        var latest = data.Months is [var newest, ..] ? newest : YearMonth.Of(DateOnly.FromDateTime(DateTime.Today));
        var startsOn = Day(new DateOnly(latest.Year, latest.Month, 1));
        if (Owed.For(data) is not { } now)
            return new(period, isYear, sharing.HasRatio ? "off" : "alone", data.BaseCurrency, null, "0.00", "0.00", "0.00", false, null, null, null, null, [], null, 0, 0, "0.00", null, [], "0.00", [], [], [], Kinds(sharing, Today), startsOn);

        var (first, last) = (new DateOnly(month.Year, isYear ? 1 : month.Month, 1), isYear ? new DateOnly(month.Year, 12, 31) : StatementCoverage.LastDay(month));
        var isNow = YearMonth.Of(last).CompareTo(now.Months[^1].Month) >= 0;
        var months = now.Months.Reverse().Select(m => new PartnerMonth(TransactionsPage.Key(m.Month), Text(m.End), Text(m.PaidBack), m.Settled != 0)).ToList();
        List<PartnerMade> made = [.. data.PartnerPayments.Where(p => p.Date >= first && p.Date <= last).Select(p => Made(data, p))];
        // Money that waits for an answer changes what is owed today, so today it is asked about whichever month it is from.
        List<PartnerAsk> asks = [.. data.Rows.Where(r => (isNow || r.Tx.Date >= first) && r.Tx.Date <= last && data.AsksPayingBack(r)).OrderByDescending(r => r.Tx.Date)
            .Select(r => new PartnerAsk(r.Id, NameOn(r), Text(r.Tx.Amount), r.Tx.Currency, Day(r.Tx.Date)))];
        DateOnly? lastPayment = data.Rows.Count == 0 ? null : data.Rows.Max(r => r.Tx.Date);
        var settledOn = now.Total == 0 && now.Moves[0] is { Kind: OwedMoveKind.Settled } mark && now.Shared.All(p => p.Row.Tx.Date <= mark.Date) ? Day(mark.Date) : null;
        var answer = new PartnerAnswer(period, isYear, "before", now.Currency, Day(now.Start.From), Text(now.Start.Owed), Text(now.Total), "0.00", isNow, null, null, lastPayment is { } paid ? Day(paid) : null, settledOn,
            [], null, 0, 0, "0.00", null, asks, "0.00", [], made, months, Kinds(sharing, Today), startsOn);
        if (Of(data, period) is not { } shown)
            return answer;

        var from = shown.Start.From;
        // Of a time that isn't over, only up to the last payment there is.
        var to = !isNow ? last : shown.Shared.Select(p => p.Row.Tx.Date).Concat(shown.Moves.Select(m => m.Date)).Concat(lastPayment is { } day ? [day] : []).Where(d => d >= from && d <= last).Max();
        var all = Spending(data, period, now.Start.From);
        return answer with
        {
            State = "counted", End = Text(shown.Total), From = Day(from), To = Day(to), Lines = Lines(sharing, shown, from, last), Joint = shown.Joint == 0 ? null : Text(shown.Joint), OtherCurrency = shown.OtherCurrency.Count,
            Unsorted = shown.Unsorted.Select(p => p.Row.Id).Distinct().Count(), UnsortedAmount = Text(Math.Abs(shown.Unsorted.Sum(p => p.Original))),
            UnsortedMonth = shown.Unsorted.Count == 0 ? null : TransactionsPage.Key(shown.Unsorted.Max(p => p.Row.Tx.Date) is var latestOpen ? YearMonth.Of(latestOpen) : default),
            Spending = Text(all.Total), Categories = SummaryPage.Lines(data, all),
        };
    }

    private static List<PartnerLine> Lines(Sharing sharing, Owed shown, DateOnly first, DateOnly last)
    {
        List<PartnerLine> lines = [new("start", Text(shown.Start.Owed), null, 0, null, null, Day(shown.Start.From))];
        Add("both", shown.Shared.Where(p => p.KindId != Sharing.ForPartner).ToList());
        Add("partner", shown.Shared.Where(p => p.KindId == Sharing.ForPartner).ToList());
        if (shown.AddedMine != 0)
        {
            var added = shown.Moves.Where(m => m.Added is not null).Select(m => m.Added!).ToList();
            lines.Add(new("made", Text(-shown.AddedMine), Text(shown.Added), added.Count, null, null, null));
        }
        Moved("paidBack", OwedMoveKind.PaidBack);
        Moved("paidPartner", OwedMoveKind.PaidPartner);
        Moved("settled", OwedMoveKind.Settled);
        return lines;

        void Add(string kind, List<LedgerPart> parts)
        {
            if (parts.Count == 0 || parts.Sum(sharing.Owes) is not (not 0 and var theirs))
                return;
            var ratios = parts.Select(p => p.KindId).Distinct().Select(sharing.Find).OfType<SharedKind>().SelectMany(k => k.Between(first, last)).Select(s => s.Mine).Distinct().ToList();
            lines.Add(new(kind, Text(theirs), Text(-parts.Sum(p => p.Whole)), parts.Select(p => p.Row.Id).Distinct().Count(), kind == "both" && ratios is [var only] ? $"{only}" : null, null, null));
        }

        void Moved(string kind, OwedMoveKind of)
        {
            var moves = shown.Moves.Where(m => m.Kind == of).ToList();
            if (moves.Sum(m => m.Effect) is not (not 0 and var effect))
                return;
            var accounts = moves.Select(m => m.Row?.Tx.Account).OfType<string>().Distinct().ToList();
            lines.Add(new(kind, Text(effect), null, moves.Count, null, accounts is [var only] ? only : null, moves is [var one] ? Day(one.Date) : null));
        }
    }

    /// <summary>What a line is made of, or a category of the shared spending ("category Id").</summary>
    public static SummaryPayments Payments(Workspace data, string period, string what)
    {
        var shown = Of(data, period) ?? throw new RefusedException("Who owes whom isn't counted for this time.");
        var sharing = data.Sharing;
        if (what.StartsWith("category ", StringComparison.Ordinal))
        {
            var id = what["category ".Length..];
            var parts = Spending(data, period, sharing.Start!.From).Parts.Where(p => p.CategoryId == id || data.Tree.LeavesUnder(id).Any(l => l.Id == p.CategoryId)).ToList();
            return new("category", data.Tree.Find(id)?.Name ?? "", Text(parts.Sum(p => p.Whole)), data.BaseCurrency, [.. parts.GroupBy(p => p.Row.Id).Select(g => SummaryPage.Payment(data, [.. g], false)).OrderByDescending(p => p.Date, StringComparer.Ordinal)]);
        }
        List<(SummaryPayment Payment, decimal Effect)> found = what switch
        {
            "both" or "partner" => [.. shown.Shared.Where(p => p.KindId == Sharing.ForPartner == (what == "partner")).GroupBy(p => p.Row.Id)
                .Select(g => (SummaryPage.Payment(data, [.. g], false) with { Effect = Text(g.Sum(sharing.Owes)) }, g.Sum(sharing.Owes)))],
            "made" => [.. shown.Moves.Where(m => m.Added is not null).Select(m => (new SummaryPayment(m.Added!.Id, m.Added.What, data.Tree.Leaf(m.Added.CategoryId) is { } leaf ? data.Tree.PathInSection(leaf.Id) : "", Text(-m.Added.Amount), m.Added.Currency, Day(m.Date), true, null, Text(m.Effect)), m.Effect))],
            "paidBack" or "paidPartner" => [.. shown.Moves.Where(m => m.Kind == (what == "paidBack" ? OwedMoveKind.PaidBack : OwedMoveKind.PaidPartner))
                .Select(m => (new SummaryPayment(m.Row!.Id, m.Row.Tx.Description, "Paying back", Text(m.Row.Tx.Amount), m.Row.Tx.Currency, Day(m.Date), false, null, Text(m.Effect)), m.Effect))],
            "settled" => [.. shown.Moves.Where(m => m.Mark is not null).Select(m => (new SummaryPayment(m.Mark!.Id, m.Mark.LetGo == 0 ? "In cash" : m.Mark.InCash == 0 ? "Let go" : "In cash, and part of it let go", "", Text(m.Effect), m.Mark.Currency, Day(m.Date), false, null, Text(m.Effect)), m.Effect))],
            _ => throw new ArgumentException($"Nobody knows '{what}'."),
        };
        return new(what, "", Text(found.Sum(f => f.Effect)), shown.Currency, [.. found.Select(f => f.Payment).OrderByDescending(p => p.Date, StringComparer.Ordinal)]);
    }

    public static PartnerTry Try(Workspace data, PartnerWish wish)
    {
        var (sharing, date) = (data.Sharing, Day(wish.Date));
        if (!sharing.HasRatio)
            throw new RefusedException("Shared costs aren't divided any more.");
        var payment = Payment(data, wish);
        var kinds = Kinds(sharing, date);
        if (sharing.Find(sharing.Resolve(payment.KindId)) is not { } kind)
            return new(null, null, null, "private", kinds);
        var yours = Text(sharing.Mine(payment.Amount, kind.Id, date));
        if (sharing.Start is not { } start)
            return new(yours, kind.Id, null, null, kinds);
        if (payment.Currency != start.Currency || date < start.From)
            return new(yours, kind.Id, null, payment.Currency != start.Currency ? "currency" : "before", kinds);
        return new(yours, kind.Id, Text(Owed.For(data, added: [.. data.PartnerPayments.Where(p => p.Id != payment.Id), payment])!.Total), null, kinds);
    }

    /// <returns>The payment's id.</returns>
    public static string Save(Workspace data, PartnerWish wish)
    {
        var payment = Payment(data, wish);
        if (!data.Sharing.HasRatio)
            throw new RefusedException("Shared costs aren't divided any more.");
        if (payment.What == "")
            throw new RefusedException("Say what it was for.");
        if (payment.Amount <= 0 || payment.Amount != Math.Round(payment.Amount, 2))
            throw new RefusedException("The amount has to be above zero, with two digits for the cents at most.");
        if (payment.CategoryId is { } category && data.Tree.SectionOf(category) != CategoryTree.Spending)
            throw new RefusedException("Choose a category of spending.");
        data.Describe(data.SavePartnerPayment(payment), $"{payment.What}, paid by {data.Sharing.Partner}, {(wish.Id is null ? "added" : "changed")}");
        return payment.Id;
    }

    public static void Delete(Workspace data, string id) =>
        data.Describe(data.DeletePartnerPayment(id), $"{data.PartnerPayments.FirstOrDefault(p => p.Id == id)?.What}, paid by {data.Sharing.Partner}, deleted");

    /// <summary>What was owed at the end of a day, which is what settling up on it is about.</summary>
    public static string OwedOn(Workspace data, string date) => Text(Owed.For(data, until: Day(date))?.Total ?? 0);

    /// <param name="owed">What the user was shown. Something can have changed since, such as from another device.</param>
    public static void Settle(Workspace data, string date, string owed, bool isLetGo)
    {
        if (data.Sharing.Start is not { } start || Day(date) < start.From)
            throw new RefusedException("Who owes whom isn't counted on that day.");
        if (OwedOn(data, date) != owed)
            throw new RefusedException("What is owed has just changed. Check it and settle again.");
        if (Number(owed) == 0)
            throw new RefusedException($"You and {data.Sharing.Partner} were even on that day.");
        data.Describe(data.SettleUp(Day(date), Number(owed), isLetGo), $"Settled up with {data.Sharing.Partner}");
    }

    public static void RemoveSettled(Workspace data, string id) => data.Describe(data.RemoveSettleMark(id), "Settling up taken back");

    /// <summary>What would be owed today from another start.</summary>
    public static string TryStart(Workspace data, string from, string owed) => Text(Owed.For(data, start: Start(data, from, owed) is var start && start.Currency == "" ? start with { Currency = data.BaseCurrency } : start)?.Total ?? 0);

    public static void SaveStart(Workspace data, string from, string owed) => data.Describe(data.SetOweStart(Start(data, from, owed)), "Starting point changed");

    public static void Stop(Workspace data) => data.Describe(data.SetOweStart(null), "Who owes whom not counted");

    // Before the first statement nothing says which currency the count is in, and it goes by the first ones that come.
    private static OweStart Start(Workspace data, string from, string owed) => new(Day(from), Number(owed), data.Sharing.Start?.Currency is { Length: > 0 } counted ? counted : data.HasBaseCurrency || Number(owed) != 0 ? data.BaseCurrency : "");

    /// <summary>The name to go by from now on, when an answer is how the app gets to know it. A bank's general wording is none.</summary>
    internal static string? PayeeOf(Workspace data, LedgerRow row) => data.Sharing.Payee != "" || !Merchant.IsNamed(row.Tx) ? null : NameOn(row);

    private static string NameOn(LedgerRow row) => row.Tx.Counterparty != "" ? row.Tx.Counterparty : row.Tx.Description;

    private static PartnerPayment Payment(Workspace data, PartnerWish wish)
    {
        var known = wish.Id is null ? null : data.PartnerPayments.FirstOrDefault(p => p.Id == wish.Id);
        // Left as it was, a kind stays as it is stored: one that was deleted can come back with an undo.
        var kind = known is not null && (wish.Kind is null || wish.Kind == data.Sharing.Resolve(known.KindId)) ? known.KindId : wish.Kind ?? data.Sharing.Resolve(wish.Category is { } category ? data.Tree.DefaultKind(category) : null);
        if (known is null && data.Sharing.Find(kind) is null)
            kind = data.Sharing.Usual?.Id;
        return new(wish.Id ?? Rules.AppRule.NewId(), Day(wish.Date), wish.What.Trim(), Number(wish.Amount), kind, wish.Category, known?.Currency ?? data.Sharing.Start?.Currency ?? data.BaseCurrency);
    }

    private static PartnerMade Made(Workspace data, PartnerPayment payment)
    {
        var kind = data.Sharing.Find(data.Sharing.Resolve(payment.KindId));
        return new(payment.Id, payment.What, Day(payment.Date), Text(payment.Amount), payment.Currency, kind is null ? null : Text(data.Sharing.Mine(payment.Amount, kind.Id, payment.Date)), kind?.Id,
            data.Tree.Leaf(payment.CategoryId) is { } leaf ? TransactionsPage.Choice(data.Tree, leaf.Id) : null);
    }

    private static List<PartnerKind> Kinds(Sharing sharing, DateOnly date) =>
        [.. sharing.PartnerChoices.Select(k => (Kind: k, k.On(date).Mine)).Select(k => new PartnerKind(k.Kind.Id, sharing.HasKinds || k.Kind.Id == Sharing.ForUser ? k.Kind.Name : Tags.Shared, $"{k.Mine}", $"{new Ratio(k.Mine.Of - k.Mine.Mine, k.Mine.Of)}", k.Kind.Id == Sharing.ForUser))];

    private static Owed? Of(Workspace data, string period) => SummaryPage.Read(period) is var (month, isYear) && isYear ? Owed.ForYear(data, month.Year) : Owed.ForMonth(data, month);

    // The same payments as Shared on Summary, from the day the count starts on.
    private static SpendingLine Spending(Workspace data, string period, DateOnly start) =>
        MonthSummary.ByCategory(data.Tree, [.. SummaryPage.Of(data, period, new(Tags.Shared, false, false))?.SpendingByCategory.Parts.Where(p => p.Row.Tx.Date >= start) ?? []]);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private static string Day(DateOnly date) => TransactionsPage.Day(date);
    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
    private static string Text(decimal amount) => TransactionsPage.Amount(amount);
}
