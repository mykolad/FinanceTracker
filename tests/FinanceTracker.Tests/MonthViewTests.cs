using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>The sentences on Summary, and its calendar and flow.</summary>
public class MonthViewTests
{
    private static string Cat(string category, string sub) => CategoryTree.SeedId("Spending", category, sub);
    private static readonly string Salary = CategoryTree.SeedId("Income", "Income", "Salary"), Pension = CategoryTree.SeedId("Investments", "Investments", "Pension");

    private sealed record Paid(DateOnly Date, decimal Amount, string Text, string Category, string? Tag = Tags.Shared);

    private static Workspace With(params IEnumerable<Paid>[] paid)
    {
        var all = paid.SelectMany(p => p).ToList();
        var w = TestWorkspace.With([.. all.Select(p => Tx(p.Amount, p.Text, date: p.Date))]);
        foreach (var g in all.Select((p, i) => (p, i)).GroupBy(x => (x.p.Category, x.p.Tag)))
            w.SetCategoryAndTag(g.Select(x => $"r{x.i}").ToList(), g.Key.Category, g.Key.Tag);
        return w;
    }

    private static IEnumerable<Paid> Monthly(string text, string category, int from, int count, decimal amount, int day, string? tag = Tags.Shared) =>
        Enumerable.Range(from, count).Select(m => new Paid(new DateOnly(2026, 1, day).AddMonths(m), amount, text, category, tag));

    // A year with a bit of everything, up to 18 December.
    private static IEnumerable<Paid>[] Year() =>
    [
        Monthly("RENT", Cat("Home loan & rent", "Rent"), 0, 12, -950, 1), Monthly("SALARY", Salary, 0, 11, 3450, 25, null), Monthly("PENSION", Pension, 0, 12, -400, 10, null),
        Monthly("EXAMPLE MUSIC", Cat("Subscriptions", "Streaming"), 10, 2, -10.99m, 3, Tags.Private), Monthly("EXAMPLE CLOUD", Cat("Subscriptions", "Cloud"), 0, 10, -2, 12, Tags.Private),
        Monthly("EXAMPLE CLOUD", Cat("Subscriptions", "Cloud"), 10, 2, -3, 12, Tags.Private), Monthly("EXAMPLE GYM", Cat("Health & Beauty", "Sport"), 0, 11, -39, 5, Tags.Private),
        Enumerable.Range(0, 10).Select(m => new Paid(new DateOnly(2026, 1, 18).AddMonths(m), m % 2 == 0 ? -680 - m : -720 + m, "EXAMPLE SHOP", Cat("Groceries", "Supermarket"))), [new(new(2026, 11, 18), -844, "EXAMPLE SHOP", Cat("Groceries", "Supermarket")), new(new(2026, 12, 18), -90, "EXAMPLE SHOP", Cat("Groceries", "Supermarket"))],
        Enumerable.Range(0, 11).Select(m => new Paid(new DateOnly(2026, 1, 20).AddMonths(m), m == 0 ? -180 : m == 10 ? -195 : -228, "EXAMPLE CAFE", Cat("Eating out", "Restaurant"))),
    ];

    private static readonly YearMonth November = new(2026, 11), December = new(2026, 12);

    [Fact]
    public void November_has_a_sentence_of_each_kind()
    {
        using var w = With(Year());
        var said = MonthSentences.For(w, November);
        Assert.Equal((false, false), (said.IsIncomplete, said.IsWaiting));
        Assert.Collection(said.Sentences,
            s => Assert.Equal(("EXAMPLE CLOUD", 2m, 3m, 12m), (((PriceSentence)s).Payment.Merchant, ((PriceSentence)s).Change.From, ((PriceSentence)s).Change.To, s.PerYear)),
            s => Assert.Equal("EXAMPLE MUSIC", ((NewSentence)s).Payment.Merchant),
            s => Assert.Equal(("Groceries", 844m, 699.5m), (((AverageSentence)s).Name, ((AverageSentence)s).Spent, ((AverageSentence)s).Average)),
            s => Assert.Equal(("Eating out", 195m, true, new YearMonth(2026, 1)), (((ExtremeSentence)s).Name, ((ExtremeSentence)s).Spent, ((ExtremeSentence)s).IsLowest, ((ExtremeSentence)s).Since)));
    }

