using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class SharingTests
{
    private static readonly string Groceries = TestWorkspace.Supermarket, Hotels = CategoryTree.SeedId("Spending", "Travel", "Hotels"), Salary = CategoryTree.SeedId("Income", "Income", "Salary");
    private static readonly DateOnly Change = new(2026, 11, 15);
    private static readonly YearMonth November = new(2026, 11);

    private static Transaction On(int month, int day, decimal amount, string text, string account = "Account A") => Tx(amount, text, date: new DateOnly(2026, month, day), account: account);

    /// <summary>Shared groceries on both sides of the change, a shared hotel, something private and a salary.</summary>
    private static Workspace With(bool hasRatio = true)
    {
        var w = TestWorkspace.With(On(11, 14, -100, "SHOP"), On(11, 15, -100, "SHOP"), On(11, 20, -50, "HOTEL"), On(11, 21, -30, "BOOKS"), On(11, 25, 2000, "SALARY"));
        w.SharesCosts = true;
        w.SetCategoryAndTag(["r0", "r1"], Groceries, Tags.Shared);
        w.SetCategoryAndTag(["r2"], Hotels, Tags.Shared);
        w.SetCategoryAndTag(["r3"], TestWorkspace.Restaurant, Tags.Private);
        w.SetCategory(["r4"], Salary);
        if (hasRatio)
        {
            w.StartSharing("Anna", new Ratio(1, 3));
            w.SetRatio(Sharing.FirstKind, Change, Ratio.Half);
        }
        return w;
    }

    [Fact]
    public void A_ratio_holds_from_its_day_and_changes_nothing_before()
    {
        using var w = With();
        var kind = w.Sharing.Usual!;
        Assert.Equal(("1/3", "1/2"), (kind.On(Change.AddDays(-1)).Mine.ToString(), kind.On(Change).Mine.ToString()));
        Assert.Equal((2, 1, 1), (kind.Between(new(2026, 11, 1), new(2026, 11, 30)).Count, kind.Between(new(2026, 10, 1), new(2026, 10, 31)).Count, kind.Between(new(2026, 12, 1), new(2026, 12, 31)).Count));
        var mine = MonthSummary.For(w, November, mine: true);
        // 33.33 + 50 + 25 of shared, and 30 of private.
        Assert.Equal((108.33m, 30m, 250m, -138.33m), (mine.SpendingByCategory.Shared, mine.SpendingByCategory.Private, mine.SpendingByCategory.WholeShared, mine.Spending));
        Assert.Equal((2000m, 1861.67m), (mine.Income, mine.Net));
        Assert.Equal(-280m, MonthSummary.For(w, November).Spending);
    }

    [Fact]
    public void The_two_shares_always_add_up()
    {
        foreach (var ratio in new Ratio[] { new(1, 3), new(2, 3), new(2, 7), Ratio.Half, new(0, 1), new(1, 1) })
            for (var cents = -50; cents <= 250; cents++)
                Assert.Equal(cents / 100m, ratio.ShareOf(cents / 100m) + (cents / 100m - ratio.ShareOf(cents / 100m)));
        Assert.Equal((0.01m, -0.01m), (Ratio.Half.ShareOf(0.01m), Ratio.Half.ShareOf(-0.01m)));
        Assert.True(Ratio.TryParse("2/5", out var two) && two == new Ratio(2, 5));
        Assert.All(new[] { "", "1", "3/2", "a/b", "1/0", "-1/2" }, t => Assert.False(Ratio.TryParse(t, out _)));
    }

    [Fact]
    public void Without_a_ratio_or_alone_nothing_is_divided()
    {
        using var w = With(hasRatio: false);
        Assert.Equal((-280m, false), (MonthSummary.For(w, November, mine: true).Spending, MonthSummary.For(w, November, mine: true).IsMine));
        w.StartSharing("Anna", Ratio.Half);
        Assert.Equal(-155m, MonthSummary.For(w, November, mine: true).Spending);
        w.SharesCosts = false;
        Assert.Equal((-280m, false), (MonthSummary.For(w, November, mine: true).Spending, w.Sharing.HasRatio));
        // The choices are kept for when it is turned on again.
        w.SharesCosts = true;
        Assert.Equal(("Anna", true), (w.Sharing.Partner, w.Sharing.HasRatio));
    }

    [Fact]
    public void A_change_can_be_moved_removed_and_undone()
    {
        using var w = With();
        decimal Mine() => MonthSummary.For(w, November, mine: true).SpendingByCategory.Shared;
        var step = w.Sharing.Usual!.Now;
        var undo = w.MoveRatio(step, Change.AddDays(-5));
        Assert.Equal(125m, Mine());
        w.Undo(undo);
        undo = w.RemoveRatio(step);
        Assert.Equal((83.33m, 1), (Mine(), w.Sharing.Usual!.Steps.Count));
        w.Undo(undo);
        Assert.Equal(108.33m, Mine());
        // Another one on the same day takes its place.
        w.SetRatio(Sharing.FirstKind, Change, new Ratio(1, 1));
        Assert.Equal((2, 183.33m), (w.Sharing.Usual!.Steps.Count, Mine()));
        // And what it would come to can be seen first.
        Assert.Equal(40m, w.Sharing.With(Sharing.FirstKind, [new RatioStep("x", null, new Ratio(2, 5))]).Mine(100, null, Change));
    }

    [Fact]
    public void A_kind_comes_from_the_user_then_the_event_then_the_category()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5), "Household");
        string? KindOf(int row) => w.Row(row).Parts[0].KindId is { } id ? w.Sharing.Find(id)!.Name : null;
        Assert.Equal(("Household", "Household", null), (KindOf(0), KindOf(2), KindOf(3)));
        w.SetCategoryKind(CategoryTree.SeedId("Spending", "Travel"), holidays);
        Assert.Equal(("Household", "Holidays"), (KindOf(0), KindOf(2)));
        var (_, trip) = w.AddEvent("Trip");
        w.SetEventKind(trip, holidays);
        w.SetEvent(["r0"], trip);
        Assert.Equal("Holidays", KindOf(0));
        w.SetTag(["r0"], Tags.Shared, Sharing.FirstKind);
        Assert.Equal("Household", KindOf(0));
        w.SetTag(["r1"], Tags.Shared, holidays);
        Assert.Equal(20m, MonthSummary.For(w, November, mine: true).SpendingByCategory.Children.Single(c => c.Name == "Groceries").Shared - 33.33m);
        // Shared again without a kind is the usual one for it.
        w.SetTag(["r1"], Tags.Shared);
        Assert.Equal("Household", KindOf(1));
    }

    [Fact]
    public void Payments_of_a_deleted_kind_go_to_another_or_become_private()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5), "Household");
        w.SetTag(["r2"], Tags.Shared, holidays);
        var undo = w.DeleteKind(holidays, Sharing.FirstKind);
        Assert.Equal((Sharing.FirstKind, false), (w.Row(2).Parts[0].KindId, w.Sharing.HasKinds));
        w.Undo(undo);
        Assert.Equal(holidays, w.Row(2).Parts[0].KindId);
        w.DeleteKind(holidays, Tags.Private);
        Assert.Equal((null, Tags.Private), (w.Row(2).Parts[0].KindId, w.Row(2).Parts[0].Tag));
        // Another can be made the usual one, and is what a payment without a kind is.
        var (_, half) = w.AddKind("Half", Ratio.Half);
        w.SetUsualKind(half);
        Assert.Equal((half, "Half"), (w.Row(0).Parts[0].KindId, w.Sharing.Usual!.Name));
    }

    [Fact]
    public void Each_line_of_a_split_has_its_own_kind_and_history_counts_the_same()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5), "Household");
        w.Split(w.Row(1), [new SplitLine(Groceries, Tags.Shared, -60), new SplitLine(Hotels, Tags.Shared, -40) { Kind = holidays }]);
        var mine = MonthSummary.For(w, November, mine: true);
        Assert.Equal(33.33m + 30 + 8 + 25, mine.SpendingByCategory.Shared);
        var history = HistorySummary.For(w, November, November, mine: true);
        Assert.Equal((mine.Spending, mine.Income), (history.Spending, history.Income));
        // The bank's own amounts stay whole for an account.
        Assert.Equal(1720m, history.Accounts(null, "EUR").Single().Change);
        var days = MonthCalendar.For(w, mine);
        Assert.Equal(-mine.Spending, days.Days.Sum(d => d.Spent));
    }

    [Fact]
    public void What_a_change_comes_to_is_known_before_it_is_made()
    {
        using var w = With();
        var kind = w.Sharing.Usual!;
        // The two of 15 and 20 November go from 1/2 to 1/5: 75 of 150 becomes 120.
        Assert.Equal(new SharingChange(2, 75m, 120m), SharingChange.Of(w, kind, [kind.Steps[0], kind.Now with { Mine = new Ratio(1, 5) }]));
        Assert.Equal(new SharingChange(0, 0m, 0m), SharingChange.Of(w, kind, kind.Steps));
        Assert.Equal(new SharingChange(2, 75m, 100m), SharingChange.Of(w, kind, [kind.Steps[0]]));
    }

    [Fact]
    public void A_share_can_be_typed_as_a_fraction_or_a_percentage()
    {
        string? Read(string text) => Ratio.TryRead(text, out var ratio) ? ratio.ToString() : null;
        Assert.Equal(("2/5", "3/7", "1/2", "9/20"), (Read("40%"), Read("3 / 7"), Read("2/4"), Read("45 %")));
        Assert.All(new[] { "", "40", "0%", "100%", "120%", "1/0", "x" }, t => Assert.Null(Read(t)));
    }

    [Fact]
    public void The_report_says_how_it_counts_and_at_which_ratio()
    {
        using var w = With();
        List<Transaction> Export(bool mine) => Excel.MonthExport.ToTransactions(w.RowsAs(mine), w.Tree, w.Events, w.Sharing);
        Assert.Equal([("1/3", -33.33m, -100m), ("1/2", -50m, -100m), ("1/2", -25m, -50m), ("", -30m, null), ("", 2000m, null)], Export(true).OrderBy(t => t.Date).Select(t => (t.Ratio, t.Amount, t.WholeAmount)));
        Assert.Equal([-100m, -100m, -50m, -30m, 2000m], Export(false).OrderBy(t => t.Date).Select(t => t.Amount));
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        try
        {
            Excel.MonthExport.Write(path, w.RowsAs(true), w.Tree, November, w.Events, w.Sharing, mine: true);
            using var book = new ClosedXML.Excel.XLWorkbook(path);
            Assert.Equal("Counted as: your share", book.Worksheet("Summary").Cell(3, 1).GetString());
            Assert.Equal(["Event", "Ratio", "Whole amount"], book.Worksheet("Transactions").Table("TxTable").Fields.TakeLast(3).Select(f => f.Name));
            Excel.MonthExport.Write(path, w.Rows, w.Tree, November, w.Events);
            using var plain = new ClosedXML.Excel.XLWorkbook(path);
            Assert.Equal("Event", plain.Worksheet("Transactions").Table("TxTable").Fields.Last().Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Months_at_different_ratios_are_compared_at_whole_cost()
    {
        // The same groceries every month: only the share changed.
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 10).SelectMany(m => new[] { On(m, 1, -300, "SHOP"), On(m, 28, -300, "SHOP") })]);
        w.SharesCosts = true;
        w.SetCategoryAndTag(w.Rows.Select(r => r.Id).ToList(), Groceries, Tags.Shared);
        w.StartSharing("Anna", new Ratio(1, 4));
        Assert.False(MonthSentences.For(w, new(2026, 9), mine: true).ComparesWhole);
        w.SetRatio(Sharing.FirstKind, new(2026, 9, 1), new Ratio(3, 4));
        var said = MonthSentences.For(w, new(2026, 9), mine: true);
        Assert.True(said.ComparesWhole);
        Assert.DoesNotContain(said.Sentences, s => s.Kind is SentenceKind.Average or SentenceKind.Extreme);
    }

    [Fact]
    public void Two_PCs_that_each_start_make_one_ratio()
    {
        using var w = With(hasRatio: false);
        w.StartSharing("Anna", new Ratio(1, 3));
        w.StartSharing("Anna", Ratio.Half);
        Assert.Equal((1, 1, "1/2"), (w.Sharing.Kinds.Count, w.Sharing.Usual!.Steps.Count, w.Sharing.Usual.Now.Mine.ToString()));
    }
}
