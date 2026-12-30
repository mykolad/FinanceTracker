using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Categorization;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class OwedTests
{
    private static readonly string Groceries = TestWorkspace.Supermarket, Other = CategoryTree.SeedId("Income", "Income", "Other income");
    private static readonly DateOnly October = new(2026, 10, 1);

    private static Transaction On(int month, int day, decimal amount, string text, string account = "Account A", string currency = "EUR") =>
        Tx(amount, text, date: new DateOnly(2026, month, day), account: account, currency: currency);

    /// <summary>
    /// 1/3 is the user's until 14 November, then 1/2. Shared: 300 before the start, 90 in October, 60 and 100 in November, 500 from the
    /// joint account. FRIEND EXAMPLE sent 50 and got 20.
    /// </summary>
    private static Workspace With()
    {
        var w = TestWorkspace.With(On(9, 20, -300, "SHOP"), On(10, 5, -90, "SHOP"), On(11, 10, -60, "SHOP"), On(11, 20, -100, "SHOP"), On(11, 21, -500, "RENT", "Joint"),
            On(11, 22, 50, "FRIEND EXAMPLE"), On(11, 23, -20, "FRIEND EXAMPLE"), On(11, 24, -40, "BOOKS"), On(11, 25, -450, "TOUR", currency: "SEK"), On(11, 26, -15, "KIOSK"));
        w.SharesCosts = true;
        w.SetCategoryAndTag(["r0", "r1", "r2", "r3", "r4", "r8"], Groceries, Tags.Shared);
        w.SetCategoryAndTag(["r7"], Groceries, Tags.Private);
        w.StartSharing("Anna", new Ratio(1, 3));
        w.SetRatio(Sharing.FirstKind, new(2026, 11, 15), Ratio.Half);
        w.SetJoint(w.Row(4).Tx.Bank, "Joint", true);
        w.SetOweStart(new OweStart(October, 0));
        return w;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_the_partner_paid_for_the_user_alone_is_owed_in_full(bool hasKinds)
    {
        using var w = With();
        w.StartSharing("Anna", new Ratio(1, 3), new OweStart(new(2026, 11, 1), 0));
        if (hasKinds)
            w.AddKind("Holidays", Ratio.Half);
        MonthSummary Of(string? tag, bool mine) => MonthSummary.For(w, new(2026, 11), tag, mine: mine);
        var (owed, spent, own) = (Owed.For(w)!.Total, Of(null, false).Spending, Of(null, true).Spending);
        var (shared, alone) = (Of(Tags.Shared, true).SpendingByCategory.Total, Of(Tags.Private, true).SpendingByCategory.Total);
        Assert.DoesNotContain(Owed.For(w)!.Kinds, k => k.Kind.Id == Sharing.ForUser);

        var undo = w.SavePartnerPayment(Paid(11, 12, 40, kind: Sharing.ForUser));
        var now = Owed.For(w)!;
        Assert.Equal((owed - 40, 40m, 40m), (now.Total, now.Added, now.AddedMine));
        Assert.Equal((0m, 40m), now.Kinds.Where(k => k.Kind.Id == Sharing.ForUser).Select(k => (k.Theirs, k.Mine)).Single());
        // A shared cost where the user's share is all of it, so it counts in full whichever way costs are shown.
        Assert.Equal((spent - 40, own - 40), (Of(null, false).Spending, Of(null, true).Spending));
        Assert.Equal((shared + 40, alone), (Of(Tags.Shared, true).SpendingByCategory.Total, Of(Tags.Private, true).SpendingByCategory.Total));
        Assert.Equal(own - 40, HistorySummary.For(w, new(2026, 11), new(2026, 11), mine: true).Spending);
        var row = Assert.Single(Excel.MonthExport.ToTransactions(w.RowsAs(true), w.Tree, w.Events, w.Sharing), t => t.Description == "Shoes");
        Assert.Equal((-40m, -40m, Tags.Shared, "All yours", "1/1"), (row.Amount, row.WholeAmount, row.Tag, row.Ratio, row.RatioIfShared));
        // The rows by kind still add up to what is owed.
        Assert.Equal(now.Total, now.Start.Owed + now.Kinds.Sum(k => k.Theirs - k.Mine) + now.PaidPartner - now.PaidBack + now.Settled);

        // It isn't a kind and can't be picked for the user's own payments. Another ratio leaves it alone.
        Assert.Equal((hasKinds, false), (w.Sharing.HasKinds, w.Sharing.Choices.Any(k => k.Id == Sharing.ForUser)));
        w.SetRatio(Sharing.FirstKind, new(2026, 11, 1), Ratio.Half);
        Assert.Equal(40m, Owed.For(w)!.AddedMine);
        w.Undo(undo);
        Assert.Empty(w.PartnerPayments);
    }

    private static PartnerPayment Paid(int month, int day, decimal amount, string id = "p1", string? kind = null) => new(id, new(2026, month, day), "Shoes", amount, kind, Groceries);

    [Fact]
    public void A_month_starts_with_what_the_months_before_left_and_ends_where_the_whole_count_is_then()
    {
        using var w = With();
        w.SetOweStart(new OweStart(new(2026, 10, 3), 25));
        w.SetPayingBack(["r5", "r6"], true, "FRIEND EXAMPLE");
        w.SavePartnerPayment(Paid(10, 20, 30));
        w.SavePartnerPayment(Paid(12, 4, 80, "p2"));
        w.SettleUp(new(2026, 11, 15), 12.5m, false);
        var all = Owed.For(w)!;
        Assert.Equal(3, all.Months.Count);

        var before = 25m;
        foreach (var month in all.Months)
        {
            var one = Owed.ForMonth(w, month.Month)!;
            Assert.Equal((before, month.End, month.Theirs, month.AddedMine, month.PaidBack, month.Settled), (one.Start.Owed, one.Total, one.Theirs, one.AddedMine, one.PaidBack - one.PaidPartner, one.Settled));
            Assert.Equal(month.Month, Assert.Single(one.Months).Month);
            Assert.All(one.Moves, m => Assert.Equal(month.Month, YearMonth.Of(m.Date)));
            Assert.All(one.Shared, p => Assert.Equal(month.Month, p.Row.Month));
            before = month.End;
        }
        Assert.Equal(all.Total, before);
        // The first one starts where the count does, and before it there is nothing.
        Assert.Equal(w.Sharing.Start, Owed.ForMonth(w, new(2026, 10))!.Start);
        Assert.Null(Owed.ForMonth(w, new(2026, 9)));
    }

    [Fact]
    public void A_year_starts_with_what_the_years_before_left()
    {
        using var w = With();
        w.SavePartnerPayment(Paid(10, 20, 30));
        w.SavePartnerPayment(new("p2", new(2027, 2, 3), "Shoes", 80, null, Groceries));
        w.SettleUp(new(2027, 3, 1), 7.5m, false);
        var (all, first, second) = (Owed.For(w)!, Owed.ForYear(w, 2026)!, Owed.ForYear(w, 2027)!);
        Assert.Equal((w.Sharing.Start, 0m), (first.Start, first.Settled));
        Assert.Equal((first.Total, all.Total, 80m, 0), (second.Start.Owed, second.Total, second.Added, second.Payments));
        Assert.Equal(all.Theirs, first.Theirs);
        Assert.Null(Owed.ForYear(w, 2025));
    }

    [Fact]
    public void A_count_that_starts_even_before_the_first_statement_goes_by_the_currency_the_statements_bring()
    {
        using var w = TestWorkspace.With();
        w.StartSharing("Anna", Ratio.Half);
        w.SetOweStart(new OweStart(new DateOnly(2026, 1, 1), 0, ""));
        TestWorkspace.Add(w, Tx(-10m, "QUIBBLE", currency: "SEK"));
        Assert.Equal("SEK", w.Sharing.Start!.Currency);

        // From the next start on it stays that, whatever comes later.
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".db");
        try
        {
            using (var first = new Workspace(new StateStore(path)))
            {
                first.StartSharing("Anna", Ratio.Half);
                first.SetOweStart(new OweStart(new DateOnly(2026, 1, 1), 0, ""));
                TestWorkspace.Add(first, Tx(-10m, "QUIBBLE", currency: "SEK"));
            }
            using var second = new Workspace(new StateStore(path));
            TestWorkspace.Add(second, [.. Enumerable.Range(0, 3).Select(i => Tx(-10m - i, "ZORBLE", currency: "EUR"))]);
            Assert.Equal(("EUR", "SEK", null), (second.BaseCurrency, second.Sharing.Start!.Currency, second.LastChange));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }

        // Nor does another PC, which settles the start it knew, change one that was set since.
        var (mine, theirs, folder) = (path + "1", path + "2", path + "sync");
        // Two changes in the same millisecond have no order, so here time goes on with every look at the clock.
        var clock = DateTimeOffset.UtcNow;
        DateTimeOffset Now() => clock = clock.AddMilliseconds(1);
        Directory.CreateDirectory(folder);
        void Sync(Workspace pc)
        {
            pc.Sync.Connect(folder);
            var job = pc.Sync.Prepare()!;
            job.Run();
            pc.FinishSync(job);
        }
        try
        {
            using (var a = new Workspace(new StateStore(mine, Now)))
            using (var b = new Workspace(new StateStore(theirs, Now)))
            {
                a.StartSharing("Anna", Ratio.Half);
                a.SetOweStart(new OweStart(new DateOnly(2026, 1, 1), 0, ""));
                Sync(a);
                Sync(b);
                TestWorkspace.Add(b, Tx(-10m, "QUIBBLE", currency: "SEK"));
                TestWorkspace.Add(a, Tx(-10m, "QUIBBLE", currency: "EUR"));
            }
            using var here = new Workspace(new StateStore(mine, Now));
            here.SetOweStart(new OweStart(new DateOnly(2026, 1, 1), 50m, "EUR"));
            using var there = new Workspace(new StateStore(theirs, Now));
            Sync(there);
            Sync(here);
            Sync(there);
            Assert.All([here, there], pc => Assert.Equal((50m, "EUR"), (pc.Sharing.Start!.Owed, pc.Sharing.Start.Currency)));

            // Of two starts, the later one counts as a whole.
            here.SetOweStart(new OweStart(new DateOnly(2026, 2, 1), 100m, "EUR"));
            there.SetOweStart(new OweStart(new DateOnly(2026, 1, 1), 50m, "SEK"));
            Sync(here);
            Sync(there);
            Sync(here);
            Assert.All([here, there], pc => Assert.Equal(new OweStart(new DateOnly(2026, 1, 1), 50m, "SEK"), pc.Sharing.Start));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(mine);
            File.Delete(theirs);
            Directory.Delete(folder, true);
        }

        // What was typed in as owed keeps its own.
        w.SetOweStart(new OweStart(new DateOnly(2026, 1, 1), 50m, "EUR"));
        Assert.Equal((50m, "EUR"), (w.Sharing.Start!.Owed, w.Sharing.Start.Currency));
    }

    [Fact]
    public void The_partners_share_counts_from_the_start_and_not_for_the_joint_account()
    {
        using var w = With();
        var owed = Owed.For(w)!;
        // 60 of 90, 40 of 60 and 50 of 100.
        Assert.Equal((150m, 250m, 150m, 3, 500m), (owed.Total, owed.Paid, owed.Theirs, owed.Payments, owed.Joint));
        Assert.Equal([60m, 150m], owed.Months.Select(m => m.End));
        Assert.Equal((0, 1), (owed.Months[0].ChangedKinds.Count, owed.Months[1].ChangedKinds.Count));
        Assert.Equal(["Account A"], owed.Accounts);
        // What isn't sorted yet and what isn't in euros is said, not counted. Money from a person isn't a cost to sort.
        Assert.Equal(["r6", "r9"], owed.Unsorted.Select(p => p.Row.Id).Order());
        Assert.Equal(["r8"], owed.OtherCurrency.Select(r => r.Id));
        Assert.Equal(360m, Owed.For(w, start: new OweStart(October, 210))!.Total);
        Assert.Equal(350m, Owed.For(w, start: new OweStart(new(2026, 9, 1), 0))!.Total);
        w.SetOweStart(null);
        Assert.Null(Owed.For(w));
    }

    [Fact]
    public void Paying_back_leaves_income_and_spending_and_changes_the_balance()
    {
        using var w = With();
        w.SetCategory(["r5"], Other);
        w.SetCategoryAndTag(["r6"], Groceries, Tags.Private);
        var november = new YearMonth(2026, 11);
        // 60, 100, 500 and 20, and 40 that is private.
        Assert.Equal((50m, -720m), (MonthSummary.For(w, november).Income, MonthSummary.For(w, november).Spending));
        var undo = w.SetPayingBack(["r5", "r6"], true);
        var summary = MonthSummary.For(w, november);
        Assert.Equal((0m, -700m), (summary.Income, summary.Spending));
        Assert.DoesNotContain(summary.Uncategorized, r => r.Id is "r5" or "r6");
        var owed = Owed.For(w)!;
        Assert.Equal((120m, 50m, 20m), (owed.Total, owed.PaidBack, owed.PaidPartner));
        Assert.False(w.Row(5).NeedsReview);
        // The bank's own movements stay whole, with events left out too.
        Assert.Equal(-300m - 90 - 60 - 100 + 50 - 20 - 40 - 15, HistorySummary.For(w, new(2026, 1), november, leaveOutEvents: true).Accounts(null, "EUR").Single(a => a is { Account: "Account A", Currency: "EUR" }).Change);
        w.Undo(undo);
        Assert.Equal((150m, 50m), (Owed.For(w)!.Total, MonthSummary.For(w, november).Income));
        // Off, it is as if nothing was ever said.
        w.SetPayingBack(["r5"], true);
        w.SharesCosts = false;
        Assert.Equal(50m, MonthSummary.For(w, november).Income);
    }

    [Fact]
    public void Money_from_somebody_called_like_the_partner_is_worth_a_question()
    {
        using var w = With();
        bool IsAsked(string name, decimal amount = 80, string text = "Private transfer") => w.Sharing.IsLikelyPartner(Tx(amount, text, counterparty: name));
        Assert.True(IsAsked("EXAMPLE ANNA") && IsAsked("Anna Example") && IsAsked("", text: "Payment from Anna Example"));
        // Going out it can be a shop, until the user has said what the partner is called at the bank.
        Assert.False(IsAsked("EXAMPLE ANNA", -80) || IsAsked("ANNABEL EXAMPLE") || IsAsked("ANNA & CO") || IsAsked("ANNA 24"));
        w.SetPayee("EXAMPLE ANNA");
        Assert.True(IsAsked("EXAMPLE ANNA", -80));
        w.SharesCosts = false;
        Assert.False(IsAsked("EXAMPLE ANNA"));
    }

    [Fact]
    public void Money_from_the_partner_is_asked_about_and_never_offered_as_a_transfer()
    {
        using var w = TestWorkspace.With(Tx(80m, "Private transfer", counterparty: "EXAMPLE ANNA"), Tx(-9m, "QUIBBLE"));
        void Guess() => w.SetSuggestions([("r0", new Suggestion(CategoryTree.OwnAccounts, Confidence.Medium, "Looks like a transfer", []))]);
        Guess();
        Assert.NotNull(w.Row(0).LikelyTransfer);
        // As the setup leaves it: a share, and nothing said about counting who owes whom.
        w.StartSharing("Anna", Ratio.Half);
        Guess();
        Assert.Null(w.Sharing.Start);
        Assert.Equal((null, true), (w.Row(0).LikelyTransfer, w.AsksPayingBack(w.Row(0))));
        Assert.False(w.AsksPayingBack(w.Row(1)));

        w.SetPayingBack(["r0"], true);
        Assert.Equal((true, false), (w.Row(0).IsPayingBack, w.AsksPayingBack(w.Row(0))));
        w.SetPayingBack(["r0"], false);
        Assert.Equal((null, false), (w.Row(0).LikelyTransfer, w.AsksPayingBack(w.Row(0))));
    }

    [Fact]
    public void Money_from_the_partner_before_the_count_starts_isnt_asked_about()
    {
        using var w = TestWorkspace.With(Tx(80m, "Private transfer", counterparty: "EXAMPLE ANNA"));
        var day = w.Row(0).Tx.Date;
        w.StartSharing("Anna", Ratio.Half, new OweStart(day, 0));
        Assert.True(w.AsksPayingBack(w.Row(0)));
        w.SetOweStart(new OweStart(day.AddDays(1), 0));
        Assert.False(w.AsksPayingBack(w.Row(0)));
    }

    [Fact]
    public void What_was_owed_at_the_start_and_paid_back_after_it_leaves_the_rest_as_it_was()
    {
        using var w = With();
        w.SetOweStart(new OweStart(new(2026, 11, 1), 0));
        var before = Owed.For(w)!.Total;
        w.SetCategory(["r5"], CategoryTree.OwnAccounts);
        w.SetPayingBack(["r5"], true);
        w.SetOweStart(new OweStart(new(2026, 11, 1), 50));
        Assert.Equal(before, Owed.For(w)!.Total);
    }

    [Fact]
    public void The_name_at_the_bank_is_only_enough_once_the_user_is_sure()
    {
        using var w = With();
        w.SetPayingBack(["r5"], true, payee: "Friend Example");
        Assert.Equal((true, false), (w.Row(5).IsPayingBack, w.Row(6).IsPayingBack));
        Assert.True(w.Sharing.IsWithPayee(w.Row(6).Tx));
        w.SetPayeeSure(true);
        Assert.True(w.Row(6).IsPayingBack);
        // What the user says of a row, or files by hand, comes first.
        w.SetPayingBack(["r6"], false);
        Assert.False(w.Row(6).IsPayingBack);
        using var other = With();
        other.SetCategory(["r6"], Groceries);
        other.SetPayee("FRIEND EXAMPLE");
        other.SetPayeeSure(true);
        Assert.Equal((true, false), (other.Row(5).IsPayingBack, other.Row(6).IsPayingBack));
        // Both put money into a joint account, which isn't paying back.
        other.SetJoint(other.Row(5).Tx.Bank, "Account A", true);
        Assert.False(other.Row(5).IsPayingBack);
    }

    [Fact]
    public void What_the_partner_paid_counts_by_its_date_and_is_in_no_statement()
    {
        using var w = With();
        var november = new YearMonth(2026, 11);
        var before = MonthSummary.For(w, november, mine: true);
        w.SavePartnerPayment(Paid(11, 12, 96));
        Assert.Equal((118m, 32m, 96m), (Owed.For(w)!.Total, Owed.For(w)!.AddedMine, Owed.For(w)!.Added));
        var after = MonthSummary.For(w, november, mine: true);
        Assert.Equal((-32m, -96m), (after.Spending - before.Spending, MonthSummary.For(w, november).Spending - -700m));
        Assert.Equal((before.Transactions, 1), (after.Transactions, after.Added.Count));
        Assert.DoesNotContain(w.Rows, r => r.Added is not null);
        var history = HistorySummary.For(w, november, november, mine: true);
        Assert.Equal(after.Spending, history.Spending);
        Assert.DoesNotContain(history.Accounts(null, "EUR"), a => a.Account == "Added by you");
        // Changed, then deleted, and back.
        w.SavePartnerPayment(Paid(11, 16, 96));
        Assert.Equal(102m, Owed.For(w)!.Total);
        var undo = w.DeletePartnerPayment("p1");
        Assert.Equal(150m, Owed.For(w)!.Total);
        w.Undo(undo);
        Assert.Equal(102m, Owed.For(w)!.Total);
        // Without a category, or in a month without statements, it is in the balance alone.
        w.SavePartnerPayment(Paid(11, 16, 96) with { CategoryId = null });
        w.SavePartnerPayment(Paid(12, 2, 10, "p2"));
        Assert.Equal((97m, before.Spending), (Owed.For(w)!.Total, MonthSummary.For(w, november, mine: true).Spending));
        Assert.DoesNotContain(new YearMonth(2026, 12), w.Months);
        Assert.Equal(0, MonthSummary.For(w, new(2026, 12), mine: true).Spending);
    }

    [Fact]
    public void Settling_up_starts_again_at_zero_and_changes_nothing_else()
    {
        using var w = With();
        var spending = MonthSummary.For(w, new(2026, 11)).Spending;
        var day = new DateOnly(2026, 11, 12);
        var then = Owed.For(w, until: day)!.Total;
        Assert.Equal(100m, then);
        var undo = w.SettleUp(day, then, isLetGo: false);
        var owed = Owed.For(w)!;
        Assert.Equal((50m, -100m, 0m, spending), (owed.Total, owed.Settled, Owed.For(w, until: day)!.Total, MonthSummary.For(w, new(2026, 11)).Spending));
        Assert.Equal([OwedMoveKind.Settled, OwedMoveKind.Start], owed.Moves.Select(m => m.Kind));
        w.Undo(undo);
        Assert.Equal(150m, Owed.For(w)!.Total);
    }

    [Fact]
    public void One_debt_that_two_PCs_settle_is_settled_once()
    {
        var folder = Directory.CreateTempSubdirectory("ft-").FullName;
        try
        {
            static void Sync(Workspace w)
            {
                var job = w.Sync.Prepare()!;
                job.Run();
                w.FinishSync(job);
            }
            using var a = With();
            using var b = new Workspace(new StateStore(":memory:"));
            a.Sync.Connect(folder);
            b.Sync.Connect(folder);
            Sync(a);
            Sync(b);
            var day = new DateOnly(2026, 11, 30);
            foreach (var w in new[] { a, b })
                w.SettleUp(day, Owed.For(w, until: day)!.Total, isLetGo: true);
            Sync(a);
            Sync(b);
            Sync(a);
            Assert.Equal((0m, 0m, 1), (Owed.For(a)!.Total, Owed.For(b)!.Total, a.SettleMarks.Count));

            // Settled again on both while offline: the later one holds as a whole, never the sum of one with the part let go of the other.
            var letGo = a.SettleMarks[0].LetGo;
            a.SettleUp(day, 50, isLetGo: true);
            b.SettleUp(day, 20, isLetGo: false);
            Sync(a);
            Sync(b);
            Sync(a);
            Assert.Equal(a.SettleMarks, b.SettleMarks);
            Assert.Contains((a.SettleMarks[0].InCash, a.SettleMarks[0].LetGo), new[] { (0m, letGo + 50), (20m, letGo) });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void What_was_paid_in_cash_and_what_was_let_go_stay_apart()
    {
        using var w = With();
        var day = new DateOnly(2026, 11, 30);
        w.SettleUp(day, 100, isLetGo: false);
        w.SettleUp(day, 50, isLetGo: true);
        var mark = Assert.Single(w.SettleMarks);
        Assert.Equal((150m, 100m, 50m, 0m), (mark.Amount, mark.InCash, mark.LetGo, Owed.For(w)!.Total));
    }

    [Fact]
    public void Undo_leaves_what_another_PC_has_changed_since()
    {
        using var w = With();
        var day = new DateOnly(2026, 11, 30);
        // A mark that came to another amount on another PC.
        var undo = w.SettleUp(day, 150, isLetGo: false);
        w.SettleUp(day, -48, isLetGo: false);
        w.Undo(undo);
        Assert.Equal((day, 102m), (Assert.Single(w.SettleMarks).Date, w.SettleMarks[0].Amount));
        // A payment that got a category there, which it had none of here.
        undo = w.SavePartnerPayment(Paid(11, 16, 96) with { CategoryId = null });
        w.SavePartnerPayment(Paid(11, 16, 96));
        w.Undo(undo);
        Assert.Equal((96m, Groceries), (Assert.Single(w.PartnerPayments).Amount, w.PartnerPayments[0].CategoryId));
        // One that nobody touched goes, and so does one that was deleted before and added again.
        undo = w.SavePartnerPayment(Paid(11, 17, 5, "p2"));
        w.Undo(undo);
        w.DeletePartnerPayment("p1");
        undo = w.SavePartnerPayment(Paid(11, 16, 90));
        w.Undo(undo);
        Assert.Empty(w.PartnerPayments);
        // A ratio whose date another PC moved stays too.
        undo = w.SetRatio(Sharing.FirstKind, new(2026, 12, 1), new Ratio(3, 4));
        w.MoveRatio(w.Sharing.Usual!.Now, new(2026, 12, 5));
        w.Undo(undo);
        Assert.Equal((new DateOnly(2026, 12, 5), new Ratio(3, 4)), (w.Sharing.Usual!.Now.From!.Value, w.Sharing.Usual.Now.Mine));
    }

    [Fact]
    public void What_is_settled_later_the_same_day_is_added()
    {
        using var w = With();
        var day = new DateOnly(2026, 11, 30);
        w.SettleUp(day, 150, isLetGo: false);
        w.SavePartnerPayment(Paid(11, 16, 96));
        var undo = w.SettleUp(day, Owed.For(w, until: day)!.Total, isLetGo: false);
        Assert.Equal((0m, 102m), (Owed.For(w)!.Total, Assert.Single(w.SettleMarks).Amount));
        w.Undo(undo);
        Assert.Equal(-48m, Owed.For(w)!.Total);
    }

    [Fact]
    public void A_change_of_ratio_or_kind_shows_its_balance_before_it_is_made()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", new Ratio(1, 4));
        w.SetTag(["r3"], Tags.Shared, holidays);
        Assert.Equal(175m, Owed.For(w)!.Total);
        Assert.Equal([(Sharing.FirstKind, 100m), (holidays, 75m)], Owed.For(w)!.Kinds.Select(k => (k.Kind.Id, k.Theirs)));
        Assert.Equal(150m, Owed.For(w, w.Sharing.Without(holidays, Sharing.FirstKind))!.Total);
        Assert.Equal(100m, Owed.For(w, w.Sharing.Without(holidays, Tags.Private))!.Total);
        w.DeleteKind(holidays, Sharing.FirstKind);
        Assert.Equal(150m, Owed.For(w)!.Total);
        var kind = w.Sharing.Usual!;
        Assert.Equal(166.67m, Owed.For(w, w.Sharing.With(kind.Id, [kind.Steps[0]]))!.Total);
        w.RemoveRatio(kind.Now);
        Assert.Equal(166.67m, Owed.For(w)!.Total);
    }

    [Fact]
    public void Paying_back_is_no_regular_payment_and_no_transfer()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 8).Select(m => On(m, 3, 600, "FRIEND EXAMPLE")), On(8, 3, -600, "OTHER", "Account B")]);
        w.SharesCosts = true;
        w.StartSharing("Anna", Ratio.Half);
        w.SetCategory(w.Rows.Where(r => r.Tx.Amount > 0).Select(r => r.Id).ToList(), Other);
        Assert.NotEmpty(w.RepeatIncome.All);
        w.SetPayingBack(w.Rows.Where(r => r.Tx.Amount > 0).Select(r => r.Id).ToList(), true);
        Assert.Empty(w.RepeatIncome.All);
        Assert.All(w.Rows, r => Assert.Null(r.LikelyTransfer));
    }

    [Fact]
    public void Paying_back_on_an_account_that_became_joint_counts_as_usual_again()
    {
        using var w = With();
        w.SetCategory(["r5"], Other);
        w.SetPayingBack(["r5"], true);
        w.SetJoint(w.Row(5).Tx.Bank, "Account A", true);
        Assert.False(w.Row(5).IsPayingBack);
        Assert.Equal(50m, MonthSummary.For(w, new(2026, 11)).Income);
    }

    [Fact]
    public void Paying_back_teaches_nothing_about_other_money_from_that_name()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 4).Select(m => On(m, 3, 600, "FRIEND EXAMPLE"))]);
        w.SharesCosts = true;
        w.StartSharing("Anna", Ratio.Half);
        w.SetCategory(["r0", "r1", "r2"], Other);
        Assert.Equal(Other, w.Row(3).CategoryId);
        Assert.NotNull(new Suggestions.HistorySuggester(w.Tree, w.Rows).Suggest(w.Row(3).Tx));
        w.SetPayingBack(["r0", "r1", "r2"], true);
        Assert.Null(w.Row(3).CategoryId);
        var history = new Suggestions.HistorySuggester(w.Tree, w.Rows);
        Assert.Null(history.Suggest(w.Row(3).Tx));
        Assert.Empty(history.Examples(w.Row(3).Tx, 24));
    }

    [Fact]
    public void A_payment_of_the_partner_keeps_its_currency_and_saving_brings_it_back()
    {
        using var w = With();
        w.SavePartnerPayment(Paid(11, 16, 96) with { Currency = "SEK" });
        Assert.Equal((150m, 0), (Owed.For(w)!.Total, MonthSummary.For(w, new(2026, 11)).Added.Count));
        Assert.Equal("SEK", Assert.Single(w.PartnerPayments).Currency);
        w.DeletePartnerPayment("p1");
        // As when another PC deleted it while it was open here.
        w.SavePartnerPayment(Paid(11, 16, 96));
        Assert.Equal(102m, Owed.For(w)!.Total);
    }

    [Fact]
    public void The_count_stays_in_its_currency_when_most_statements_are_in_another()
    {
        using var w = With();
        w.SetOweStart(new OweStart(October, 10));
        w.SettleUp(new(2026, 11, 12), 100, isLetGo: true);
        w.SavePartnerPayment(Paid(11, 16, 96));
        var before = Owed.For(w)!;
        w.AddImport(new Importing.ImportRecord("more", "more.csv", "SEB", "", "2026-12-01", "2026-12-31", 20, 20, 0, []),
            Enumerable.Range(1, 20).Select(d => On(12, d, -100, "BUTIK", "Account S", "SEK").WithId($"s{d}")));
        Assert.Equal("SEK", w.BaseCurrency);
        Assert.Equal((before.Total, "EUR"), (Owed.For(w)!.Total, Owed.For(w)!.Currency));
    }

    [Fact]
    public void Sharing_can_start_with_an_amount_owed()
    {
        using var w = With();
        w.StartSharing("Anna", new Ratio(1, 3), new OweStart(October, 25));
        Assert.Equal(new OweStart(October, 25), w.Sharing.Start);
    }

    [Fact]
    public void What_isnt_paying_back_after_all_waits_to_be_sorted()
    {
        using var w = With();
        w.SetPayee("FRIEND EXAMPLE");
        Assert.DoesNotContain(Owed.For(w)!.Unsorted, p => p.Row.Id == "r6");
        w.SetPayingBack(["r6"], false);
        Assert.Contains(Owed.For(w)!.Unsorted, p => p.Row.Id == "r6");
    }

    [Fact]
    public void Another_kind_is_no_new_decision_about_the_merchant()
    {
        using var w = With();
        var (_, holidays) = w.AddKind("Holidays", Ratio.Half);
        var decided = w.Row(1).DecidedAt;
        var undo = w.SetTag(["r1"], Tags.Shared, holidays);
        Assert.Equal((holidays, decided), (w.Row(1).Parts[0].KindId, w.Row(1).DecidedAt));
        w.SetTag(["r1"], Tags.Shared);
        Assert.Equal((Sharing.FirstKind, decided), (w.Row(1).Parts[0].KindId, w.Row(1).DecidedAt));
        w.SetTag(["r1"], Tags.Private);
        // Nor is another tag.
        Assert.Equal((Tags.Private, decided), (w.Row(1).Tag, w.Row(1).DecidedAt));
    }

    [Fact]
    public void What_the_partner_paid_goes_along_when_its_category_is_merged_or_deleted()
    {
        using var w = With();
        w.SavePartnerPayment(Paid(11, 16, 96));
        Assert.Equal(1, w.PartnerPaymentsUnder(Groceries));
        // Also while sharing is off, or deleting the category would say that nothing uses it.
        var off = new List<UndoStep>();
        while (w.Sharing.HasRatio)
            off.Add(w.RemoveRatio(w.Sharing.Kinds.SelectMany(k => k.Steps).First()));
        Assert.Equal((0, 1), (w.PartnerPayments.Count, w.PartnerPaymentsUnder(Groceries)));
        foreach (var step in Enumerable.Reverse(off))
            w.Undo(step);
        var undo = w.MergeInto(Groceries, TestWorkspace.Restaurant);
        Assert.Equal((TestWorkspace.Restaurant, 1), (w.PartnerPayments[0].CategoryId, MonthSummary.For(w, new(2026, 11)).Added.Count));
        w.Undo(undo);
        Assert.Equal(Groceries, w.PartnerPayments[0].CategoryId);
        w.DeleteNode(Groceries, null, keepRules: false);
        Assert.Equal((null, 102m), (w.PartnerPayments[0].CategoryId, Owed.For(w)!.Total));
    }

    [Fact]
    public void A_choice_whose_category_is_gone_still_asks_for_another()
    {
        using var w = With();
        var (_, gone) = w.AddNode(CategoryTree.SeedId("Spending", "Groceries"), "Gone");
        w.SetCategory(["r6"], gone);
        w.SetPayee("FRIEND EXAMPLE");
        w.SetPayeeSure(true);
        Assert.False(w.Row(6).IsPayingBack);
        // As when another PC deleted it.
        w.DeleteNode(gone, null, keepRules: false);
        Assert.Equal((true, false), (w.Row(6).IsLeftOpen, w.Row(6).IsPayingBack));
        w.SetPayingBack(["r6"], true);
        Assert.True(w.Row(6).IsPayingBack);
    }

    private static Transaction Friend(int month, int day, decimal amount, string text) => Tx(amount, text, "EXAMPLE ANNA", date: new DateOnly(2026, month, day));

    /// <summary>The partner's part of the rent goes out each month, and once their part of a tax came in.</summary>
    private static Workspace WithRent(bool isSure)
    {
        var w = TestWorkspace.With(Friend(10, 2, -285, "Rent share"), Friend(10, 21, 400, "Tax for rent"), Friend(11, 2, -285, "Rent share"), Friend(11, 9, 50, "Dinner"),
            Friend(11, 12, -30, "Dinner"), Friend(12, 2, -285, "Rent share"), Friend(9, 2, -285, "Rent share"));
        w.SharesCosts = true;
        w.StartSharing("Anna", Ratio.Half, new OweStart(new(2026, 9, 1), 0));
        w.SetPayee("EXAMPLE ANNA");
        w.SetPayeeSure(isSure);
        return w;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_payment_like_one_that_was_filed_under_a_category_goes_the_same_way(bool isSure)
    {
        using var w = WithRent(isSure);
        (bool IsPayingBack, bool IsAsked, string? Category) Is(int row) => (w.Row(row).IsPayingBack, w.AsksPayingBack(w.Row(row)), w.Row(row).IsPayingBack ? null : w.Row(row).CategoryId);
        var open = (isSure, !isSure, (string?)null);
        Assert.All(Enumerable.Range(0, 7), i => Assert.Equal(open, Is(i)));

        var undo = w.SetCategory(["r0"], Other);
        Assert.Equal((false, false, Other), Is(2));
        Assert.Equal((false, false, Other), Is(5));
        Assert.Equal(-285m, MonthSummary.For(w, new YearMonth(2026, 12), mine: true).Income);
        // Neither what came before it nor what says something else.
        Assert.All([1, 3, 4], i => Assert.Equal(open, Is(i)));
        Assert.Equal((isSure, !isSure), (Is(6).IsPayingBack, Is(6).IsAsked));
        Assert.Equal(isSure ? 285m - 400 - 50 + 30 : 0, Owed.For(w)!.Total);

        // What was said last counts.
        w.SetPayingBack(["r2"], true);
        Assert.Equal((isSure, !isSure), (Is(5).IsPayingBack, Is(5).IsAsked));
        w.SetPayingBack(["r2"], false);
        Assert.Equal((false, false, Other), Is(5));
        w.Undo(undo);
        Assert.Equal(open, Is(5));
    }

    [Fact]
    public void A_payment_that_was_filed_as_a_transfer_or_left_open_says_nothing_of_later_ones()
    {
        using var w = WithRent(isSure: true);
        w.SetCategory(["r0"], Other);
        w.SetCategory(["r2"], CategoryTree.OwnAccounts);
        Assert.True(w.Row(5).IsPayingBack);
        w.SetCategory(["r2"], Assignment.Uncategorized);
        Assert.True(w.Row(5).IsPayingBack);
        w.SetCategory(["r2"], Groceries);
        Assert.False(w.Row(5).IsPayingBack);
        w.Split(w.Row(2), [new SplitLine(CategoryTree.OwnAccounts, null, -200), new SplitLine(CategoryTree.Securities, null, -85)]);
        Assert.True(w.Row(5).IsPayingBack);
        w.Split(w.Row(2), [new SplitLine(Other, null, -200), new SplitLine(Groceries, Tags.Private, -85)]);
        Assert.False(w.Row(5).IsPayingBack);
    }

    [Fact]
    public void A_payment_that_a_rule_files_the_same_way_is_reviewed_too_when_it_stops_being_paying_back()
    {
        using var w = WithRent(isSure: true);
        w.SaveRules([new AppRule { Id = "rent", Name = "Rent", Kind = RuleKind.Category, CategoryId = Other, Conditions = [new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Contains, Values = ["Rent share"] }] }]);
        w.AcceptReview(w.Rows.Select(r => r.Id));
        Assert.True(w.Row(5).IsPayingBack);
        w.SetCategory(["r0"], Other);
        Assert.False(w.Row(5).IsPayingBack);
        Assert.Contains("r5", w.InReview);

        // Accepted like that it stays, also when the one it followed is paying back after all.
        w.AcceptReview(w.Rows.Select(r => r.Id));
        w.SetPayingBack(["r0"], true);
        Assert.Equal((false, Other), (w.Row(5).IsPayingBack, w.Row(5).CategoryId));
        // The rule still says what it is, and the user's own word comes first.
        w.SetPayingBack(["r5"], true);
        Assert.True(w.Row(5).IsPayingBack);
    }

    [Fact]
    public void A_payment_kept_as_it_was_filed_stays_when_the_one_it_followed_is_paying_back()
    {
        using var w = TestWorkspace.With(Friend(10, 2, -285, "Rent share"));
        w.StartSharing("Anna", Ratio.Half, new OweStart(October, 0));
        w.SetPayee("EXAMPLE ANNA");
        w.SetPayeeSure(true);
        w.SetCategory(["r0"], Other);
        TestWorkspace.Add(w, Friend(10, 2, -285, "Rent share"), Friend(11, 2, -285, "Rent share"));
        Assert.Equal((false, false, Other), (w.Row(1).IsPayingBack, w.Row(1).NeedsReview, w.Row(1).CategoryId));
        w.SetCategory(["r0"], Groceries);
        Assert.Equal((false, Other), (w.Row(1).IsPayingBack, w.Row(1).CategoryId));
        w.SetPayingBack(["r0"], true);
        Assert.Equal((false, Other), (w.Row(1).IsPayingBack, w.Row(1).CategoryId));
    }

    [Fact]
    public void A_payment_that_waits_for_review_after_a_split_one_stays_in_review_when_that_one_is_paying_back()
    {
        using var w = TestWorkspace.With(Friend(10, 2, -285, "Rent share"));
        w.StartSharing("Anna", Ratio.Half, new OweStart(October, 0));
        w.SetPayee("EXAMPLE ANNA");
        w.SetPayeeSure(true);
        // Left open first, which the split settles.
        w.SetCategory(["r0"], Assignment.Uncategorized);
        w.Split(w.Row(0), [new SplitLine(Other, null, -200), new SplitLine(Groceries, Tags.Private, -85)]);
        TestWorkspace.Add(w, Friend(10, 2, -285, "Rent share"), Friend(11, 2, -285, "Rent share"));
        Assert.Equal((false, true, false), (w.Row(1).IsPayingBack, w.Row(1).NeedsReview, w.InReview.Contains("r1")));
        w.SetPayingBack(["r0"], true);
        Assert.Equal((true, true), (w.Row(1).IsPayingBack, w.InReview.Contains("r1")));
    }

    [Fact]
    public void A_payment_that_stops_or_starts_being_paying_back_with_a_choice_is_reviewed()
    {
        using var w = WithRent(isSure: true);
        w.SetCategory(["r0"], Other);
        Assert.Contains("r2", w.InReview);
        Assert.Contains("r5", w.InReview);
        w.AcceptReview(["r0", "r2", "r5"]);
        Assert.DoesNotContain("r5", w.InReview);
        // Accepted as it was, so this stays although the choices behind it are gone.
        w.SetPayingBack(["r0", "r2"], true);
        Assert.True(w.Row(5) is { IsPayingBack: false, IsUserCategory: true });
    }

    [Fact]
    public void Without_a_description_of_its_own_each_payment_is_asked_about()
    {
        using var w = TestWorkspace.With(Friend(10, 2, -285, "Payment"), Friend(11, 2, -285, "Payment"));
        w.StartSharing("Anna", Ratio.Half, new OweStart(October, 0));
        w.SetPayee("EXAMPLE ANNA");
        w.SetCategory(["r0"], Other);
        Assert.True(w.AsksPayingBack(w.Row(1)));
        w.SetPayeeSure(true);
        Assert.True(w.Row(1).IsPayingBack);
    }

    [Fact]
    public void In_the_report_a_transfer_can_become_a_shared_cost()
    {
        using var w = With();
        w.SetCategory(["r3"], CategoryTree.OwnAccounts);
        w.SetPayingBack(["r5"], true);
        var rows = Excel.MonthExport.ToTransactions(w.RowsAs(true), w.Tree, w.Events, w.Sharing);
        var transfer = rows.Single(t => t.Date == new DateOnly(2026, 11, 20));
        Assert.Equal((-100m, "1/2", "", "1/2"), (transfer.Amount, transfer.RatioIfShared, transfer.Ratio, rows.Single(t => t.Amount == 50).RatioIfShared));
    }

    [Fact]
    public void A_category_stays_once_something_the_partner_paid_is_in_it()
    {
        using var w = With();
        var parent = CategoryTree.SeedId("Spending", "Groceries");
        var (undo, used) = w.AddNode(parent, "Market");
        var (undoOther, unused) = w.AddNode(parent, "Other market");
        w.SavePartnerPayment(Paid(11, 16, 96) with { CategoryId = used });
        w.SharesCosts = false;
        w.UndoUnlessUsed(undo);
        w.UndoUnlessUsed(undoOther);
        Assert.Equal((true, false), (w.Tree.Leaf(used) is not null, w.Tree.Leaf(unused) is not null));
    }

    [Fact]
    public void A_name_of_nothing_but_marks_is_no_name()
    {
        using var w = With();
        w.SetPayee(" . ");
        Assert.Equal("", w.Sharing.Payee);
        // Nor if an older version stored it.
        w.SetSetting("payee", ".,");
        w.SetPayeeSure(true);
        Assert.False(w.Sharing.IsWithPayee(Tx(-5, "SHOP", counterparty: "")));
        Assert.DoesNotContain(w.Rows, r => r.IsPayingBack);
    }

    [Fact]
    public void The_report_finds_a_free_name_for_paying_back()
    {
        using var w = With();
        w.AddNode(CategoryTree.Spending, "Paying back");
        w.AddNode(CategoryTree.Income, "Paying back 2");
        w.SetPayingBack(["r5"], true);
        Assert.Equal("Paying back 3", Excel.MonthExport.ToTransactions(w.Rows, w.Tree, w.Events, w.Sharing).Single(t => t.Amount == 50).Category);
    }

    [Fact]
    public void The_report_keeps_paying_back_out_of_net()
    {
        using var w = With();
        w.SetPayingBack(["r5"], true);
        var rows = Excel.MonthExport.ToTransactions(w.Rows, w.Tree, w.Events, w.Sharing);
        Assert.Equal((10, "Paying back", 50m), (rows.Count, rows.Single(t => t.Description == "FRIEND EXAMPLE" && t.Amount > 0).Category, rows.Single(t => t.Category == "Paying back").Amount));
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        try
        {
            Excel.MonthExport.Write(path, w.Rows, w.Tree, Period.Of(new(2026, 11)), w.Events, w.Sharing);
            using var book = new ClosedXML.Excel.XLWorkbook(path);
            Assert.Contains("Transfers > Paying back > Paying back", book.Worksheet("Transfers").Table("TfTable").DataRange.Rows().Select(r => r.Cell(9).GetString()));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void What_is_behind_each_figure_adds_up_to_it()
    {
        // Spending, a refund, a joint account's, one split in three ways, one before the start and one in dollars.
        var refund = On(10, 9, 12.35m, "QUIBBLE");
        LedgerRow[] Of(Workspace w, IEnumerable<LedgerPart> parts) => parts.Select(p => p.Row).Distinct().ToArray();
        using var w = TestWorkspace.With(On(10, 2, -285.01m, "QUIBBLE"), On(10, 3, -60.03m, "ZORBLE"), refund, On(10, 5, -100, "WIMBLE"),
            On(9, 5, -40, "SNARK"), On(10, 6, -40, "GRONK", currency: "USD"), On(10, 7, -50, "FLUMP"));
        w.StartSharing("Anna", new Ratio(2, 3), new OweStart(October, 0));
        var half = w.AddKind("Half", Ratio.Half).Id;
        w.SetCategory(["r0", "r1", "r2", "r4", "r5", "r6"], Groceries);
        w.SetTag(["r0", "r1", "r2", "r4", "r5", "r6"], Tags.Shared);
        w.SetTag(["r1"], Tags.Shared, half);
        w.SetTag(["r6"], Tags.Shared, Sharing.ForPartner);
        w.Split(w.Row(3), [new SplitLine(Groceries, Tags.Shared, -70), new SplitLine(Groceries, Tags.Shared, -20) { Kind = half }, new SplitLine(Other, Tags.Private, -10)]);
        var owed = Owed.For(w)!;
        var all = Of(w, owed.Shared);
        Assert.Equal(5, all.Length);
        Assert.Equal(owed.Paid, -all.Sum(r => new RowFilter(Tag: RowFilter.Divided).AmountOf(r, w.Tree)));
        Assert.Equal(owed.Theirs, all.SelectMany(r => r.Parts).Sum(w.Sharing.Owes));
        foreach (var kind in owed.Kinds)
        {
            var filter = new RowFilter(Tag: RowFilter.OfKind(kind.Kind.Id));
            var rows = Of(w, owed.Shared.Where(p => p.KindId == kind.Kind.Id));
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.True(filter.Has(r, w.Tree)));
            Assert.Equal(kind.Theirs, rows.SelectMany(r => filter.PartsOf(r, w.Tree)).Sum(w.Sharing.Owes));
        }
        // What comes back takes away from what is owed.
        Assert.Equal(-4.12m, w.Row(2).Parts.Sum(w.Sharing.Owes));
        // Nothing is owed for what was before the start, or isn't in the currency of the count.
        Assert.Equal(0, w.Row(4).Parts.Concat(w.Row(5).Parts).Sum(w.Sharing.Owes));
        // A category and a tag have to be true of the same line.
        Assert.False(new RowFilter(Other, Tags.Shared).Has(w.Row(3), w.Tree));
        Assert.Equal(-10, new RowFilter(CategoryTree.Income, Tags.Private).AmountOf(w.Row(3), w.Tree));
    }

    [Fact]
    public void Shared_income_is_a_group_of_its_own_as_it_is_not_divided()
    {
        using var w = TestWorkspace.With(On(10, 2, 20, "QUIBBLE"), On(10, 3, -30, "ZORBLE"));
        w.SetCategoryAndTag(["r0"], Other, Tags.Shared);
        w.SetCategoryAndTag(["r1"], Groceries, Tags.Shared);
        IEnumerable<string> Keys() => RowGroups.Of(w.Rows, GroupBy.Tag, w.Tree, w.Sharing).Select(g => g.Key);
        Assert.Equal([Tags.Shared], Keys());
        w.StartSharing("Anna", Ratio.Half, null);
        Assert.Equal([Tags.Shared, RowGroups.SharedIncome], Keys());
        var income = w.Rows.Single(r => r.Id == "r0");
        var cost = w.Rows.Single(r => r.Id == "r1");
        Assert.True(new RowFilter(Tag: RowGroups.SharedIncome).Has(income, w.Tree));
        Assert.False(new RowFilter(Tag: RowGroups.SharedIncome).Has(cost, w.Tree));
        Assert.True(new RowFilter(Tag: RowFilter.Divided).Has(cost, w.Tree));
        Assert.True(new RowFilter(Tag: Tags.Shared).Has(income, w.Tree));
    }

    [Fact]
    public void Investments_have_no_tag_and_one_moved_to_a_cost_gets_that_of_its_category()
    {
        using var w = TestWorkspace.With(On(10, 2, -20, "QUIBBLE"), On(10, 3, -30, "ZORBLE"));
        w.StartSharing("Anna", new Ratio(1, 3));
        w.SetOweStart(new OweStart(October, 0));
        w.SetDefaultTag(Groceries, Tags.Shared);
        w.SetTag(["r0"], Tags.Private);
        // What was said of the category, a tag rule and the row itself all count for nothing while it is an investment.
        w.SetDefaultTag(CategoryTree.Securities, Tags.Shared);
        w.SaveRules([new Rules.AppRule { Id = "t", Kind = Rules.RuleKind.Tag, Tag = Tags.Shared, Conditions = [new Categorization.RuleCondition { Field = Categorization.RuleFields.Description, Op = Categorization.RuleOps.Contains, Values = ["QUIBBLE"] }] }]);
        w.SetCategory(["r0"], CategoryTree.Securities);
        LedgerRow Row() => w.Rows.Single(r => r.Id == "r0");
        Assert.Equal((Tags.Private, false, ""), (Row().Tag, Row().IsUserTag, Row().TagRuleName));
        Assert.Equal(RowGroups.Invested, RowGroups.KeyOf(Row(), GroupBy.Tag, w.Sharing));
        Assert.Equal(0, Owed.For(w)!.Total);
        w.SaveRules([]);
        w.DeleteRule("t");
        var moved = w.SetCategory(["r0"], Groceries);
        Assert.Equal((Tags.Shared, false), (Row().Tag, Row().IsUserTag));
        Assert.Equal(13.33m, Owed.For(w)!.Total);
        w.Undo(moved);
        Assert.Equal(CategoryTree.Investments, Row().SectionId);
        // The line of a split one too.
        w.Split(w.Rows.Single(r => r.Id == "r1"), [new SplitLine(CategoryTree.Securities, Tags.Shared, -10), new SplitLine(Groceries, Tags.Shared, -20)]);
        Assert.Equal([Tags.Private, Tags.Shared], w.Rows.Single(r => r.Id == "r1").Parts.Select(p => p.Tag));
        Assert.Equal(13.33m, Owed.For(w)!.Total);
    }

    [Fact]
    public void By_category_adds_up_to_the_partners_share_of_every_kind()
    {
        using var w = With();
        var kind = w.AddKind("Half", Ratio.Half).Id;
        var gifts = CategoryTree.SeedId("Spending", "Gifts", "Gifts");
        w.Split(w.Rows.Single(r => r.Id == "r2"), [new SplitLine(Groceries, Tags.Shared, -21) { Kind = Sharing.ForPartner }, new SplitLine(gifts, Tags.Private, -9), new SplitLine(gifts, Tags.Shared, -30) { Kind = kind }]);
        // Shared already, but nobody has said what it was.
        w.SetTag(["r9"], Tags.Shared);
        var owed = Owed.For(w)!;
        var all = owed.ByCategory(w.Tree, w.Sharing);
        Assert.Equal((owed.Theirs, owed.Paid), (all.Total, all.WholeShared));
        Assert.Equal(all.Total, all.Children.Sum(c => c.Total));
        Assert.Contains(all.Children, c => c.Id == RowFilter.None && c.Children.Count == 0 && c.WholeShared == 15);
        foreach (var k in owed.Kinds)
            Assert.Equal(k.Theirs, owed.ByCategory(w.Tree, w.Sharing, k.Kind.Id).Total);
        Assert.Equal((21m, 21m), (owed.ByCategory(w.Tree, w.Sharing, Sharing.ForPartner).Total, owed.ByCategory(w.Tree, w.Sharing, Sharing.ForPartner).WholeShared));
    }

    [Theory]
    [InlineData("choice")]
    [InlineData("rule")]
    [InlineData("alike")]
    [InlineData("order")]
    [InlineData("move")]
    [InlineData("merge")]
    [InlineData("delete")]
    public void A_tag_from_before_it_was_an_investment_is_forgotten_when_it_becomes_a_cost(string how)
    {
        using var w = TestWorkspace.With(On(10, 2, -20, "QUIBBLE"), On(10, 3, -30, "QUIBBLE"));
        w.StartSharing("Anna", Ratio.Half);
        w.SetDefaultTag(Groceries, Tags.Shared);
        w.SetTag(["r0"], Tags.Private);
        // One of its own, to move, merge and delete.
        var zorbles = w.AddNode(CategoryTree.Investments, "Zorbles").Id;
        var shares = w.Tree.LeavesUnder(zorbles).Single();
        w.SetDefaultTag(shares.Id, Tags.Shared);
        var (above, below) = (TestWorkspace.Rule("QUIBBLE", shares.Id, 1), TestWorkspace.Rule("QUIBBLE", Groceries, 2));
        w.SaveRules([above, below]);
        Assert.All(w.Rows, r => Assert.Equal(CategoryTree.Investments, r.SectionId));
        var undo = how switch
        {
            "choice" => w.SetCategory(["r0"], Groceries),
            "rule" => w.SaveRules([TestWorkspace.Rule("QUIBBLE", Groceries, 0)]),
            "order" => w.Reorder([below.Id, above.Id]),
            "move" => w.MoveNode(shares.ParentId!, CategoryTree.Spending),
            "merge" => w.MergeInto(shares.Id, Groceries),
            "delete" => w.DeleteNode(shares.Id, Groceries, keepRules: false),
            _ => w.FileAlike(w.Rows, Groceries, null, forLater: true).Undo,
        };
        Assert.Equal((CategoryTree.Spending, Tags.Shared, false), (w.Rows.Single(r => r.Id == "r0").SectionId, w.Rows.Single(r => r.Id == "r0").Tag, w.Rows.Single(r => r.Id == "r0").IsUserTag));
        w.Undo(undo);
        Assert.All(w.Rows, r => Assert.Equal(CategoryTree.Investments, r.SectionId));
    }

    [Theory]
    [InlineData("move")]
    [InlineData("merge")]
    [InlineData("mergeCategory")]
    [InlineData("delete")]
    public void So_is_one_of_a_line_of_a_split(string how)
    {
        using var w = TestWorkspace.With(On(10, 2, -50, "QUIBBLE"));
        w.StartSharing("Anna", Ratio.Half);
        w.SetDefaultTag(Groceries, Tags.Shared);
        var hobbies = w.AddNode(CategoryTree.Spending, "Wimbles").Id;
        w.SetDefaultTag(hobbies, Tags.Private);
        var place = w.Tree.LeavesUnder(hobbies).Single().Id;
        var zorbles = w.AddNode(CategoryTree.Investments, "Zorbles").Id;
        var shares = w.Tree.LeavesUnder(zorbles).Single();
        w.SetDefaultTag(zorbles, Tags.Private);
        w.Split(w.Rows.Single(), [new(shares.Id, Tags.Shared, -20) { Kind = Sharing.AsUsual }, new(place, Tags.Shared, -30)]);
        var undo = how switch
        {
            "move" => w.MoveNode(zorbles, CategoryTree.Spending),
            "merge" => w.MergeInto(shares.Id, place),
            "mergeCategory" => w.MergeInto(zorbles, hobbies),
            _ => w.DeleteNode(zorbles, place, keepRules: true),
        };
        // The line it was picked for stays shared, and the other has the tag of where it is now.
        Assert.Equal([(CategoryTree.Spending, Tags.Private), (CategoryTree.Spending, Tags.Shared)], w.Rows.Single().Parts.Select(p => (p.SectionId, p.Tag)));
        w.Undo(undo);
        Assert.Equal([Tags.Shared, Tags.Shared], w.Rows.Single().Split.Select(l => l.Tag));
    }

    [Fact]
    public void A_payment_that_was_left_out_does_not_come_back_with_the_tag_it_had_as_an_investment()
    {
        using var w = TestWorkspace.With(On(10, 2, -20, "QUIBBLE"));
        var zorbles = w.AddNode(CategoryTree.Spending, "Zorbles").Id;
        w.SetDefaultTag(zorbles, Tags.Shared);
        w.SetCategory(["r0"], w.Tree.LeavesUnder(zorbles).Single().Id);
        w.SetTag(["r0"], Tags.Private);
        w.MoveNode(zorbles, CategoryTree.Investments);
        w.SetLeftOut(["r0"], true);
        var undo = w.MoveNode(zorbles, CategoryTree.Spending);
        w.SetLeftOut(["r0"], false);
        Assert.Equal((CategoryTree.Spending, Tags.Shared, false), (w.Rows.Single().SectionId, w.Rows.Single().Tag, w.Rows.Single().IsUserTag));
        w.Undo(undo);
        Assert.Equal((CategoryTree.Investments, Tags.Private), (w.Rows.Single().SectionId, w.Rows.Single().Tag));
    }

    [Fact]
    public void A_row_that_was_kept_as_filed_has_no_tag_once_its_category_is_an_investment()
    {
        using var w = TestWorkspace.With(On(10, 2, -20, "QUIBBLE"));
        w.StartSharing("Anna", Ratio.Half);
        var zorbles = w.AddNode(CategoryTree.Spending, "Zorbles").Id;
        w.SetDefaultTag(zorbles, Tags.Private);
        w.SetCategory(["r0"], w.Tree.LeavesUnder(zorbles).Single().Id);
        // Tagged while a rule filed it, and filed like the first one since the rule is gone.
        var rule = TestWorkspace.Rule("QUIBBLE", Groceries);
        w.SaveRules([rule]);
        w.AddImport(new Importing.ImportRecord("j", "later.csv", "SEB", "", "2026-10-09", "2026-10-09", 1, 1, 0, []), [On(10, 9, -30, "QUIBBLE").WithId("r1")]);
        w.SetTag(["r1"], Tags.Shared);
        w.DeleteRule(rule.Id);
        w.SetCategory(["r0"], Groceries);
        LedgerRow Kept() => w.Rows.Single(r => r.Id == "r1");
        Assert.Equal((CategoryTree.Spending, "Zorbles", Tags.Shared), (Kept().SectionId, w.Tree.Leaf(Kept().CategoryId)!.Name, Kept().Tag));
        Assert.True(Kept().IsFromPastChoices);
        w.MoveNode(zorbles, CategoryTree.Investments);
        Assert.Equal((CategoryTree.Investments, Tags.Private, false), (Kept().SectionId, Kept().Tag, Kept().IsUserTag));
        w.MoveNode(zorbles, CategoryTree.Spending);
        Assert.Equal((CategoryTree.Spending, Tags.Private), (Kept().SectionId, Kept().Tag));
    }

    [Fact]
    public void A_tag_rule_shows_no_investments_as_it_counts_none()
    {
        using var w = TestWorkspace.With(On(10, 2, -20, "QUIBBLE"));
        w.SetCategory(["r0"], CategoryTree.Securities);
        var rule = new Rules.AppRule { Id = "t", Kind = Rules.RuleKind.Tag, Tag = Tags.Shared, Conditions = [new Categorization.RuleCondition { Field = Categorization.RuleFields.Text, Values = ["QUIBBLE"] }] };
        Assert.Empty(Rules.RuleAnalysis.Preview(w.Input, w.Rows, [rule], "t").Matches);
        w.SetCategory(["r0"], Groceries);
        Assert.Single(Rules.RuleAnalysis.Preview(w.Input, w.Rows, [rule], "t").Matches);
    }

    [Fact]
    public void A_category_that_is_gone_has_no_usual_tag()
    {
        using var w = TestWorkspace.With();
        Assert.Null(w.Tree.DefaultTag("gone"));
    }
}