    [Fact]
    public void Only_the_chosen_tag_is_talked_about_and_a_kind_can_be_turned_off()
    {
        using var w = With(Year());
        Assert.Equal([SentenceKind.Price, SentenceKind.New], MonthSentences.For(w, November, Tags.Private).Sentences.Select(s => s.Kind));
        Assert.Equal([SentenceKind.Average, SentenceKind.Extreme], MonthSentences.For(w, November, Tags.Shared).Sentences.Select(s => s.Kind));
        var undo = w.SetTold([SentenceKind.Price], false);
        Assert.DoesNotContain(MonthSentences.For(w, November).Sentences, s => s.Kind == SentenceKind.Price);
        w.Undo(undo);
        Assert.Contains(MonthSentences.For(w, November).Sentences, s => s.Kind == SentenceKind.Price);
    }

    [Fact]
    public void A_month_still_going_says_what_did_not_come_and_what_will()
    {
        using var w = With(Year());
        var said = MonthSentences.For(w, December);
        Assert.True(said.IsIncomplete);
        Assert.Equal("EXAMPLE GYM", Assert.IsType<MissingSentence>(said.Sentences[0]).Payment.Merchant);
        var expected = Assert.IsType<ExpectedSentence>(said.Sentences[1]);
        Assert.Equal((3450m, 228m), (expected.In, expected.Out));
        Assert.Equal(["EXAMPLE CAFE", "SALARY"], expected.Payments.Select(p => p.Payment.Merchant));
        Assert.Equal(2, said.Sentences.Count);
    }

    [Fact]
    public void With_too_few_months_nothing_is_compared_and_a_quiet_month_says_nothing()
    {
        using var w = With(Monthly("RENT", Cat("Home loan & rent", "Rent"), 0, 3, -950, 30));
        Assert.True(MonthSentences.For(w, new(2026, 2)).IsEmpty);
        using var longer = With(Monthly("RENT", Cat("Home loan & rent", "Rent"), 0, 9, -950, 1));
        Assert.True(MonthSentences.For(longer, new(2026, 6)).IsEmpty);
    }

    [Fact]
    public void Events_are_left_out_of_both_sides()
    {
        using var w = With([.. Year(), [new(new(2026, 11, 14), -300, "HOTEL", Cat("Travel", "Hotels"))]]);
        w.SetEvent([w.Rows.Single(r => r.Tx.Description == "HOTEL").Id], w.AddEvent("Trip").Id);
        var (all, ordinary) = (MonthSummary.For(w, November), MonthSummary.For(w, November, leaveOutEvents: true));
        Assert.Equal((300m, 300m), (ordinary.Spending - all.Spending, ordinary.AllEvents.Total));
        Assert.DoesNotContain(ordinary.SpendingByCategory.Children, c => c.Name == "Travel");
        Assert.Equal(all.Spending, MonthSummary.For(w, November, Tags.Private).Spending);
        Assert.Equal(52.99m, MonthSummary.For(w, November, Tags.Private).SpendingByCategory.Total);
    }

    [Fact]
    public void The_calendar_shades_by_the_month_itself_and_shows_what_is_expected()
    {
        using var w = With(Year());
        var december = MonthCalendar.For(w, MonthSummary.For(w, December));
        Assert.Equal((31, 1), (december.Days.Count, december.Before));
        Assert.Equal((4, 950m, "RENT"), (december.Days[0].Level, december.Days[0].Spent, december.Days[0].Regular.Single().Merchant));
        Assert.Equal((0, 1), (december.Days[1].Level, december.Days[11].Level));
        Assert.Equal((true, false), (december.Days[17].IsKnown, december.Days[18].IsKnown));
        Assert.True(december.Days[24].Expected.Single().IsIncome);
        Assert.Equal([5m, 10m, 90m], MonthCalendar.For(w, MonthSummary.For(w, December)).Limits);
        // With a tag there is no income.
        Assert.All(MonthCalendar.For(w, MonthSummary.For(w, December, Tags.Shared)).Days, d => Assert.Equal((0m, 0), (d.Income, d.Expected.Count(e => e.IsIncome))));
    }

