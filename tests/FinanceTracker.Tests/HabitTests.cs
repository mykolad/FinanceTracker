using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Learning from what the user did with a merchant before.</summary>
public class HabitTests
{
    private static readonly string Fuel = CategoryTree.SeedId("Spending", "Transport", "Fuel");
    private static readonly string Coffee = TestWorkspace.Restaurant;
    private static readonly string Beauty = CategoryTree.SeedId("Spending", "Health & Beauty", "Beauty");

    private static Transaction On(int month, int day, decimal amount, string merchant = "RIVERSTOP") =>
        Tx(amount, merchant, date: new DateOnly(2026, month, day));

    [Fact]
    public void A_merchant_is_remembered_and_asked_about_until_it_is_consistent()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m), On(1, 2, -11m), On(1, 3, -12m), On(2, 1, -13m));
        w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
        Assert.Equal((Coffee, Tags.Private, RowSource.Suggested, true), (w.Row(3).CategoryId, w.Row(3).Tag, w.Row(3).Source, w.Row(3).NeedsReview));

        w.SetCategoryAndTag(["r1", "r2"], Coffee, Tags.Private);
        Assert.Equal((Coffee, RowSource.Learned, false), (w.Row(3).CategoryId, w.Row(3).Source, w.Row(3).NeedsReview));
    }

    [Fact]
    public void Amounts_tell_fuel_from_coffee()
    {
        using var w = TestWorkspace.With(
            On(1, 1, -60m), On(1, 5, -55m), On(1, 9, -70m), On(1, 2, -4m), On(1, 6, -5m), On(1, 8, -4.5m),
            On(2, 1, -58m), On(2, 2, -4.2m), On(2, 3, -18m));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Fuel, Tags.Shared);
        w.SetCategoryAndTag(["r3", "r4", "r5"], Coffee, Tags.Private);

        Assert.Equal((Fuel, Tags.Shared, false), (w.Row(6).CategoryId, w.Row(6).Tag, w.Row(6).NeedsReview));
        Assert.Equal((Coffee, Tags.Private, false), (w.Row(7).CategoryId, w.Row(7).Tag, w.Row(7).NeedsReview));
        // Nothing like it was seen before, so it's a guess with both to choose from.
        Assert.True(w.Row(8).NeedsReview);
        Assert.Equal(2, w.Row(8).PastChoices.Count);
        Assert.Contains("from 4.00 to 5.00 EUR", w.Row(7).Reason);
    }

    [Fact]
    public void Where_amounts_say_nothing_the_most_common_choice_is_a_guess()
    {
        using var w = TestWorkspace.With(On(1, 1, -50m), On(1, 2, -50m), On(1, 3, -50m), On(1, 4, -50m), On(2, 1, -50m));
        w.SetCategoryAndTag(["r0", "r1", "r3"], Coffee, Tags.Private);
        w.SetCategoryAndTag(["r2"], Fuel, Tags.Shared);
        var row = w.Row(4);
        Assert.Equal((Coffee, true), (row.CategoryId, row.NeedsReview));
        Assert.Equal([(Coffee, 3), (Fuel, 1)], row.PastChoices.Select(c => (c.CategoryId!, c.Times)));
    }

    [Fact]
    public void A_rule_stands_against_one_exception_and_gives_way_to_a_habit()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(1, 3, -4.5m), On(2, 1, -4m));
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
        Assert.Equal((Fuel, false), (w.Row(3).CategoryId, w.Row(3).NeedsReview));

        w.SetCategoryAndTag(["r1"], Coffee, Tags.Private);
        Assert.Equal((Coffee, true), (w.Row(3).CategoryId, w.Row(3).NeedsReview));
        w.SetCategoryAndTag(["r2"], Coffee, Tags.Private);
        Assert.Equal((Coffee, false), (w.Row(3).CategoryId, w.Row(3).NeedsReview));
    }

    [Fact]
    public void A_rule_made_after_the_corrections_is_the_last_word()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(1, 3, -4.5m), On(2, 1, -4m));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        Assert.Equal((Fuel, RowSource.Rule, false), (w.Row(3).CategoryId, w.Row(3).Source, w.Row(3).NeedsReview));
    }

    [Fact]
    public void A_later_choice_only_suggests_for_earlier_rows()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m), On(3, 1, -10m), On(3, 2, -10m), On(3, 3, -10m));
        w.SetCategoryAndTag(["r1", "r2", "r3"], Coffee, Tags.Private);
        Assert.Equal((Coffee, true), (w.Row(0).CategoryId, w.Row(0).NeedsReview));
    }

    [Fact]
    public void Accepting_a_guess_settles_it()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m), On(2, 1, -10m));
        w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
        w.MarkReviewed(["r1"]);
        w.SetCategoryAndTag(["r0"], Fuel, Tags.Shared);
        Assert.Equal((Coffee, Tags.Private, false), (w.Row(1).CategoryId, w.Row(1).Tag, w.Row(1).NeedsReview));
    }

    [Fact]
    public void A_split_is_repeated_for_the_same_merchant_and_amount()
    {
        using var w = TestWorkspace.With(On(1, 1, -75m), On(2, 1, -75m), On(3, 1, -75m), On(4, 1, -40m));
        w.Split(w.Row(0), [new(Beauty, Tags.Private, -45m), new(Beauty, Tags.Shared, -30m)]);

        Assert.True(w.Row(1) is { IsSplit: true, NeedsReview: true, IsFromPastChoices: true });
        Assert.False(w.Row(3).IsSplit);
        Assert.Equal(30m, MonthSummary.For(w, new(2026, 2)).SpendingByCategory.Shared);

        w.MarkReviewed(["r1"]);
        Assert.True(w.Row(2) is { IsSplit: true, NeedsReview: false });

        w.SplitsLikeBefore = false;
        Assert.False(w.Row(2).IsSplit);
        Assert.True(Assert.Single(w.Row(2).PastChoices).IsSplit);
        Assert.True(w.Row(1).IsSplit);
    }

    [Fact]
    public void Past_choices_never_make_a_transfer_by_themselves()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m), On(1, 2, -10m), On(1, 3, -10m), On(2, 1, -10m));
        w.SetCategory(["r0", "r1", "r2"], CategoryTree.OwnAccounts);
        Assert.Null(w.Row(3).CategoryId);
        Assert.Equal(CategoryTree.OwnAccounts, w.Row(3).PastChoices[0].CategoryId);
    }

    [Fact]
    public void Wording_that_names_nobody_teaches_nothing()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m, "Mobile payment"), On(2, 1, -10m, "Mobile payment"));
        w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
        Assert.Null(w.Row(1).CategoryId);
    }
}
