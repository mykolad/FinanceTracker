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
        Monthly("RENT", Cat("Home", "Rent"), 0, 12, -950, 1), Monthly("SALARY", Salary, 0, 11, 3450, 25, null), Monthly("PENSION", Pension, 0, 12, -400, 10, null),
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
        Assert.Equal((false, 0), (said.IsIncomplete, said.TooFew.Count));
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
        using var w = With(Monthly("RENT", Cat("Home", "Rent"), 0, 3, -950, 30));
        Assert.Equal([new YearMonth(2026, 1), new YearMonth(2026, 2)], MonthSentences.For(w, new(2026, 2)).TooFew);
        using var longer = With(Monthly("RENT", Cat("Home", "Rent"), 0, 9, -950, 1));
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

    private static MoneyFlow Flow(Workspace w, YearMonth month, string? tag = null, string? chosen = null) =>
        MoneyFlow.For(MonthSummary.For(w, month, tag), w.Tree, w.Rows.Where(r => r.Month == month).SelectMany(r => r.Parts).Where(p => p.SectionId == CategoryTree.Income), chosen);

    [Fact]
    public void What_flows_in_flows_out()
    {
        using var w = With(Year());
        var flow = Flow(w, November, chosen: CategoryTree.SeedId("Spending", "Home"));
        Assert.Equal(["Salary", "Spending", "Invested", "Left over", "Home", "Groceries", "Eating out", "Other", "Rent"], flow.Nodes.Select(n => n.Name));
        Assert.Equal((2, 52.99m), (flow.Nodes.Single(n => n.Id == MoneyFlow.Other).Members, flow.Nodes.Single(n => n.Id == MoneyFlow.Other).Value));
        foreach (var column in new[] { 0, 1 })
            Assert.Equal(3450m, flow.Nodes.Where(n => n.Column == column).Sum(n => n.Value));
        flow.Place(420, 14);
        Assert.All(flow.Nodes, n => Assert.True(n.Top >= 10 && n.Top + n.Height <= 411));
        Assert.All(flow.Links.GroupBy(l => l.From), g => Assert.Equal(g.Key.Height, g.Sum(l => l.FromHeight), 3));
        Assert.Equal(["Groceries", "Eating out", "Home"], Flow(w, November, Tags.Shared).Nodes.Skip(1).Select(n => n.Name).OrderBy(n => n switch { "Groceries" => 0, "Eating out" => 1, _ => 2 }));
        Assert.Equal("Shared spending", Flow(w, November, Tags.Shared).Nodes[0].Name);
    }

    [Fact]
    public void More_out_than_in_comes_from_savings_and_a_category_with_refunds_only_is_named()
    {
        using var w = With(Monthly("SALARY", Salary, 0, 1, 1000, 25, null), Monthly("RENT", Cat("Home", "Rent"), 0, 1, -1500, 1), Monthly("SHOP", Cat("Shopping", "Clothing"), 0, 1, 100, 5));
        var flow = Flow(w, new(2026, 1));
        Assert.Equal((400m, "From savings", "Shopping"), (flow.FromSavings, flow.Nodes[1].Name, flow.Refunded.Single().Name));
        flow.Place(400, 14);
        // The category is worth more than the spending it comes from, so the two ends differ.
        var link = flow.Links.Single(l => l.To.Name == "Home");
        Assert.True(link.ToHeight > link.FromHeight);
        Assert.True(Flow(w, new(2026, 5)).IsEmpty);
    }
}
