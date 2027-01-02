using FinanceTracker.Apple;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>The iPad's Transactions page, and the figures of the design (its handovers' lists of tests) worked out by the app from the same payments.</summary>
// The bridge has one set of data open at a time, so these two may not run side by side.
[Collection("Bridge")]
public sealed class AppleTransactionsTests : IDisposable
{
    private static readonly YearMonth December = new(2026, 12), November = new(2026, 11);
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public AppleTransactionsTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private TransactionsAnswer Page(string tab = TransactionsPage.Money, bool onlyReview = true) => TransactionsPage.Answer(_data, new(2026, 12, tab, onlyReview));
    private PaymentRow Row(string title, bool onlyReview = true) => Page(onlyReview: onlyReview).Days.SelectMany(d => d.Rows).First(r => r.Title == title);
    private string Leaf(string path) => _data.Tree.Leaves.First(l => _data.Tree.PathInSection(l.Id) == path).Id;

    [Fact]
    public void DecemberAfterTheImport()
    {
        var page = Page();
        Assert.Equal((37, "2026-12-18", 5, 3, 2, 0), (page.Transactions, page.LastDay, page.ToReview, page.Suggested, page.ToDecide, page.Done));
        Assert.Equal(["Mobile payment", "FERN & FEATHER", "SUNDAY OVEN", "PUZZLE ATTIC", "PARCEL SHOP"], page.Days.SelectMany(d => d.Rows).Select(r => r.Title));
        Assert.Equal(["2026-12-18", "2026-12-17", "2026-12-16", "2026-12-14"], page.Days.Select(d => d.Date));
        Assert.Equal(35, Page(onlyReview: false).Days.Sum(d => d.Rows.Count));
        Assert.Equal(2, Page(TransactionsPage.Transfers, false).Days.Sum(d => d.Rows.Count));
        Assert.Equal(("suggested", 2, "3.92", "Shared"), (Row("SUNDAY OVEN").How, Row("SUNDAY OVEN").Strength, Row("SUNDAY OVEN").PartnerPart, Row("SUNDAY OVEN").TagName));
        Assert.Equal(47.40m, MonthSummary.For(_data, December).Uncategorized.Sum(r => -r.Tx.Amount));
    }

    [Fact]
    public void ConfirmLeavesTwoAndOneUndoBringsFiveBack()
    {
        TransactionsPage.Confirm(_data, [.. Page().ToConfirm]);
        Assert.Equal("3 suggestions confirmed", TransactionsPage.State(_data, "2026-12").Undo);
        Assert.Equal((2, 0, 2), (Page().ToReview, Page().Suggested, Page().ToDecide));
        Assert.Equal(2, TransactionsPage.State(_data, "2026-12").ToReview);
        _data.TakeBack(_data.LastChange!);
        Assert.Equal((5, 3, 2), (Page().ToReview, Page().Suggested, Page().ToDecide));
        Assert.Null(TransactionsPage.State(_data, "2026-12").Undo);
    }

    [Fact]
    public void WhatIsFiledStaysInTheList()
    {
        TransactionsPage.SetCategory(_data, Row("PARCEL SHOP").Id, Leaf("Shopping › Online"));
        var page = Page();
        Assert.Equal((1, 3, 1), (page.Done, page.Suggested, page.ToDecide));
        Assert.Equal(("you", "Private", null), (Row("PARCEL SHOP").How, Row("PARCEL SHOP").TagName, Row("PARCEL SHOP").Asks));
        Assert.Equal(4, page.ToConfirm.Count);
        Assert.Equal(Leaf("Shopping › Online"), TransactionsPage.Categories(_data, Row("SUNDAY OVEN").Id).Recent[0].Id);
    }

    [Fact]
    public void ACategoryIsFoundByItsSectionToo()
    {
        var own = TransactionsPage.Categories(_data, null).Groups.SelectMany(g => g.Categories).Single(c => c.Name == "Between own accounts");

        Assert.Equal("", own.Group);
        Assert.Equal("Transfers › Between own accounts", own.FullPath);
    }

