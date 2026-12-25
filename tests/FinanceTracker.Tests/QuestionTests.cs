using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public sealed class QuestionTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 22);

    private readonly Workspace _workspace;
    private readonly string _trip;

    public QuestionTests()
    {
        static Transaction On(int month, int day, decimal amount, string text, string currency = "EUR") => Tx(amount, text, date: new DateOnly(2026, month, day), currency: currency);
        _workspace = TestWorkspace.With(On(10, 5, -50m, "QUIBBLE"), On(10, 6, 10m, "QUIBBLE"), On(11, 5, -30m, "QUIBBLE"), On(11, 7, -100m, "ZORBLE"), On(11, 25, 2000m, "WORK"),
            On(12, 3, -7m, "QUIBBLE"), On(11, 8, -9m, "NOBODY KNOWS"), On(11, 9, -8m, "QUIBBLE", "USD"), On(7, 10, -400m, "HOTEL"), On(3, 2, -200m, "FLIGHT"), On(11, 10, -500m, "MOVE"));
        _workspace.SetCategory(["r0", "r1", "r2", "r5", "r7"], TestWorkspace.Supermarket);
        _workspace.SetCategory(["r3"], TestWorkspace.Restaurant);
        _workspace.SetCategory(["r4"], CategoryTree.SeedId("Income", "Income", "Salary"));
        _workspace.SetCategory(["r8"], CategoryTree.SeedId("Spending", "Travel", "Hotels"));
        _workspace.SetCategory(["r9"], CategoryTree.SeedId("Spending", "Travel", "Flights & ferries"));
        _workspace.SetCategory(["r10"], CategoryTree.OwnAccounts);
        _trip = _workspace.AddEvent("Lake Garda").Id;
        _workspace.SetEvent(["r8", "r9"], _trip);
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("How much did we spend on the car this year?", "Transport", "Transport", null)]
    [InlineData("How much did we spend on travel?", "Travel", "Travel", null)]
    [InlineData("How much did we spend on public transport?", "Transport", "Transport", "Public transport")]
    [InlineData("How much did we spend on car insurance?", "Transport", "Transport", "Car insurance")]
    public void A_category_stays_as_wide_as_the_question_has_it(string question, string answer, string category, string? kind)
    {
        var asked = Ask(question, Says("spent", answer))!;
        Assert.Equal((Wanted.Spent, kind is null ? CategoryTree.SeedId("Spending", category) : CategoryTree.SeedId("Spending", category, kind)), (asked.Wanted, asked.Search.CategoryId));
    }

    [Theory]
    [InlineData("How many euros did we spend in November?")]
    [InlineData("How many EUR did we spend in November?")]
    [InlineData("How much did we spend in Nov?")]
    public void An_amount_of_money_is_no_count_and_a_short_month_no_shop(string question)
    {
        var asked = Ask(question, Says("spent"))!;
        Assert.Equal((Wanted.Spent, "", CategoryTree.Spending), (asked.Wanted, asked.Search.Text ?? "", asked.Search.CategoryId));
        Assert.Equal(new DateOnly(2026, 11, 1), asked.Search.From);
        Assert.Equal(Wanted.Count, Ask("How many times did we eat out in November?", Says("spent", "Eating out"))!.Wanted);
    }

    private static string Says(string want, string category = "", string name = "", string @event = "") =>
        $$"""{"when": "some time", "want": "{{want}}", "category": "{{category}}", "name": "{{name}}", "event": "{{@event}}"} (Note: more words)""";

    private LedgerQuestion? Ask(string question, string answer) => LedgerQuestion.Understand(answer, question, _workspace, Today);
    private Answer Answered(string question, string answer) => Answer.For(_workspace, Ask(question, answer)!);

    [Theory]
    [InlineData("in October", "2026-10-01", "2026-10-31")]
    [InlineData("in october 2024", "2024-10-01", "2024-10-31")]
    [InlineData("last March", "2026-03-01", "2026-03-31")]
    [InlineData("last December", "2025-12-01", "2025-12-31")]
    [InlineData("in December", "2026-12-01", "2026-12-31")]
    [InlineData("last month", "2026-11-01", "2026-11-30")]
    [InlineData("this month", "2026-12-01", "2026-12-31")]
    [InlineData("this year so far", "2026-01-01", "2026-12-31")]
    [InlineData("last year", "2025-01-01", "2025-12-31")]
    [InlineData("in 2024", "2024-01-01", "2024-12-31")]
    [InlineData("since August", "2026-08-01", "2026-12-22")]
    [InlineData("since 5 November", "2026-11-05", "2026-12-22")]
    [InlineData("since November 5th, 2025", "2025-11-05", "2026-12-22")]
    [InlineData("from 5 November", "2026-11-05", "2026-12-22")]
    [InlineData("from November", "2026-11-01", "2026-12-22")]
    [InlineData("from November 2025", "2025-11-01", "2026-12-22")]
    [InlineData("from November onwards", "2026-11-01", "2026-12-22")]
    [InlineData("from November until today", "2026-11-01", "2026-12-22")]
    [InlineData("from 2025", "2025-01-01", "2026-12-22")]
    [InlineData("from last month", "2026-11-01", "2026-12-22")]
    [InlineData("on expenses from November", "2026-11-01", "2026-11-30")]
    [InlineData("on payments from last month", "2026-11-01", "2026-11-30")]
    [InlineData("since last summer", "2026-06-01", "2026-12-22")]
    [InlineData("since last month", "2026-11-01", "2026-12-22")]
    [InlineData("from March 2025 to May", "2025-03-01", "2025-05-31")]
    [InlineData("from November 2025 to February", "2025-11-01", "2026-02-28")]
    [InlineData("since 2025", "2025-01-01", "2026-12-22")]
    [InlineData("from March to May", "2026-03-01", "2026-05-31")]
    [InlineData("between November and February 2026", "2025-11-01", "2026-02-28")]
    [InlineData("in the last 3 months", "2026-09-01", "2026-11-30")]
    [InlineData("in the past year", "2025-12-23", "2026-12-22")]
    [InlineData("the last two weeks", "2026-12-09", "2026-12-22")]
    [InlineData("on 5 March", "2026-03-05", "2026-03-05")]
    [InlineData("on March 5th, 2025", "2025-03-05", "2025-03-05")]
    [InlineData("in the first quarter", null, null)]
    [InlineData("in the first quarter of 2026", "2026-01-01", "2026-03-31")]
    [InlineData("in Q3", "2026-07-01", "2026-09-30")]
    [InlineData("in the first half of the year", "2026-01-01", "2026-06-30")]
    [InlineData("last summer", "2026-06-01", "2026-08-31")]
    [InlineData("last winter", "2025-12-01", "2026-02-28")]
    [InlineData("this winter", "2026-12-01", "2027-02-28")]
    [InlineData("this weekend", "2026-12-26", "2026-12-27")]
    [InlineData("this week", "2026-12-21", "2026-12-27")]
    [InlineData("last weekend", "2026-12-19", "2026-12-20")]
    [InlineData("yesterday", "2026-12-21", "2026-12-21")]
    [InlineData("on 31 February", "2026-02-01", "2026-02-28")]
    [InlineData("at the marketplace, may I ask", null, null)]
    [InlineData("on the car", null, null)]
    public void Reads_the_time_a_question_is_about(string words, string? from, string? to)
    {
        var found = SpokenPeriod.Find($"How much did we spend {words}?", Today);
        if (from is null)
            Assert.Empty(found);
        else
            Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to!)), (Assert.Single(found).From, found[0].To));
    }

    [Fact]
    public void Payments_in_other_currencies_count_converted_as_in_Summary()
    {
        // r7 is 8 dollars, and worth 4 euros here. r11 is split, with a line that is a transfer.
        _workspace.AddImport(new Importing.ImportRecord("usd", "usd.csv", "SEB", "", "2026-11-01", "2026-11-30", 1, 1, 0, []), [Tx(-20m, "QUIBBLE", date: new DateOnly(2026, 11, 9), currency: "USD").WithId("r11")]);
        _workspace.Split(_workspace.Rows.Single(r => r.Tx.Amount == -20m), [new(TestWorkspace.Supermarket, null, -12m), new(CategoryTree.OwnAccounts, null, -8m)]);
        _workspace.UseRates(EcbRates.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Date,USD,\n2026-11-09,2,"))));
        var november = MonthSummary.For(_workspace, new(2026, 11));
        var spent = Answered("How much did we spend in November?", Says("spent"));
        Assert.Equal((140m, -november.Spending, 0), (spent.Amount, spent.Amount, spent.OtherCurrency));
        Assert.Equal(spent.Amount, -spent.Hits.Sum(h => h.Amount));
        Assert.Equal(("EUR", -140m, 0m), Assert.Single(new SearchResult(spent.Hits).Totals));
        var left = Answered("What was left over in November?", Says("left"));
        Assert.Equal((november.Net, november.Net), (left.Amount, left.Hits.Sum(h => h.Amount)));
        Assert.Equal(4m + 6m + 30m, Answered("How much did we spend at Quibble in November?", Says("spent", "", "Quibble")).Amount);
        // A search is of what the bank has.
        Assert.Equal([-20m, -8m], new RowSearch { Text = "quibble", From = new(2026, 11, 9), To = new(2026, 11, 9) }.Find(_workspace).Hits.Where(h => h.Currency == "USD").Select(h => h.Amount).Order());
    }

    [Fact]
    public void The_answer_is_what_Summary_says()
    {
        var november = MonthSummary.For(_workspace, new(2026, 11));
        var spent = Answered("How much did we spend in November?", Says("spent"));
        Assert.Equal((130m, -november.Spending, 1, 1), (spent.Amount, spent.Amount, spent.OtherCurrency, spent.Uncategorized));
        // Whatever the model makes up about what it went on.
        Assert.Equal(spent.Amount, Answered("How much did we spend in November?", Says("spent", "Home > Garden")).Amount);
        var left = Answered("What was left in November?", Says("left"));
        Assert.Equal((november.Net, 2000m, 130m), (left.Amount, left.Income, left.Spent));
        // Only what was counted is shown with it: no transfer, no other currency and nothing without a category.
        Assert.Equal(["WORK", "ZORBLE", "QUIBBLE"], left.Hits.Select(h => h.Row.Tx.Description));
        Assert.Equal(2000m, Answered("How much salary came in in November?", Says("received", "Income > Salary")).Amount);
    }

    [Fact]
    public void What_came_back_is_taken_off_a_category_and_told_apart_for_a_name()
    {
        Assert.Equal((40m, 0m), Answered("Groceries in October?", Says("spent", "Groceries")) is var a ? (a.Amount, a.Back) : default);
        Assert.Equal((50m, 10m), Answered("How much did I pay Quibble in October?", Says("spent", "", "Quibble")) is var b ? (b.Amount, b.Back) : default);
        var often = Answered("How often did I go to Quibble?", Says("spent", "", "Quibble"));
        Assert.Equal((Wanted.Count, 3), (often.Wanted, often.Hits.Count));
        Assert.Equal(["ZORBLE", "QUIBBLE"], Answered("What were the biggest purchases in November?", Says("spent")).Hits.Select(h => h.Row.Tx.Description));
        // A transfer to an own account isn't spent.
        Assert.Equal(0, Answered("What did I pay for Move?", Says("spent", "", "Move")).Amount);
    }

    [Fact]
    public void An_average_leaves_out_the_month_that_is_not_over()
    {
        var question = Ask("What do we usually spend on groceries since October?", Says("spent", "Groceries"))!;
        Assert.Equal((Wanted.Average, new DateOnly(2026, 11, 30)), (question.Wanted, question.Search.To));
        Assert.Equal((70m, 2, 35m), Answer.For(_workspace, question) is var a ? (a.Amount, a.Months, a.PerMonth) : default);
    }

    [Fact]
    public void Transfers_never_count_and_what_is_left_out_is_said()
    {
        _workspace.Split(_workspace.Row(3), [new SplitLine(CategoryTree.OwnAccounts, null, -80m), new SplitLine(TestWorkspace.Restaurant, null, -20m)]);
        var question = Ask("How much did I pay for Zorble?", Says("spent", "", "Zorble"))!;
        Assert.Equal(20m, Answer.For(_workspace, question).Amount);
        Assert.Equal(0m, Answer.For(_workspace, question with { Search = new RowSearch { CategoryId = CategoryTree.OwnAccounts } }).Amount);
        // What was left after one kind of spending isn't that spending.
        Assert.Null(Ask("What was left after groceries in November?", Says("left", "Groceries")));

        _workspace.SetCategory(["r4"], null);
        var received = Answered("How much income did we have in November?", Says("received"));
        Assert.Equal((0m, 1), (received.Amount, received.Uncategorized));
    }

    [Fact]
    public void Counts_and_averages_keep_which_money_they_are_of()
    {
        Assert.Equal((2000m, 1, Wanted.Received), Answered("How much do I earn per month in November?", Says("average")) is var a ? (a.PerMonth, a.Hits.Count, a.Of) : default);
        Assert.Equal((1, 2000m), Answered("How often did Work pay me?", Says("count", "", "Work")) is var b ? (b.Hits.Count, b.Amount) : default);
        Assert.Equal("WORK", Answered("What was the largest amount that came in?", Says("largest")).Hits[0].Row.Tx.Description);
        Assert.Equal(CategoryTree.Investments, Ask("How much do we save per month?", Says("average"))!.Search.CategoryId);
        // A category chosen afterwards says it itself.
        var question = Ask("How much do I earn per month in November?", Says("average"))!;
        Assert.Equal((Wanted.Spent, 30m), Answer.For(_workspace, question with { Search = question.Search with { CategoryId = TestWorkspace.Supermarket } }) is var c ? (c.Of, c.Amount) : default);
    }

    [Fact]
    public void Shared_costs_and_what_the_partner_paid_add_up_to_the_answer()
    {
        _workspace.SharesCosts = true;
        _workspace.SetCategoryAndTag(["r3"], TestWorkspace.Restaurant, Tags.Shared);
        _workspace.StartSharing("Anna", Ratio.Half);
        _workspace.SavePartnerPayment(new PartnerPayment("p1", new(2026, 11, 12), "Shoes", 96, null, TestWorkspace.Supermarket));
        var left = Answered("What was left in November?", Says("left"));
        Assert.Equal((MonthSummary.For(_workspace, new(2026, 11), mine: true).Net, 1887m), (left.Amount, left.Amount));
        Assert.Equal(left.Amount, left.Hits.Sum(h => h.Amount));
        var spent = Answered("How much did we spend in November?", Says("spent"));
        Assert.Equal((-MonthSummary.For(_workspace, new(2026, 11)).Spending, 226m), (spent.Amount, spent.Amount));
        Assert.Equal(-spent.Amount, spent.Hits.Sum(h => h.Amount));
    }

    [Fact]
    public void An_event_is_found_by_its_name_or_by_when_it_was()
    {
        foreach (var (text, model) in new[] { ("What did Lake Garda cost?", Says("spent", "Travel")), ("How much was the summer trip?", Says("spent", "Travel > Other travel")), ("How much was the trip?", Says("spent", "", "", "Lake Garda")) })
        {
            var question = Ask(text, model)!;
            // With the flight, which was paid for in March.
            Assert.Equal((_trip, null, null, 600m), (question.Search.EventId, question.Search.From, question.Search.CategoryId, Answer.For(_workspace, question).Amount));
        }
        Assert.NotNull(Ask("What do we spend in an average month?", Says("average")));
        // Not where the model only mistakes a time for one.
        Assert.Null(Ask("How much did we spend in November?", Says("spent", "", "", "Lake Garda"))!.Search.EventId);
    }

    [Theory]
    [InlineData("Did we spend more in October than in November?", "spent")]
    [InlineData("Spending in October and in July", "spent")]
    [InlineData("How much did we spend in January and March?", "spent")]
    [InlineData("How much did we spend before June?", "spent")]
    [InlineData("How much did we spend in the first quarter?", "spent")]
    [InlineData("How much did we spend two weeks ago?", "spent")]
    [InlineData("How much did we spend from 5 March to 10 March?", "spent")]
    [InlineData("How much did we spend on 5-10 November?", "spent")]
    [InlineData("How much did we spend from 5 to 10 November?", "spent")]
    [InlineData("How much did we spend from November 5 to 10?", "spent")]
    [InlineData("How much did we spend on the 1st and 2nd of November?", "spent")]
    [InlineData("How much did we spend on 14.11.2026?", "spent")]
    [InlineData("How much did we spend on 2026-11-14?", "spent")]
    [InlineData("How much did we spend in the first week of November?", "spent")]
    [InlineData("How much did we spend at Christmas 2025?", "spent")]
    [InlineData("How much did we spend starting in November?", "spent")]
    [InlineData("How much will we spend next year?", "spent")]
    [InlineData("How much did we spend in January 2027?", "spent")]
    [InlineData("What is my balance?", "left")]
    [InlineData("How is the weather?", "other")]
    [InlineData("What was left from 5 November?", "nonsense")]
    [InlineData("How much did we spend from November 2025 to 5 March?", "spent")]
    [InlineData("How much did we spend from November to the 5th?", "spent")]
    [InlineData("What was left per month this year?", "left")]
    [InlineData("What was left per month this year?", "average")]
    [InlineData("What do we keep on average this year?", "left")]
    [InlineData("How much money remained on average this year?", "spent")]
    public void What_the_transactions_cannot_say_is_not_answered(string question, string want) => Assert.Null(Ask(question, Says(want)));

    [Theory]
    [InlineData("How much did we spend in the month of November?")]
    [InlineData("How much did we spend per week in November 2026?")]
    [InlineData("How much did we spend in November. And on what?")]
    public void A_word_about_time_beside_a_month_is_no_other_time(string question) => Assert.Equal(new DateOnly(2026, 11, 1), Ask(question, Says("spent"))!.Search.From);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I spent 500 euros.")]
    [InlineData("{\"want\": 5}")]
    [InlineData("{\"want\": \"spent\", ")]
    public void An_answer_that_is_no_search_is_not_used(string? answer) => Assert.Null(Ask("How much did we pay for something strange?", answer!));

    [Fact]
    public void A_name_that_is_not_in_the_question_is_made_up()
    {
        Assert.Null(Ask("How much did we pay the plumber?", Says("spent", "", "Zorble")));
        // More of the question than the name is cut down to it.
        Assert.Equal("Zorble", Ask("How much did I pay for Zorble rides?", Says("spent", "", "Zorble rides"))!.Search.Text);
    }

    [Theory]
    [InlineData("How much did we spend together in November?", "Shared")]
    [InlineData("My private spending in November", "Private")]
    [InlineData("What did it cost all together in November?", null)]
    public void Shared_and_private_come_from_the_question(string question, string? tag) => Assert.Equal(tag, Ask(question, Says("spent"))!.Search.Tag);

    [Theory]
    [InlineData("My private spending in November", "", "spending")]
    [InlineData("My private spending in November", "Private", "spending")]
    [InlineData("How much private money went on groceries?", "Private", "spending/groceries")]
    [InlineData("What did I pay back of my private debt?", "Private > Private debt", "spending/private debt/private debt")]
    public void Private_in_a_question_is_the_tag_and_not_the_category_of_that_name(string question, string category, string expected)
    {
        var search = Ask(question, Says("spent", category))!.Search;
        Assert.Equal((Tags.Private, expected), (search.Tag, search.CategoryId));
    }
}
