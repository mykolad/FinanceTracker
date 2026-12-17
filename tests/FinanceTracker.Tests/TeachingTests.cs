using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>One decision for a merchant settles its rows in every month, and the ones that come in later.</summary>
public class TeachingTests
{
    private static readonly string Fuel = CategoryTree.SeedId("Spending", "Transport", "Fuel");

    private static Transaction On(int month, int day, decimal amount, string merchant) => Tx(amount, merchant, date: new DateOnly(2026, month, day));

    [Fact]
    public void Merchants_with_the_most_open_rows_come_first()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE 1"), On(2, 1, -900m, "BOOKNOOK"), On(3, 1, -6m, "QUIBBLE 2"), On(3, 2, 6m, "QUIBBLE 2"),
            On(1, 5, -1m, "Mobile payment"), On(1, 6, -1m, "LIDL"));
        var open = Teaching.Open(w.Rows);
        // LIDL is filed by a rule, and a payment that names nobody can't be taught.
        Assert.Equal([("QUIBBLE", true, 2), ("BOOKNOOK", true, 1), ("QUIBBLE", false, 1)], open.Select(m => (m.Name, m.IsOut, m.Rows.Count)));
    }

    [Fact]
    public void Teaching_a_merchant_files_every_month_and_what_comes_later()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE 1"), On(2, 1, -60m, "QUIBBLE 2"));
        var undo = w.Teach(Teaching.Open(w.Rows), TestWorkspace.Takeaway, Tags.Private);
        Assert.Empty(Teaching.Open(w.Rows));

        w.AddImport(new ImportRecord("later", "later.csv", "SEB", "", "2026-03-01", "2026-03-31", 1, 1, 0, []), [On(3, 1, -7m, "QUIBBLE 3").WithId("new")]);
        Assert.All(w.Rows, r => Assert.Equal((TestWorkspace.Takeaway, Tags.Private, false), (r.CategoryId, r.Tag, r.NeedsReview)));

        w.Undo(undo);
        Assert.Equal(3, Teaching.Open(w.Rows).Single().Rows.Count);
    }

    [Fact]
    public void A_merchant_that_goes_different_ways_gets_no_rule_for_all_of_it()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE"), On(1, 2, -62m, "QUIBBLE"), On(1, 3, -61m, "QUIBBLE"), On(2, 1, -4m, "QUIBBLE"));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Fuel, Tags.Shared);
        w.SetCategory(["r3"], null);
        var rules = w.Rules.Count;
        var open = new OpenMerchant("QUIBBLE", "QUIBBLE", true, [w.Row(3)], []);
        w.Teach([open], TestWorkspace.Takeaway, Tags.Private);
        Assert.Equal(rules, w.Rules.Count);
        Assert.Equal(TestWorkspace.Takeaway, w.Row(3).CategoryId);
        Assert.Equal(Fuel, w.Row(0).CategoryId);
    }

    [Fact]
    public void Similar_rows_are_looked_for_in_every_month_and_by_amount_where_the_merchant_varies()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE 1"), On(2, 1, -55m, "QUIBBLE 2"), On(3, 1, -4m, "QUIBBLE 3"), On(3, 2, -60m, "BOOKNOOK"), On(4, 1, -61m, "QUIBBLE"));
        w.SetCategoryAndTag(["r4"], TestWorkspace.Takeaway, Tags.Private);
        w.SetCategoryAndTag(["r0"], Fuel, Tags.Shared);
        Assert.Equal(["r1", "r2"], Teaching.Similar(w.Rows, w.Row(0), isMixed: false).Select(r => r.Id).Order());
        // Never one the user filed, and here only an amount like it.
        Assert.Equal(["r1"], Teaching.Similar(w.Rows, w.Row(0), isMixed: true).Select(r => r.Id));
    }

    [Fact]
    public void Another_branch_of_a_shop_is_related_unless_the_word_means_different_things()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE NORTH"), On(1, 2, -5m, "QUIBBLE SOUTH"), On(1, 3, -5m, "BOOKNOOK"), On(1, 4, -5m, "QUIBBLE WEST"));
        Assert.Equal([("QUIBBLE SOUTH", true), ("QUIBBLE WEST", true)],
            Teaching.Related(w.Rows, "QUIBBLE NORTH", true, Fuel).Select(r => (r.Merchant.Name, r.IsLikely)).Order());
        w.SetCategory(["r3"], TestWorkspace.Takeaway);
        Assert.Equal([("QUIBBLE SOUTH", false)], Teaching.Related(w.Rows, "QUIBBLE NORTH", true, Fuel).Select(r => (r.Merchant.Name, r.IsLikely)));
    }
}
