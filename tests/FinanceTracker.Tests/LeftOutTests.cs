using FinanceTracker.Excel;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

/// <summary>Payments the user left out: they count nowhere, and stay known.</summary>
public class LeftOutTests
{
    private static readonly YearMonth January = new(2026, 1);

    private static decimal Spent(Workspace w) => MonthSummary.For(w.RowsAs(false), w.Tree, January, w.BaseCurrency).Spending;

    [Fact]
    public void A_payment_left_out_counts_nowhere_until_it_is_brought_back()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-10, "QUIBBLE"), Tx(-7, "WIMBLE"));
        w.SetCategory(["r0", "r1", "r2"], Supermarket);
        var undo = w.SetLeftOut(["r1"], true);
        Assert.Equal(["r0", "r2"], w.Rows.Select(r => r.Id).Order());
        Assert.Equal("r1", Assert.Single(w.LeftOut).Id);
        Assert.Equal(-17, Spent(w));
        Assert.Equal((2, -17), HistorySummary.For(w, January, January).Accounts(null, "EUR").Select(a => (a.Transactions, a.Change)).Single());

        Assert.Equal(UndoResult.All, w.Undo(undo));
        Assert.Equal((3, -27, 0), (w.Rows.Count, Spent(w), w.LeftOut.Count));

        w.SetLeftOut(["r0", "r1"], true);
        w.SetLeftOut(["r1"], false);
        // As it was filed before.
        Assert.Equal((Supermarket, true), (w.Row(1).CategoryId, w.Row(1).IsUserCategory));
        Assert.Equal("r0", Assert.Single(w.LeftOut).Id);
        w.Undo(w.LastChange!);
        Assert.Equal(["r2"], w.Rows.Select(r => r.Id));
    }

    [Fact]
    public void Importing_the_statement_again_does_not_bring_it_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        new StatementImporter(w).Import(SebSample);
        var (count, id) = (w.Rows.Count, w.Rows[0].Id);
        w.SetLeftOut([id], true);
        Assert.Empty(new StatementImporter(w).Import(SebSample).NewRowIds);
        Assert.Equal(count - 1, w.Rows.Count);
        Assert.DoesNotContain(w.Rows, r => r.Id == id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void It_stays_out_when_its_other_layout_is_imported(bool isBriefFirst)
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var files = isBriefFirst ? new[] { RevolutAccountSample, RevolutSample } : [RevolutSample, RevolutAccountSample];
        new StatementImporter(w).Import(files[0]);
        var left = w.Rows.First(r => r.Tx.Description == "Booking.com");
        w.SetLeftOut([left.Id], true);
        new StatementImporter(w).Import(files[1]);
        Assert.Equal(8, w.Rows.Count);
        Assert.DoesNotContain(w.Rows, r => r.Tx.Description == "Booking.com");
        w.SetLeftOut([Assert.Single(w.LeftOut).Id], false);
        Assert.Equal(9, w.Rows.Count);
    }

    [Fact]
    public void It_stays_out_when_the_layout_it_was_left_out_in_is_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        importer.Import(RevolutAccountSample);
        var count = w.Rows.Count;
        var full = importer.Import(RevolutSample);
        var row = w.Rows.First(r => r.Tx.Description == "Booking.com");
        Assert.False(row.Tx.IsBrief);
        w.SetLeftOut([row.Id], true);
        importer.UndoImports([full]);
        Assert.Equal(count - 1, w.Rows.Count);
        Assert.True(Assert.Single(w.LeftOut).IsBrief);
        importer.Import(RevolutSample);
        Assert.Single(w.LeftOut);
        w.SetLeftOut([w.LeftOut[0].Id], false);
        Assert.Empty(w.LeftOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Undo_and_bringing_back_work_after_its_layout_was_taken_back(bool isUndone)
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        importer.Import(RevolutAccountSample);
        var count = w.Rows.Count;
        var full = importer.Import(RevolutSample);
        var undo = w.SetLeftOut([w.Rows.First(r => r.Tx.Description == "Booking.com").Id], true);
        importer.UndoImports([full]);
        if (isUndone)
            w.Undo(undo);
        else
            w.SetLeftOut([Assert.Single(w.LeftOut).Id], false);
        Assert.Equal(count, w.Rows.Count);
        importer.Import(RevolutSample);
        Assert.Empty(w.LeftOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void It_stays_out_when_the_other_layout_came_later_and_the_first_is_taken_back(bool isBriefFirst)
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        var (one, other) = isBriefFirst ? (RevolutAccountSample, RevolutSample) : (RevolutSample, RevolutAccountSample);
        var first = importer.Import(one);
        var undo = w.SetLeftOut([w.Rows.First(r => r.Tx.Description == "Booking.com").Id], true);
        importer.Import(other);
        importer.UndoImports([first]);
        Assert.Equal("Booking.com", Assert.Single(w.LeftOut).Description);
        w.Undo(undo);
        Assert.Empty(w.LeftOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Left_out_in_both_layouts_on_two_PCs_it_stays_out_when_an_import_is_taken_back(bool isItsOwn)
    {
        var store = new StateStore(":memory:");
        store.Write([(new Entry("assign", "f1", "leftOut"), "\"f1\""), (new Entry("assign", "b1", "leftOut"), "\"b1\"")]);
        using var w = new Workspace(store);
        Import(w, "full", Equal("f1", false));
        var brief = Import(w, "brief", Equal("b1", true));
        var other = Import(w, "other", new Transaction { Id = "r1", Date = new(2026, 1, 9), Bank = "SEB", Account = "SEB Main", Description = "QUIBBLE", Counterparty = "QUIBBLE", Amount = -77m, Currency = "EUR" });
        Assert.Single(w.LeftOut);
        w.Undo(isItsOwn ? brief : other);
        Assert.Single(w.LeftOut);
        Assert.Equal(isItsOwn ? 1 : 0, w.Rows.Count);
    }

    [Fact]
    public void Nobody_is_told_of_a_state_where_it_counts_while_an_import_is_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        var full = importer.Import(RevolutSample);
        w.SetLeftOut([w.Rows.First(r => r.Tx.Description == "Booking.com").Id], true);
        importer.Import(RevolutAccountSample);
        var seen = new List<int>();
        w.Changed += (_, _) => seen.Add(w.LeftOut.Count);
        importer.UndoImports([full]);
        Assert.NotEmpty(seen);
        Assert.All(seen, count => Assert.Equal(1, count));
    }

    [Fact]
    public void Leaving_out_and_bringing_back_with_both_layouts_undo_one_by_one()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        importer.Import(RevolutSample);
        importer.Import(RevolutAccountSample);
        var count = w.Rows.Count;
        var id = w.Rows.First(r => r.Tx.Description == "Booking.com").Id;
        var steps = new[] { true, false, true, false }.Select(o => w.SetLeftOut([id], o)).ToList();
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            w.Undo(steps[i]);
            Assert.Equal(i % 2, w.LeftOut.Count);
            Assert.Equal(count - i % 2, w.Rows.Count);
        }
    }

    [Fact]
    public void Undoing_that_it_was_brought_back_works_after_its_layout_was_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        var full = importer.Import(RevolutSample);
        w.SetLeftOut([w.Rows.First(r => r.Tx.Description == "Booking.com").Id], true);
        importer.Import(RevolutAccountSample);
        var back = w.SetLeftOut([Assert.Single(w.LeftOut).Id], false);
        Assert.Empty(w.LeftOut);
        importer.UndoImports([full]);
        Assert.Empty(w.LeftOut);
        w.Undo(back);
        Assert.True(Assert.Single(w.LeftOut).IsBrief);
    }

    [Fact]
    public void Of_equal_payments_as_many_stay_out_when_an_import_is_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var full = Import(w, "full", Equal("f1", false));
        var undo = w.SetLeftOut(["f1"], true);
        Import(w, "brief", Equal("b1", true), Equal("b2", true));
        Assert.Equal((1, 1), (w.Rows.Count, w.LeftOut.Count));
        w.Undo(full);
        Assert.Equal((1, 1), (w.Rows.Count, w.LeftOut.Count));
        w.Undo(undo);
        Assert.Equal((2, 0), (w.Rows.Count, w.LeftOut.Count));
    }

    [Fact]
    public void Two_equal_ones_stay_out_when_the_import_of_one_is_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var one = Import(w, "one", Equal("f1", false));
        Import(w, "two", Equal("f2", false));
        Import(w, "brief", Equal("b1", true), Equal("b2", true));
        w.SetLeftOut(["f1", "f2"], true);
        w.Undo(one);
        Assert.Equal((0, 2), (w.Rows.Count, w.LeftOut.Count));
        w.SetLeftOut(["f2"], false);
        Assert.Equal(("f2", "b2"), (Assert.Single(w.Rows).Id, Assert.Single(w.LeftOut).Id));
    }

    [Fact]
    public void One_stays_out_when_its_other_version_speaks_for_another()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        Import(w, "first", Equal("f1", false), Equal("b1", true));
        w.SetLeftOut(["f1"], true);
        var second = Import(w, "second", Equal("f0", false));
        Import(w, "third", Equal("b2", true));
        w.SetLeftOut(["f0"], true);
        Assert.Empty(w.Rows);
        w.Undo(second);
        Assert.Equal((0, 2), (w.Rows.Count, w.LeftOut.Count));
    }

    [Fact]
    public void One_that_counts_is_not_left_out_when_an_equal_one_is_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var first = Import(w, "first", Equal("f1", false));
        Import(w, "second", Equal("f2", false), Equal("b1", true));
        w.SetLeftOut(["f1"], true);
        w.Undo(first);
        Assert.Equal("f2", Assert.Single(w.Rows).Id);
        Assert.Empty(w.LeftOut);
    }

    [Fact]
    public void Undoing_that_one_of_equal_ones_was_brought_back_works_after_its_import_was_taken_back()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        var full = Import(w, "full", Equal("f1", false));
        w.SetLeftOut(["f1"], true);
        Import(w, "brief", Equal("b1", true), Equal("b2", true));
        var back = w.SetLeftOut(["f1"], false);
        w.Undo(full);
        Assert.Equal((2, 0), (w.Rows.Count, w.LeftOut.Count));
        w.Undo(back);
        Assert.Equal((1, 1), (w.Rows.Count, w.LeftOut.Count));
    }

    [Fact]
    public void Leaving_out_the_new_match_keeps_the_old_one_out()
    {
        var store = new StateStore(":memory:");
        store.Write([(new Entry("assign", "f0", "leftOut"), "\"f0\""), (new Entry("assign", "b1", "leftOut"), "\"f0\"")]);
        using var w = new Workspace(store);
        Import(w, "old", Other("f0", 50m));
        Import(w, "new", Equal("f1", false), Equal("b1", true));
        Assert.Equal("f0", Assert.Single(w.LeftOut).Id);
        w.SetLeftOut(["f1"], true);
        Assert.Equal(["f0", "f1"], w.LeftOut.Select(t => t.Id).Order());
    }

    [Fact]
    public void What_was_owed_at_the_start_stays_in_its_currency()
    {
        var store = new StateStore(":memory:");
        store.Write([(new Entry("setting", "oweFrom", "value"), "\"2026-01-01\""), (new Entry("setting", "oweStart", "value"), "\"100\"")]);
        using var w = new Workspace(store);
        Import(w, "rows", Other("e1", 1m), Other("u1", 2m, "USD"), Other("u2", 3m, "USD"));
        Assert.Equal("USD", w.Sharing.Start!.Currency);
        w.SetLeftOut(["u1", "u2"], true);
        Assert.Equal(("EUR", "USD"), (w.BaseCurrency, w.Sharing.Start!.Currency));
    }

    private static Transaction Other(string id, decimal balance, string currency = "EUR") => new()
    {
        Id = id, Date = new(2026, 1, 9), Bank = "Revolut", Account = $"Revolut Personal Account ({currency})", Description = "QUIBBLE", Counterparty = "QUIBBLE",
        Amount = -7m, Currency = currency, BalanceAfter = balance,
    };

    // The copy of what was said stays with b1 when that goes with another payment.
    [Fact]
    public void Leaving_one_out_never_takes_out_two()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        Import(w, "both", Equal("b1", true), Equal("f1", false));
        w.SetLeftOut(["f1"], true);
        Import(w, "more", Equal("f0", false));
        Assert.Equal(("f0", "f1"), (Assert.Single(w.Rows).Id, Assert.Single(w.LeftOut).Id));
        Import(w, "even more", Equal("b0", true), Equal("b2", true));
        Assert.Equal((2, 1), (w.Rows.Count, w.LeftOut.Count));
        w.SetLeftOut([w.LeftOut[0].Id], false);
        Assert.Empty(w.LeftOut);
    }

    private static Transaction Equal(string id, bool isBrief) => new()
    {
        Id = id, Date = new(2026, 1, 5), Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = "SHOP", Counterparty = "SHOP",
        Amount = -5m, Currency = "EUR", IsBrief = isBrief, BalanceAfter = 90m,
    };

    private static UndoStep Import(Workspace w, string name, params Transaction[] rows) =>
        w.AddImport(new ImportRecord(name, name, "Revolut", "", "2026-01-01", "2026-01-31", rows.Length, rows.Length, 0, []), rows);

    // The bank has one payment twice in one export and once in the other: whichever of the two was left out, one stays.
    [Theory]
    [InlineData("b1")]
    [InlineData("b2")]
    public void Of_a_payment_the_bank_has_twice_one_stays_when_the_other_layout_has_it_once(string left)
    {
        using var w = new Workspace(new StateStore(":memory:"));
        Import(w, "brief", Equal("b1", true), Equal("b2", true));
        w.SetLeftOut([left], true);
        Import(w, "full", Equal("f1", false));
        Assert.Single(w.Rows);
        var out1 = Assert.Single(w.LeftOut).Id;

        w.SetLeftOut([out1], false);
        Assert.Equal((2, 0), (w.Rows.Count, w.LeftOut.Count));
        // Another equal one, with which they pair the other way round.
        w.Undo(w.LastChange!);
        Assert.Equal((1, out1), (w.Rows.Count, Assert.Single(w.LeftOut).Id));
        w.SetLeftOut([out1], false);
        Import(w, "full2", Equal("f0", false));
        Assert.Equal((2, 0), (w.Rows.Count, w.LeftOut.Count));
    }

    [Fact]
    public void The_statement_still_goes_as_far_and_its_account_is_still_the_users()
    {
        static Transaction Day(int day, decimal amount = -10) => Tx(amount, "QUIBBLE", date: new(2026, 1, day));
        using var w = With([.. Enumerable.Range(1, 9).Select(i => Day(i)), Day(31)]);
        var end = w.Coverage.End;
        w.SetLeftOut(["r9"], true);
        Assert.Equal((end, new DateOnly(2026, 1, 31)), (w.Coverage.End, w.Coverage.KnownUntil(January)));

        const string mine = "EE000000000000000001", savings = "EE000000000000000002";
        using var two = With(Tx(-100, "SAVINGS", account: "Main").WithIbans(mine, savings), Tx(100, "SAVINGS", account: "Savings", date: new(2026, 1, 11)).WithIbans(savings, mine));
        Assert.True(two.Row(0).IsTransfer);
        two.SetLeftOut(["r1"], true);
        Assert.True(two.Row(0).IsTransfer);
        Assert.Null(two.Row(0).OtherSide);
    }

    [Fact]
    public void Sharing_that_counts_from_a_day_works_with_a_payment_left_out()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "QUIBBLE"));
        w.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
        w.SetTag(["r0", "r1"], Tags.Shared);
        w.SetCategory(["r0", "r1"], Supermarket);
        w.SetLeftOut(["r1"], true);
        Assert.Equal(5, Owed.For(w)!.Total);
    }

    [Fact]
    public void The_totals_are_in_the_currency_of_what_is_left()
    {
        using var w = With(Tx(-10, "QUIBBLE", currency: "USD"), Tx(-10, "QUIBBLE", currency: "USD"), Tx(-7, "WIMBLE"));
        Assert.Equal("USD", w.BaseCurrency);
        w.SetLeftOut(["r0", "r1"], true);
        Assert.Equal("EUR", w.BaseCurrency);
        w.SetLeftOut(["r2"], true);
        Assert.Equal("USD", w.BaseCurrency);
    }

    [Fact]
    public void What_was_brought_back_takes_no_equal_payment_out_after_a_later_import()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        Import(w, "brief", Equal("b1", true));
        w.SetLeftOut(["b1"], true);
        Import(w, "full", Equal("f2", false));
        w.SetLeftOut(["f2"], false);
        Assert.Single(w.Rows);
        Import(w, "full2", Equal("f1", false));
        Assert.Equal((2, 0), (w.Rows.Count, w.LeftOut.Count));
        w.Undo(w.LastChange!);
        Assert.Single(w.LeftOut);
    }

    [Fact]
    public void One_brought_back_keeps_no_other_one_in()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        Import(w, "brief", Equal("b1", true), Equal("b2", true));
        w.SetLeftOut(["b1"], true);
        Import(w, "full", Equal("f1", false));
        w.SetLeftOut(["f1"], false);
        w.SetLeftOut(["b2"], true);
        // Now f0 goes with b1, and f1 with b2.
        Import(w, "full2", Equal("f0", false));
        Assert.Equal(("f0", "f1"), (Assert.Single(w.Rows).Id, Assert.Single(w.LeftOut).Id));
    }

    [Fact]
    public void One_brought_back_before_and_undone_after_keeps_no_other_one_in()
    {
        using var w = new Workspace(new StateStore(":memory:"));
        Import(w, "full", Equal("f1", false));
        w.SetLeftOut(["f1"], true);
        w.SetLeftOut(["f1"], false);
        w.SetLeftOut(["f1"], true);
        w.Undo(w.LastChange!);
        Assert.Single(w.Rows);
        Import(w, "brief", Equal("b1", true), Equal("b2", true));
        w.SetLeftOut(["b2"], true);
        Import(w, "full2", Equal("f0", false));
        Assert.Equal(("f0", "f1"), (Assert.Single(w.Rows).Id, Assert.Single(w.LeftOut).Id));
    }

    [Fact]
    public void Everything_left_out_leaves_nothing()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        w.SetLeftOut(["r0"], true);
        Assert.Empty(w.Rows);
        // The statement is still there.
        Assert.Equal([January], w.Months);
        Assert.Equal((1, 0m), (HistorySummary.For(w, January, January).MonthsWithData, Spent(w)));
        Assert.Empty(w.Repeats.All);
        Assert.Equal("EUR", w.BaseCurrency);
    }
}
