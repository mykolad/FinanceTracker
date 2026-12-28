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
    public void The_latest_ratio_can_be_corrected_with_its_date_or_made_to_hold_for_all_payments()
    {
        using var w = With();
        string Steps() => string.Join(" ", w.Sharing.Usual!.Steps.Select(s => $"{s.From:yyyy-MM-dd}:{s.Mine}"));
        var before = Steps();
        var moved = w.CorrectRatio(w.Sharing.Usual!, new(2026, 10, 1), new Ratio(2, 3));
        Assert.Equal(":1/3 2026-10-01:2/3", Steps());
        var all = w.CorrectRatio(w.Sharing.Usual!, null, new Ratio(3, 4));
        Assert.Equal(":3/4", Steps());
        // With one ratio there is only the share to correct.
        var share = w.CorrectRatio(w.Sharing.Usual!, null, new Ratio(1, 4));
        Assert.Equal(":1/4", Steps());
        w.Undo(share);
        w.Undo(all);
        w.Undo(moved);
        Assert.Equal(before, Steps());
    }

    [Fact]
    public void A_kind_comes_from_the_user_then_the_event_then_the_category()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
        string? KindOf(int row) => w.Row(row).Parts[0].KindId is { } id ? w.Sharing.Find(id)!.Name : null;
        Assert.Equal(("Default", "Default", null), (KindOf(0), KindOf(2), KindOf(3)));
        w.SetCategoryKind(CategoryTree.SeedId("Spending", "Travel"), holidays);
        Assert.Equal(("Default", "Holidays"), (KindOf(0), KindOf(2)));
        var (_, trip) = w.AddEvent("Trip");
        w.SetEventKind(trip, holidays);
        w.SetEvent(["r0"], trip);
        Assert.Equal("Holidays", KindOf(0));
        w.SetTag(["r0"], Tags.Shared, Sharing.FirstKind);
        Assert.Equal("Default", KindOf(0));
        w.SetTag(["r1"], Tags.Shared, holidays);
        Assert.Equal(20m, MonthSummary.For(w, November, mine: true).SpendingByCategory.Children.Single(c => c.Name == "Groceries").Shared - 33.33m);
        // Shared again without a kind is the usual one for it.
        w.SetTag(["r1"], Tags.Shared);
        Assert.Equal("Default", KindOf(1));
    }

    [Fact]
    public void What_is_bought_for_the_partner_alone_is_theirs_in_full()
    {
        using var w = With();
        w.StartSharing("Anna", new Ratio(1, 3), new OweStart(new(2026, 11, 1), 0));
        var (before, spent) = (Owed.For(w)!.Total, MonthSummary.For(w, November, mine: true).Spending);
        // It isn't a kind, so nothing else on screen speaks of kinds, and none of its own can be the usual one.
        Assert.Equal((false, 1, "For Anna"), (w.Sharing.HasKinds, w.Sharing.Kinds.Count, w.Sharing.Choices[^1].Name));
        var undo = w.SetTag(["r3"], Tags.Shared, Sharing.ForPartner);

        // Books that were private: 30 less of the user's own spending, and 30 more that Anna owes.
        var mine = MonthSummary.For(w, November, mine: true);
        Assert.Equal((spent + 30, before + 30), (mine.Spending, Owed.For(w)!.Total));
        Assert.Equal(mine.Spending, HistorySummary.For(w, November, November, mine: true).Spending);
        Assert.Equal(MonthSummary.For(w, November, mine: false).Spending, w.Rows.Where(r => r.Tx.Amount < 0).Sum(r => r.Tx.Amount));
        Assert.Equal(30m, Owed.For(w)!.Kinds.Single(k => k.Kind.Id == Sharing.ForPartner).Theirs);
        // Nobody shares it, so it isn't in what the two put together. The dialog says how many aren't.
        var export = Excel.SharedExport.For(w, new(2026, 11, 1), new(2026, 11, 30));
        Assert.Equal((250m, 1), (export.Total, export.ForPartner));
        // A group of its own beside Shared.
        Assert.Equal(["Shared", "kind partner"], RowGroups.Of(w.Rows.Where(r => r.Tag == Tags.Shared), GroupBy.Tag, w.Tree, w.Sharing).Select(g => g.Key));

        w.SetPartner("Maria");
        Assert.Equal("For Maria", w.Sharing.Find(w.Row(3).Parts[0].KindId)!.Name);
        w.SetPartner("");
        Assert.Equal("For partner", w.Sharing.Find(Sharing.ForPartner)!.Name);
        // Another ratio for what is shared leaves it alone.
        w.SetRatio(Sharing.FirstKind, new(2026, 11, 20), new Ratio(3, 4));
        Assert.Equal(0m, w.Sharing.Mine(-30, Sharing.ForPartner, new(2026, 11, 21)));
        w.Undo(undo);
        Assert.Equal((Tags.Private, null), (w.Row(3).Tag, w.Row(3).Parts[0].KindId));
    }

    [Fact]
    public void A_line_of_a_split_or_a_category_can_be_for_the_partner_alone()
    {
        using var w = With();
        w.Split(w.Row(1), [new SplitLine(Groceries, Tags.Shared, -60), new SplitLine(Groceries, Tags.Shared, -40) { Kind = Sharing.ForPartner }]);
        Assert.Equal([-30m, 0m], w.RowsAs(true).Single(r => r.Id == "r1").Parts.Select(p => p.Amount));
        w.SetCategoryKind(Hotels, Sharing.ForPartner);
        Assert.Equal(0m, w.RowsAs(true).Single(r => r.Id == "r2").Parts.Single().Amount);
        // Shared as usual after all, although the category says otherwise.
        w.SetTag(["r2"], Tags.Shared, Sharing.FirstKind);
        Assert.Equal(-25m, w.RowsAs(true).Single(r => r.Id == "r2").Parts.Single().Amount);
        // Money back for it is the partner's too, and there is no such choice while nothing is divided.
        Assert.Equal(0m, w.Sharing.Mine(12, Sharing.ForPartner, November_1));
        using var undivided = With(hasRatio: false);
        Assert.Empty(undivided.Sharing.Choices);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_picked_for_a_payment_stays_when_its_category_is_a_private_one(bool isForPartner)
    {
        // Shared only because its category is.
        using var w = TestWorkspace.With(On(11, 14, -100, "BOLT FOOD"), On(11, 20, -40, "BOLT FOOD"));
        w.StartSharing("Anna", new Ratio(1, 3), new OweStart(new(2026, 11, 1), 0));
        w.SetDefaultTag(TestWorkspace.Takeaway, Tags.Shared);
        Assert.Equal((Tags.Shared, false, RowSource.Rule), (w.Row(0).Tag, w.Row(0).IsUserTag, w.Row(0).Source));
        var kind = isForPartner ? Sharing.ForPartner : w.AddKind("Holidays", new Ratio(1, 5)).Id;
        var undo = w.SetTag(["r0"], Tags.Shared, kind);
        // It is about this one, and teaches nothing about the merchant.
        Assert.Equal((RowSource.Rule, true, Sharing.FirstKind), (w.Row(0).Source, w.Row(0).IsKept, w.Row(1).Parts[0].KindId));

        var clothes = CategoryTree.SeedId("Spending", "Shopping", "Clothing");
        w.SetDefaultTag(clothes, Tags.Private);
        var moved = w.SetCategory(["r0"], clothes);
        Assert.Equal((Tags.Shared, kind), (w.Row(0).Tag, w.Row(0).Parts[0].KindId));
        w.Undo(moved);
        w.Undo(undo);
        Assert.Equal((false, Sharing.FirstKind), (w.Row(0).IsUserTag, w.Row(0).Parts[0].KindId));
    }

    private static readonly DateOnly November_1 = new(2026, 11, 1);

    [Fact]
    public void The_report_has_what_is_for_the_partner_at_nothing_and_the_whole_beside_it()
    {
        using var w = With();
        w.SetTag(["r3"], Tags.Shared, Sharing.ForPartner);
        var row = Excel.MonthExport.ToTransactions([w.RowsAs(true).Single(r => r.Id == "r3")], w.Tree, w.Events, w.Sharing).Single();
        Assert.Equal((0m, -30m, "0/1", Tags.Shared), (row.Amount, row.WholeAmount, row.Ratio, row.Tag));
    }

    [Fact]
    public void Payments_of_a_deleted_kind_go_to_another_or_become_private()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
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
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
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
            Excel.MonthExport.Write(path, w.RowsAs(true), w.Tree, Period.Of(November), w.Events, w.Sharing, mine: true);
            using var book = new ClosedXML.Excel.XLWorkbook(path);
            Assert.Equal("Counted as: your share", book.Worksheet("Summary").Cell(3, 1).GetString());
            Assert.Equal(["Event", "Ratio", "Whole amount"], book.Worksheet("Transactions").Table("TxTable").Fields.TakeLast(3).Select(f => f.Name));
            string NetOf(ClosedXML.Excel.XLWorkbook report) => report.Worksheet("Summary").RowsUsed().Single(r => r.Cell(1).GetString() == "Net (excl. Transfers)").Cell(3).FormulaA1;
            Assert.NotEqual("", NetOf(book));
            // With both partners' spending there is no net to speak of.
            Excel.MonthExport.Write(path, w.Rows, w.Tree, Period.Of(November), w.Events, w.Sharing);
            using (var whole = new ClosedXML.Excel.XLWorkbook(path))
                Assert.Equal(("Counted as: whole cost", ""), (whole.Worksheet("Summary").Cell(3, 1).GetString(), NetOf(whole)));
            Excel.MonthExport.Write(path, w.Rows, w.Tree, Period.Of(November), w.Events);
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
    public void In_the_report_a_row_made_private_counts_in_full()
    {
        using var w = With();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        try
        {
            Excel.MonthExport.Write(path, w.RowsAs(true), w.Tree, Period.Of(November), w.Events, w.Sharing, mine: true);
            using var book = new ClosedXML.Excel.XLWorkbook(path);
            var sheet = book.Worksheet("Transactions");
            // The first is 100 at 1/3. Only Excel works the formula out.
            Assert.Equal("IF(AND($M2=\"Shared\",$J2=\"Spending\"),ROUND($T2*1/3,2),$T2)", sheet.Cell("G2").FormulaA1);
            Assert.Equal((-100, -30), (sheet.Cell("T2").GetDouble(), sheet.Cell("T5").GetDouble()));
            // The private one would be shared at the ratio of its day.
            Assert.Equal("IF(AND($M5=\"Shared\",$J5=\"Spending\"),ROUND($T5*1/2,2),$T5)", sheet.Cell("G5").FormulaA1);
            Assert.Equal("", sheet.Cell("S5").GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_category_gives_its_kind_whatever_the_tags_say()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
        var travel = CategoryTree.SeedId("Spending", "Travel");
        w.SetCategoryKind(travel, holidays);
        w.SetDefaultTag(Hotels, Tags.Shared);
        Assert.Equal(holidays, w.Row(2).Parts[0].KindId);
        // One of its subcategories can go back to the usual one, and a new one goes with the category.
        w.SetCategoryKind(Hotels, null);
        Assert.Equal(Sharing.FirstKind, w.Row(2).Parts[0].KindId);
        var (_, trains) = w.AddNode(travel, "Trains");
        Assert.Equal(holidays, w.Sharing.Resolve(w.Tree.DefaultKind(trains)));
    }

    [Fact]
    public void Of_two_ratios_for_one_day_the_latest_holds()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"ft-{Guid.NewGuid()}");
        try
        {
            var clock = DateTimeOffset.Parse("2026-11-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
            using var a = new Workspace(new StateStore(":memory:", () => clock));
            using var b = new Workspace(new StateStore(":memory:", () => clock));
            Directory.CreateDirectory(folder);
            a.Sync.Connect(folder);
            b.Sync.Connect(folder);
            static void Sync(Workspace w)
            {
                var job = w.Sync.Prepare()!;
                job.Run();
                w.FinishSync(job);
            }
            a.SharesCosts = true;
            a.StartSharing("Anna", new Ratio(1, 3));
            Sync(a);
            Sync(b);
            // Both offline: each saves one for the same day, and the second is the later.
            a.SetRatio(Sharing.FirstKind, Change, Ratio.Half);
            clock = clock.AddMinutes(1);
            b.SetRatio(Sharing.FirstKind, Change, new Ratio(1, 4));
            Sync(a);
            Sync(b);
            Sync(a);
            Assert.Equal(("1/4", "1/4"), (a.Sharing.Usual!.Now.Mine.ToString(), b.Sharing.Usual!.Now.Mine.ToString()));
            // Taking it out leaves none of that day behind.
            var undo = a.RemoveRatio(a.Sharing.Usual!.Now);
            Assert.Equal("1/3", Assert.Single(a.Sharing.Usual!.Steps).Mine.ToString());
            a.Undo(undo);
            Assert.Equal("1/4", a.Sharing.Usual!.Now.Mine.ToString());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Another_kind_for_a_line_is_saved_and_can_be_undone()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
        List<SplitLine> lines = [new SplitLine(Groceries, Tags.Shared, -60), new SplitLine(Hotels, Tags.Shared, -40)];
        w.Split(w.Row(1), lines);
        var decided = w.Row(1).DecidedAt;
        var undo = w.Split(w.Row(1), [lines[0], lines[1] with { Kind = holidays }]);
        Assert.Equal((holidays, decided), (w.Row(1).Parts[1].KindId, w.Row(1).DecidedAt));
        w.Undo(undo);
        Assert.Equal(Sharing.FirstKind, w.Row(1).Parts[1].KindId);
    }

    [Fact]
    public void What_became_private_with_its_kind_can_be_shared_again()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
        w.SetCategoryKind(CategoryTree.SeedId("Spending", "Travel"), holidays);
        w.DeleteKind(holidays, Tags.Private);
        Assert.Equal((Tags.Private, Tags.Private), (w.Row(2).Tag, w.Row(2).Parts[0].Tag));
        w.SetTag(["r2"], Tags.Shared);
        Assert.Equal((Tags.Shared, Sharing.FirstKind), (w.Row(2).Tag, w.Row(2).Parts[0].KindId));
    }

    [Fact]
    public void What_is_expected_is_shared_as_a_payment_would_be()
    {
        using var w = TestWorkspace.With([.. new[] { 100m, 102, 100, 102, 100, 102, 101, 101 }.Select((a, i) => On(i + 1, 5, -a, "POWER"))]);
        w.SharesCosts = true;
        w.SetCategoryAndTag(w.Rows.Select(r => r.Id).ToList(), CategoryTree.SeedId("Spending", "Utilities", "Electricity"), Tags.Shared);
        w.StartSharing("Anna", new Ratio(1, 3));
        var bill = Assert.Single(w.Repeats.All);
        Assert.Equal(Math.Round(bill.Amount / 3, 2, MidpointRounding.AwayFromZero), bill.Mine(w.Sharing, null, false, new(2026, 9, 5))!.Amount);
        Assert.Equal(33.67m, (bill with { Amount = 101 }).Mine(w.Sharing, null, false, new(2026, 9, 5))!.Amount);
    }

    [Fact]
    public void A_kind_that_was_replaced_many_times_comes_to_the_last_one()
    {
        var kinds = new[] { new SharedKind("usual one", "Default", [new RatioStep("a", null, Ratio.Half)]), new SharedKind("k30", "Last", [new RatioStep("b", null, new Ratio(1, 3))]) };
        var sharing = new Sharing("Anna", kinds, "usual one", id => id.StartsWith('k') ? $"k{int.Parse(id[1..]) + 1}" : id == "x" ? "y" : id == "y" ? "x" : null);
        Assert.Equal(("k30", "usual one", "usual one"), (sharing.Resolve("k1"), sharing.Resolve("x"), sharing.Resolve("gone")));
    }

    [Fact]
    public void A_split_that_is_learned_leaves_the_kind_to_each_payment()
    {
        using var w = TestWorkspace.With(On(10, 1, -100, "SHOP"), On(11, 1, -100, "SHOP"));
        w.SharesCosts = true;
        w.StartSharing("Anna", new Ratio(1, 3));
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 5));
        w.Split(w.Row(0), [new SplitLine(Groceries, Tags.Shared, -60) { Kind = holidays }, new SplitLine(Hotels, Tags.Shared, -40)]);
        Assert.True(w.Row(1).IsSplit);
        Assert.Equal((holidays, Sharing.FirstKind), (w.Row(0).Parts[0].KindId, w.Row(1).Parts[0].KindId));
    }

    [Fact]
    public void Shared_and_private_parts_of_what_is_expected_add_up()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 8).Select(m => On(m, 5, -100, "POWER"))]);
        w.SharesCosts = true;
        w.SetCategory(w.Rows.Select(r => r.Id).ToList(), CategoryTree.SeedId("Spending", "Utilities", "Electricity"));
        w.StartSharing("Anna", new Ratio(1, 3));
        w.Split(w.Row(7), [new SplitLine(Groceries, Tags.Shared, -33.33m), new SplitLine(Hotels, Tags.Shared, -33.33m), new SplitLine(TestWorkspace.Restaurant, Tags.Private, -33.34m)]);
        var bill = Assert.Single(w.Repeats.All) with { Amount = 101.01m };
        decimal Mine(string? tag) => bill.Mine(w.Sharing, tag, false, new(2026, 9, 5))!.Amount;
        Assert.Equal((56.11m, 56.11m), (Mine(null), Mine(Tags.Shared) + Mine(Tags.Private)));
        Assert.Equal(101.01m, bill.For(Tags.Shared)!.Amount + bill.For(Tags.Private)!.Amount);
    }

    [Fact]
    public void Two_PCs_that_each_start_make_one_ratio()
    {
        using var w = With(hasRatio: false);
        w.StartSharing("Anna", new Ratio(1, 3));
        w.StartSharing("Anna", Ratio.Half);
        Assert.Equal((1, 1, "1/2"), (w.Sharing.Kinds.Count, w.Sharing.Usual!.Steps.Count, w.Sharing.Usual.Now.Mine.ToString()));
    }

    [Fact]
    public void The_setup_suggests_half_each_and_never_replaces_what_is_set()
    {
        using var w = TestWorkspace.With();
        w.SharesCosts = false;
        w.SuggestSharing();
        w.SharesCosts = true;
        Assert.False(w.Sharing.HasRatio);
        w.SuggestSharing();
        Assert.Equal((Ratio.Half, ""), (w.Sharing.Usual!.Now.Mine, w.StoredPartner));
        // Changed before the user went on: the rest of it is stored along.
        w.CorrectRatio(w.Sharing.Usual!.Now, new Ratio(1, 3));
        w.SetPartner("Anna");
        w.SuggestSharing();
        Assert.Equal((new Ratio(1, 3), "Anna"), (w.Sharing.Usual!.Now.Mine, w.StoredPartner));

        // What the user chose stays when they say no after all.
        w.DropSuggestedSharing();
        Assert.True(w.Sharing.HasRatio);

        // A suggestion that nobody made anything of goes, and can come again.
        using var undecided = TestWorkspace.With();
        undecided.SharesCosts = true;
        undecided.SuggestSharing();
        undecided.SharesCosts = false;
        undecided.DropSuggestedSharing();
        undecided.SharesCosts = true;
        Assert.False(undecided.Sharing.HasRatio);
        undecided.SuggestSharing();
        Assert.Equal(Ratio.Half, undecided.Sharing.Usual!.Now.Mine);

        // Totals of payments that are there don't change unasked, nor of those that were left out and can come back.
        using var other = TestWorkspace.With(Tx(-10m, "LIDL"));
        other.SharesCosts = true;
        other.SuggestSharing();
        Assert.False(other.Sharing.HasRatio);
        other.SetLeftOut([other.Row(0).Id], true);
        other.SuggestSharing();
        Assert.False(other.Sharing.HasRatio);
    }

    [Fact]
    public void A_suggestion_stays_on_its_PC_until_it_is_confirmed_and_goes_when_payments_arrive()
    {
        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var setup = TestWorkspace.With();
            using var peer = TestWorkspace.With(Tx(-10m, "LIDL"));
            Directory.CreateDirectory(folder);
            setup.Sync.Connect(folder);
            peer.Sync.Connect(folder);
            peer.SharesCosts = true;
            static void Sync(Workspace w)
            {
                var job = w.Sync.Prepare()!;
                job.Run();
                w.FinishSync(job);
            }
            setup.SharesCosts = true;
            setup.SuggestSharing();
            Sync(setup);
            Sync(peer);
            Assert.False(peer.Sharing.HasRatio);
            setup.DropSuggestedSharing();
            setup.SuggestSharing();
            Assert.True(setup.Sharing.HasRatio);
            // The payments of the other PC come while the step is open.
            Sync(setup);
            Assert.Single(setup.Rows);
            Assert.False(setup.Sharing.HasRatio);
            setup.ConfirmSuggestedSharing();
            Sync(setup);
            Sync(peer);
            Assert.Equal((false, false), (setup.Sharing.HasRatio, peer.Sharing.HasRatio));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_ratio_chosen_on_one_PC_beats_what_the_setup_of_another_suggested_later(bool suggestedFirst)
    {
        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var clock = DateTimeOffset.Parse("2026-11-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
            using var a = new Workspace(new StateStore(":memory:", () => clock));
            using var b = new Workspace(new StateStore(":memory:", () => clock));
            Directory.CreateDirectory(folder);
            a.Sync.Connect(folder);
            b.Sync.Connect(folder);
            static void Sync(Workspace w)
            {
                var job = w.Sync.Prepare()!;
                job.Run();
                w.FinishSync(job);
            }
            a.StartSharing("Anna", new Ratio(1, 3));
            clock = clock.AddMinutes(1);
            // What the other one chose hasn't arrived yet.
            b.SharesCosts = true;
            b.SuggestSharing();
            Assert.Equal(Ratio.Half, b.Sharing.Usual!.Now.Mine);
            b.ConfirmSuggestedSharing();
            Assert.Equal(Ratio.Half, b.Sharing.Usual!.Now.Mine);
            foreach (var w in suggestedFirst ? new[] { b, a, b } : [a, b, a])
                Sync(w);
            Assert.Equal((new Ratio(1, 3), new Ratio(1, 3)), (a.Sharing.Usual!.Now.Mine, b.Sharing.Usual!.Now.Mine));

            // Only seen and then taken back, it says nothing to the others, and neither does it before the user went on.
            using var c = new Workspace(new StateStore(":memory:", () => clock));
            c.Sync.Connect(folder);
            c.SharesCosts = true;
            c.SuggestSharing();
            c.DropSuggestedSharing();
            Assert.False(c.Sharing.HasRatio);
            c.SuggestSharing();
            foreach (var w in new[] { c, a, b, c })
                Sync(w);
            Assert.Equal((new Ratio(1, 3), new Ratio(1, 3), new Ratio(1, 3)), (a.Sharing.Usual!.Now.Mine, b.Sharing.Usual!.Now.Mine, c.Sharing.Usual!.Now.Mine));
            c.ConfirmSuggestedSharing();
            Assert.Equal(new Ratio(1, 3), c.Sharing.Usual!.Now.Mine);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
