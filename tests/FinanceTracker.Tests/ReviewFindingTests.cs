using FinanceTracker.Suggestions;
using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Cases that once went wrong without any sign of it.</summary>
public sealed class ReviewFindingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-findings").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private JsonImport ImportJson(Workspace w, string text) => RuleJson.Import(w, [Write("config.json", text)]);

    [Fact]
    public void Categories_go_by_name_but_the_model_is_asked_in_the_order_they_were_added()
    {
        using var w = TestWorkspace.With();
        string Shown(string id) => string.Join(", ", w.Tree.Children(id).Select(c => c.Name));
        var shopping = CategoryTree.SeedId("Spending", "Shopping");
        var asked = ModelPrompt.System(w.Tree);
        Assert.Equal("Clothing, Electronics, Home goods, Other shopping", Shown(shopping));
        Assert.StartsWith("Cash, Eating out, Financial, Gifts, Groceries", Shown(CategoryTree.Spending));
        Assert.True(asked.IndexOf("Home loan & rent > Rent", StringComparison.Ordinal) < asked.IndexOf("Eating out > Restaurant", StringComparison.Ordinal));

        // A new one goes in its place, before the catch-all, and is last in what the model is asked.
        w.AddNode(shopping, "Presents");
        w.AddNode(shopping, "books");
        Assert.Equal("books, Clothing, Electronics, Home goods, Presents, Other shopping", Shown(shopping));
        Assert.Equal(["Presents", "books"], w.Tree.ChildrenAsStored(shopping).Select(c => c.Name).TakeLast(2));

        // Within its own category there is nothing to move it to.
        Assert.True(w.MoveNode(CategoryTree.SeedId("Spending", "Shopping", "Clothing"), shopping).IsEmpty);
        w.MoveNode(CategoryTree.SeedId("Spending", "Shopping", "Electronics"), CategoryTree.SeedId("Spending", "Gifts"));
        Assert.Equal("Charity, Electronics, Gifts", Shown(CategoryTree.SeedId("Spending", "Gifts")));
    }

    [Theory]
    [InlineData(null, "Everyday meal")]
    [InlineData("Lunch", "Lunch")]
    public void A_default_that_got_another_name_keeps_what_was_filed_there(string? chosen, string expected)
    {
        const string id = "spending/eating out/canteen";
        // As an earlier version left it.
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", id, "name"), "\"Canteen\"")]);
        if (chosen is not null)
            store.Write([(new Entry("node", id, "name"), $"\"{chosen}\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-7m, "QUIBBLE"), Tx(-8m, "Canteen"));
        w.SetCategory([w.Row(0).Id], id);

        Assert.Equal(id, CategoryTree.SeedId("Spending", "Eating out", "Everyday meal"));
        Assert.Equal(expected, w.Tree.Find(id)!.Name);
        Assert.Equal((id, id), (w.Row(0).CategoryId, w.Row(1).CategoryId));
        Assert.Equal(3, w.Tree.Children(TestWorkspace.EatingOut).Count());
        Assert.Equal(Tags.Shared, w.Tree.DefaultTag(id));
    }

    [Theory]
    [InlineData(null, "Tax refund")]
    [InlineData("Money back", "Money back")]
    public void Refunds_became_Tax_refund_with_what_was_filed_there_unless_the_user_named_it(string? chosen, string expected)
    {
        const string id = "income/income/refunds";
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", id, "name"), "\"Refunds\"")]);
        if (chosen is not null)
            store.Write([(new Entry("node", id, "name"), $"\"{chosen}\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(120m, "QUIBBLE"));
        w.SetCategory([w.Row(0).Id], id);

        Assert.Equal((id, expected), (CategoryTree.SeedId("Income", "Income", "Tax refund"), w.Tree.Find(w.Row(0).CategoryId!)!.Name));
        Assert.Equal(4, w.Tree.Children(CategoryTree.SeedId("Income", "Income")).Count());
        Assert.NotEqual(CategoryIcons.Of(w.Tree, CategoryTree.SeedId("Income", "Income", "Salary")), CategoryIcons.Of(w.Tree, id));
    }

    [Fact]
    public void A_default_keeps_its_old_name_beside_a_category_that_has_the_new_one()
    {
        const string id = "spending/eating out/canteen";
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", id, "name"), "\"Canteen\"")]);
        store.Write([(new Entry("node", "mine", "name"), "\"Everyday meal\""), (new Entry("node", "mine", "parent"), $"\"{TestWorkspace.EatingOut}\"")]);
        using var w = new Workspace(store);

        Assert.Equal(["Canteen", "Everyday meal", "Restaurant", "Takeaway"], w.Tree.Children(TestWorkspace.EatingOut).Select(c => c.Name));
    }

    [Theory]
    [InlineData("Financial", "Bank fees", Tags.Private)]
    [InlineData("Financial", "Life insurance", Tags.Private)]
    [InlineData("Financial", "Loan interest", Tags.Private)]
    [InlineData("Financial", "Other insurance", Tags.Private)]
    [InlineData("Travel", "Travel insurance", Tags.Shared)]
    [InlineData("Home", "Home insurance", Tags.Shared)]
    [InlineData("Transport", "Car insurance", Tags.Shared)]
    [InlineData("Transport", "Road tax", Tags.Shared)]
    [InlineData("Home", "Property tax", Tags.Shared)]
    [InlineData("Taxes", "Income tax", Tags.Private)]
    [InlineData("Taxes", "Other taxes", Tags.Private)]
    public void Money_matters_are_private_by_default_and_what_the_home_and_the_car_need_is_shared(string category, string name, string tag)
    {
        using var w = TestWorkspace.With();
        Assert.Equal(tag, w.Tree.DefaultTag(CategoryTree.SeedId("Spending", category, name)));
        // Also after the setup, where the user leaves the categories as they are ticked.
        var node = CategoryTree.SeedId("Spending", category);
        w.SetUsualTags([(node, w.Tree.DefaultTag(node)!)]);
        Assert.Equal(tag, w.Tree.DefaultTag(CategoryTree.SeedId("Spending", category, name)));
    }

    [Theory]
    [InlineData("Taxi", 1)]
    [InlineData("taxi", 1)]
    [InlineData("Taxi to work", 2)]
    public void A_new_default_isnt_added_beside_one_the_user_made(string own, int count)
    {
        const string transport = "spending/transport", taxi = "spending/transport/taxi";
        // From before there was one.
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", transport, "name"), "\"Transport\""), (new Entry("node", transport, "parent"), "\"spending\"")]);
        store.Write([(new Entry("node", "mine", "name"), $"\"{own}\""), (new Entry("node", "mine", "parent"), $"\"{transport}\"")]);

        using var w = new Workspace(store);

        Assert.Equal(count, w.Tree.Children(transport).Count(c => c.Name.StartsWith("taxi", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(count == 2, w.Tree.Find(taxi) is not null);
        Assert.NotNull(w.Tree.Find("spending/transport/fuel"));
        Assert.Equal(count == 2 ? taxi : "mine", FinanceTracker.Suggestions.PlainWords.Suggest(Tx(-7m, "QUIBBLE TAXI"), w.Tree)?.CategoryId);
    }

    [Theory]
    [InlineData("deleted", "true")]
    [InlineData("name", "\"Rides\"")]
    public void A_default_left_out_for_the_users_own_doesnt_come_later(string field, string value)
    {
        const string transport = "spending/transport";
        var path = Path.Combine(_folder, "own.db");
        using (var store = new StateStore(path))
        {
            store.Seed([(new Entry("node", transport, "name"), "\"Transport\""), (new Entry("node", transport, "parent"), "\"spending\"")]);
            store.Write([(new Entry("node", "mine", "name"), "\"Taxi\""), (new Entry("node", "mine", "parent"), $"\"{transport}\"")]);
        }
        using (var w = new Workspace(new StateStore(path)))
            Assert.Null(w.Tree.Find("spending/transport/taxi"));
        using (var store = new StateStore(path))
            store.Write([(new Entry("node", "mine", field), value)]);
        using var again = new Workspace(new StateStore(path));
        Assert.DoesNotContain(again.Tree.Children(transport), c => c.Name == "Taxi");
    }

    [Fact]
    public void Road_and_property_tax_move_with_their_payments_and_the_card_payment_becomes_a_transfer()
    {
        const string road = "spending/taxes/road tax", property = "spending/taxes/property tax", card = "transfers/transfer/credit card payment";
        var path = Path.Combine(_folder, "moved.db");
        using (var before = new Workspace(new StateStore(path)))
        {
            TestWorkspace.Add(before, Tx(-7m, "QUIBBLE"), Tx(-8m, "ZORBLE"), Tx(-9m, "VOLTA"));
            before.SetCategory(["r0"], road);
            before.SetCategory(["r1"], property);
        }
        using (var store = new StateStore(path))
        {
            store.Write([(new Entry("node", road, "parent"), "\"spending/taxes\""), (new Entry("node", property, "parent"), "\"mine\""),
                (new Entry("node", "mine", "name"), "\"Mine\""), (new Entry("node", "mine", "parent"), "\"spending\""),
                (new Entry("node", card, "name"), "\"Credit card payment\""), (new Entry("node", card, "parent"), "\"transfers/transfer\""),
                (new Entry("assign", "r2", "category"), $"\"{card}\"")]);
        }
        using var w = new Workspace(new StateStore(path));
        // Where the user put one stays.
        Assert.Equal("Mine › Property tax", w.Tree.ShortPath(w.Row(1).CategoryId!));
        Assert.Equal("Taxes › Road tax", w.Tree.ShortPath(w.Row(0).CategoryId!));
        Assert.Equal((CategoryTree.OwnAccounts, null, null), (w.Row(2).CategoryId, w.Tree.Find(card), w.LastChange));

        var fresh = new StateStore(":memory:");
        fresh.Seed([(new Entry("node", road, "name"), "\"Road tax\""), (new Entry("node", road, "parent"), "\"spending/taxes\"")]);
        using var moved = new Workspace(fresh);
        Assert.Equal("Transport › Road tax", moved.Tree.ShortPath(road));
    }

    [Theory]
    [InlineData("transfers/transfer/credit card payment")]
    [InlineData("transfers/transfer/between own accounts")]
    public void The_card_payment_stays_where_the_user_moved_one_of_the_two_out_of_transfers(string moved)
    {
        const string card = "transfers/transfer/credit card payment";
        var store = new StateStore(":memory:");
        store.Write([(new Entry("node", card, "name"), "\"Credit card payment\""), (new Entry("node", card, "parent"), "\"transfers/transfer\""), (new Entry("node", moved, "parent"), "\"spending/financial\""),
            (new Entry("assign", "r0", "category"), $"\"{card}\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-9m, "VOLTA"));
        Assert.Equal((card, true), (w.Row(0).CategoryId, w.Tree.Leaf(card) is not null));
    }

    [Fact]
    public void What_another_PC_still_files_as_a_card_payment_becomes_a_transfer_when_it_arrives()
    {
        const string card = "transfers/transfer/credit card payment";
        var folder = Path.Combine(_folder, "shared");
        Directory.CreateDirectory(folder);
        using var here = new Workspace(new StateStore(":memory:"));
        TestWorkspace.Add(here, Tx(-9m, "VOLTA"));
        var older = new StateStore(":memory:");
        using var there = new Workspace(older);
        older.Write([(new Entry("assign", "r0", "category"), $"\"{card}\"")]);
        foreach (var pc in new[] { there, here })
        {
            pc.Sync.Connect(folder);
            var job = pc.Sync.Prepare()!;
            job.Run();
            pc.FinishSync(job);
        }
        Assert.Equal((CategoryTree.OwnAccounts, true, null), (here.Row(0).CategoryId, here.Row(0).IsUserCategory, here.LastChange));
    }

    [Fact]
    public void Merging_the_card_payment_loses_no_rule_that_another_PC_changed_before()
    {
        const string card = "transfers/transfer/credit card payment", rule = "mine";
        var (earlier, later) = (Path.Combine(_folder, "earlier.db"), Path.Combine(_folder, "later.db"));
        var folder = Path.Combine(_folder, "rules");
        Directory.CreateDirectory(folder);
        void Sync(Workspace pc)
        {
            pc.Sync.Connect(folder);
            var job = pc.Sync.Prepare()!;
            job.Run();
            pc.FinishSync(job);
        }
        AppRule Rule(string word, string category) => new() { Id = rule, Name = "Card", Kind = RuleKind.Category, CategoryId = category, Conditions = [new RuleCondition { Field = RuleFields.Text, Values = [word] }] };
        using (var here = new Workspace(new StateStore(earlier)))
        using (var there = new Workspace(new StateStore(later)))
        {
            here.SaveRules([Rule("QUIBBLE", CategoryTree.OwnAccounts)]);
            Sync(here);
            Sync(there);
        }
        using (var store = new StateStore(earlier))
        {
            var doc = store.Get(new Entry("rule", rule, "doc"))!;
            store.Write([(new Entry("rule", rule, "doc"), doc.Replace(CategoryTree.OwnAccounts, card))], new HashSet<Entry> { new("rule", rule, "doc") });
        }
        using var other = new Workspace(new StateStore(later));
        other.SaveRules([Rule("ZORBLE", CategoryTree.OwnAccounts)]);
        // The other one merges only now, so after that change was made.
        using var merged = new Workspace(new StateStore(earlier));
        Assert.Equal(CategoryTree.OwnAccounts, merged.Rules.Single(r => r.Id == rule).CategoryId);
        Sync(merged);
        Sync(other);
        Sync(merged);
        Assert.All([merged, other], pc => Assert.Equal("ZORBLE", pc.Rules.Single(r => r.Id == rule).Conditions[0].Values[0]));
    }

    [Fact]
    public void A_default_keeps_its_old_name_where_the_user_moved_it_beside_one_that_has_the_new_name()
    {
        const string id = "spending/eating out/canteen", groceries = "spending/groceries";
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", id, "name"), "\"Canteen\"")]);
        store.Write([(new Entry("node", id, "parent"), $"\"{groceries}\""), (new Entry("node", "mine", "name"), "\"Everyday meal\""), (new Entry("node", "mine", "parent"), $"\"{groceries}\"")]);
        using var w = new Workspace(store);
        Assert.Equal((groceries, "Canteen"), (w.Tree.Find(id)!.ParentId, w.Tree.Find(id)!.Name));
    }

    [Fact]
    public void A_payment_for_life_insurance_is_filed_as_that_before_other_insurance()
    {
        using var w = TestWorkspace.With(Tx(-9m, "Life and Pension Health insurance"));
        Assert.Equal(CategoryTree.SeedId("Spending", "Financial", "Life insurance"), w.Row(0).CategoryId);
        // The rules that were there before keep their numbers, so it is the same for who has them from an earlier version.
        var order = w.Rules.ToDictionary(r => r.Id, r => r.Order);
        Assert.Equal(order["starter-insurance"] - 0.5, order["starter-life insurance"]);
        Assert.Equal(order["starter-car rental"] - 0.5, order["starter-travel insurance"]);
        Assert.Equal(order["starter-electricity"] - 0.5, order["starter-housing association"]);
    }

    [Theory]
    [InlineData("Utilities")]
    [InlineData("Bills")]
    public void A_new_rule_files_into_the_category_that_the_user_has_of_that_name(string above)
    {
        const string utilities = "spending/utilities";
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", utilities, "name"), "\"Utilities\""), (new Entry("node", utilities, "parent"), "\"spending\"")]);
        store.Write([(new Entry("node", utilities, "name"), $"\"{above}\""), (new Entry("node", "mine", "name"), "\"Housing association\""), (new Entry("node", "mine", "parent"), $"\"{utilities}\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, [Tx(-30m, "QUIBBLE KORTERIÜHISTU")]);
        Assert.Equal("mine", w.Row(0).CategoryId);
        Assert.Contains(w.RulesUnder("mine"), r => r.Id == "starter-housing association");
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("rename the category above")]
    [InlineData("merge")]
    [InlineData("merge the category above")]
    public void A_new_rule_stays_with_the_users_category_that_is_renamed_moved_or_merged(string how)
    {
        const string utilities = "spending/utilities", id = "starter-housing association", garden = "spending/home/garden";
        var path = Path.Combine(_folder, "renamed.db");
        using (var store = new StateStore(path))
        {
            store.Seed([(new Entry("node", utilities, "name"), "\"Utilities\""), (new Entry("node", utilities, "parent"), "\"spending\"")]);
            store.Write([(new Entry("node", "mine", "name"), "\"Housing association\""), (new Entry("node", "mine", "parent"), $"\"{utilities}\"")]);
        }
        using (var w = new Workspace(new StateStore(path)))
        {
            TestWorkspace.Add(w, [Tx(-30m, "QUIBBLE KORTERIÜHISTU")]);
            var rule = w.Rules.Single(r => r.Id == id);
            // Saved as it is, it isn't a new decision.
            w.SaveRules([rule]);
            Assert.Equal(rule.ChangedAt, w.Rules.Single(r => r.Id == id).ChangedAt);

            var undo = how switch { "rename" => w.RenameNode("mine", "Our street"), "move" => w.MoveNode("mine", "spending/home"), "merge" => w.MergeInto("mine", garden), "merge the category above" => w.MergeInto(utilities, "spending/home"), _ => w.RenameNode(utilities, "Bills") };
            Assert.Equal(how == "merge" ? garden : "mine", w.Row(0).CategoryId);
            w.Undo(undo);
            Assert.Equal("mine", w.Row(0).CategoryId);
            _ = how switch { "rename" => w.RenameNode("mine", "Our street"), "move" => w.MoveNode("mine", "spending/home"), "merge" => w.MergeInto("mine", garden), "merge the category above" => w.MergeInto(utilities, "spending/home"), _ => w.RenameNode(utilities, "Bills") };
        }
        using var again = new Workspace(new StateStore(path));
        Assert.Equal(how == "merge" ? garden : "mine", again.Row(0).CategoryId);
        // Older than any choice of the user.
        Assert.True(string.CompareOrdinal(again.Rules.Single(r => r.Id == id).ChangedAt, "001") < 0);
    }

    [Fact]
    public void A_change_to_a_rule_that_arrives_after_the_users_category_was_renamed_does_not_bring_the_default_back()
    {
        const string utilities = "spending/utilities", shipped = "spending/utilities/housing association", id = "starter-housing association";
        var path = Path.Combine(_folder, "lateRename.db");
        var store = new StateStore(path);
        store.Seed([(new Entry("node", utilities, "name"), "\"Utilities\""), (new Entry("node", utilities, "parent"), "\"spending\"")]);
        store.Write([(new Entry("node", "mine", "name"), "\"Housing association\""), (new Entry("node", "mine", "parent"), $"\"{utilities}\"")]);
        string before;
        using (var w = new Workspace(store))
        {
            before = store.NextStamp();
            w.RenameNode("mine", "Our street");
        }
        // Another PC, where the default was still there, changed the rule just before that, and was offline.
        using (var late = new StateStore(path))
            late.Apply([new Change("rule", id, "doc", late.Get(new Entry("rule", id, "doc"))!.Replace("\"mine\"", $"\"{shipped}\""), before)]);
        using var again = new Workspace(new StateStore(path));
        TestWorkspace.Add(again, [Tx(-30m, "QUIBBLE KORTERIÜHISTU")]);
        Assert.Equal("mine", again.Row(0).CategoryId);
    }

    [Fact]
    public void Words_taken_out_of_a_rule_leave_the_time_of_a_change_on_another_PC()
    {
        const string id = "starter-housing association";
        var path = Path.Combine(_folder, "trimmed.db");
        var store = new StateStore(path);
        string edited;
        using (var w = new Workspace(store))
        {
            edited = store.NextStamp();
            w.TrimRules([w.Rules.Single(r => r.Id == id) with { Name = "Trimmed" }], []);
        }
        using (var late = new StateStore(path))
            late.Apply([new Change("rule", id, "changedAt", $"\"{edited}\"", edited), new Change("rule", id, "doc", late.Get(new Entry("rule", id, "doc"))!.Replace("Trimmed", "Edited"), edited)]);
        using var again = new Workspace(new StateStore(path));
        var rule = again.Rules.Single(r => r.Id == id);
        Assert.Equal(("Edited", edited), (rule.Name, rule.ChangedAt));
    }

    [Fact]
    public void A_change_to_a_rule_that_arrives_after_its_category_was_merged_does_not_bring_that_back()
    {
        const string association = "spending/utilities/housing association", garden = "spending/home/garden", id = "starter-housing association";
        var path = Path.Combine(_folder, "late.db");
        var store = new StateStore(path);
        string before;
        using (var w = new Workspace(store))
        {
            before = store.NextStamp();
            w.MergeInto(association, garden);
        }
        // Another PC changed the rule just before that, and was offline.
        using (var late = new StateStore(path))
        {
            var doc = late.Get(new Entry("rule", id, "doc"))!.Replace(garden, association);
            late.Apply([new Change("rule", id, "doc", doc, before)]);
        }
        using var again = new Workspace(new StateStore(path));
        TestWorkspace.Add(again, [Tx(-30m, "QUIBBLE KORTERIÜHISTU")]);
        Assert.Equal(garden, again.Row(0).CategoryId);
        // It still is no decision of the user.
        Assert.True(string.CompareOrdinal(again.Rules.Single(r => r.Id == id).ChangedAt, "001") < 0);
    }

    [Fact]
    public void A_rule_follows_when_the_users_own_category_comes_from_another_PC()
    {
        const string utilities = "spending/utilities", shipped = "spending/utilities/housing association";
        var path = Path.Combine(_folder, "other.db");
        using (var w = new Workspace(new StateStore(path)))
            Assert.NotNull(w.Tree.Find(shipped));
        // That PC had one of its own when the default came, so it says that the default is gone.
        using (var store = new StateStore(path))
            store.Write([(new Entry("node", "mine", "name"), "\"Housing association\""), (new Entry("node", "mine", "parent"), $"\"{utilities}\""), (new Entry("node", shipped, "deleted"), "true")]);
        using var again = new Workspace(new StateStore(path));
        TestWorkspace.Add(again, [Tx(-30m, "QUIBBLE KORTERIÜHISTU")]);
        Assert.Equal("mine", again.Row(0).CategoryId);
        // Deleted with its rules, the rule goes too.
        again.DeleteNode("mine", targetLeafId: null, keepRules: false);
        Assert.DoesNotContain(again.Rules, r => r.Id == "starter-housing association");
    }

    [Theory]
    [InlineData("Quibble Homeowners' Association maintenance")]
    [InlineData("Quibble Waterfront Housing Association")]
    [InlineData("Quibble Homeowners’ Association maintenance")]
    [InlineData("Quibble Aiandusühistu")]
    [InlineData("KORTERIÜHISTU ZORBLE 12")]
    [InlineData("Quibble Housing Association maintenance")]
    public void An_association_is_filed_before_the_rules_for_the_garden_and_the_home(string name)
    {
        using var w = TestWorkspace.With(Tx(-9m, name));
        Assert.Equal(CategoryTree.SeedId("Spending", "Utilities", "Housing association"), w.Row(0).CategoryId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_associations_fee_is_no_home_maintenance_unless_the_user_changed_that_rule(bool isTheirs)
    {
        const string id = "starter-home maintenance";
        AppRule before;
        using (var now = TestWorkspace.With())
            before = now.Rules.Single(r => r.Id == id) with { Conditions = [new RuleCondition { Values = ["Haldus", "Maintenance"] }] };
        var store = new StateStore(":memory:");
        (Entry, string?)[] old = [Workspace.Set("rule", id, "doc", before)];
        if (isTheirs)
            store.Write(old);
        else
            store.Seed(old);

        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-9m, "MTÜ QUIBBLE HALDUS"));

        Assert.Equal(isTheirs ? CategoryTree.SeedId("Spending", "Home", "Maintenance") : null, w.Rows.Single().CategoryId);
        Assert.NotNull(w.Tree.Find(CategoryTree.SeedId("Spending", "Utilities", "Housing association")));
    }

    [Fact]
    public void Insurance_is_filed_by_what_is_insured_and_by_the_insurer_only_suggested()
    {
        // As an earlier version left the category.
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", "spending/financial/insurance", "name"), "\"Insurance\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-9m, "Reisikindlustus ERGO"), Tx(-31m, "PZU Kindlustus"), Tx(-31m, "ZORBLE Insurance"));
        var other = CategoryTree.SeedId("Spending", "Financial", "Other insurance");
        Assert.Equal(("spending/financial/insurance", "Other insurance"), (other, w.Tree.Find(other)!.Name));
        Assert.Equal((CategoryTree.SeedId("Spending", "Travel", "Travel insurance"), RowSource.Rule), (w.Row(0).CategoryId, w.Row(0).Source));
        Assert.All(new[] { 1, 2 }, i => Assert.Equal((other, RowSource.Suggested), (w.Row(i).CategoryId, w.Row(i).Source)));
        Assert.All(new[] { 1, 2 }, i => Assert.True(w.Row(i).NeedsReview));
    }

    [Fact]
    public void A_category_that_repeats_its_section_is_left_out_on_screen()
    {
        using var w = TestWorkspace.With();
        Assert.Equal("Investments › Pension", w.Tree.Path(CategoryTree.SeedId("Investments", "Investments", "Pension")));
        Assert.Equal("Transfers › Between own accounts", w.Tree.Path(CategoryTree.OwnAccounts));
        Assert.Equal("Salary", w.Tree.PathInSection(CategoryTree.SeedId("Income", "Income", "Salary")));
        Assert.Equal("Investments", w.Tree.Path(CategoryTree.SeedId("Investments", "Investments")));
        Assert.Contains(CategoryTree.Securities, w.Tree.ShownChildren(CategoryTree.Investments).Select(c => c.Id));

        // One of the user's own beside it is shown with the rest, and everything is there once.
        var (_, id) = w.AddNode(CategoryTree.Investments, "Quibbles");
        var shown = w.Tree.ShownChildren(CategoryTree.Investments).ToList();
        Assert.Contains(id, shown.Select(c => c.Id));
        Assert.DoesNotContain(CategoryTree.SeedId("Investments", "Investments"), shown.Select(c => c.Id));
        Assert.Equal(w.Tree.LeavesUnder(CategoryTree.Investments).Select(l => l.Id).Order(), shown.SelectMany(c => w.Tree.LeavesUnder(c.Id)).Select(l => l.Id).Order());
        Assert.Equal("Investments › Quibbles › Quibbles", w.Tree.Path(w.Tree.Children(id).Single().Id));
        Assert.Equal(w.Tree.Children(CategoryTree.Spending), w.Tree.ShownChildren(CategoryTree.Spending));

        // The whole section can be searched for, and be what a tag rule is about, with the user's own too.
        var (_, own) = w.AddNode(id, "Zorbles");
        TestWorkspace.Add(w, Tx(-7m, "VOLTA"), Tx(-8m, "QUIBBLE"), Tx(-9m, "SNORKEL"), Tx(5m, "WIMBLE"));
        w.SetCategory(["r0"], own);
        w.SetCategory(["r3"], CategoryTree.SeedId("Income", "Income", "Other income"));
        w.SetCategory(["r1"], CategoryTree.Securities);
        w.SaveRules([new AppRule { Id = "t", Kind = RuleKind.Tag, Tag = Tags.Shared, Conditions = [new RuleCondition { Field = RuleFields.Category, Op = RuleOps.Is, Values = [CategoryTree.Income, CategoryTree.Investments] }] }]);
        string? TagOf(string id) => w.Rows.Single(r => r.Id == id).Tag;
        Assert.Equal(Tags.Shared, TagOf("r3"));
        Assert.NotEqual(Tags.Shared, TagOf("r2"));
        // Investments have no tag, whatever a rule says.
        Assert.Equal((Tags.Private, Tags.Private), (TagOf("r0"), TagOf("r1")));
        Assert.Equal(2, new RowSearch { CategoryId = CategoryTree.Investments }.Find(w).Hits.Count);
    }

    [Fact]
    public void Private_debt_became_a_part_of_Private_and_keeps_what_was_filed_there()
    {
        const string category = "spending/private debt", debt = "spending/private debt/private debt";
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", category, "name"), "\"Private debt\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, Tx(-7m, "QUIBBLE"));
        w.SetCategory([w.Row(0).Id], debt);

        Assert.Equal("Private › Private debt", w.Tree.ShortPath(w.Row(0).CategoryId!));
        Assert.Equal(Tags.Private, w.Row(0).Tag);
        Assert.Equal([debt], w.Tree.Children(category).Select(c => c.Id));
        Assert.Single(w.Tree.Children(CategoryTree.Spending), c => c.Name.StartsWith("Private", StringComparison.Ordinal));
    }

    [Fact]
    public void A_default_isnt_renamed_to_a_category_of_another_section()
    {
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", "spending/private debt", "name"), "\"Private debt\"")]);
        store.Write([(new Entry("node", "mine", "name"), "\"Private\""), (new Entry("node", "mine", "parent"), $"\"{CategoryTree.Income}\"")]);
        using var w = new Workspace(store);

        Assert.Null(w.Tree.NameCollision);
    }

    [Fact]
    public void Every_default_category_has_an_icon()
    {
        using var w = TestWorkspace.With();
        string Icon(params string[] path) => CategoryIcons.Of(w.Tree, CategoryTree.SeedId(path));
        var icons = w.Tree.Sections.SelectMany(s => w.Tree.Children(s.Id)).Select(c => CategoryIcons.Of(w.Tree, c.Id)).ToList();
        Assert.DoesNotContain(CategoryIcons.Neutral, icons);
        Assert.DoesNotContain("", icons);
        Assert.Equal("", CategoryIcons.Of(w.Tree, CategoryTree.Spending));
        Assert.Equal("", CategoryIcons.Of(w.Tree, null));
        Assert.Equal(CategoryIcons.Library.Count, CategoryIcons.Library.Select(i => i.Glyph).Distinct().Count());

        // One that has none of its own has its category's, and renaming changes nothing.
        Assert.NotEqual(Icon("Spending", "Home"), Icon("Spending", "Home", "Garden"));
        var groceries = Icon("Spending", "Groceries");
        w.RenameNode(CategoryTree.SeedId("Spending", "Groceries"), "Food");
        Assert.Equal(groceries, Icon("Spending", "Groceries", "Supermarket"));
    }

    [Theory]
    [InlineData("gifts", "Gifts,Charity")]
    [InlineData("charity", "Charity")]
    [InlineData("GIFTS char", "Charity")]
    // The section with a category of that name comes first, and nothing is lost of the others.
    [InlineData("en", "Pension,Charity,Gifts,Fuel")]
    [InlineData("", "Charity,Gifts,Fuel,Pension")]
    [InlineData("zorble", "")]
    public void A_category_called_what_is_typed_comes_before_the_others_of_its_group(string typed, string found)
    {
        CategoryChoice Choice(string section, string group, string name) => new(name, $"{group} › {name}", section, name, $"{section} › {group} › {name}");
        CategoryChoice[] choices = [Choice("Spending", "Gifts", "Charity"), Choice("Spending", "Gifts", "Gifts"), Choice("Spending", "Transport", "Fuel"), Choice("Investments", "Investments", "Pension")];
        Assert.Equal(found, string.Join(",", CategorySearch.Find(choices, typed).Select(c => c.Name)));
    }

    [Fact]
    public void The_drawn_icons_are_the_ones_in_the_font()
    {
        // The font is built from this list, so a character that isn't in it would show as an empty box.
        var drawn = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "icons.tsv")).Select(l => l.Split('\t'))
            .Select(l => (l[1], ((char)Convert.ToInt32(l[0], 16)).ToString()));
        Assert.Equal(drawn, CategoryIcons.Library.Where(i => CategoryIcons.IsDrawn(i.Glyph)));

        // Emoji would be the only colourful ones among the defaults.
        using var w = TestWorkspace.With();
        Assert.All(w.Tree.Sections.SelectMany(s => w.Tree.LeavesUnder(s.Id)), l => Assert.Contains(CategoryIcons.Of(w.Tree, l.Id), CategoryIcons.Library.Select(i => i.Glyph)));
    }

    [Fact]
    public void An_icon_the_user_chose_goes_before_the_usual_one()
    {
        using var w = TestWorkspace.With();
        var (_, plain) = w.AddNode(CategoryTree.Spending, "Quibbles");
        Assert.Equal(CategoryIcons.Neutral, CategoryIcons.Of(w.Tree, plain));
        var (_, dogs) = w.AddNode(CategoryTree.Spending, "Dogs", icon: "🐕");
        Assert.All(w.Tree.LeavesUnder(dogs), l => Assert.Equal("🐕", CategoryIcons.Of(w.Tree, l.Id)));

        var kids = CategoryTree.SeedId("Spending", "Kids");
        var usual = CategoryIcons.Of(w.Tree, kids);
        var undo = w.SetIcon(kids, "🧸");
        Assert.Equal("🧸", CategoryIcons.Of(w.Tree, kids));
        Assert.Equal(usual, CategoryIcons.UsualOf(w.Tree, kids));
        Assert.Equal("🧸", CategoryIcons.ForNew(w.Tree, kids));
        w.Undo(undo);
        Assert.Equal(usual, CategoryIcons.Of(w.Tree, kids));
    }

    [Theory]
    [InlineData("🐕", "🐕")]
    [InlineData("🐕🧸", "🧸")]
    [InlineData(" 🇪🇪 ", "🇪🇪")]
    [InlineData("👨‍👩‍👧", "👨‍👩‍👧")]
    [InlineData("👍🏽", "👍🏽")]
    [InlineData("❤️", "❤️")]
    [InlineData("dog 🐕 dog", "🐕")]
    [InlineData("dog", null)]
    [InlineData("12", null)]
    [InlineData("", null)]
    public void An_emoji_is_found_in_what_was_typed(string typed, string? emoji) => Assert.Equal(emoji, CategoryIcons.EmojiIn(typed));

    [Fact]
    public void Nothing_is_exported_while_two_categories_share_a_name()
    {
        using var w = TestWorkspace.With();
        var (_, first) = w.AddNode(CategoryTree.Spending, "Pets");
        var (_, second) = w.AddNode(CategoryTree.Spending, "Animals");
        Assert.Null(w.Tree.NameCollision);

        // As when two PCs each add one before they sync.
        w.RenameNode(second, "pets");
        w.MoveNode(second, CategoryTree.Investments);
        Assert.Equal("Spending › Pets and Investments › pets", w.Tree.NameCollision);
        Assert.Throws<InvalidOperationException>(() => w.Tree.ToConfig());

        w.MergeInto(second, first);
        Assert.Null(w.Tree.NameCollision);
    }

    [Fact]
    public void Rows_moved_to_Uncategorized_stay_there_although_a_rule_matches()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-10m, "PIZZA"));
        w.SetCategory(["r0"], TestWorkspace.Takeaway);
        w.DeleteNode(TestWorkspace.Takeaway, targetLeafId: null, keepRules: false);

        Assert.All(w.Rows, r => Assert.Null(r.CategoryId));
        Assert.All(w.Rows, r => Assert.True(r.NeedsReview));
        Assert.All(w.Rows, r => Assert.False(r.LostCategory));
    }

    [Fact]
    public void A_choice_whose_category_is_gone_is_flagged_not_replaced_by_a_rule()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"));
        w.SetCategory(["r0"], "deleted-elsewhere");
        Assert.Null(w.Row(0).CategoryId);
        Assert.True(w.Row(0) is { LostCategory: true, NeedsReview: true });
    }

    private static CsvFormatParser Format() => new(new CsvFormat
    {
        Bank = "B", Account = "A", Header = "d;t;a;c;b", DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2, CurrencyColumn = 3, BalanceColumn = 4,
    });

    [Fact]
    public void Each_currency_has_its_own_running_balance()
    {
        var path = Write("two.csv", "d;t;a;c;b\n01.11.2026;X;-10;EUR;90\n01.11.2026;Y;-5;USD;45\n02.11.2026;X;-10;EUR;80\n02.11.2026;Y;-5;USD;40\n");
        Assert.Empty(Format().Read(path).BalanceChecks);
    }

    [Fact]
    public void Several_gaps_are_added_up()
    {
        var path = Write("gaps.csv", "d;t;a;c;b\n01.11.2026;X;-10;EUR;90\n02.11.2026;X;-20;EUR;65\n03.11.2026;X;-30;EUR;25\n");
        Assert.Equal(-15m, Assert.Single(Format().Read(path).BalanceChecks).Difference);
    }

    [Fact]
    public void Gaps_that_cancel_out_still_fail()
    {
        var path = Write("cancel.csv", "d;t;a;c;b\n01.11.2026;X;-10;EUR;90\n02.11.2026;X;-20;EUR;65\n03.11.2026;X;-30;EUR;40\n");
        var check = Assert.Single(Format().Read(path).FailedChecks);
        Assert.Equal(0m, check.Difference);
    }

    [Fact]
    public void Two_rows_newest_first_are_read_by_their_dates()
    {
        var path = Write("newest.csv", "d;t;a;c;b\n03.11.2026;X;-20;EUR;70\n02.11.2026;X;-10;EUR;95\n");
        Assert.Equal(-5m, Assert.Single(Format().Read(path).FailedChecks).Difference);
    }

    [Fact]
    public void A_payment_to_Revolut_does_not_make_a_file_a_Revolut_statement()
    {
        var path = Write("other.csv", "d;t;a;c;b\n01.11.2026;Revolut top up;-10;EUR;90\n");
        Assert.False(new RevolutCsvParser().CanParse(path));
        Assert.True(new RevolutCsvParser().CanParse(RevolutSample));
    }

    [Fact]
    public void A_split_line_without_a_category_asks_for_review()
    {
        using var w = TestWorkspace.With(Tx(-30m, "LIDL"));
        w.Split(w.Row(0), [new(TestWorkspace.Supermarket, Tags.Shared, -10m), new("deleted-elsewhere", Tags.Shared, -20m)]);
        Assert.True(w.Row(0) is { NeedsReview: true, LostCategory: true });
        w.Split(w.Row(0), [new(TestWorkspace.Supermarket, Tags.Shared, -10m), new(TestWorkspace.Takeaway, Tags.Shared, -20m)]);
        Assert.False(w.Row(0).NeedsReview);
        w.DeleteNode(TestWorkspace.Takeaway, null, true);
        Assert.True(w.Row(0) is { NeedsReview: true, LostCategory: false });
    }

    [Fact]
    public void Any_generic_word_among_several_asks_for_the_users_name()
    {
        using var w = TestWorkspace.With();
        Assert.True(RuleAnalysis.NeedsOwnName(TestWorkspace.Rule("payment, bank transfer", CategoryTree.OwnAccounts), w.Tree));
        Assert.DoesNotContain(w.Rules, r => RuleAnalysis.NeedsOwnName(r, w.Tree));
    }

    [Fact]
    public void A_statement_cut_off_before_an_account_fails_that_accounts_check()
    {
        var whole = File.ReadAllText(RevolutSample);
        var path = Write("cut.csv", whole[..whole.LastIndexOf("Holiday (EUR)", StringComparison.Ordinal)]);
        Assert.Contains(new RevolutCsvParser().Read(path).FailedChecks, c => c.Account == "Revolut Holiday (EUR)");
    }

    [Fact]
    public void Equal_payments_to_different_people_are_different_rows()
    {
        var a = Tx(-20m, "Mobile payment", "FRIEND EXAMPLE");
        var b = Tx(-20m, "Mobile payment", "OTHER EXAMPLE");
        Assert.NotEqual(TransactionId.ForFile([a])[0], TransactionId.ForFile([b])[0]);
        Assert.Equal(TransactionId.ForFile([a])[0], TransactionId.ForFile([b, a])[1]);
    }

    [Fact]
    public void An_empty_rule_list_clears_the_rules_and_an_unusable_one_does_not()
    {
        using var w = TestWorkspace.With();
        ImportJson(w, """{ "rules": [ { "name": "X", "any": ["X"], "category": "Nope", "subcategory": "Nope" } ] }""");
        Assert.NotEmpty(w.Rules);
        ImportJson(w, """{ "rules": [] }""");
        Assert.Empty(w.Rules);
    }

    [Fact]
    public void The_files_default_tag_replaces_what_categories_usually_are()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-10m, "SOMEONE"));
        Assert.Equal(Tags.Shared, w.Row(0).Tag);

        var undo = ImportJson(w, """{ "defaultTag": "Private", "rules": [] }""").Undo!;
        Assert.All(w.Rows, r => Assert.Equal(Tags.Private, r.Tag));
        w.Undo(undo);
        Assert.Equal(Tags.Shared, w.Row(0).Tag);

        ImportJson(w, """{ "defaultTag": "Untagged", "rules": [] }""");
        Assert.All(w.Rows, r => Assert.Null(r.Tag));
    }

    [Fact]
    public void An_imported_category_goes_to_the_section_the_file_has_it_in()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"));
        var result = ImportJson(w, """{ "categories": { "Investments": { "Groceries": ["Supermarket"] } } }""");

        Assert.Equal(CategoryTree.Investments, w.Row(0).SectionId);
        Assert.Equal("Groceries was moved from Spending to Investments, where the file has it.", Assert.Single(result.Problems));
        w.Undo(result.Undo!);
        Assert.Equal(CategoryTree.Spending, w.Row(0).SectionId);
    }

    [Fact]
    public void A_category_s_usual_tag_is_for_all_its_subcategories_or_only_for_new_ones()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"));
        var groceries = w.Tree.Find(TestWorkspace.Supermarket)!.ParentId!;
        w.SetDefaultTag(groceries, Tags.Shared);
        w.SetCategory([w.Row(0).Id], TestWorkspace.Supermarket);

        // The one there is went along with its category, and keeps what that said.
        var undo = w.SetUsualTag(groceries, Tags.Private, alsoExisting: false);
        var added = w.AddNode(groceries, "Market").Id;
        Assert.Equal((Tags.Shared, Tags.Private), (w.Row(0).Tag, w.Tree.DefaultTag(added)));

        w.SetUsualTag(groceries, Tags.Private, alsoExisting: true);
        Assert.Equal(Tags.Private, w.Row(0).Tag);

        w.Undo(undo);
        w.SetTag([w.Row(0).Id], Tags.Private);
        w.SetUsualTag(groceries, Tags.Shared, alsoExisting: true);
        Assert.Equal(Tags.Private, w.Row(0).Tag);
    }

    [Fact]
    public void A_subcategory_with_no_usual_tag_gets_none_from_a_choice_for_new_ones()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"));
        var (_, category) = w.AddNode(CategoryTree.Spending, "Hobby");
        w.SetUsualTag(category, Tags.Private, alsoExisting: false);
        Assert.Null(w.Tree.DefaultTag(w.Tree.Children(category).Single().Id));
    }

    [Fact]
    public void A_format_keeps_what_a_newer_version_put_in_it()
    {
        using var w = TestWorkspace.With(Tx(-1m, "SHOP"));
        var json = """{"bank":"B","account":"A","header":"a;b;c","dateColumn":0,"descriptionColumn":1,"amountColumn":2,"notesColumn":3}""";
        var format = System.Text.Json.JsonSerializer.Deserialize<CsvFormat>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        w.SaveFormat("f", format with { Bank = "C" });
        Assert.Equal(("C", 3), (w.Formats["f"].Bank, w.Formats["f"].Unknown!["notesColumn"].GetInt32()));
    }

    [Fact]
    public void Each_bank_is_listed_once_with_every_kind_of_statement_it_has()
    {
        var added = new CsvFormat { Bank = "Example Bank", Account = "Everyday", Header = "a;b;c", DateColumn = 0, AmountColumn = 1, DescriptionColumn = 2 };
        var revolutToo = added with { Bank = "revolut" };
        var banks = SupportedBank.All(new Dictionary<string, CsvFormat> { ["a"] = added, ["b"] = revolutToo });
        Assert.Equal(["Example Bank", "LHV", "Revolut", "SEB", "Spiir", "Wise"], banks.Select(b => b.Name));
        Assert.Equal([true, false, false, false, false, false], banks.Select(b => b.IsAdded));
        Assert.StartsWith("All accounts in one file, or one account", banks[2].Statements);
        Assert.Equal(("Consolidated statement, or account statement, or statement", "a", "b", 0), (banks[2].FilesToExport, banks[0].FormatIds.Single(), banks[2].FormatIds.Single(), banks[3].FormatIds.Count));
        Assert.Equal(("One account in each file", "CSV", "CSV or XML"), (banks[0].Covers, banks[0].FileFormat, banks[1].FileFormat));
        // Where there is room for a few, those the user has files from come first, and then those they set up.
        Assert.Equal(["Example Bank", "SEB"], SupportedBank.Few(banks, ["seb"], 2).Select(b => b.Name));
        Assert.Equal(["Example Bank", "LHV", "Wise"], SupportedBank.Few(banks, ["Wise", "Nobody"], 3).Select(b => b.Name));
        Assert.Equal(banks, SupportedBank.Few(banks, [], 9));
    }

    [Fact]
    public void Ticking_shared_categories_also_sets_their_subcategories()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"));
        var groceries = w.Tree.Find(TestWorkspace.Supermarket)!.ParentId!;
        var eatingOut = CategoryTree.SeedId("Spending", "Eating out");
        Assert.False(w.HasSaidSharesCosts);
        w.SetUsualTags([(groceries, Tags.Private), (eatingOut, Tags.Shared)]);
        Assert.All(w.Tree.Children(groceries), c => Assert.Equal(Tags.Private, w.Tree.DefaultTag(c.Id)));
        Assert.All(w.Tree.Children(eatingOut), c => Assert.Equal(Tags.Shared, w.Tree.DefaultTag(c.Id)));
    }

    [Fact]
    public void A_subcategory_is_by_default_what_its_category_is()
    {
        using var w = TestWorkspace.With();
        string[] sections = [CategoryTree.Income, CategoryTree.Spending, CategoryTree.Investments, CategoryTree.Transfers];
        foreach (var category in sections.SelectMany(w.Tree.Children))
            Assert.All(w.Tree.Children(category.Id), c => Assert.Equal((category.Name, c.Name, w.Tree.DefaultTag(category.Id)), (category.Name, c.Name, w.Tree.DefaultTag(c.Id))));
    }

    [Fact]
    public void A_trimmed_rule_is_as_old_as_before_once_the_app_has_started_again()
    {
        var path = Path.Combine(_folder, "trim.db");
        var fuel = CategoryTree.SeedId("Spending", "Transport", "Fuel");
        var rule = TestWorkspace.Rule("QUIBBLE, VOLTA", TestWorkspace.Takeaway, -10);
        using (var w = new Workspace(new StateStore(path)))
        {
            TestWorkspace.Add(w, Tx(-5m, "QUIBBLE"), Tx(-6m, "VOLTA", date: new DateOnly(2026, 2, 1)), Tx(-7m, "VOLTA", date: new DateOnly(2026, 2, 2)), Tx(-8m, "VOLTA", date: new DateOnly(2026, 2, 9)));
        }
        // As older data has it: with no time of its own, only that of the document.
        using (var store = new StateStore(path))
            store.Apply([new Change("rule", rule.Id, "doc", System.Text.Json.JsonSerializer.Serialize(rule, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), $"{1000:D15}-00000-older")]);
        using (var w = new Workspace(new StateStore(path)))
        {
            Assert.Equal(TestWorkspace.Takeaway, w.Row(3).CategoryId);
            w.SetCategory(["r1", "r2"], fuel);
            Assert.Equal(fuel, w.Row(3).CategoryId);
            w.TrimRules([RuleChip.Of(rule, w.Tree, a => $"{a}")[0].Without(rule)!], []);
        }
        using var again = new Workspace(new StateStore(path));
        Assert.Equal((null, fuel), (again.Row(0).CategoryId, again.Row(3).CategoryId));
    }

    [Fact]
    public void It_depends_survives_the_JSON_files()
    {
        using var w = TestWorkspace.With(Tx(-10m, "LIDL"), Tx(-10m, "PIZZA"));
        w.SetDefaultTag(TestWorkspace.Supermarket, Tags.Depends);
        RuleJson.Export(w, _folder);

        var rows = new[] { Tx(-10m, "LIDL"), Tx(-10m, "PIZZA") };
        Categorizer.FromFile(Path.Combine(_folder, "rules.json")).Apply(rows);
        var tags = Tagger.ReadConfig(Path.Combine(_folder, "tags.json"));
        new Tagger(tags.Rules, tags.DefaultTag).Apply(rows);
        Assert.Equal([Tagger.Untagged, Tags.Shared], rows.Select(r => r.Tag));

        RuleJson.Import(w, [Path.Combine(_folder, "tags.json")]);
        Assert.Equal((null, Tags.Shared), (w.Row(0).Tag, w.Row(1).Tag));
    }
}
