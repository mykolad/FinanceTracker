using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

/// <summary>Finding transactions of any month.</summary>
public class SearchTests
{
    private static Workspace Sample()
    {
        var w = With(Tx(-45.20m, "QUIBBLE", date: new(2025, 3, 1)), Tx(-45, "Rõõmu Kohvik", date: new(2026, 1, 5)), Tx(45.99m, "MYSTERY", date: new(2026, 1, 6)),
            Tx(-30, "ZORBLE", account: "Other", date: new(2026, 2, 7)), Tx(-450, "TOUR", currency: "SEK", date: new(2026, 2, 8)), Tx(-12, "To own account", date: new(2026, 2, 9)));
        w.SetCategoryAndTag(["r0"], Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r1"], Restaurant, Tags.Private);
        w.SetCategory(["r5"], CategoryTree.OwnAccounts);
        w.Split(w.Row(3), [new SplitLine(Supermarket, Tags.Private, -20), new SplitLine(Restaurant, Tags.Shared, -10)]);
        return w;
    }

    private static string Found(Workspace w, RowSearch search) => string.Join(" ", search.Find(w).Hits.Select(h => h.Row.Id[1..]).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("quibble", "0")]
    [InlineData("roomu kohv", "1")]
    [InlineData("KOHVIK rõõ", "1")]
    [InlineData("ro\u0303o\u0303mu", "1")]
    [InlineData("supermarket", "0 3")]
    [InlineData("eating restaurant", "1 3")]
    [InlineData("uncategorized", "2 4")]
    [InlineData("45", "0 1 2")]
    [InlineData("45.2", "0")]
    [InlineData("45,20", "0")]
    [InlineData("-45.00", "1")]
    [InlineData("20", "3")]
    [InlineData("other", "3")]
    [InlineData("quibble 46", "")]
    [InlineData("  ", "0 1 2 3 4 5")]
    public void Words_are_found_in_all_that_is_known_of_a_row(string text, string rows)
    {
        using var w = Sample();
        Assert.Equal(rows, Found(w, new RowSearch { Text = text }));
    }

    [Fact]
    public void Everything_that_is_set_has_to_fit()
    {
        using var w = Sample();
        Assert.Equal("0 1 2 3", Found(w, new RowSearch { AmountFrom = 20, AmountTo = 50 }));
        // A line of a split payment has an amount too.
        Assert.Equal("3 5", Found(w, new RowSearch { AmountFrom = 10, AmountTo = 12 }));
        Assert.Equal("1 2", Found(w, new RowSearch { From = new(2026, 1, 5), To = new(2026, 1, 6) }));
        Assert.Equal("3", Found(w, new RowSearch { Account = "Other" }));
        Assert.Equal("1 3", Found(w, new RowSearch { CategoryId = EatingOut }));
        Assert.Equal("2 4", Found(w, new RowSearch { CategoryId = RowSearch.None }));
        Assert.Equal("4", Found(w, new RowSearch { Tag = RowSearch.None }));
        Assert.Equal("1", Found(w, new RowSearch { CategoryId = EatingOut, Tag = Tags.Private }));
        Assert.Equal("", Found(w, new RowSearch { CategoryId = EatingOut, Tag = Tags.Private, From = new(2026, 2, 1) }));
    }

    [Fact]
    public void Of_a_split_payment_the_lines_that_fit_count()
    {
        using var w = Sample();
        var result = new RowSearch { CategoryId = EatingOut }.Find(w);
        Assert.Equal([-10m, -45m], result.Hits.Select(h => h.Amount));
        Assert.Equal([("EUR", -55m, 0m)], result.Totals);
    }

    [Fact]
    public void The_sums_are_for_each_currency_and_say_how_many_are_transfers()
    {
        using var w = Sample();
        var all = new RowSearch { AmountFrom = 0 }.Find(w);
        Assert.Equal([("EUR", -132.20m, 45.99m), ("SEK", -450m, 0m)], all.Totals);
        Assert.Equal(1, all.Transfers);
        Assert.Equal(all.Hits.Select(h => h.Row.Tx.Date).OrderDescending(), all.Hits.Select(h => h.Row.Tx.Date));
    }

    [Fact]
    public void Events_are_found_by_name_and_also_once_merged()
    {
        using var w = Sample();
        var (_, trip) = w.AddEvent("Riga");
        var (_, other) = w.AddEvent("Spring");
        w.SetEvent(["r1"], trip);
        Assert.Equal("1", Found(w, new RowSearch { Text = "riga" }));
        Assert.Equal("1", Found(w, new RowSearch { EventId = RowSearch.Any }));
        // A transfer can't be in one, so it isn't missing from any.
        Assert.Equal("0 2 3 4", Found(w, new RowSearch { EventId = RowSearch.None }));
        w.MergeEvent(trip, other);
        Assert.Equal("1", Found(w, new RowSearch { EventId = trip }));
        Assert.Equal("1", Found(w, new RowSearch { Text = "spring" }));
    }

    [Fact]
    public void A_saved_search_is_replaced_by_one_of_its_name_follows_its_category_and_can_be_undone()
    {
        using var w = Sample();
        w.SaveSearch("Food", new RowSearch { CategoryId = Restaurant, Text = " kohv " });
        w.SaveSearch("food", new RowSearch { CategoryId = Takeaway, AmountFrom = 1.5m, From = new(2026, 1, 1) });
        var saved = Assert.Single(w.SavedSearches);
        Assert.Equal(new SavedSearch(saved.Id, "food", new RowSearch { CategoryId = Takeaway, AmountFrom = 1.5m, From = new(2026, 1, 1) }), saved);
        w.MergeInto(Takeaway, Supermarket);
        Assert.Equal(Supermarket, w.SavedSearches[0].Search.CategoryId);
        w.Undo(w.LastChange!);
        w.Undo(w.LastChange!);
        Assert.Equal(("Food", Restaurant, "kohv"), (w.SavedSearches[0].Name, w.SavedSearches[0].Search.CategoryId, w.SavedSearches[0].Search.Text));
        w.DeleteSearch(saved.Id);
        Assert.Empty(w.SavedSearches);
        w.Undo(w.LastChange!);
        Assert.Single(w.SavedSearches);
    }

    [Fact]
    public void A_search_made_by_a_newer_version_finds_nothing_rather_than_too_much()
    {
        using var w = Sample();
        var search = System.Text.Json.JsonSerializer.Deserialize<RowSearch>("""{ "Text": "quibble", "weekday": "Monday" }""")!;
        Assert.True(search.NeedsNewerApp);
        Assert.Empty(search.Find(w).Hits);
    }

    [Fact]
    public void A_bank_can_write_a_letter_and_its_mark_apart()
    {
        using var w = With(Tx(-1, "Ro\u0303o\u0303mu Kohvik"));
        Assert.Equal("0", Found(w, new RowSearch { Text = "roomu" }));
        Assert.Equal("0", Found(w, new RowSearch { Text = "Rõõmu" }));
    }

    [Fact]
    public void What_a_newer_version_keeps_with_a_saved_search_stays_when_it_is_replaced()
    {
        using var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        store.Write([(new Entry("setting", "search:x", "value"), """{"name":"Food","search":{"text":"a"},"color":"red"}""")]);
        w.SaveSearch("Food", new RowSearch { Text = "b" });
        Assert.Contains("\"color\":\"red\"", store.Get(new Entry("setting", "search:x", "value")));
        Assert.Equal("b", w.SavedSearches.Single().Search.Text);
    }

    [Fact]
    public void Ten_years_are_searched_while_typing()
    {
        using var w = With([.. Enumerable.Range(0, 20000).Select(i => Tx(-i % 300 - 1, $"Rõõmu SHOP {i}", date: new DateOnly(2016, 1, 1).AddDays(i / 6)))]);
        _ = w.Rows;
        new RowSearch { Text = "shop 1" }.Find(w);
        var best = Enumerable.Range(0, 3).Min(i =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.NotEmpty(new RowSearch { Text = $"shop 1{i}" }.Find(w).Hits);
            return watch.ElapsedMilliseconds;
        });
        Assert.True(best < 500, $"{best} ms");
    }
}