    [Fact]
    public void A_month_is_complete_when_every_account_in_use_has_it_and_nothing_is_due()
    {
        static Transaction On(DateOnly date, string account, string text = "SHOP", decimal amount = -10) => Tx(amount, text, date: date, account: account);
        static IEnumerable<Transaction> Daily(string account, DateOnly end) => Enumerable.Range(0, 200).Select(i => new DateOnly(2026, 1, 1).AddDays(i * 2)).TakeWhile(d => d <= end).Select(d => On(d, account));
        bool IsComplete(YearMonth month, params IEnumerable<Transaction>[] rows)
        {
            using var w = TestWorkspace.With([.. rows.SelectMany(r => r)]);
            return MonthSentences.IsComplete(w, month);
        }
        Assert.True(IsComplete(new(2026, 4), Daily("A", new(2026, 4, 30))));
        // The other account stops halfway, also when the first one goes on into the next month.
        Assert.False(IsComplete(new(2026, 4), Daily("A", new(2026, 5, 9)), Daily("B", new(2026, 4, 15))));
        Assert.True(IsComplete(new(2026, 4), Daily("A", new(2026, 6, 20)), Daily("B", new(2026, 4, 15))));
        // An account with a row now and then says nothing about how far its statement goes.
        Assert.True(IsComplete(new(2026, 4), Daily("A", new(2026, 4, 30)), [On(new(2026, 4, 2), "Savings")]));
        // One that is used every few days can be quiet at the end, but not for longer than it was before.
        IEnumerable<Transaction> Weekly(DateOnly end) => Enumerable.Range(0, 60).Select(i => new DateOnly(2026, 1, 1).AddDays(i / 2 * 5 + i % 2)).TakeWhile(d => d <= end).Select(d => On(d, "B"));
        Assert.True(IsComplete(new(2026, 4), Daily("A", new(2026, 4, 30)), Weekly(new(2026, 4, 27))));
        Assert.False(IsComplete(new(2026, 4), Daily("A", new(2026, 4, 30)), Weekly(new(2026, 4, 22))));
        // The rent always comes on the last day.
        var rent = Enumerable.Range(1, 4).Select(m => On(new(2026, m, DateTime.DaysInMonth(2026, m)), "A", "RENT", -900)).ToList();
        Assert.False(IsComplete(new(2026, 4), Daily("A", new(2026, 4, 29)), rent.Take(3)));
        Assert.True(IsComplete(new(2026, 4), Daily("A", new(2026, 4, 29)), rent));
    }

