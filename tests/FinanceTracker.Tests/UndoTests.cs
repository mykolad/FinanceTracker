using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

/// <summary>One Undo for the last changes, whatever they were.</summary>
public class UndoTests
{
    // All that a change can be seen by.
    private static string Look(Workspace w) => string.Join("\n",
    [
        .. w.Rows.OrderBy(r => r.Id, StringComparer.Ordinal).Select(r => $"{r.Id} {r.Tx.Date} {r.Tx.Description} {r.Tx.Amount} {r.CategoryId} {r.Tag} {r.Source} {r.IsReviewed} {r.NeedsReview} {r.IsPayingBack} {string.Join(",", r.Split)} {string.Join(",", r.EventIds)} {string.Join(",", r.Parts.Select(p => p.KindId))} {w.NoteOf(r.Id)} {string.Join(",", w.FilesOf(r.Id).Select(f => $"{f} {w.HasFile(f.Id)}"))}"),
        .. w.Tree.Sections.SelectMany(s => w.Tree.LeavesUnder(s.Id)).Select(l => $"{w.Tree.Path(l.Id)} {w.Tree.DefaultTag(l.Id)} {w.Tree.DefaultKind(l.Id)}"),
        .. w.Rules.OrderBy(r => r.Order).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => $"{r.Id} {r.Name} {r.CategoryId} {r.Tag} {r.ChangedAt}"),
        .. w.Events.All.Select(e => $"{e.Id} {e.Name} {e.Kind}"),
        .. w.Sharing.Kinds.Select(k => $"{k.Id} {k.Name} {string.Join(",", k.Steps)}"),
        .. w.PartnerPayments.Select(p => p.ToString()), .. w.SettleMarks.Select(m => m.ToString()),
        string.Join(",", w.LeftOut.Select(t => t.Id)),
        $"{w.Sharing.Partner} {w.Sharing.Payee} {w.Sharing.Start} {w.Sharing.Usual?.Id} {string.Join(",", w.InvestedOutside)}",
    ]);

    [Fact]
    public void The_last_changes_are_taken_back_one_after_the_other()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "QUIBBLE"));
        Assert.Null(w.LastChange);
        w.Describe(w.SetCategory(["r0"], Supermarket), "'QUIBBLE' is filed as Groceries. Later ones will be too.");
        w.Describe(w.RenameNode(Supermarket, "Food shops"), "Renamed 'Supermarket' to 'Food shops'.");
        Assert.Equal("Renamed 'Supermarket' to 'Food shops'", w.LastChange!.Text);
        Assert.Equal(UndoResult.All, w.Undo(w.LastChange));
        Assert.Equal(("Supermarket", "'QUIBBLE' is filed as Groceries"), (w.Tree.Leaf(Supermarket)!.Name, w.LastChange!.Text));
        w.Undo(w.LastChange);
        Assert.Null(w.Row(0).CategoryId);
        Assert.Null(w.LastChange);
    }

    [Fact]
    public void After_the_setup_nothing_of_it_can_be_taken_back()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        var step = w.RenameNode(Supermarket, "Food shops");
        List<UndoStep> expired = [];
        w.Expired += expired.Add;
        w.ForgetChanges();
        Assert.Null(w.LastChange);
        Assert.Equal([step], expired);
        Assert.Equal(UndoResult.Nothing, w.TakeBack(step));
        Assert.Equal("Food shops", w.Tree.Leaf(Supermarket)!.Name);
        w.RenameNode(Supermarket, "Shops");
        Assert.Single(w.Changes);
    }

    [Fact]
    public void Only_so_many_are_kept_and_only_what_the_user_did()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        w.SetSuggestions([("r0", new Suggestion(Supermarket, Confidence.High, "", []))]);
        w.OwnNames = ["YOUR NAME"];
        w.StopAsking("x");
        Assert.Null(w.LastChange);
        // The category is there already, so nothing changes.
        w.RenameNode(Supermarket, "Supermarket");
        Assert.Null(w.LastChange);
        for (var i = 0; i < 30; i++)
            w.RenameNode(Supermarket, $"Shops {i}");
        Assert.Equal(Workspace.ChangesKept, w.Changes.Count);
        while (w.LastChange is { } last)
            w.Undo(last);
        Assert.Equal("Shops 9", w.Tree.Leaf(Supermarket)!.Name);
    }

    [Fact]
    public void A_category_made_for_a_payment_goes_with_it_in_one_step()
    {
        using var w = With(Tx(-10, "WIMBLE"));
        var (added, id) = w.AddNode(EatingOut, "Zoo café");
        w.After(added, () => w.SetCategory(["r0"], id));
        Assert.Single(w.Changes);
        w.Undo(w.LastChange!);
        Assert.Null(w.Tree.Find(id));
        Assert.Null(w.LastChange);
    }

    [Fact]
    public void Two_steps_that_belong_together_take_one_place_and_the_first_stays_when_nothing_follows()
    {
        using var w = With(Tx(-10, "WIMBLE"));
        for (var i = 0; i < Workspace.ChangesKept - 1; i++)
            w.RenameNode(Supermarket, $"Shops {i}");
        var (added, id) = w.AddNode(EatingOut, "Zoo café");
        var both = w.After(added, () => w.SetCategory(["r0"], id));
        Assert.Equal((Workspace.ChangesKept, both), (w.Changes.Count, w.LastChange));
        w.Undo(both);

        (added, id) = w.AddNode(EatingOut, "Zoo café");
        Assert.Same(added, w.After(added, () => w.SetCategory([], id)));
        Assert.Same(added, w.LastChange);
    }

    [Fact]
    public void One_that_is_too_long_ago_is_said_so_and_does_nothing_any_more()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        var expired = new List<UndoStep>();
        w.Expired += expired.Add;
        var first = w.SetCategory(["r0"], Supermarket);
        for (var i = 0; i < Workspace.ChangesKept; i++)
            w.RenameNode(Takeaway, $"Shops {i}");
        Assert.Equal([first], expired);
        Assert.Equal(UndoResult.Nothing, w.TakeBack(first));
        Assert.Equal(Supermarket, w.Row(0).CategoryId);
    }

    [Fact]
    public void What_is_shown_of_a_row_tells_whether_it_was_changed()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        var (_, id) = w.AddEvent("Trip");
        var before = w.Row(0);
        w.SetEvent(["r0"], id);
        Assert.True(before.IsFiledLike(w.Row(0)));
        Assert.False(before.LooksLike(w.Row(0)));
        w.Undo(w.LastChange!);
        Assert.True(before.LooksLike(w.Row(0)));
    }

    [Fact]
    public void An_edited_bank_format_can_be_taken_back_but_not_the_one_made_for_an_import()
    {
        using var w = With();
        var format = new Parsing.CsvFormat { Bank = "Bank", Account = "A", Header = "a;b;c", DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2 };
        w.SaveFormat("f", format);
        Assert.Null(w.LastChange);
        w.SaveFormat("f", format with { Account = "B" });
        Assert.Equal(UndoResult.All, w.Undo(w.LastChange!));
        Assert.Equal("A", w.Formats["f"].Account);
    }

    [Fact]
    public void Taken_back_by_another_button_it_is_not_offered_again()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        var told = new List<UndoStep>();
        w.Undone += told.Add;
        var first = w.SetCategory(["r0"], Supermarket);
        var second = w.RenameNode(Supermarket, "Shops");
        w.Undo(first);
        Assert.Equal([first], told);
        Assert.Same(second, w.LastChange);
    }

    [Fact]
    public void What_another_PC_changed_since_stays()
    {
        InTwo((a, b, sync) =>
        {
            var rule = Rule("QUIBBLE", Supermarket);
            a.SaveRules([rule]);
            a.RenameNode(Supermarket, "Shops");
            var (_, id) = a.AddNode(EatingOut, "Café");
            sync();
            b.SaveRules([rule with { Name = "Theirs", CategoryId = Restaurant }]);
            b.SetCategory(["r0"], id);
            sync();
            // The category is in use now, so it stays, with its name and its place.
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal("Spending › Eating out › Café", a.Tree.Path(id));
            Assert.Equal(UndoResult.All, a.Undo(a.LastChange!));
            Assert.Equal("Supermarket", a.Tree.Leaf(Supermarket)!.Name);
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(("Theirs", Restaurant), (a.Rules.Single(r => r.Id == rule.Id).Name, a.Rules.Single(r => r.Id == rule.Id).CategoryId));
            sync();
            Assert.Equal(Look(b), Look(a));
        });
    }

    [Fact]
    public void A_rule_that_another_PC_trimmed_keeps_its_place_in_time()
    {
        InTwo((a, b, sync) =>
        {
            var rule = Rule("QUIBBLE, ZORBLE", Supermarket);
            a.SaveRules([rule]);
            a.SaveRules([rule with { CategoryId = Restaurant, ChangedAt = AppRule.JustNow }]);
            var at = a.Rules.Single(r => r.Id == rule.Id).ChangedAt;
            sync();
            var theirs = b.Rules.Single(r => r.Id == rule.Id);
            b.TrimRules([theirs with { Conditions = Rule("QUIBBLE", null).Conditions }], []);
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal((Restaurant, at), (a.Rules.Single(r => r.Id == rule.Id).CategoryId, a.Rules.Single(r => r.Id == rule.Id).ChangedAt));
        });
    }

    [Fact]
    public void An_event_that_another_PC_added_to_stays_and_that_is_said()
    {
        InTwo((a, b, sync) =>
        {
            var (made, id) = a.AddEvent("Trip");
            a.After(made, () => a.SetEvent(["r0"], id));
            sync();
            b.SetEvent(["r1"], id);
            sync();
            Assert.Equal(UndoResult.Part, a.Undo(a.LastChange!));
            Assert.Equal((0, 1), (a.Row(0).EventIds.Count, a.Row(1).EventIds.Count));
        });
    }

    [Fact]
    public void Of_imported_categories_only_those_that_something_needs_stay()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ft-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{ "categories": { "Spending": { "Pets": ["Vet", "Food for pets"], "Boats": ["Sails"], "Eating out": ["Picnic"] } } }""");
        try
        {
            InTwo((a, b, sync) =>
            {
                RuleJson.Import(a, [file]);
                string Id(string name) => a.Tree.Leaves.Single(l => l.Name == name).Id;
                var (vet, sails, picnic) = (Id("Vet"), Id("Sails"), Id("Picnic"));
                sync();
                // A new name on another PC is kept, and so is what it is under.
                b.RenameNode(vet, "Animal doctor");
                sync();
                Assert.Equal(UndoResult.Part, a.Undo(a.LastChange!));
                Assert.Equal("Spending › Pets › Animal doctor", a.Tree.Path(vet));
                Assert.Null(a.Tree.Find(sails));
                Assert.Null(a.Tree.Find(picnic));
            });
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_name_that_another_PC_took_since_is_not_given_back()
    {
        InTwo((a, b, sync) =>
        {
            var (_, pets) = a.AddNode(CategoryTree.Spending, "Pets");
            a.RenameNode(pets, "Animals");
            sync();
            b.AddNode(CategoryTree.Spending, "Pets");
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal("Animals", a.Tree.Find(pets)!.Name);
            Assert.Null(a.Tree.NameCollision);
        });
    }

    [Fact]
    public void A_deleted_category_whose_name_was_taken_stays_deleted_with_its_payments_where_they_went()
    {
        InTwo((a, b, sync) =>
        {
            var (_, pets) = a.AddNode(CategoryTree.Spending, "Pets");
            var vet = a.Tree.Children(pets).Single().Id;
            a.SetCategory(["r0"], vet);
            a.DeleteNode(pets, Restaurant, keepRules: true);
            sync();
            b.AddNode(CategoryTree.Spending, "Pets");
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(Restaurant, a.Row(0).CategoryId);
        });
    }

    [Fact]
    public void A_subcategory_does_not_go_back_under_a_category_that_is_gone()
    {
        InTwo((a, b, sync) =>
        {
            var (_, pets) = a.AddNode(CategoryTree.Spending, "Pets");
            var (_, vet) = a.AddNode(pets, "Vet");
            a.SetCategory(["r0"], vet);
            a.MoveNode(vet, EatingOut);
            sync();
            b.DeleteNode(pets, null, keepRules: true);
            sync();
            a.Undo(a.LastChange!);
            Assert.Equal(("Spending › Eating out › Vet", vet), (a.Tree.Path(vet), a.Row(0).CategoryId));
        });
    }

    [Fact]
    public void A_kind_of_shared_that_another_PC_renamed_or_used_keeps_its_ratio()
    {
        foreach (var isUsed in new[] { false, true })
        {
            InTwo((a, b, sync) =>
            {
                a.StartSharing("Partner", Ratio.Half);
                var id = a.AddKind("Holidays", new Ratio(1, 3)).Id;
                sync();
                if (isUsed)
                    b.SetTag(["r0"], Tags.Shared, id);
                else
                    b.RenameKind(id, "Trips");
                sync();
                Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
                Assert.Equal((isUsed ? "Holidays" : "Trips", new Ratio(1, 3)), (a.Sharing.Find(id)!.Name, a.Sharing.Find(id)!.Now.Mine));
            });
        }
    }

    [Fact]
    public void Lines_that_were_put_in_events_since_stay_split()
    {
        InTwo((a, b, sync) =>
        {
            a.Split(a.Row(0), [new SplitLine(Supermarket, null, -6), new SplitLine(Restaurant, null, -4)]);
            var (_, trip) = b.AddEvent("Trip");
            sync();
            b.Split(b.Row(0), b.Row(0).Split.ToList(), [null, trip]);
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal([trip], a.Row(0).EventIds);
            Assert.Equal(2, a.Row(0).Parts.Count);
        });
    }

    [Fact]
    public void A_category_added_for_a_question_takes_no_place_until_it_is_answered()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        for (var i = 0; i < Workspace.ChangesKept; i++)
            w.RenameNode(Supermarket, $"Shops {i}");
        var before = w.Changes.ToList();
        var (added, id) = w.AddNode(EatingOut, "Café", isForNow: true);
        Assert.Equal(before, w.Changes);
        w.Undo(added);
        Assert.Null(w.Tree.Find(id));
        Assert.Equal(before, w.Changes);

        (added, id) = w.AddNode(EatingOut, "Café", isForNow: true);
        w.After(added, () => w.SetCategory(["r0"], id));
        w.Undo(w.LastChange!);
        Assert.Null(w.Tree.Find(id));

        (added, _) = w.AddNode(EatingOut, "Café", isForNow: true);
        w.Confirm(added);
        Assert.Same(added, w.LastChange);
    }

    [Fact]
    public void Nothing_goes_back_to_a_category_that_another_PC_deleted()
    {
        InTwo((a, b, sync) =>
        {
            var rule = Rule("ZORBLE", Takeaway);
            a.SaveRules([rule]);
            a.SetCategory(["r0"], Takeaway);
            a.SetCategory(["r0"], Supermarket);
            a.SaveRules([rule with { CategoryId = Supermarket }]);
            sync();
            b.DeleteNode(Takeaway, Restaurant, keepRules: true);
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal((Supermarket, Supermarket), (a.Rules.Single(r => r.Id == rule.Id).CategoryId, a.Row(0).CategoryId));
        });
    }

    [Fact]
    public void A_suggestion_does_not_go_back_to_a_category_that_stays_deleted()
    {
        InTwo((a, b, sync) =>
        {
            var (_, pets) = a.AddNode(CategoryTree.Spending, "Pets");
            var vet = a.Tree.Children(pets).Single().Id;
            a.SetSuggestions([("r0", new Suggestion(vet, Confidence.High, "", [vet]))]);
            a.DeleteNode(pets, Restaurant, keepRules: true);
            sync();
            b.AddNode(CategoryTree.Spending, "Pets");
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(Restaurant, a.Row(0).Suggestion!.CategoryId);
        });
    }

    [Fact]
    public void A_payment_does_not_go_back_to_a_subcategory_whose_category_is_gone()
    {
        InTwo((a, b, sync) =>
        {
            var (_, pets) = a.AddNode(CategoryTree.Spending, "Pets");
            sync();
            // Added here while the other one deletes the category, so nobody deletes the subcategory itself.
            var (_, vet) = a.AddNode(pets, "Vet");
            a.SetCategory(["r0"], vet);
            a.SetCategory(["r0"], Restaurant);
            b.DeleteNode(pets, null, keepRules: true);
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(Restaurant, a.Row(0).CategoryId);
        });
    }

    [Fact]
    public void A_kind_keeps_its_first_ratio_once_another_PC_gave_it_a_later_one()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half);
            var id = a.AddKind("Holidays", new Ratio(1, 3)).Id;
            sync();
            b.SetRatio(id, new(2026, 6, 1), new Ratio(1, 4));
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(new Ratio(1, 3), a.Sharing.Find(id)!.On(new(2026, 1, 1)).Mine);
        });
    }

    [Fact]
    public void What_another_PC_changed_before_the_undo_stays_also_when_it_arrives_after_it()
    {
        InTwo((a, b, sync) =>
        {
            a.SetCategory(["r0", "r1"], Supermarket);
            a.RenameNode(Takeaway, "Food to go");
            sync();
            b.SetCategory(["r0"], Restaurant);
            b.RenameNode(Takeaway, "Pizza");
            a.Undo(a.LastChange!);
            a.Undo(a.LastChange!);
            sync();
            foreach (var w in new[] { a, b })
                Assert.Equal((Restaurant, false, "Pizza"), (w.Row(0).CategoryId, w.Row(1).IsUserCategory, w.Tree.Leaf(Takeaway)!.Name));
        });
    }

    [Fact]
    public void A_ratio_that_goes_back_to_its_date_leaves_another_PCs_newer_one_there()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half);
            a.SetRatio(Sharing.FirstKind, new(2026, 6, 1), new Ratio(1, 3));
            a.MoveRatio(a.Sharing.Usual!.Now, new(2026, 7, 1));
            sync();
            b.SetRatio(Sharing.FirstKind, new(2026, 6, 1), new Ratio(1, 5));
            sync();
            a.Undo(a.LastChange!);
            sync();
            foreach (var w in new[] { a, b })
                Assert.Equal(new Ratio(1, 5), w.Sharing.Usual!.On(new(2026, 6, 15)).Mine);
        });
    }

    [Fact]
    public void A_kind_that_another_kinds_payments_went_to_stays()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half);
            var trips = a.AddKind("Trips", new Ratio(1, 4)).Id;
            a.SetTag(["r0"], Tags.Shared, trips);
            var holidays = a.AddKind("Holidays", new Ratio(1, 3)).Id;
            sync();
            b.DeleteKind(trips, holidays);
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(holidays, a.Row(0).Parts[0].KindId);
        });
    }

    [Fact]
    public void Events_stay_on_their_lines_whichever_of_the_two_another_PC_changed()
    {
        SplitLine Line(string category, decimal amount) => new(category, null, amount);
        InTwo((a, b, sync) =>
        {
            var (_, trip) = a.AddEvent("Trip");
            a.Split(a.Row(0), [Line(Supermarket, -6), Line(Restaurant, -4)], [null, trip]);
            a.SetEvent(["r0"], trip);
            sync();
            b.Split(b.Row(0), [Line(Supermarket, -5), Line(Restaurant, -3), Line(Takeaway, -2)]);
            sync();
            // The list for two lines says nothing about three.
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal([trip, trip, trip], a.Row(0).Parts.Select(p => p.EventId));
        });
        InTwo((a, b, sync) =>
        {
            a.Split(a.Row(0), [Line(Supermarket, -6), Line(Restaurant, -4)]);
            a.Split(a.Row(0), [Line(Restaurant, -9), Line(Supermarket, -1)]);
            var (_, trip) = b.AddEvent("Trip");
            sync();
            b.Split(b.Row(0), b.Row(0).Split.ToList(), [null, trip]);
            sync();
            // As many lines as before, but the one in the event is another.
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal((-1m, trip), (a.Row(0).Parts[1].Amount, a.Row(0).Parts[1].EventId));
        });
    }

    [Fact]
    public void The_start_of_the_count_goes_back_as_a_whole_or_not_at_all()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 10));
            a.SetOweStart(new OweStart(new(2026, 3, 1), 20));
            sync();
            b.SetOweStart(new OweStart(new(2026, 3, 1), 25));
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(new OweStart(new(2026, 3, 1), 25), a.Sharing.Start);
        });
    }

    [Fact]
    public void A_trimmed_rule_stays_trimmed_also_when_that_arrives_after_the_undo()
    {
        InTwo((a, b, sync) =>
        {
            var rule = Rule("QUIBBLE, ZORBLE", Supermarket);
            a.SaveRules([rule]);
            a.SaveRules([rule with { CategoryId = Restaurant, ChangedAt = AppRule.JustNow }]);
            var at = a.Rules.Single(r => r.Id == rule.Id).ChangedAt;
            sync();
            b.TrimRules([b.Rules.Single(r => r.Id == rule.Id) with { Conditions = Rule("QUIBBLE", null).Conditions }], []);
            a.Undo(a.LastChange!);
            sync();
            foreach (var w in new[] { a, b })
                Assert.Equal((Restaurant, at, 1), (w.Rules.Single(r => r.Id == rule.Id).CategoryId, w.Rules.Single(r => r.Id == rule.Id).ChangedAt, w.Rules.Single(r => r.Id == rule.Id).Conditions[0].Values.Count));
        });
    }

    [Fact]
    public void A_corrected_amount_keeps_the_date_it_was_corrected_for()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 10));
            // Only the date changes, and then only the amount.
            a.SetOweStart(new OweStart(new(2026, 3, 1), 10));
            sync();
            b.SetOweStart(new OweStart(new(2026, 3, 1), 25));
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal(new OweStart(new(2026, 3, 1), 25), a.Sharing.Start);
        });
    }

    [Fact]
    public void Always_is_not_given_back_for_another_name()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
            a.SetPayee("FRIEND EXAMPLE");
            a.SetPayeeSure(true);
            a.SetPayeeSure(false);
            sync();
            b.SetPayee("QUIBBLE");
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.False(a.Sharing.IsPayeeSure);
            Assert.DoesNotContain(a.Rows, r => r.IsPayingBack);
        });
    }

    [Fact]
    public void A_subcategory_does_not_go_back_next_to_one_of_the_same_name()
    {
        InTwo((a, b, sync) =>
        {
            var pets = a.AddNode(CategoryTree.Spending, "Pets").Id;
            var supplies = a.AddNode(pets, "Supplies").Id;
            a.MoveNode(supplies, EatingOut);
            sync();
            b.AddNode(pets, "Supplies");
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(a.LastChange!));
            Assert.Equal("Spending › Eating out › Supplies", a.Tree.Path(supplies));
        });
    }

    [Fact]
    public void A_rule_sent_elsewhere_by_a_late_merge_keeps_its_place_in_time()
    {
        InTwo((a, b, sync) =>
        {
            var rule = Rule("QUIBBLE", Supermarket);
            a.SaveRules([rule]);
            a.SaveRules([rule with { CategoryId = Takeaway, ChangedAt = AppRule.JustNow }]);
            var at = a.Rules.Single(r => r.Id == rule.Id).ChangedAt;
            sync();
            b.MergeInto(Takeaway, Restaurant);
            a.Undo(a.LastChange!);
            sync();
            foreach (var w in new[] { a, b })
                Assert.Equal((Restaurant, at), (w.Rules.Single(r => r.Id == rule.Id).CategoryId, w.Rules.Single(r => r.Id == rule.Id).ChangedAt));
        });
    }

    [Fact]
    public void Always_holds_for_the_name_it_was_said_of_also_when_another_arrives_late()
    {
        InTwo((a, b, sync) =>
        {
            a.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
            a.SetPayee("FRIEND EXAMPLE");
            a.SetPayeeSure(true);
            a.SetPayeeSure(false);
            sync();
            b.SetPayee("QUIBBLE");
            a.Undo(a.LastChange!);
            Assert.True(a.Sharing.IsPayeeSure);
            sync();
            foreach (var w in new[] { a, b })
                Assert.Equal(("QUIBBLE", false), (w.Sharing.Payee, w.Sharing.IsPayeeSure));
        });
    }

    [Fact]
    public void A_removed_bank_format_does_not_come_back_next_to_the_one_that_took_its_place()
    {
        using var w = With();
        var format = new Parsing.CsvFormat { Bank = "Bank", Account = "A", Header = "a;b;c", DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2 };
        w.SaveFormat("old", format);
        w.DeleteFormat("old");
        w.SaveFormat("new", format with { AmountColumn = 1 });
        Assert.Equal(UndoResult.Nothing, w.Undo(w.LastChange!));
        Assert.Equal("new", Assert.Single(w.Formats).Key);
    }

    [Fact]
    public void A_bulk_change_says_when_only_part_of_it_was_taken_back()
    {
        InTwo((a, b, sync) =>
        {
            a.SetCategory(["r0", "r1"], Supermarket);
            sync();
            b.SetCategory(["r1"], Restaurant);
            sync();
            Assert.Equal(UndoResult.Part, a.Undo(a.LastChange!));
            Assert.Equal((false, Restaurant), (a.Row(0).IsUserCategory, a.Row(1).CategoryId));
        });
    }

    [Fact]
    public void A_merge_is_taken_back_for_a_row_that_was_changed_and_changed_back()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "QUIBBLE"));
        w.SetCategory(["r0", "r1"], Takeaway);
        w.MergeInto(Takeaway, Restaurant);
        w.SetCategory(["r0"], Supermarket);
        w.Undo(w.LastChange!);
        Assert.Equal(Restaurant, w.Row(0).CategoryId);
        w.Undo(w.LastChange!);
        Assert.Equal((Takeaway, Takeaway), (w.Row(0).CategoryId, w.Row(1).CategoryId));
    }

    [Fact]
    public void Imported_rules_are_one_change()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        w.SetCategory(["r0"], Supermarket);
        var before = Look(w);
        RuleJson.Import(w, [ExampleConfig("rules"), ExampleConfig("tags"), ExampleConfig("categories")]);
        Assert.Equal(2, w.Changes.Count);
        Assert.Equal(UndoResult.All, w.Undo(w.LastChange!));
        Assert.Equal(before, Look(w));
    }

    [Theory]
    [InlineData("'A. Le Coq' is filed as Drinks. Later ones will be too.", "'A. Le Coq' is filed as Drinks")]
    [InlineData("Marked as settled on 18 Dec 2026. You are settled now.", "Marked as settled on 18 Dec 2026")]
    [InlineData("3 rows tagged Shared", "3 rows tagged Shared")]
    public void The_button_says_what_was_done_and_not_what_comes_next(string message, string text)
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        Assert.Equal(text, w.Describe(w.SetCategory(["r0"], Supermarket), message).Text);
    }

    // Any changes in any order: taking them back one by one shows each state on the way again.
    [Fact]
    public void Every_kind_of_change_is_taken_back_as_it_was()
    {
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            using var w = With(Rows());
            w.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
            foreach (var old in w.Changes.ToList())
                w.Describe(old, "start");
            var looks = new List<string>();
            for (var i = 0; i < 15; i++)
            {
                var before = Look(w);
                var last = w.LastChange;
                ChangeSomething(w, random, i);
                if (w.LastChange != last)
                    looks.Add(before);
            }
            Assert.True(looks.Count > 5);
            for (var i = looks.Count - 1; i >= 0; i--)
            {
                var result = w.Undo(w.LastChange!);
                Assert.True(looks[i] == Look(w), $"Seed {seed}, change {i}");
                Assert.Equal(UndoResult.All, result);
            }
        }
    }

    // As with all that is changed in a payment's details.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gathered_changes_are_taken_back_together(bool areKept)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed);
            using var w = With(Rows());
            w.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
            for (var i = 0; i < 5; i++)
                ChangeSomething(w, random, i);
            var (before, changes) = (Look(w), w.Changes.ToList());
            w.Gather();
            Assert.False(w.HasGathered);
            for (var i = 5; i < 12; i++)
                ChangeSomething(w, random, i);
            Assert.True(w.HasGathered);
            if (areKept)
            {
                var all = w.KeepGathered();
                Assert.Same(all, w.LastChange);
                Assert.Equal([.. changes, all!], w.Changes);
                Assert.Equal(UndoResult.All, w.TakeBack(all!));
            }
            else
            {
                w.TakeBackGathered();
            }
            Assert.True(before == Look(w), $"Seed {seed}");
            Assert.Equal(changes, w.Changes);
            // Those before can still be taken back.
            while (w.LastChange is { } last)
                Assert.Equal(UndoResult.All, w.Undo(last));
        }
    }

    [Fact]
    public void What_was_gathered_before_a_category_that_is_needed_by_now_is_taken_back_too()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "ZORBLE"));
        w.Gather();
        w.SetNoteAndFiles("r0", "A note", [], [], new(2026, 1, 20));
        var (added, id) = w.AddNode(EatingOut, "Café", isForNow: true);
        w.After(added, () => w.SetCategory(["r0"], id));
        var all = w.KeepGathered()!;
        w.SetCategory(["r1"], id);
        Assert.Equal(UndoResult.Part, w.Undo(all));
        Assert.Equal((null, null, id), (w.NoteOf("r0"), w.Row(0).IsUserCategory ? "chosen" : null, w.Row(1).CategoryId));
        Assert.NotNull(w.Tree.Leaf(id));
    }

    [Fact]
    public void Where_another_PC_changed_all_of_it_nothing_is_taken_back_and_that_is_said()
    {
        InTwo((a, b, sync) =>
        {
            var (added, id) = a.AddNode(EatingOut, "Café", isForNow: true);
            var both = a.After(added, () => a.SetCategory(["r0"], id));
            sync();
            b.SetCategory(["r0"], Supermarket);
            b.SetCategory(["r1"], id);
            sync();
            Assert.Equal(UndoResult.Nothing, a.Undo(both));
        });
    }

    [Fact]
    public void What_another_PC_chose_since_stays_also_when_it_was_chosen_here_on_the_way()
    {
        InTwo((a, b, sync) =>
        {
            a.SetCategory(["r0"], Restaurant);
            a.Gather();
            a.SetNoteAndFiles("r0", "A note", [], [], new(2026, 1, 20));
            a.SetCategory(["r0"], Supermarket);
            a.SetCategory(["r0"], Takeaway);
            var all = a.KeepGathered()!;
            sync();
            b.SetCategory(["r0"], Supermarket);
            sync();
            Assert.Equal(UndoResult.Part, a.Undo(all));
            Assert.Equal((Supermarket, null), (a.Row(0).CategoryId, a.NoteOf("r0")));
            sync();
            Assert.Equal((Supermarket, null), (b.Row(0).CategoryId, b.NoteOf("r0")));
        });
    }

    [Fact]
    public void Gathering_costs_no_earlier_change_its_place_unless_something_is_kept()
    {
        using var w = With(Tx(-10, "QUIBBLE"));
        for (var i = 0; i < Workspace.ChangesKept; i++)
            w.RenameNode(Supermarket, $"Shops {i}");
        var before = w.Changes.ToList();
        List<UndoStep> expired = [];
        w.Expired += expired.Add;
        void Change()
        {
            w.Gather();
            for (var i = 0; i < 25; i++)
                w.SetTag(["r0"], i % 2 == 0 ? Tags.Private : Tags.Shared);
            var (added, id) = w.AddNode(EatingOut, "Café", isForNow: true);
            w.Confirm(added);
            w.SetCategory(["r0"], id);
        }
        Change();
        w.TakeBackGathered();
        Assert.Equal(before, w.Changes);
        Assert.Empty(expired);
        Assert.Null(w.Row(0).CategoryId);
        Change();
        w.KeepGathered();
        Assert.Equal([before[0]], expired);
        w.Undo(w.LastChange!);
        Assert.DoesNotContain(w.Tree.LeavesUnder(EatingOut), l => l.Name == "Café");
        Assert.Equal(before[1..], w.Changes);
        w.Gather();
        Assert.Null(w.KeepGathered());
        Assert.Equal(before[1..], w.Changes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rule_that_two_gathered_changes_trimmed_goes_back_to_what_it_was(bool areKept)
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "ZORBLE"), Tx(-30, "WIMBLE"), Tx(-40, "FRIMBLE"));
        var rule = Rule("QUIBBLE, ZORBLE, WIMBLE, FRIMBLE", Supermarket);
        w.SaveRules([rule]);
        void Trim(string words) => w.TrimRules([w.Rules.Single(r => r.Id == rule.Id) with { Conditions = Rule(words, null).Conditions }], []);
        var first = Look(w);
        Trim("QUIBBLE, ZORBLE, WIMBLE");
        var before = Look(w);
        w.Gather();
        Trim("QUIBBLE, ZORBLE");
        Trim("QUIBBLE");
        if (areKept)
            Assert.Equal(UndoResult.All, w.Undo(w.KeepGathered()!));
        else
            w.TakeBackGathered();
        Assert.Equal(before, Look(w));
        Assert.Equal(UndoResult.All, w.Undo(w.LastChange!));
        Assert.Equal(first, Look(w));
    }

    private static Models.Transaction[] Rows() => [.. Enumerable.Range(0, 12).Select(i => Tx(i == 11 ? 40 : -10 - i, new[] { "QUIBBLE", "ZORBLE", "WIMBLE" }[i % 3], counterparty: i == 11 ? "FRIEND EXAMPLE" : "", date: new(2026, 1, 1 + i)).WithIbans("EE000000000000000001", $"EE00000000000000000{i % 5}"))];

    private static TransactionByHand ByHand(int number, decimal paid) => new($"cash{number}", new(2026, 1, 8), "FLEA MARKET", -paid, "EUR");

    private static void ChangeSomething(Workspace w, Random random, int i)
    {
        string Some() => $"r{random.Next(12)}";
        string Leaf() => w.Tree.LeavesUnder(CategoryTree.Spending).ElementAt(random.Next(w.Tree.LeavesUnder(CategoryTree.Spending).Count())).Id;
        string Category() => w.Tree.Children(CategoryTree.Spending).ElementAt(random.Next(w.Tree.Children(CategoryTree.Spending).Count())).Id;
        switch (random.Next(37))
        {
            case 0: w.SetCategory([Some(), Some()], Leaf()); break;
            case 32: w.SetCategory([Some()], Leaf()); break;
            case 34: w.KeepInReview(w.Rows.Select(r => r.Id)); w.AcceptReview([Some(), Some()]); break;
            case 33: var only = Some(); w.SetTag([only], random.Next(2) == 0 ? Tags.Shared : Tags.Private); break;
            case 1: w.SetTag([Some(), Some(), Some()], random.Next(2) == 0 ? Tags.Shared : Tags.Private); break;
            case 2: w.FileAlike(w.Rows.Where(r => r.Tx.Description == "QUIBBLE" && !r.IsSplit).ToList(), Leaf(), Tags.Shared, forLater: true); break;
            case 3: w.MergeInto(Leaf(), Leaf() is var to && to == Leaf() ? Restaurant : to); break;
            case 4: w.DeleteNode(Leaf(), random.Next(2) == 0 ? null : Leaf(), keepRules: false); break;
            case 5: w.RenameNode(Leaf(), $"Name {i}"); break;
            case 6: w.AddNode(EatingOut, $"New {i}"); break;
            case 36: w.SetInvestingAccounts(new Dictionary<string, string?> { ["EE00000000000000000" + random.Next(1, 4)] = random.Next(3) == 0 ? null : Leaf() }); break;
            case 35: w.SetIcon(random.Next(2) == 0 ? Leaf() : Category(), random.Next(3) == 0 ? null : CategoryIcons.Library[i % CategoryIcons.Library.Count].Glyph); break;
            case 7: w.MoveNode(Leaf(), EatingOut); break;
            case 8: w.SaveRules([Rule("ZORBLE", Leaf(), i)]); break;
            case 9 when w.Rules.Count > 0: w.DeleteRule(w.Rules.OrderBy(r => r.Order).ElementAt(random.Next(w.Rules.Count)).Id); break;
            case 10: w.Reorder(w.Rules.Select(r => r.Id).OrderBy(_ => random.Next()).ToList()); break;
            case 11 when w.Rows.ElementAtOrDefault(random.Next(12)) is { IsPayingBack: false } row: w.Split(row, [new SplitLine(Leaf(), Tags.Shared, row.Tx.Amount + 1), new SplitLine(Leaf(), Tags.Private, -1)]); break;
            case 12 when w.Rows.FirstOrDefault(r => r.IsSplit) is { } split: w.Join(split); break;
            case 13: var (made, trip) = w.AddEvent($"Trip {i}"); w.After(made, () => w.SetEvent([Some()], trip)); break;
            case 14 when w.Events.All.Count > 0: w.DeleteEvent(w.Events.All[0].Id); break;
            case 15: w.AddKind($"Kind {i}", new Ratio(1, 3)); break;
            case 16 when w.Sharing.Kinds.Count > 1: w.DeleteKind(w.Sharing.Kinds[^1].Id, w.Sharing.Kinds[0].Id); break;
            case 17: w.SetPayingBack(["r11"], random.Next(2) == 0); break;
            case 18: w.SavePartnerPayment(new PartnerPayment($"p{random.Next(3)}", new(2026, 1, 5), $"What {i}", 10 + i, i % 2 == 0 ? Sharing.ForUser : null, Leaf())); break;
            case 19: w.SettleUp(new(2026, 1, 20), 5 + i, random.Next(2) == 0); break;
            case 21: w.SetRatio(w.Sharing.Kinds[random.Next(w.Sharing.Kinds.Count)].Id, new(2026, 1, 1 + random.Next(20)), new Ratio(1, 2 + random.Next(4))); break;
            case 22 when w.Tree.Children(CategoryTree.Spending).Count() > 3: w.DeleteNode(Category(), null, keepRules: false); break;
            case 23: w.AddNode(Category(), $"Under {i}"); break;
            case 24: w.SetInvestedOutside(random.Next(4) * 100, random.Next(3) == 0 ? null : new YearMonth(2026, 1 + random.Next(4))); break;
            case 25:
                var noted = Some();
                w.SetNoteAndFiles(noted, random.Next(3) == 0 ? null : $"Note {i}", random.Next(2) == 0 ? [] : [($"{i}.pdf", [(byte)i])], random.Next(2) == 0 ? [] : [.. w.FilesOf(noted).Take(1).Select(f => f.Id)], new(2026, 1, 20));
                break;
            case 26 when w.Rows.FirstOrDefault(r => w.FilesOf(r.Id).Count > 0) is { } withFile: w.SetNoteAndFiles(withFile.Id, w.NoteOf(withFile.Id), [], [w.FilesOf(withFile.Id)[0].Id], new(2026, 1, 20)); break;
            case 27: w.AddByHand(ByHand(random.Next(3), 10 + i), random.Next(2) == 0 ? null : Leaf()); break;
            case 28 when w.Rows.FirstOrDefault(r => r.Tx.IsByHand) is { } cash: w.ChangeByHand(TransactionByHand.Of(cash.Tx) with { Amount = -100 - i }); break;
            case 30 when w.Rows.FirstOrDefault(r => r.Tx.IsByHand) is { IsPayingBack: false } whole: w.Split(whole, [new SplitLine(Leaf(), Tags.Shared, whole.Tx.Amount + 1), new SplitLine(Leaf(), Tags.Private, -1)]); break;
            case 29 when w.Rows.FirstOrDefault(r => r.Tx.IsByHand) is { } old: w.DeleteByHand(old.Id); break;
            case 31: w.SetLeftOut([Some(), random.Next(3) == 0 && w.Rows.FirstOrDefault(r => r.Tx.IsByHand) is { } hand ? hand.Id : Some()], random.Next(3) > 0); break;
            case 20: w.SetUsualTag(EatingOut, random.Next(2) == 0 ? Tags.Shared : Tags.Private, alsoExisting: true); break;
        }
    }

    // Two PCs change things at random. Whatever one of them takes back then, nothing is left that points to what isn't there.
    [Fact]
    public void Taking_back_next_to_changes_from_another_PC_leaves_nothing_broken()
    {
        for (var seed = 0; seed < 25; seed++)
        {
            InTwo((a, b, sync) =>
            {
                var random = new Random(seed);
                a.StartSharing("Partner", Ratio.Half, new OweStart(new(2026, 1, 1), 0));
                sync();
                for (var i = 0; i < 8; i++)
                    ChangeSomething(a, random, i);
                sync();
                for (var i = 0; i < 8; i++)
                    ChangeSomething(b, random, 100 + i);
                // Every other time they only arrive after the undo.
                var isLate = seed % 2 == 1;
                if (!isLate)
                    sync();
                var before = Broken(a);
                while (a.LastChange is { } last)
                {
                    a.Undo(last);
                    var now = Broken(a).Except(before).ToList();
                    Assert.True(isLate || now.Count == 0, $"Seed {seed}: {string.Join(", ", now)}");
                }
                sync();
                Assert.True(Look(a) == Look(b), $"Seed {seed}: the two PCs differ");
            }, Rows());
        }
    }

    private static List<string> Broken(Workspace w) =>
    [
        .. w.Rows.Where(r => r.LostCategory).Select(r => $"{r.Id} is in a category that is gone"),
        .. w.Rows.Where(r => r.Split.Any(l => l.CategoryId is not null && w.Tree.Leaf(l.CategoryId) is null)).Select(r => $"a line of {r.Id} is in a category that is gone"),
        .. w.Rules.Where(r => r.CategoryId is not null && w.Tree.Leaf(r.CategoryId) is null).Select(r => $"rule {r.Name} files into a category that is gone"),
        .. w.Tree.NameCollision is { } collision ? new[] { collision } : [],
        .. w.Tree.Sections.SelectMany(s => w.Tree.Children(s.Id)).SelectMany(c => w.Tree.Children(c.Id).GroupBy(l => l.Name.ToUpperInvariant()).Where(g => g.Count() > 1).Select(g => $"{c.Name} has {g.Key} twice")),
        .. w.PartnerPayments.Where(p => p.CategoryId is not null && w.Tree.Leaf(p.CategoryId) is null).Select(p => $"{p.What} is in a category that is gone"),
        .. w.Sharing.Kinds.Where(k => k.Steps.Count(s => s.From is null) != 1).Select(k => $"{k.Name} has no first ratio"),
    ];

    private static void InTwo(Action<Workspace, Workspace, Action> run, Models.Transaction[]? rows = null)
    {
        var folder = Directory.CreateTempSubdirectory("ft-undo").FullName;
        try
        {
            static void Sync(Workspace w)
            {
                var job = w.Sync.Prepare()!;
                job.Run();
                w.FinishSync(job);
            }
            using var a = With(rows ?? [Tx(-10, "QUIBBLE"), Tx(-20, "QUIBBLE")]);
            using var b = new Workspace(new StateStore(":memory:"));
            a.Sync.Connect(folder);
            b.Sync.Connect(folder);
            void Both()
            {
                foreach (var w in new[] { a, b, a, b })
                    Sync(w);
            }
            Both();
            run(a, b, Both);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
