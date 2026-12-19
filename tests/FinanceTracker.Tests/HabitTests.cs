using FinanceTracker.Categorization;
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

    private static AppRule TagRule(string words, string tag) => new()
    {
        Id = AppRule.NewId(), Name = tag, Kind = RuleKind.Tag, Tag = tag, Conditions = [new() { Values = [words] }],
    };

    private static Workspace ThreeCoffees(params AppRule[] rules)
    {
        var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(1, 3, -4.5m), On(2, 1, -4m));
        w.SaveRules(rules);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        return w;
    }

    [Fact]
    public void A_later_tag_rule_changes_the_tag_and_leaves_the_learned_category()
    {
        using var w = ThreeCoffees(TestWorkspace.Rule("RIVERSTOP", Fuel, -10));
        w.SaveRules([TagRule("RIVERSTOP", Tags.Shared)]);
        Assert.Equal((Coffee, Tags.Shared, false), (w.Row(3).CategoryId, w.Row(3).Tag, w.Row(3).NeedsReview));
    }

    [Fact]
    public void Undoing_a_rule_edit_brings_back_what_was_learned()
    {
        var rule = TestWorkspace.Rule("RIVERSTOP", Fuel, -10);
        using var w = ThreeCoffees(rule);
        var undo = w.SaveRules([rule with { Name = "Edited" }]);
        Assert.Equal(Fuel, w.Row(3).CategoryId);
        w.Undo(undo);
        Assert.Equal(Coffee, w.Row(3).CategoryId);
    }

    [Fact]
    public void A_preview_shows_what_saving_does_to_learned_rows()
    {
        using var w = ThreeCoffees();
        var rule = TestWorkspace.Rule("RIVERSTOP", Fuel, -10);
        Assert.Equal(1, RuleAnalysis.Preview(w.Input, w.Rows, [.. w.Rules, rule], rule.Id).ChangedRows);
        w.SaveRules([rule]);
        Assert.Equal(Fuel, w.Row(3).CategoryId);
        Assert.Equal(0, RuleAnalysis.Preview(w.Input, w.Rows, w.Rules.ToList(), rule.Id).ChangedRows);
    }

    [Fact]
    public void Tagging_a_learned_row_keeps_its_category()
    {
        using var w = ThreeCoffees(TestWorkspace.Rule("RIVERSTOP", Fuel, -10));
        w.SetTag(["r3"], Tags.Shared);
        Assert.Equal((Coffee, Tags.Shared), (w.Row(3).CategoryId, w.Row(3).Tag));
    }

    [Fact]
    public void A_few_corrections_among_many_rows_do_not_unsettle_a_rule()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(0, 40).Select(i => On(1, 1 + i % 28, -50m - i)), On(2, 1, -60m)]);
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Equal((Fuel, false), (w.Row(40).CategoryId, w.Row(40).NeedsReview));
    }

    [Fact]
    public void Years_of_mixed_rows_are_worked_out_quickly()
    {
        using var w = TestWorkspace.With(Enumerable.Range(0, 1000).Select(i => On(1 + i % 12, 1 + i % 28, -1m - i * 0.07m)).ToArray());
        w.SetCategoryAndTag(Enumerable.Range(0, 500).Where(i => i % 2 == 0).Select(i => $"r{i}"), Coffee, Tags.Private);
        w.SetCategoryAndTag(Enumerable.Range(0, 500).Where(i => i % 2 == 1).Select(i => $"r{i}"), Fuel, Tags.Shared);
        // It takes about a second. On a build machine that is busy with the other tests one try can take several times that.
        var times = new List<TimeSpan>();
        while (times.Count < 3 && times.All(t => t >= TimeSpan.FromSeconds(3)))
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            LedgerBuilder.Build(w.Input);
            times.Add(time.Elapsed);
        }
        Assert.True(times.Min() < TimeSpan.FromSeconds(3), string.Join(", ", times));
    }

    [Fact]
    public void Rows_without_any_text_teach_nothing()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m, ""), On(1, 2, -5m, ""), On(1, 3, -4.5m, ""), On(2, 1, -4m, ""));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Null(w.Row(3).CategoryId);
        Assert.Empty(w.Row(3).PastChoices);
    }

    [Fact]
    public void A_new_rule_for_large_amounts_is_not_overruled_by_older_small_ones()
    {
        var broad = TestWorkspace.Rule("RIVERSTOP", Fuel);
        using var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(1, 3, -4.5m), On(2, 1, -60m), On(2, 2, -4m));
        w.SaveRules([broad]);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10) with { AmountMin = 50 }]);
        Assert.Equal((Fuel, Coffee), (w.Row(3).CategoryId, w.Row(4).CategoryId));
    }

    [Fact]
    public void The_same_amount_filed_two_ways_is_always_asked_about()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 20).Select(d => On(1, d, -50m)), On(2, 1, -50m)]);
        w.SetCategoryAndTag(Enumerable.Range(0, 10).Select(i => $"r{i}"), Coffee, Tags.Private);
        w.SetCategoryAndTag(Enumerable.Range(10, 10).Select(i => $"r{i}"), Fuel, Tags.Shared);
        Assert.True(w.Row(20).NeedsReview);
        Assert.Equal(2, w.Row(20).PastChoices.Count);
    }

    [Fact]
    public void One_exception_does_not_unsettle_a_tag_rule()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(2, 1, -4m));
        w.SaveRules([TagRule("RIVERSTOP", Tags.Shared)]);
        w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
        Assert.Equal((Coffee, Tags.Shared, true), (w.Row(2).CategoryId, w.Row(2).Tag, w.Row(2).NeedsReview));
        Assert.Contains(w.Row(2).PastChoices, c => (c.CategoryId, c.Tag) == (Coffee, Tags.Private));
        w.SetCategoryAndTag(["r1"], Coffee, Tags.Private);
        Assert.Equal(Tags.Private, w.Row(2).Tag);
    }

    [Fact]
    public void Numbered_bank_wording_is_not_a_merchant()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m, "Mobile payment 123"), On(1, 2, -5m, "Mobile payment 456"), On(1, 3, -6m, "Mobile payment 789"), On(2, 1, -4m, "Mobile payment 321"));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Null(w.Row(3).CategoryId);
    }

    [Fact]
    public void Later_rows_never_settle_an_earlier_one()
    {
        // Three corrections among the twenty rows up to March: too few to unsettle the rule by itself then.
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 19).Select(d => On(1, d, -50m)), On(3, 1, -50m), .. Enumerable.Range(1, 9).Select(d => On(4, d, -50m))]);
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Equal((Fuel, false), (w.Row(19).CategoryId, w.Row(19).NeedsReview));
        w.SetCategoryAndTag(Enumerable.Range(20, 9).Select(i => $"r{i}"), Coffee, Tags.Private);
        Assert.True(w.Row(19).NeedsReview);
    }

    [Fact]
    public void Later_rows_leave_what_was_already_learned_alone()
    {
        using var w = TestWorkspace.With([On(1, 1, -4m), On(1, 2, -4m), On(1, 3, -4m), On(2, 1, -4m), .. Enumerable.Range(0, 60).Select(i => On(3 + i / 28, 1 + i % 28, -4m))]);
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Equal((Coffee, false), (w.Row(3).CategoryId, w.Row(3).NeedsReview));
    }

    [Fact]
    public void An_amount_halfway_between_two_choices_is_asked_about()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m), On(1, 2, -10m), On(1, 3, -10m), On(1, 4, -14.4m), On(1, 5, -14.4m), On(1, 6, -14.4m), On(2, 1, -12m));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        w.SetCategoryAndTag(["r3", "r4", "r5"], Fuel, Tags.Shared);
        Assert.True(w.Row(6).NeedsReview);
    }

    [Fact]
    public void Choosing_only_tags_says_nothing_against_the_category_rule()
    {
        using var w = TestWorkspace.With(On(1, 1, -10m), On(1, 2, -60m), On(1, 3, -62m), On(1, 4, -61m), On(2, 1, -10m), On(2, 2, -61m));
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
        w.SetTag(["r1", "r2", "r3"], Tags.Private);
        Assert.Equal(Fuel, w.Row(4).CategoryId);
        // The tag itself is learned all the same.
        Assert.Equal((Fuel, Tags.Private), (w.Row(5).CategoryId, w.Row(5).Tag));
    }

    [Fact]
    public void Splits_alone_do_not_unsettle_a_rule_for_other_amounts()
    {
        using var w = TestWorkspace.With(On(1, 1, -75m), On(1, 2, -75m), On(1, 20, -40m));
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Beauty, -10)]);
        w.Split(w.Row(0), [new(Beauty, Tags.Private, -45m), new(Beauty, Tags.Shared, -30m)]);
        w.Split(w.Row(1), [new(Beauty, Tags.Private, -45m), new(Beauty, Tags.Shared, -30m)]);
        Assert.Equal((Beauty, false), (w.Row(2).CategoryId, w.Row(2).IsSplit));
    }

    [Fact]
    public void Data_from_before_the_times_were_kept_gets_them_from_the_store()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ft-{Guid.NewGuid():N}.db");
        try
        {
            var rule = TestWorkspace.Rule("RIVERSTOP", Fuel, -10);
            using (var w = new Workspace(new StateStore(path)))
            {
                w.SetCategoryAndTag(["r0"], Coffee, Tags.Private);
                w.SaveRules([rule]);
            }
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = "DELETE FROM state WHERE field IN ('changedAt', 'decidedAt')";
                Assert.True(command.ExecuteNonQuery() >= 2);
            }
            using var again = new Workspace(new StateStore(path));
            var decided = again.Input.Assignments["r0"].DecidedAt;
            Assert.NotEqual("", decided);
            Assert.True(string.CompareOrdinal(again.Rules.Single(r => r.Id == rule.Id).ChangedAt, decided) > 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Times_worked_out_for_older_data_do_not_depend_on_when_it_arrived()
    {
        static string At(int second) => $"{second * 1000L:D15}-00000-oldpc";
        static Change Category(int second) => new("assign", "r0", "category", $"\"{(second == 1 ? Coffee : Fuel)}\"", At(second));
        static string DecidedAt(StateStore store) => new Workspace(store).Input.Assignments["r0"].DecidedAt;

        using var bitByBit = new StateStore(":memory:");
        bitByBit.Apply([Category(1)]);
        Assert.Equal(At(1), DecidedAt(bitByBit));
        bitByBit.Apply([Category(3)]);
        using var atOnce = new StateStore(":memory:");
        atOnce.Apply([Category(1), Category(3)]);
        Assert.Equal(At(3), DecidedAt(bitByBit));
        Assert.Equal(At(3), DecidedAt(atOnce));

        // What an edit or its undo put there stays.
        using var w = new Workspace(bitByBit);
        var undo = w.SetCategory(["r0"], Coffee);
        Assert.NotEqual(At(3), w.Input.Assignments["r0"].DecidedAt);
        w.Undo(undo);
        Assert.Equal(At(3), DecidedAt(bitByBit));
    }

    private static Workspace TwoSplits()
    {
        var w = TestWorkspace.With(On(1, 1, -75m), On(1, 2, -75m), On(2, 1, -75m));
        foreach (var i in (int[])[0, 1])
            w.Split(w.Row(i), [new(Beauty, Tags.Private, -45m), new(Beauty, Tags.Shared, -30m)]);
        return w;
    }

    [Fact]
    public void A_split_never_sets_aside_the_tag_the_user_gave_the_row()
    {
        using var w = TwoSplits();
        Assert.Equal((true, false), (w.Row(2).IsSplit, w.Row(2).NeedsReview));
        w.SetTag(["r2"], Tags.Shared);
        Assert.Equal((false, Tags.Shared, true), (w.Row(2).IsSplit, w.Row(2).Tag, w.Row(2).NeedsReview));
        Assert.Contains(w.Row(2).PastChoices, c => c.IsSplit);
    }

    [Fact]
    public void A_preview_counts_rows_that_stop_being_split()
    {
        using var w = TwoSplits();
        var rule = TestWorkspace.Rule("RIVERSTOP", null, -10);
        var preview = RuleAnalysis.Preview(w.Input, w.Rows, [.. w.Rules, rule], rule.Id);
        var before = w.Rows.ToDictionary(r => r.Id);
        w.SaveRules([rule]);
        Assert.Equal((false, 1), (w.Row(2).IsSplit, preview.ChangedRows));
        Assert.Equal(1, w.Rows.Count(r => !r.IsFiledLike(before[r.Id])));
    }

    [Fact]
    public void Saving_a_rule_unchanged_leaves_what_was_learned()
    {
        var rule = TestWorkspace.Rule("RIVERSTOP", Fuel, -10);
        using var w = ThreeCoffees(rule);
        Assert.True(w.SaveRules([rule]).IsEmpty);
        Assert.Equal(Coffee, w.Row(3).CategoryId);
    }

    [Fact]
    public void Replacing_rules_keeps_one_that_is_in_the_new_set_too()
    {
        var (kept, dropped) = (TestWorkspace.Rule("RIVERSTOP", Fuel, -10), TestWorkspace.Rule("BOOKNOOK", Coffee, -9));
        using var w = ThreeCoffees(kept, dropped);
        w.ReplaceRules(RuleKind.Category, [kept]);
        Assert.Equal([kept.Id], w.Rules.Where(r => r.Kind == RuleKind.Category).Select(r => r.Id));
        Assert.Equal(Coffee, w.Row(3).CategoryId);
    }

    [Fact]
    public void A_later_choice_alone_does_not_file_an_earlier_row_without_a_rule()
    {
        using var w = TestWorkspace.With(
            On(1, 1, -10m, "RIVERSTOP 1 ALPHA"), On(1, 2, -10m, "RIVERSTOP 1 ALPHA"), On(1, 3, -10m, "RIVERSTOP 1 ALPHA"),
            On(1, 4, -60m, "RIVERSTOP 1 ALPHA"), On(1, 5, -60m, "RIVERSTOP 1 ALPHA"), On(1, 6, -60m, "RIVERSTOP 1 ALPHA"),
            On(1, 7, -1m, "BOOKNOOK"), On(2, 1, -10m, "RIVERSTOP 2"), On(3, 1, -10m, "RIVERSTOP 2"));
        w.SaveRules([TestWorkspace.Rule("ALPHA", Coffee, -10) with { AmountMax = 20 }, TestWorkspace.Rule("ALPHA", Fuel, -9)]);
        w.SetCategory(["r6", "r8"], Coffee);
        Assert.Equal((Coffee, true), (w.Row(7).CategoryId, w.Row(7).NeedsReview));
    }

    [Fact]
    public void Corrections_of_another_tag_rule_do_not_count()
    {
        AppRule Coffees(string tag, decimal? min, decimal? max) => TagRule("RIVERSTOP", tag) with { Conditions = [new() { Values = ["RIVERSTOP"] }, new() { Field = RuleFields.Category, Values = [Coffee] }], AmountMin = min, AmountMax = max };
        using var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -4.5m), On(1, 3, -6m), On(1, 4, -60m), On(1, 5, -61m), On(2, 1, -6m));
        w.SaveRules([Coffees(Tags.Private, null, 5) with { Order = -10 }, Coffees(Tags.Shared, 5, null) with { Order = -9 }, TagRule("RIVERSTOP", Tags.Shared) with { Order = -8 }]);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        w.SetCategoryAndTag(["r3", "r4"], Fuel, Tags.Private);
        Assert.Equal((Coffee, Tags.Shared), (w.Row(5).CategoryId, w.Row(5).Tag));
    }

    [Fact]
    public void Corrections_of_small_amounts_do_not_refile_large_ones_unasked()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(1, 3, -4.5m), On(2, 1, -60m), On(2, 2, -4m));
        w.SaveRules([TestWorkspace.Rule("RIVERSTOP", Fuel, -10)]);
        w.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Equal((Fuel, false), (w.Row(3).CategoryId, w.Row(3).NeedsReview));
        Assert.Equal((Coffee, false), (w.Row(4).CategoryId, w.Row(4).NeedsReview));

        // With a rule of their own for small amounts, they say nothing about the one for large amounts.
        using var two = TestWorkspace.With(On(1, 1, -4m), On(1, 2, -5m), On(1, 3, -4.5m), On(2, 1, -60m));
        two.SaveRules([TestWorkspace.Rule("RIVERSTOP", TestWorkspace.Takeaway, -10) with { AmountMax = 20 }, TestWorkspace.Rule("RIVERSTOP", Fuel, -9)]);
        two.SetCategoryAndTag(["r0", "r1", "r2"], Coffee, Tags.Private);
        Assert.Equal((Fuel, false), (two.Row(3).CategoryId, two.Row(3).NeedsReview));
    }

    [Fact]
    public void A_later_tag_rule_reaches_the_lines_of_a_learned_split_but_not_of_the_users_own()
    {
        using var w = TwoSplits();
        w.SaveRules([TagRule("RIVERSTOP", Tags.Shared)]);
        Assert.Equal([Tags.Private, Tags.Shared], w.Row(0).Split.Select(l => l.Tag));
        Assert.Equal([Tags.Shared, Tags.Shared], w.Row(2).Split.Select(l => l.Tag));
        // Asked about, with the split as it was next to it, and not again once the user has answered.
        Assert.True(w.Row(2).NeedsReview);
        var before = w.Row(2).PastChoices[1];
        Assert.Equal([Tags.Private, Tags.Shared], before.Split.Select(l => l.Tag));
        w.Choose([w.Row(2)], before);
        Assert.Equal([Tags.Private, Tags.Shared], w.Row(2).Split.Select(l => l.Tag));
    }

    [Fact]
    public void A_row_that_stays_as_its_rule_says_keeps_saying_which_rule_that_is()
    {
        using var w = TestWorkspace.With(On(1, 1, -75m), On(1, 2, -75m), On(2, 1, -75m));
        var rule = TestWorkspace.Rule("RIVERSTOP", Beauty, -10);
        w.SaveRules([rule]);
        // A split with an investment in it is only ever offered.
        var invest = w.Tree.LeavesUnder(CategoryTree.Investments).First().Id;
        foreach (var i in (int[])[0, 1])
            w.Split(w.Row(i), [new(Beauty, Tags.Private, -45m), new(invest, Tags.Private, -30m)]);
        Assert.NotEmpty(w.Row(2).PastChoices);
        Assert.Equal((Beauty, rule.Id), (w.Row(2).CategoryId, w.Row(2).RuleId));
        Assert.NotEqual("", w.Row(2).RuleChangedAt);
    }
}
