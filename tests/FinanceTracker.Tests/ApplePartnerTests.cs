using System.Globalization;
using System.Text.Json.Nodes;
using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The iPad's page about the two, with the figures of the design.</summary>
[Collection("Bridge")]
public sealed class ApplePartnerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public ApplePartnerTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private PartnerAnswer Page(string period = "2026-12") => PartnerPage.Answer(_data, period);
    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
    private string Leaf(string path) => _data.Tree.Leaves.First(l => _data.Tree.PathInSection(l.Id) == path).Id;
    private static (string, string)[] Amounts(PartnerAnswer page) => [.. page.Lines.Select(l => (l.Kind, l.Amount))];
    private void Undo() => _data.TakeBack(_data.LastChange!);

    [Fact]
    public void DecemberAsInTheDesign()
    {
        var page = Page();
        Assert.Equal(("counted", "473.33", "473.33", true), (page.State, page.Now, page.End, page.IsNow));
        Assert.Equal(("2026-06-01", "2026-12-01", "2026-12-18", "2026-12-18"), (page.CountedFrom, page.From, page.To, page.LastPayment));
        Assert.Equal([("start", "-4.64"), ("both", "477.97")], Amounts(page));
        Assert.Equal(("1194.93", 16, "3/5"), (page.Lines[1].Whole, page.Lines[1].Count, page.Lines[1].Ratio));
        Assert.Equal((2, "47.40", "2026-12"), (page.Unsorted, page.UnsortedAmount, page.UnsortedMonth));
        Assert.Equal([("Home loan & rent", "780.00"), ("Kids", "122.50"), ("Groceries", "116.05"), ("Utilities", "90.38"), ("Transport", "67.80"), ("Eating out", "18.20")], page.Categories.Select(c => (c.Name, c.Total)));
        Assert.Equal("1194.93", page.Spending);
        Assert.Empty(page.Made);
        Assert.Empty(page.Asks);
    }

    [Fact]
    public void NovemberAsInTheDesign()
    {
        var page = Page("2026-11");
        Assert.Equal(("473.33", "-4.64", false, "2026-11-30"), (page.Now, page.End, page.IsNow, page.To));
        Assert.Equal([("start", "-50.20"), ("both", "748.01"), ("made", "-152.45"), ("paidBack", "-550.00")], Amounts(page));
        Assert.Equal(("1870.01", 28), (page.Lines[1].Whole, page.Lines[1].Count));
        Assert.Equal(("254.09", 2), (page.Lines[2].Whole, page.Lines[2].Count));
        Assert.Equal("Example Bank Everyday", page.Lines[3].Account);
        Assert.Equal([("HOTEL EXAMPLE", "138.00", "82.80"), ("FRESHMART", "116.09", "69.65")], page.Made.Select(m => (m.What, m.Amount, m.Yours)));
        Assert.Equal("2124.10", page.Spending);
    }

    [Fact]
    public void MonthsJoinUpAndEveryLineAddsUp()
    {
        Assert.Equal(["473.33", "-4.64", "-50.20", "-33.39", "17.86", "-17.87", "-60.85"], Page().Months.Select(m => m.End));
        Assert.Equal(["0.00", "550.00", "700.00", "700.00", "600.00", "850.00", "650.00"], Page().Months.Select(m => m.PaidBack));
        var before = "-67.92";
        foreach (var month in Page().Months.Reverse())
        {
            var page = Page(month.Month);
            Assert.Equal(before, page.Lines[0].Amount);
            Assert.Equal(Number(page.End), page.Lines.Sum(l => Number(l.Amount)));
            foreach (var line in page.Lines.Skip(1))
            {
                var behind = PartnerPage.Payments(_data, month.Month, line.Kind);
                Assert.Equal((line.Amount, line.Count), (behind.Sum, behind.Payments.Count));
                Assert.Equal(Number(line.Amount), behind.Payments.Sum(p => Number(p.Effect!)));
            }
            foreach (var category in page.Categories)
                Assert.Equal(Number(category.Total), -Number(PartnerPage.Payments(_data, month.Month, $"category {category.Id}").Sum!));
            before = page.End;
        }
        var year = Page("2026");
        Assert.Equal(("-67.92", "473.33", true, "2026-06-01"), (year.Lines[0].Amount, year.End, year.IsNow, year.From));
        Assert.Equal(473.33m, year.Lines.Sum(l => Number(l.Amount)));
    }

    [Fact]
    public void WhatMayaPaidCountsLiveAndWhenSaved()
    {
        var wish = new PartnerWish(null, "2026-12-17", "Kindergarten party", "45.00", null, Leaf("Kids › Activities"));
        var tried = PartnerPage.Try(_data, wish);
        Assert.Equal(("27.00", "446.33", Sharing.FirstKind), (tried.Yours, tried.Then, tried.Kind));
        Assert.Equal([("Shared", "3/5", "2/5"), ("For you alone", "1/1", "0/1")], tried.Kinds.Select(k => (k.Name, k.Mine, k.Theirs)));
        var alone = PartnerPage.Try(_data, wish with { Kind = Sharing.ForUser });
        Assert.Equal(("45.00", "428.33"), (alone.Yours, alone.Then));

        var id = PartnerPage.Save(_data, wish);
        Assert.Equal(("446.33", "-27.00"), (Page().Now, Page().Lines.Single(l => l.Kind == "made").Amount));
        Assert.Equal("Activities", Page().Made.Single().Category!.Name);
        Assert.Equal("1239.93", Page().Spending);
        // It isn't added to itself while it is changed.
        Assert.Equal("428.33", PartnerPage.Try(_data, wish with { Id = id, Kind = Sharing.ForUser }).Then);
        PartnerPage.Save(_data, wish with { Id = id, Kind = Sharing.ForUser });
        Assert.Equal(("428.33", "user"), (Page().Now, Page().Made.Single().Kind));
        PartnerPage.Delete(_data, id);
        Assert.Equal("473.33", Page().Now);
        Undo();
        Assert.Equal("428.33", Page().Now);
    }

    [Fact]
    public void WhatCanNotBeSavedSaysWhy()
    {
        var wish = new PartnerWish(null, "2026-12-17", "Party", "45.00", null, null);
        Assert.Throws<RefusedException>(() => PartnerPage.Save(_data, wish with { What = " " }));
        Assert.Throws<RefusedException>(() => PartnerPage.Save(_data, wish with { Amount = "0" }));
        Assert.Throws<RefusedException>(() => PartnerPage.Save(_data, wish with { Amount = "1.005" }));
        Assert.Throws<RefusedException>(() => PartnerPage.Save(_data, wish with { Category = CategoryTree.OwnAccounts }));
        Assert.Equal(("before", null), (PartnerPage.Try(_data, wish with { Date = "2026-05-31" }).Why, PartnerPage.Try(_data, wish with { Date = "2026-05-31" }).Then));
        // Without a category it is between the two, and not in Summary.
        PartnerPage.Save(_data, wish);
        Assert.Equal(("446.33", "1194.93"), (Page().Now, Page().Spending));
    }

    [Fact]
    public void SettlingUpStartsAgainAtNothing()
    {
        Assert.Equal("473.33", PartnerPage.OwedOn(_data, "2026-12-19"));
        Assert.Throws<RefusedException>(() => PartnerPage.Settle(_data, "2026-12-19", "400.00", false));
        Assert.Throws<RefusedException>(() => PartnerPage.Settle(_data, "2026-05-19", "0.00", false));
        PartnerPage.Settle(_data, "2026-12-19", "473.33", false);
        var page = Page();
        Assert.Equal(("0.00", "2026-12-19"), (page.Now, page.SettledOn));
        Assert.Equal([("start", "-4.64"), ("both", "477.97"), ("settled", "-473.33")], Amounts(page));
        var mark = PartnerPage.Payments(_data, "2026-12", "settled").Payments.Single();
        Assert.Equal(("In cash", "2026-12-19"), (mark.Title, mark.Date));
        PartnerPage.RemoveSettled(_data, mark.Id);
        Assert.Equal("473.33", Page().Now);
        Undo();
        Undo();
        Assert.Equal(("473.33", null), (Page().Now, Page().SettledOn));
    }

    [Fact]
    public void TheStartCanBeAnotherAndTheCountCanStop()
    {
        Assert.Equal("541.25", PartnerPage.TryStart(_data, "2026-06-01", "0"));
        PartnerPage.SaveStart(_data, "2026-06-01", "0");
        Assert.Equal(("541.25", "0.00"), (Page().Now, Page().StartOwed));
        PartnerPage.SaveStart(_data, "2026-12-01", "0");
        Assert.Equal(("477.97", 1), (Page().Now, Page().Months.Count));
        Assert.Equal(("before", "477.97"), (Page("2026-11").State, Page("2026-11").Now));
        PartnerPage.Stop(_data);
        var off = Page();
        Assert.Equal(("off", "2026-12-01"), (off.State, off.StartsOn));
        // Shared and Private go on.
        Assert.Equal("1436.10", SummaryPage.Answer(_data, "2026-11") is { OtherSpending: var mine } ? mine : null);
        Undo();
        Assert.Equal("counted", Page().State);
    }

    [Fact]
    public void WhatWasBoughtForMayaAloneHasItsOwnLine()
    {
        var row = _data.Rows.First(r => r.Month == new YearMonth(2026, 12) && r.Tag == Tags.Shared && !r.IsSplit);
        TransactionsPage.SetTag(_data, row.Id, Sharing.ForPartner);
        var page = Page();
        Assert.Equal(TransactionsPage.Amount(-row.Tx.Amount), page.Lines.Single(l => l.Kind == "partner").Amount);
        Assert.Equal(15, page.Lines.Single(l => l.Kind == "both").Count);
        Assert.Equal(Number(page.Now), page.Lines.Sum(l => Number(l.Amount)));
    }

    [Fact]
    public void MoneyFromMayaIsAskedAbout()
    {
        var income = SummaryPage.Answer(_data, "2026-12").Income;
        // Nobody has said yet what Maya is called at the bank, only that the earlier ones were paying back.
        _data.SetPayeeSure(false);
        Assert.Equal(6, Page().Asks.Count);
        foreach (var earlier in Page().Asks)
            TransactionsPage.SayPayingBack(_data, earlier.Id, true);
        _data.SetPayee(null);
        _data.AddImport(new("more", "more.csv", "SEB", "", "2026-12-16", "2026-12-16", 1, 1, 0, []),
            [new Transaction { Date = new(2026, 12, 16), Bank = "SEB", Account = "Everyday", Description = "Transfer", Counterparty = "MAYA EXAMPLE", Amount = 300, Currency = "EUR" }.WithId("maya")]);
        var ask = Page().Asks.Single();
        Assert.Equal(("MAYA EXAMPLE", "300.00", "2026-12-16", "473.33"), (ask.Name, ask.Amount, ask.Date, Page().Now));
        TransactionsPage.SayPayingBack(_data, ask.Id, true);
        Assert.Equal(("173.33", 0), (Page().Now, Page().Asks.Count));
        Assert.Equal(income, SummaryPage.Answer(_data, "2026-12").Income);
        Assert.Equal("MAYA EXAMPLE", _data.Sharing.Payee);
        Undo();
        TransactionsPage.SayPayingBack(_data, ask.Id, false);
        Assert.Equal(("473.33", 0), (Page().Now, Page().Asks.Count));
    }

    [Fact]
    public void AnswersThroughTheBridge()
    {
        JsonObject Ask(JsonObject asked) => JsonNode.Parse(Bridge.Handle(asked.ToJsonString()))!.AsObject();
        try
        {
            Ask(new() { ["do"] = "open", ["folder"] = Path.Combine(_folder, "data") });
            Ask(new() { ["do"] = "sample", ["folder"] = _folder });
            Assert.Equal("473.33", (string?)Ask(new() { ["do"] = "partnerPage", ["month"] = "2026-12" })["now"]);
            Assert.Equal("748.01", (string?)Ask(new() { ["do"] = "partnerPayments", ["month"] = "2026-11", ["name"] = "both" })["sum"]);
            var paid = new JsonObject { ["date"] = "2026-12-17", ["what"] = "Party", ["amount"] = "45.00", ["kind"] = "user" };
            Assert.Equal("428.33", (string?)Ask(new() { ["do"] = "tryPartnerPayment", ["paid"] = paid.DeepClone() })["then"]);
            var id = (string?)Ask(new() { ["do"] = "savePartnerPayment", ["paid"] = paid })["id"];
            Assert.True((bool)Ask(new() { ["do"] = "deletePartnerPayment", ["id"] = id })["ok"]!);
            Assert.Equal("541.25", (string?)Ask(new() { ["do"] = "tryStart", ["date"] = "2026-06-01", ["owed"] = "0" })["owed"]);
            Assert.True((bool)Ask(new() { ["do"] = "settleUp", ["date"] = "2026-12-19", ["owed"] = "473.33", ["yes"] = false })["ok"]!);
            Assert.True((bool)Ask(new() { ["do"] = "stopCounting" })["ok"]!);
        }
        finally
        {
            Bridge.Handle("""{"do":"close"}""");
        }
    }
}
