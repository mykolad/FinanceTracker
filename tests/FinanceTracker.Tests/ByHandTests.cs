using FinanceTracker.Excel;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

/// <summary>Transactions the user types in, such as cash.</summary>
public class ByHandTests
{
    private static readonly string OtherIncome = CategoryTree.SeedId("Income", "Income", "Other income");
    private static readonly YearMonth January = new(2026, 1), February = new(2026, 2), March = new(2026, 3);

    private static TransactionByHand Cash(decimal amount, string id = "c1", int month = 1, int day = 20, string what = "WIMBLE", string currency = "EUR") => new(id, new(2026, month, day), what, amount, currency);

    private static LedgerRow Of(Workspace w, string id = "c1") => w.Rows.Single(r => r.Id == id);

    // Something every other day, so that it shows how far the statement goes.
    private static Transaction[] Daily(DateOnly from, DateOnly to) => [.. Enumerable.Range(0, 400).Select(i => from.AddDays(i * 2)).TakeWhile(d => d <= to).Select(d => Tx(-10, "SHOP", date: d))];

    [Fact]
    public void Cash_counts_in_the_month_like_any_other_and_goes_with_an_undo()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.SetCategory(["r0"], Supermarket);
        var added = w.AddByHand(Cash(50), OtherIncome);
        w.AddByHand(Cash(-5, "c2"), Supermarket);
        var month = MonthSummary.For(w, January);
        Assert.Equal((50m, -15m), (month.Income, month.Spending));
        Assert.Equal((true, "Cash", "", false), (Of(w).Tx.IsByHand, Of(w).Tx.Account, Of(w).Tx.Bank, Of(w).NeedsReview));
        // Apart from the bank's accounts, whose change is still what the bank says.
        Assert.Equal([("Account A", -10m), ("Cash", 45m)], HistorySummary.For(w, January, January).Accounts(null, "EUR").Select(a => (a.Account, a.Change)).Order());
        Assert.Equal(UndoResult.All, w.Undo(added));
        Assert.DoesNotContain(w.Rows, r => r.Id == "c1");
        Assert.Equal(Assignment.None, w.Stored("c1") with { DecidedAt = "", Events = EventNames.None });
    }

    [Fact]
    public void Without_a_category_the_rules_decide_or_it_waits_for_review()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-5));
        Assert.True(Of(w).NeedsReview);
        w.SaveRules([Rule("WIMBLE", Supermarket)]);
        Assert.Equal((Supermarket, RowSource.Rule), (Of(w).CategoryId, Of(w).Source));
        // Chosen to be without one, the rules leave it alone.
        w.AddByHand(Cash(-6, "c2"), Assignment.Uncategorized);
        Assert.Equal((null, true), (Of(w, "c2").CategoryId, Of(w, "c2").NeedsReview));
    }

    [Fact]
    public void The_tag_is_that_of_the_category_unless_the_user_picked_another()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.StartSharing("Anna", new Ratio(3, 5));
        var usual = w.Sharing.Usual!.Id;
        Assert.Equal((Tags.Shared, usual), w.UsualTag(Cash(-6), Supermarket));
        w.AddByHand(Cash(-6), Supermarket);
        w.AddByHand(Cash(-6, "c2"), Supermarket, Tags.Private);
        var forAnna = w.AddByHand(Cash(-6, "c3"), Supermarket, Tags.Shared, Sharing.ForPartner);
        Assert.Equal([(Tags.Shared, usual), (Tags.Private, null), (Tags.Shared, Sharing.ForPartner)], new[] { "c1", "c2", "c3" }.Select(id => (Of(w, id).Tag!, Of(w, id).Parts[0].KindId)));
        Assert.Equal(2.40m, 6 - w.Sharing.Mine(6, usual, new(2026, 1, 20)));
        // Only what the user picked stays when the category changes.
        w.SetDefaultTag(Supermarket, Tags.Private);
        Assert.Equal([Tags.Private, Tags.Private, Tags.Shared], new[] { "c1", "c2", "c3" }.Select(id => Of(w, id).Tag));
        Assert.Equal((Tags.Private, usual), w.UsualTag(Cash(-6), Supermarket));
        w.Undo(forAnna);
        Assert.Equal(Assignment.None, w.Stored("c3") with { DecidedAt = "", Events = EventNames.None });
    }

    [Fact]
    public void A_tag_without_a_category_is_left_to_review()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-6), null, Tags.Shared);
        Assert.Equal((null, null, true), (Of(w).CategoryId, w.Stored("c1").Tag, Of(w).NeedsReview));
    }

    [Fact]
    public void A_change_keeps_what_was_said_and_a_deleted_one_comes_back_with_it()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-5), Supermarket);
        w.SetTag(["c1"], Tags.Private);
        w.ChangeByHand(Cash(-7, day: 21, what: "ZORBLE"));
        Assert.Equal((-7m, new DateOnly(2026, 1, 21), "ZORBLE", Supermarket, Tags.Private), (Of(w).Tx.Amount, Of(w).Tx.Date, Of(w).Tx.Description, Of(w).CategoryId, Of(w).Tag));
        var deleted = w.DeleteByHand("c1");
        Assert.Single(w.Rows);
        w.Undo(deleted);
        Assert.Equal((-7m, Supermarket, Tags.Private), (Of(w).Tx.Amount, Of(w).CategoryId, Of(w).Tag));
        Assert.Throws<ArgumentException>(() => w.AddByHand(Cash(0, "c3")));
    }

    [Fact]
    public void Another_amount_makes_a_split_one_whole_again()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-10));
        w.Split(Of(w), [new SplitLine(Supermarket, Tags.Shared, -8), new SplitLine(Restaurant, Tags.Private, -2)]);
        w.ChangeByHand(Cash(-10, day: 22));
        Assert.True(Of(w).IsSplit);
        var change = w.ChangeByHand(Cash(-12));
        Assert.Equal((false, Supermarket, Tags.Shared), (Of(w).IsSplit, Of(w).CategoryId, Of(w).Tag));
        w.Undo(change);
        Assert.Equal((true, -10m), (Of(w).IsSplit, Of(w).Tx.Amount));
    }

    [Fact]
    public void It_says_nothing_about_how_far_the_statements_go()
    {
        using var w = With(Daily(new(2026, 1, 1), new(2026, 2, 28)));
        w.AddByHand(Cash(-5, month: 3), Supermarket);
        Assert.Equal((new DateOnly(2026, 2, 28), new DateOnly(2026, 2, 28)), (w.Coverage.End, w.Repeats.End));
        Assert.Equal((true, false), (MonthSentences.IsComplete(w, February), MonthSentences.IsComplete(w, March)));
        Assert.Equal([March, February, January], w.Months);
        // The day with the cash is shown all the same.
        var days = MonthCalendar.For(w, MonthSummary.For(w, March)).Days;
        Assert.DoesNotContain(days, d => d.IsKnown);
        Assert.Equal([20], days.Where(d => d.IsShown).Select(d => d.Date.Day));
    }

    [Fact]
    public void A_month_with_cash_alone_between_statements_has_none()
    {
        using var w = With([.. Daily(new(2026, 1, 1), new(2026, 1, 31)), .. Daily(new(2026, 3, 1), new(2026, 3, 31))]);
        w.AddByHand(Cash(-5, month: 2), Supermarket);
        Assert.False(MonthSentences.IsComplete(w, February));
        var days = MonthCalendar.For(w, MonthSummary.For(w, February)).Days;
        Assert.DoesNotContain(days, d => d.IsKnown);
        Assert.Equal([20], days.Where(d => d.IsShown).Select(d => d.Date.Day));
        Assert.Equal("February 2026", SharedExport.For(w, new(2026, 1, 1), new(2026, 3, 31)).MissingStatements);
    }

    [Fact]
    public void Cash_that_was_not_typed_in_is_not_a_missing_payment()
    {
        Transaction[] rent = [.. Enumerable.Range(1, 5).Select(m => Tx(-900, "RENT", date: new(2026, m, 3)))];
        using var w = With([.. rent, Tx(-10, "SHOP", date: new(2026, 8, 30))]);
        for (var m = 1; m <= 5; m++)
            w.AddByHand(Cash(-60, $"c{m}", m, 5, "CLEANER"));
        w.AddByHand(Cash(-3, "c9", 8, 28));
        Assert.Equal(RepeatState.Active, w.Repeats.All.Single(p => p.Merchant == "CLEANER").State);
        Assert.NotEqual(RepeatState.Active, w.Repeats.All.Single(p => p.Merchant == "RENT").State);
    }

    [Fact]
    public void With_nothing_imported_cash_is_all_there_is()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        w.AddByHand(Cash(-5), Supermarket);
        Assert.Equal((new DateOnly(2026, 1, 20), "EUR", -5m), (w.Coverage.End, w.BaseCurrency, MonthSummary.For(w, January).Spending));
        // But no statement, also when it is from the last days of the month.
        w.AddByHand(Cash(-5, "c2", day: 30), Supermarket);
        Assert.Equal((true, false), (w.Coverage.IsEmpty, MonthSentences.IsComplete(w, January)));
        var days = MonthCalendar.For(w, MonthSummary.For(w, January)).Days;
        Assert.DoesNotContain(days, d => d.IsKnown);
        Assert.Equal([20, 30], days.Where(d => d.IsShown).Select(d => d.Date.Day));
        Assert.Equal("January 2026", SharedExport.For(w, new(2026, 1, 1), new(2026, 1, 31)).MissingStatements);
    }

    [Fact]
    public void Cash_put_in_the_bank_is_a_transfer_with_two_sides()
    {
        using var w = With(Tx(100, "DEPOSIT", date: new(2026, 1, 21)));
        w.AddByHand(Cash(-100), CategoryTree.OwnAccounts);
        w.SetCategory(["r0"], CategoryTree.OwnAccounts);
        Assert.Equal("r0", Of(w).OtherSide?.Id);
    }

    [Fact]
    public void It_goes_to_the_other_PC_and_what_changed_there_stays_when_adding_it_is_undone() => OnTwoPCs((a, b, Sync) =>
    {
        var first = a.AddByHand(Cash(-5), Supermarket);
        var second = a.AddByHand(Cash(-6, "c2"), Supermarket);
        Sync();
        Assert.Equal((-5m, Supermarket), (Of(b).Tx.Amount, Of(b).CategoryId));
        b.ChangeByHand(Cash(-8));
        Sync();
        a.Undo(first);
        a.Undo(second);
        Sync();
        foreach (var w in new[] { a, b })
        {
            // With its category: without one it would wait for review again.
            Assert.Equal((-8m, Supermarket), (Of(w).Tx.Amount, Of(w).CategoryId));
            Assert.DoesNotContain(w.Rows, r => r.Id == "c2");
        }
    });

    [Fact]
    public void One_that_was_filed_on_the_other_PC_stays_when_adding_it_is_undone() => OnTwoPCs((a, b, Sync) =>
    {
        var filed = a.AddByHand(Cash(-5));
        var split = a.AddByHand(Cash(-10, "c2"));
        var suggested = a.AddByHand(Cash(-7, "c3"));
        Sync();
        b.SetCategory(["c1"], Supermarket);
        b.Split(Of(b, "c2"), [new SplitLine(Supermarket, Tags.Shared, -8), new SplitLine(Restaurant, Tags.Private, -2)]);
        b.SetSuggestions([("c3", new Suggestions.Suggestion(Restaurant, Suggestions.Confidence.High, "", []).MadeFor(Of(b, "c3").Tx))]);
        Sync();
        foreach (var step in new[] { filed, split, suggested })
            a.Undo(step);
        Sync();
        foreach (var w in new[] { a, b })
        {
            Assert.Equal((Supermarket, true), (Of(w).CategoryId, Of(w, "c2").IsSplit));
            // Nobody said anything about this one.
            Assert.DoesNotContain(w.Rows, r => r.Id == "c3");
        }
    });

    [Fact]
    public void Undoing_a_change_never_takes_the_amount_and_a_newer_split_apart() => OnTwoPCs((a, b, Sync) =>
    {
        a.AddByHand(Cash(-10), Supermarket);
        a.AddByHand(Cash(-10, "c2"));
        a.Split(Of(a, "c2"), [new SplitLine(Supermarket, Tags.Shared, -8), new SplitLine(Restaurant, Tags.Private, -2)]);
        // One is split by the other PC after its amount changed. The other was split, and gets yet another amount there.
        var (first, second) = (a.ChangeByHand(Cash(-12)), a.ChangeByHand(Cash(-12, "c2")));
        Sync();
        b.Split(Of(b), [new SplitLine(Supermarket, Tags.Shared, -8), new SplitLine(Restaurant, Tags.Private, -4)]);
        b.ChangeByHand(Cash(-15, "c2"));
        Sync();
        a.Undo(first);
        a.Undo(second);
        Sync();
        foreach (var w in new[] { a, b })
        {
            Assert.Equal((-12m, true), (Of(w).Tx.Amount, Of(w).IsSplit));
            Assert.Equal((-15m, false, Supermarket), (Of(w, "c2").Tx.Amount, Of(w, "c2").IsSplit, Of(w, "c2").CategoryId));
            Assert.Null(w.Stored("c2").Split);
        }
    });

    [Fact]
    public void One_split_on_one_PC_while_its_amount_changed_on_another_waits_for_review() => OnTwoPCs((a, b, Sync) =>
    {
        for (var i = 1; i <= 5; i++)
            a.AddByHand(Cash(-10, $"c{i}"), Supermarket);
        Sync();
        for (var i = 1; i <= 5; i++)
        {
            b.Split(Of(b, $"c{i}"), [new SplitLine(Restaurant, Tags.Shared, -8), new SplitLine(Supermarket, Tags.Private, -2)]);
            a.ChangeByHand(Cash(-12, $"c{i}"));
        }
        Sync();
        foreach (var w in new[] { a, b })
        {
            foreach (var row in w.Rows.Where(r => r.Tx.IsByHand))
                Assert.Equal((-12m, true, true, null), (row.Tx.Amount, row.HasLostSplit, row.NeedsReview, row.CategoryId));
        }
        // Each way to decide settles it, and undoing that asks again.
        a.SetCategory(["c1"], Restaurant);
        a.FileAlike([Of(a, "c2")], Restaurant, null, false);
        a.Split(Of(a, "c3"), [new SplitLine(Supermarket, Tags.Shared, -11), new SplitLine(Restaurant, Tags.Private, -1)]);
        a.MarkReviewed(["c4"]);
        a.ChangeByHand(Cash(-10, "c5"));
        Assert.DoesNotContain(a.Rows, r => r.HasLostSplit || (r.Tx.IsByHand && r.NeedsReview));
        Assert.Equal([Restaurant, Restaurant, null], new[] { "c1", "c2", "c4" }.Select(id => Of(a, id).CategoryId));
        Assert.Equal((true, true), (Of(a, "c3").IsSplit, Of(a, "c5").IsSplit));
        while (a.Rows.Count(r => r.HasLostSplit) < 5)
            Assert.Equal(UndoResult.All, a.Undo(a.LastChange!));
        // Not when the other PC has split it anew since.
        var settled = a.ChangeByHand(Cash(-10, "c5"));
        Sync();
        b.Split(Of(b, "c5"), [new SplitLine(Restaurant, Tags.Shared, -6), new SplitLine(Supermarket, Tags.Private, -4)]);
        Sync();
        a.Undo(settled);
        Assert.Equal((-10m, true), (Of(a, "c5").Tx.Amount, Of(a, "c5").IsSplit));
    });

    [Fact]
    public void A_suggestion_counts_only_for_the_payment_it_was_made_for()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-10));
        var suggested = new Suggestions.Suggestion(Restaurant, Suggestions.Confidence.High, "", []).MadeFor(Of(w).Tx);
        w.SetSuggestions([("c1", suggested)]);
        Assert.Equal(Restaurant, Of(w).CategoryId);
        // On another day it is the same payment.
        w.ChangeByHand(Cash(-10, day: 21));
        Assert.Equal(Restaurant, Of(w).CategoryId);
        foreach (var other in new[] { Cash(-10, what: "TRAIN"), Cash(-90), Cash(10), Cash(-10, currency: "USD") })
        {
            var changed = w.ChangeByHand(other);
            Assert.Equal((null, null, true), (Of(w).CategoryId, Of(w).Suggestion, Of(w).NeedsReview));
            // Also when the app was still working on it.
            w.SetSuggestions([("c1", suggested)]);
            Assert.Null(Of(w).Suggestion);
            w.Undo(changed);
            Assert.Equal(Restaurant, Of(w).CategoryId);
        }
        // What the user approved or chose stays.
        var approved = w.MarkReviewed(["c1"]);
        w.ChangeByHand(Cash(-90, what: "TRAIN"));
        Assert.Equal((Restaurant, false, -90m), (Of(w).CategoryId, Of(w).NeedsReview, MonthSummary.For(w, January).Spending));
        w.ChangeByHand(Cash(-10));
        w.Undo(approved);
        Assert.Equal((Restaurant, RowSource.Suggested), (Of(w).CategoryId, Of(w).Source));
        w.SetCategory(["c1"], Supermarket);
        w.ChangeByHand(Cash(-90, what: "TRAIN"));
        Assert.Equal(Supermarket, Of(w).CategoryId);
    }

    [Fact]
    public void Next_to_a_statement_that_is_left_out_it_is_still_no_statement()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-5, month: 3), Restaurant);
        w.SetLeftOut(["r0"], true);
        Assert.Equal((true, false, January), (w.Coverage.Has(January), w.Coverage.Has(March), YearMonth.Of(w.Coverage.End)));
        Assert.Equal([March, January], w.Months);
        w.SetLeftOut(["c1"], true);
        Assert.Empty(w.Rows);
        w.SetLeftOut(["c1"], false);
        Assert.Equal(-5, MonthSummary.For(w, March).Spending);
    }

    [Fact]
    public void One_approved_on_one_PC_while_it_changed_on_another_keeps_its_category() => OnTwoPCs((a, b, Sync) =>
    {
        a.AddByHand(Cash(-10));
        a.SetSuggestions([("c1", new Suggestions.Suggestion(Restaurant, Suggestions.Confidence.High, "", []).MadeFor(Of(a).Tx))]);
        Sync();
        b.ChangeByHand(Cash(-12));
        a.MarkReviewed(["c1"]);
        Sync();
        Assert.All([a, b], w => Assert.Equal((-12m, Restaurant, false), (Of(w).Tx.Amount, Of(w).CategoryId, Of(w).NeedsReview)));
    });

    [Fact]
    public void In_another_currency_it_counts_at_the_rate_of_its_day()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-10, currency: "USD"), Restaurant);
        Assert.Equal(0, MonthSummary.For(w, January).Spending);
        Assert.Equal(["c1"], w.WithoutRate.Select(r => r.Id));
        w.UseRates(EcbRates.Read(new MemoryStream("Date,USD,\n2026-01-20,1.25,"u8.ToArray())));
        var month = MonthSummary.For(w, January);
        Assert.Equal((-8m, 8m), (month.Spending, MonthCalendar.For(w, month).Days[19].Spent));
    }

    [Fact]
    public void One_that_is_paying_back_on_one_PC_and_split_on_another_can_be_changed() => OnTwoPCs((a, b, Sync) =>
    {
        a.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
        var trip = a.AddEvent("Trip").Id;
        a.AddByHand(Cash(10), OtherIncome);
        Sync();
        b.Split(Of(b), [new SplitLine(OtherIncome, null, 8), new SplitLine(Restaurant, Tags.Private, 2)], [trip, null]);
        a.SetPayingBack(["c1"], true);
        Sync();
        Assert.Equal((true, true, 0), (Of(a).IsPayingBack, Of(a).IsSplit, Of(a).Parts.Count));
        a.ChangeByHand(Cash(12));
        Assert.Equal((true, false, 12m), (Of(a).IsPayingBack, Of(a).IsSplit, Of(a).Tx.Amount));
        // It is still in the event its largest line was in.
        a.SetPayingBack(["c1"], false);
        Assert.Equal([trip], Of(a).EventIds);
    });

    private static void OnTwoPCs(Action<Workspace, Workspace, Action> test)
    {
        var folder = Directory.CreateTempSubdirectory("ft-byhand").FullName;
        try
        {
            using var a = With(Tx(-10, "SHOP"));
            using var b = new Workspace(new StateStore(":memory:"));
            a.Sync.Connect(folder);
            b.Sync.Connect(folder);
            test(a, b, () =>
            {
                foreach (var w in new[] { a, b, a, b })
                {
                    var job = w.Sync.Prepare()!;
                    job.Run();
                    w.FinishSync(job);
                }
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Importing_the_statement_later_never_takes_it_for_a_bank_row()
    {
        using var w = With(Tx(-10, "SHOP"));
        w.AddByHand(Cash(-5));
        Assert.DoesNotContain(w.Transactions, t => t.Id == "c1");
        Assert.False(w.HasTransaction("c1"));
    }
}