    [Theory]
    [InlineData(12, -1406.35, 1194.93, 928.38, 1871.62)]
    [InlineData(11, -2285.75, 2124.10, 1436.10, 1363.90)]
    public void MonthsAddUpAsInTheDesign(int month, double spending, double shared, double mine, double net)
    {
        var (whole, own) = (MonthSummary.For(_data, new(2026, month)), MonthSummary.For(_data, new(2026, month), mine: true));
        Assert.Equal(((decimal)spending, (decimal)shared, -(decimal)mine, (decimal)net), (whole.Spending, whole.SpendingByCategory.Shared, own.Spending, own.Net));
    }

    [Fact]
    public void WhoOwesWhomAsInTheDesign()
    {
        Assert.Equal(473.33m, Owed.For(_data)!.Total);
        Assert.Equal([-60.85m, -17.87m, 17.86m, -33.39m, -50.20m, -4.64m, 473.33m], Owed.For(_data)!.Months.OrderBy(m => m.Month.Year * 12 + m.Month.Month).Select(m => m.End));
    }

    [Fact]
    public void ForThePartnerAlone()
    {
        TransactionsPage.SetTag(_data, Row("NEEDLE & LOOM", false).Id, Sharing.ForPartner);
        var row = Page(onlyReview: false).Days.SelectMany(d => d.Rows).First(r => r is { Title: "NEEDLE & LOOM", Amount: "-34.00" });
        Assert.Equal((Sharing.ForPartner, "For Maya", "34.00"), (row.Tag, row.TagName, row.PartnerPart));
        Assert.Equal(507.33m, Owed.For(_data)!.Total);
        Assert.Equal((-1406.35m, 1905.62m), (MonthSummary.For(_data, December).Spending, MonthSummary.For(_data, December, mine: true).Net));
        // Another category leaves a tag that was chosen by hand, and one Undo takes back only that.
        TransactionsPage.SetCategory(_data, row.Id, Leaf("Gifts › Gifts"));
        Assert.Equal((Sharing.ForPartner, "Gifts"), (Row("NEEDLE & LOOM", false).Tag, Row("NEEDLE & LOOM", false).Category));
        _data.TakeBack(_data.LastChange!);
        Assert.Equal((Sharing.ForPartner, "Clothing"), (Row("NEEDLE & LOOM", false).Tag, Row("NEEDLE & LOOM", false).Category));
    }

    [Fact]
    public void AYearIsAllItsMonths()
    {
        var months = Enumerable.Range(1, 12).Select(m => TransactionsPage.Answer(_data, new(2026, m, TransactionsPage.Money, false))).ToList();
        var year = TransactionsPage.Answer(_data, new(2026, 0, TransactionsPage.Money, false));
        Assert.Equal(months.Sum(m => m.Days.Sum(d => d.Rows.Count)), year.Days.Sum(d => d.Rows.Count));
        Assert.Equal(months.Sum(m => m.ToReview), year.ToReview);
        Assert.Equal(months.Sum(m => m.ToConfirm.Count), year.ToConfirm.Count);
        Assert.Equal(months[11].LastDay, year.LastDay);
        Assert.Equal(TransactionsPage.State(_data, "2026-12").ToReview, TransactionsPage.State(_data, "2026").ToReview);
    }

    [Fact]
    public void ATransferIsOneLineWithBothAccounts()
    {
        var row = Page(TransactionsPage.Transfers, false).Days[0].Rows[0];
        Assert.Equal(("Everyday", "Travel", "-100.00", false), (row.Account.Replace("Example Bank ", ""), row.ToAccount!.Replace("Example Bank ", ""), row.Amount, row.HasTag));
    }

    [Fact]
    public void ThroughTheTextThatSwiftSends()
    {
        var folder = Path.Combine(_folder, "app").Replace('\\', '/');
        Assert.Contains("\"ok\":true", Bridge.Handle($$"""{"do":"open","folder":"{{folder}}"}"""));
        Assert.Contains("\"ok\":true", Bridge.Handle($$"""{"do":"sample","folder":"{{folder}}"}"""));
        Assert.Contains("\"toReview\":5", Bridge.Handle("""{"do":"transactions","query":{"year":2026,"month":12,"tab":"money","onlyReview":true}}"""));
        Assert.Contains("\"partner\":\"Maya\"", Bridge.Handle("""{"do":"state","month":"2026-12"}"""));
        Assert.Contains("\"ok\":true", Bridge.Handle("""{"do":"close"}"""));
    }
}