    [Fact]
    public void What_the_bank_says_of_its_period_counts_for_the_days_without_a_payment()
    {
        var rows = Enumerable.Range(1, 20).Select(d => Tx(-10, "SHOP", date: new(2026, 10, d), account: "A")).Append(Tx(-5, "SHOP", date: new(2026, 10, 31), account: "B")).ToList();
        YearMonth october = new(2026, 10);
        Assert.Equal([("A", new DateOnly(2026, 10, 20))], new StatementCoverage(rows).Behind(october));
        StatementCoverage Until(int day) => new(rows, new Dictionary<(string, string), DateOnly> { [("SEB", "A")] = new(2026, 10, day) });
        Assert.Equal(new DateOnly(2026, 10, 31), Until(31).KnownUntil(october));
        // Before the month is over nobody knows yet that its last days are quiet, and a gap is the days between two payments.
        var weekly = Enumerable.Range(0, 9).Select(i => Tx(-10, "SHOP", date: new DateOnly(2026, 10, 25).AddDays(-7 * i), account: "A")).Concat(Enumerable.Range(0, 8).Select(_ => Tx(-1, "SHOP", date: new(2026, 10, 25), account: "A"))).ToList();
        Assert.Equal([new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 31)], new[] { 25, 32 }.Select(d => new StatementCoverage(weekly, today: new DateOnly(2026, 9, 30).AddDays(d)).KnownUntil(october)));
        Assert.Equal(new DateOnly(2026, 10, 24), new StatementCoverage(weekly.Select(t => Tx(-10, "SHOP", date: t.Date.AddDays(-1), account: "A")).ToList()).KnownUntil(october));
        // It says that the last days aren't in it, so they aren't taken for quiet ones.
        Assert.Equal(new DateOnly(2026, 10, 30), Until(30).KnownUntil(october));
        Assert.Equal(new DateOnly(2026, 10, 20), Until(10).KnownUntil(october));
        // It was made on the 20th, which wasn't over. The newest date there is stays that of B.
        Assert.Equal((new DateOnly(2026, 10, 19), new DateOnly(2026, 10, 31)), (Until(19).KnownUntil(october), Until(19).End));
        // Of another bank with an account of that name it says nothing, but of one that is hardly used it does.
        Assert.Equal(new DateOnly(2026, 10, 20), new StatementCoverage(rows, new Dictionary<(string, string), DateOnly> { [("Other", "A")] = new(2026, 10, 31) }).KnownUntil(october));
        var few = rows.TakeLast(1).Append(Tx(-5, "SHOP", date: new(2026, 10, 3), account: "C")).ToList();
        Assert.Equal(new DateOnly(2026, 10, 12), new StatementCoverage(few, new Dictionary<(string, string), DateOnly> { [("SEB", "C")] = new(2026, 10, 12) }).KnownUntil(october));
    }

    [Fact]
    public void The_months_side_by_side_add_up_as_the_summary_and_name_the_biggest_change()
    {
        using var w = With(Year());
        var shown = MonthsInOut.For(w, November);
        Assert.Equal(Enumerable.Range(6, 6).Select(m => new YearMonth(2026, m)), shown.Months.Select(m => m.Month));
        var s = MonthSummary.For(w, November);
        Assert.Equal((s.Income, -s.Spending, s.Invested, true), (shown.Months[^1].Income, shown.Months[^1].Spent, shown.Months[^1].Invested, shown.Months[^1].HasData));
        Assert.Equal(("Groceries", 133m), (shown.Change!.Value.Name, shown.Change.Value.By));
        // The card above says it of Groceries already.
        Assert.Null(MonthsInOut.For(w, November, said: MonthSentences.For(w, November)).Change);
        // December isn't complete.
        Assert.Null(MonthsInOut.For(w, December).Change);
        // Nothing of that tag in either month.
        Assert.Null(MonthsInOut.For(w, November, Tags.Private).Change);
        // The first month there is stands alone.
        var first = MonthsInOut.For(w, new(2026, 1));
        Assert.Equal((1, null), (first.Months.Count, first.Change));
        // Another ratio is no change of what things cost.
        w.SharesCosts = true;
        w.StartSharing("Anna", Ratio.Half);
        w.SetRatio(Sharing.FirstKind, new(2026, 11, 1), new Ratio(1, 4));
        var mine = MonthsInOut.For(w, November, mine: true);
        Assert.Equal((true, ("Groceries", 133m)), (mine.ComparesWhole, (mine.Change!.Value.Name, mine.Change.Value.By)));
    }

    [Fact]
    public void Regular_payments_of_an_event_are_left_out_with_it()
    {
        using var w = With(Year());
        w.SetEvent(w.Rows.Where(r => r.Tx.Description == "EXAMPLE MUSIC").Select(r => r.Id), w.AddEvent("Course").Id);
        Assert.Contains(MonthSentences.For(w, November).Sentences, s => s is NewSentence);
        Assert.DoesNotContain(MonthSentences.For(w, November, leaveOutEvents: true).Sentences, s => s is NewSentence);
    }

    [Fact]
    public void A_split_payment_has_its_share_under_each_tag()
    {
        using var w = With(Year());
        var streaming = Cat("Subscriptions", "Streaming");
        foreach (var row in w.Rows.Where(r => r.Tx.Description == "EXAMPLE MUSIC").ToList())
            w.Split(row, [new SplitLine(streaming, Tags.Shared, -8), new SplitLine(streaming, Tags.Private, -2.99m)]);
        decimal New(string? tag) => MonthSentences.For(w, November, tag).Sentences.OfType<NewSentence>().Single().Payment.Amount;
        Assert.Equal((10.99m, 8m, 2.99m), (New(null), New(Tags.Shared), New(Tags.Private)));
    }

    [Fact]
    public void A_sentence_goes_by_the_tag_of_the_payment_it_is_about()
    {
        using var w = With(Year());
        w.SetTag(w.Rows.Where(r => r.Month == November && r.Tx.Description == "EXAMPLE CLOUD").Select(r => r.Id).ToList(), Tags.Shared);
        bool Says(string tag) => MonthSentences.For(w, November, tag).Sentences.Any(s => s is PriceSentence);
        Assert.Equal((true, false), (Says(Tags.Shared), Says(Tags.Private)));
    }

    [Fact]
    public void What_an_account_that_is_behind_would_have_paid_is_not_expected_tomorrow()
    {
        static Transaction On(DateOnly date, string account, string text, decimal amount) => Tx(amount, text, date: date, account: account);
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 3).Select(m => On(new(2026, m, 5), "Card", "EXAMPLE MUSIC", -11)), .. Enumerable.Range(0, 100).Select(i => On(new DateOnly(2026, 1, 1).AddDays(i * 2), "A", "SHOP", -10 - i)), On(new(2026, 7, 20), "A", "SHOP", -3)]);
        Assert.Empty(ExpectedPayment.In(w, new(2026, 7)));
    }

    [Fact]
    public void Of_a_payment_partly_for_an_event_the_rest_counts()
    {
        using var w = With(Year());
        var (streaming, id) = (Cat("Subscriptions", "Streaming"), w.AddEvent("Course").Id);
        foreach (var row in w.Rows.Where(r => r.Tx.Description == "EXAMPLE MUSIC").ToList())
            w.Split(row, [new SplitLine(streaming, Tags.Shared, -8), new SplitLine(streaming, Tags.Private, -2.99m)], [null, id]);
        List<NewSentence> New(string? tag) => MonthSentences.For(w, November, tag, leaveOutEvents: true).Sentences.OfType<NewSentence>().ToList();
        Assert.Equal((8m, 8m, 0), (New(null).Single().Payment.Amount, New(Tags.Shared).Single().Payment.Amount, New(Tags.Private).Count));
    }

    [Fact]
    public void Later_payments_do_not_change_what_a_month_says()
    {
        using var w = With([.. Year()[..1], Monthly("EXAMPLE MUSIC", Cat("Subscriptions", "Streaming"), 5, 3, -10, 3), Monthly("EXAMPLE MUSIC", Cat("Subscriptions", "Streaming"), 8, 3, -12, 3), Monthly("EXAMPLE GYM", Cat("Health & Beauty", "Sport"), 0, 6, -39, 5), Monthly("EXAMPLE GYM", Cat("Health & Beauty", "Sport"), 8, 4, -39, 5)]);
        Assert.Equal(10m, MonthSentences.For(w, new(2026, 6)).Sentences.OfType<NewSentence>().Single().Payment.Amount);
        // The gym didn't come in July and August, and did again after that. That is said once.
        var missed = MonthSentences.For(w, new(2026, 7)).Sentences.OfType<MissingSentence>().Single();
        Assert.Equal(("EXAMPLE GYM", new DateOnly(2026, 7, 5)), (missed.Payment.Merchant, missed.Date));
        Assert.Empty(MonthSentences.For(w, new(2026, 8)).Sentences.OfType<MissingSentence>());
    }

    [Fact]
    public void Another_split_of_a_bill_is_not_a_new_price_for_the_part_that_stayed()
    {
        var category = Cat("Subscriptions", "Streaming");
        using var w = With([.. Year()[..1], Monthly("EXAMPLE MEDIA", category, 0, 6, -100, 3), Monthly("EXAMPLE MEDIA", category, 6, 6, -120, 3)]);
        foreach (var row in w.Rows.Where(r => r.Tx.Description == "EXAMPLE MEDIA").ToList())
            w.Split(row, [new SplitLine(category, Tags.Shared, -80), new SplitLine(category, Tags.Private, row.Tx.Amount + 80)]);
        List<PriceChange> Says(string? tag) => MonthSentences.For(w, new(2026, 7), tag).Sentences.OfType<PriceSentence>().Select(s => s.Change).ToList();
        Assert.Empty(Says(Tags.Shared));
        Assert.Equal((20m, 40m, 100m, 120m), (Says(Tags.Private)[0].From, Says(Tags.Private)[0].To, Says(null)[0].From, Says(null)[0].To));
    }

    [Fact]
    public void A_refund_in_the_same_deposit_does_not_lower_the_expected_income()
    {
        using var w = With(Year());
        var id = w.AddEvent("Trip").Id;
        var last = w.Rows.First(r => r.Month == November && r.Tx.Description == "SALARY");
        w.Split(last, [new SplitLine(Salary, null, 3350), new SplitLine(Cat("Travel", "Hotels"), Tags.Shared, 100)], [null, id]);
        var expected = ExpectedPayment.In(w, December, leaveOutEvents: true).Single(e => e.IsIncome).Payment;
        Assert.Equal(w.RepeatIncome.All.Single().Amount, expected.Amount);
    }

    [Fact]
    public void A_bill_that_varies_is_missed_at_what_it_was_until_then()
    {
        decimal[] amounts = [60, 70, 80, 65, 75, 0, 200, 210, 190, 220];
        using var w = With([.. Year()[..1], amounts.Select((a, m) => new Paid(new(2026, m + 1, 12), -a, "EXAMPLE POWER", Cat("Utilities", "Electricity"))).Where(p => p.Amount != 0)]);
        Assert.Equal(70m, MonthSentences.For(w, new(2026, 6)).Sentences.OfType<MissingSentence>().Single().Payment.Amount);
    }

    [Fact]
    public void Money_back_within_a_bill_is_not_a_cost_of_its_own()
    {
        var category = Cat("Subscriptions", "Streaming");
        using var w = With([.. Year()[..1], Monthly("EXAMPLE MEDIA", category, 0, 6, -100, 3)]);
        foreach (var row in w.Rows.Where(r => r.Tx.Description == "EXAMPLE MEDIA").ToList())
            w.Split(row, [new SplitLine(category, Tags.Shared, -120), new SplitLine(category, Tags.Private, 20)]);
        var media = w.Repeats.All.Single(p => p.Merchant == "EXAMPLE MEDIA");
        Assert.Equal((120m, null), (media.For(Tags.Shared)!.Amount, media.For(Tags.Private)));
    }

    [Fact]
    public void Next_to_nothing_is_no_average_to_compare_with()
    {
        using var w = With([.. Year()[..1], [new(new(2026, 1, 9), -0.01m, "SHOP", Cat("Shopping", "Clothing")), new(new(2026, 6, 9), -100, "SHOP", Cat("Shopping", "Clothing"))]]);
        Assert.DoesNotContain(MonthSentences.For(w, new(2026, 6)).Sentences, s => s is AverageSentence);
    }

    [Fact]
    public void An_event_that_only_got_money_back_is_still_in_the_month()
    {
        using var w = With(Year());
        var id = w.AddEvent("Trip").Id;
        w.SetEvent([w.Rows.First(r => r.Month == November && r.Tx.Description == "SALARY").Id], id);
        var month = MonthSummary.For(w, November);
        Assert.Equal((0, id), (month.AllEvents.Events.Count, month.EventIds.Single()));
        Assert.Equal(0m, MonthSummary.For(w, November, leaveOutEvents: true).Income);
    }

    [Fact]
    public void Income_that_was_returned_flows_out_and_tiny_blocks_fit()
    {
        using var w = With([[new(new(2026, 1, 5), -100, "SALARY BACK", Salary, null), new(new(2026, 1, 6), -100, "RENT", Cat("Home loan & rent", "Rent"))]]);
        var flow = Flow(w, new(2026, 1));
        Assert.Equal((200m, 200m), (flow.FromSavings, flow.Nodes.Where(n => n.Column == 1).Sum(n => n.Value)));
        Assert.Contains(flow.Nodes, n => n.Kind == FlowKind.Returned);

        string[] leaves = ["Salary", "Rent income", "Tax refund", "Other income"];
        using var tiny = With(leaves.Select((l, i) => new Paid(new(2026, 1, 2 + i), i == 0 ? 10000 : 0.5m, "IN " + (char)('A' + i), CategoryTree.SeedId("Income", "Income", l), null)), [new(new(2026, 1, 6), -100, "RENT", Cat("Home loan & rent", "Rent"))]);
        var small = Flow(tiny, new(2026, 1));
        small.Place(100, 10);
        Assert.All(small.Nodes, n => Assert.True(n.Height >= 2 && n.Top + n.Height <= 90.01));
    }

    private static MoneyFlow Flow(Workspace w, YearMonth month, string? tag = null, string? chosen = null) =>
        MoneyFlow.For(MonthSummary.For(w, month, tag), w.Tree, w.Rows.Where(r => r.Month == month).SelectMany(r => r.Parts).Where(p => p.SectionId == CategoryTree.Income), chosen);

    [Fact]
    public void What_flows_in_flows_out()
    {
        using var w = With(Year());
        var flow = Flow(w, November, chosen: CategoryTree.SeedId("Spending", "Home loan & rent"));
        Assert.Equal(["Salary", "Spending", "Invested", "Left over", "Home loan & rent", "Groceries", "Eating out", "Other", "Rent"], flow.Nodes.Select(n => n.Name));
        Assert.Equal((2, 52.99m), (flow.Nodes.Single(n => n.Id == MoneyFlow.Other).Members, flow.Nodes.Single(n => n.Id == MoneyFlow.Other).Value));
        foreach (var column in new[] { 0, 1 })
            Assert.Equal(3450m, flow.Nodes.Where(n => n.Column == column).Sum(n => n.Value));
        flow.Place(420, 14);
        Assert.All(flow.Nodes, n => Assert.True(n.Top >= 10 && n.Top + n.Height <= 411));
        Assert.All(flow.Links.GroupBy(l => l.From), g => Assert.Equal(g.Key.Height, g.Sum(l => l.FromHeight), 3));
        Assert.Equal(["Groceries", "Eating out", "Home loan & rent"], Flow(w, November, Tags.Shared).Nodes.Skip(1).Select(n => n.Name).OrderBy(n => n switch { "Groceries" => 0, "Eating out" => 1, _ => 2 }));
        Assert.Equal("Shared spending", Flow(w, November, Tags.Shared).Nodes[0].Name);
    }

    [Fact]
    public void More_out_than_in_comes_from_savings_and_a_category_with_refunds_only_is_named()
    {
        using var w = With(Monthly("SALARY", Salary, 0, 1, 1000, 25, null), Monthly("RENT", Cat("Home loan & rent", "Rent"), 0, 1, -1500, 1), Monthly("SHOP", Cat("Shopping", "Clothing"), 0, 1, 100, 5));
        var flow = Flow(w, new(2026, 1));
        Assert.Equal((400m, "From savings", "Shopping"), (flow.FromSavings, flow.Nodes[1].Name, flow.Refunded.Single().Name));
        flow.Place(400, 14);
        // The category is worth more than the spending it comes from, so the two ends differ.
        var link = flow.Links.Single(l => l.To.Name == "Home loan & rent");
        Assert.True(link.ToHeight > link.FromHeight);
        Assert.True(Flow(w, new(2026, 5)).IsEmpty);
    }
}
