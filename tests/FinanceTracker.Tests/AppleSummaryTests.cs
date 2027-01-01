using System.Globalization;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>
/// The iPad's Summary page, with the figures of the design worked out by the app from the same payments. The design counts what the partner paid
/// in events too, which the app can't, so those figures differ by that.
/// </summary>
[Collection("Bridge")]
public sealed class AppleSummaryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public AppleSummaryTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private SummaryAnswer Page(string period = "2026-11", string? tag = null, bool mine = false, bool without = false)
    {
        SummaryPage.Keep(_data, new(tag, mine, without));
        return SummaryPage.Answer(_data, period);
    }

    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
    private static decimal Sum(IEnumerable<string> texts) => texts.Sum(Number);
    private string Leaf(string path) => _data.Tree.Leaves.First(l => _data.Tree.PathInSection(l.Id) == path).Id;

    [Fact]
    public void NovemberAsInTheDesign()
    {
        var page = Page();
        // Its averages have November itself in them, and the app's only the months before.
        Assert.Equal((41, 2, 2, false), (page.Transactions, page.Transfers, page.ByPartner, page.IsSoFar));
        Assert.Equal(("3180.00", "-2285.75", "380.00", "1363.90"), (page.Income, page.Spending, page.Invested, page.Net));
        Assert.Equal(("2026-10", "3180.00", "-1959.73", "1436.10"), (page.Before, page.IncomeBefore, page.SpendingBefore, page.OtherSpending));
        Assert.Equal(("2124.10", "161.65", "0.00", "473.33"), (page.Shared, page.Private, page.Untagged, page.Owed));
        Assert.Equal(("Weekend in Riga", "120.40"), (page.Events.Single().Name, page.Events.Single().Amount));
        Assert.Equal([("Home loan & rent", "780.00", 34), ("Groceries", "475.47", 21), ("Travel", "212.00", 9)], page.Lines.Take(3).Select(l => (l.Name, l.Total, l.Percent)));
        Assert.Equal((1d, 1d), (page.Lines[0].Part, page.Lines[0].SharedPart));
        Assert.Equal([("Shopping", "63.57", "7.46", 752), ("Travel", "212.00", "170.56", 24), ("Eating out", "178.61", "141.10", 27), ("MORNING PAPER", "9.90", null, 0)],
            page.Facts!.Facts.Select(f => (f.Name, f.Amount, f.Before, f.Percent)));
        Assert.Equal(["2351", "3183", "2310", "2419", "2340", "2666"], page.InOut.Select(m => Math.Round(Number(m.Out)).ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(("318.00", 10, 1d, "2280.00", "2026-06"), (page.Investing.Goal, page.Investing.Percent, page.Investing.Reached, page.Investing.Total, page.Investing.Since));
        Assert.Empty(page.Checks);
    }

    [Fact]
    public void DecemberIsNotOverYet()
    {
        var page = Page("2026-12");
        Assert.Equal((true, "2026-12-18", 2, "47.40"), (page.IsSoFar, page.To, page.Uncategorized, page.UncategorizedAmount));
        Assert.Equal(("-1406.35", "928.38", "1871.62", null), (page.Spending, page.OtherSpending, page.Net, page.SpendingBefore));
        Assert.Null(page.IncomeBefore);
        Assert.Contains(page.Facts!.Facts, f => f is { Kind: "new", Name: "LAKESIDE GYM", Amount: "29.00", Date: "2026-12-10" });
        Assert.Contains(page.Facts!.Facts, f => f is { Kind: "missing", Name: "HOME COVER", Amount: "42.00", Date: "2026-12-04" });
        Assert.Contains(Page("2026-09").Facts!.Facts, f => f is { Kind: "price", Name: "CLOUD DRAWER", Amount: "2.99", Before: "1.99", Date: "2026-08" });
        Assert.False(page.Calendar.Cells[^1].IsKnown);
    }

    [Fact]
    public void SeveralCurrenciesAreNotAddedUp()
    {
        void Pay(string id, string currency) => _data.AddByHand(new(id, new DateOnly(2026, 11, 20), $"FERRY {currency}", -100m, currency));
        Pay("one", "USD");
        Assert.Equal(("-100.00", "USD"), SummaryPage.Payments(_data, "2026-11", "otherCurrency") is var one ? (one.Sum, one.Currency) : default);
        Pay("two", "SEK");
        Assert.Equal((null, 2), SummaryPage.Payments(_data, "2026-11", "otherCurrency") is var both ? (both.Sum, both.Payments.Count) : default);
    }

    [Fact]
    public void TheYearAsInTheDesign()
    {
        var page = Page("2026");
        Assert.Equal(("22260.00", "-14394.41", "8973.84", "2660.00", "10626.16"), (page.Income, page.Spending, page.OtherSpending, page.Invested, page.Net));
        Assert.Equal((7, true, "2026-06-01", "2026-12-18"), (page.Months, page.IsSoFar, page.From, page.To));
        Assert.Equal((3, 1009.90m, null), (page.Events.Count, Sum(page.Events.Select(e => e.Amount)), page.Facts));
        Assert.Equal(["1000.00", "1500.00", "2250.00"], page.Calendar.Limits);
        Assert.Equal([0, 0, 0, 0, 0, 3, 4, 3, 3, 3, 4, 2], page.Calendar.Cells.Select(c => c.Level));
        Assert.Equal((false, true), (page.Calendar.Cells[0].IsKnown, page.Calendar.Cells[11].IsKnown));
        Assert.Equal(7, page.InOut.Count);
        Assert.Equal("-13384.51", Page("2026", without: true).Spending);
    }

    [Theory]
    [InlineData(null, true, false, "-1436.10")]
    [InlineData("Shared", false, false, "-2124.10")]
    [InlineData("Shared", true, false, "-1274.45")]
    [InlineData("Private", false, false, "-161.65")]
    [InlineData(null, false, true, "-2165.35")]
    [InlineData(null, true, true, "-1363.86")]
    public void WhatIsCountedChangesOnlySpending(string? tag, bool mine, bool without, string spending)
    {
        var page = Page(tag: tag, mine: mine, without: without);
        Assert.Equal((spending, "3180.00", "380.00", "1363.90"), (page.Spending, page.Income, page.Invested, page.Net));
        Assert.Equal(Page().Facts!.Facts, page.Facts!.Facts);
        Assert.Equal(Page().InOut, page.InOut);
    }

    [Fact]
    public void YourShare()
    {
        var page = Page(mine: true);
        Assert.Equal("285.27", page.Lines.Single(l => l.Name == "Groceries").Total);
        Assert.Equal(("3/5", "2285.75"), (page.Ratio, page.OtherSpending));
        Assert.Equal("20.93", page.Calendar.Cells.Single(c => c.Id == "2026-11-14").Spent);
        var day = SummaryPage.Payments(_data, "2026-11", "day 2026-11-14");
        Assert.Equal("-20.93", day.Sum);
        Assert.Contains(day.Payments, p => p is { Title: "FIX IT FAST", Yours: "17.94" });
        Assert.Contains(day.Payments, p => p is { Title: "CLOUD DRAWER", Amount: "-2.99", Yours: null });
        Assert.Equal("72.24", Page(mine: true).Events.Single().Amount);
    }

    [Fact]
    public void TheFlowOfNovember()
    {
        var flow = Page().Flow;
        Assert.Equal([("partner", "849.65"), ("income", "3180.00")], flow.Sources.Select(s => (s.Kind, s.Amount)));
        Assert.Equal(4029.65m, Sum(flow.Targets.Select(t => t.Amount)));
        Assert.Equal(["invested", "left"], flow.Targets.TakeLast(2).Select(t => t.Kind));
        Assert.Equal(3180m, Sum(Page(mine: true).Flow.Targets.Select(t => t.Amount)));
        Assert.Equal([("partner", "849.65"), ("you", "1274.45")], Page(tag: "Shared").Flow.Sources.Select(s => (s.Kind, s.Amount)));
        Assert.Contains(Page(without: true).Flow.Targets, t => t is { Kind: "events", Amount: "120.40" });
    }

    [Fact]
    public void EveryChoiceAddsUpEverywhere()
    {
        foreach (var period in new[] { "2026-06", "2026-07", "2026-08", "2026-09", "2026-10", "2026-11", "2026-12", "2026" })
            foreach (var tag in new[] { null, Tags.Shared, Tags.Private })
                foreach (var mine in new[] { false, true })
                    foreach (var without in new[] { false, true })
                    {
                        var page = Page(period, tag, mine, without);
                        var spent = -Number(page.Spending);
                        Assert.Equal(spent, Sum(page.Lines.Select(l => l.Total)));
                        Assert.Equal(spent, Number(page.Shared) + Number(page.Private) + Number(page.Untagged));
                        Assert.Equal(spent, Sum(page.Calendar.Cells.Select(c => c.Spent)));
                        Assert.Equal(-spent, Number(SummaryPage.Payments(_data, period, "spending").Sum!));
                        Assert.All(page.Lines, l => Assert.Equal(-Number(l.Total), Number(SummaryPage.Payments(_data, period, $"category {l.Id}").Sum!)));
                        var (from, to) = (page.Flow.Sources, page.Flow.Targets);
                        Assert.Equal(Sum(from.Select(s => s.Amount)), Sum(to.Select(t => t.Amount)));
                        Assert.Equal(Sum(page.Lines.Select(l => l.Total).Where(t => !t.StartsWith('-'))), Sum(to.Where(t => t.Kind == "category").Select(t => t.Amount)));
                        for (var i = 0; i < from.Count; i++)
                            Assert.Equal((double)Number(from[i].Amount), to.Sum(t => t.Bands[i]), 6);
                        Assert.All(to, t => Assert.Equal((double)Number(t.Amount), t.Bands.Sum(), 6));
                        Assert.All(to.SelectMany(t => t.Bands), b => Assert.True(b >= -1e-9));
                    }
    }

    [Fact]
    public void MoreRefundedThanSpent()
    {
        TransactionsPage.SetTag(_data, _data.Rows.First(r => r.Tx.Description == "NEEDLE & LOOM" && r.Tx.Amount == -34).Id, Sharing.ForPartner);
        var page = Page("2026-12", Tags.Private);
        Assert.Contains(page.Lines, l => l is { Name: "Shopping", Total: "-12.00", Part: 0 });
        Assert.Contains(page.Flow.Sources, s => s is { Kind: "refunds", Amount: "12.00" });
        Assert.Equal(("34.00", "1228.93"), (Page("2026-12").ForPartner, Page("2026-12").Shared));
    }

    [Fact]
    public void WhatThePartnerPaidForTheUserAloneCountsInFull()
    {
        var before = (Page("2026-12").Spending, Page("2026-12", mine: true).Spending);
        _data.SavePartnerPayment(new PartnerPayment("alone", new(2026, 12, 15), "GIFT", 45, Sharing.ForUser, Leaf("Gifts › Gifts")));
        Assert.Equal((Number(before.Item1) - 45, Number(before.Item2) - 45), (Number(Page("2026-12").Spending), Number(Page("2026-12", mine: true).Spending)));
    }

    [Fact]
    public void ThePaymentsBehindAFigure()
    {
        var page = Page();
        var riga = SummaryPage.Payments(_data, "2026-11", $"event {page.Events[0].Id}");
        Assert.Equal(("Weekend in Riga", "-120.40"), (riga.Name, riga.Sum));
        Assert.Equal([("NORTH FERRY", "-74.00", false), ("OLD TOWN TABLE", "-46.40", false)], riga.Payments.OrderBy(p => p.Date).ThenByDescending(p => p.IsByPartner).Select(p => (p.Title, p.Amount, p.IsByPartner)));
        // A fact is about whole costs, also when the page counts the user's share.
        Page(mine: true);
        Assert.Equal("-63.57", SummaryPage.Payments(_data, "2026-11", page.Facts!.Facts[0].Opens!, isFact: true).Sum);
        Assert.Equal("3180.00", SummaryPage.Payments(_data, "2026-11", "income").Sum);
        Assert.Equal("-380.00", SummaryPage.Payments(_data, "2026-11", "invested").Sum);
        Assert.Equal(2, SummaryPage.Payments(_data, "2026-12", "uncategorized").Payments.Count);
        Assert.All(SummaryPage.Answer(_data, "2026-12").Facts!.Facts.Where(f => f.Kind is "new" or "price"), f => Assert.NotEmpty(SummaryPage.Payments(_data, "2026-12", f.Opens!, true).Payments));
    }

    [Fact]
    public void AMonthWithoutStatementsIsEmpty()
    {
        var page = Page("2026-03");
        Assert.False(page.HasData);
        Assert.Equal("473.33", page.Owed);
    }

    [Fact]
    public void TheReportOfTheDatesThatWereChosen()
    {
        var path = SummaryPage.Export(_data, new("2026-11-01", "2026-11-30", false), _folder);
        Assert.Equal("Offworld Budget November 2026.xlsx", Path.GetFileName(path));
        using var book = new XLWorkbook(path);
        Assert.Contains("Summary", book.Worksheets.Select(s => s.Name));
        Assert.Throws<RefusedException>(() => SummaryPage.Export(_data, new("2025-01-01", "2025-01-31", false), _folder));
        Assert.Throws<RefusedException>(() => SummaryPage.Export(_data, new("2026-11-30", "2026-11-01", false), _folder));
    }

    [Fact]
    public void ThroughTheTextThatSwiftSends()
    {
        var folder = Path.Combine(_folder, "app").Replace('\\', '/');
        JsonNode Ask(string text) => JsonNode.Parse(Bridge.Handle(text))!;
        Ask($$"""{"do":"open","folder":"{{folder}}"}""");
        Ask($$"""{"do":"sample","folder":"{{folder}}"}""");
        Assert.True((bool)Ask("""{"do":"keepSummaryChoices","choices":{"tag":"Shared","mine":true,"leaveOutEvents":false,"view":"flow"}}""")["ok"]!);
        var page = Ask("""{"do":"summaryPage","month":"2026-11"}""");
        Assert.Equal(("-1274.45", "flow"), ((string)page["spending"]!, (string)page["choices"]!["view"]!));
        Assert.Equal("-1274.45", (string)Ask("""{"do":"summaryPayments","month":"2026-11","name":"spending"}""")["sum"]!);
        Assert.EndsWith(".xlsx", (string)Ask($$$"""{"do":"exportReport","folder":"{{{folder}}}","export":{"from":"2026-01-01","to":"2026-12-31","mine":true}}""")["path"]!);
        Assert.True((bool)Ask("""{"do":"close"}""")["ok"]!);
    }
}
