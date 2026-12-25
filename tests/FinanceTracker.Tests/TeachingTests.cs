using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>One change can settle a merchant's rows in every month, and the ones that come in later.</summary>
public class TeachingTests
{
    private static readonly string Fuel = CategoryTree.SeedId("Spending", "Transport", "Fuel");
    private static readonly string Takeaway = TestWorkspace.Takeaway;

    private static Transaction On(int month, int day, decimal amount, string merchant, string counterparty = "") =>
        Tx(amount, merchant, counterparty, date: new DateOnly(2026, month, day));

    private static List<LedgerRow> Rows(Workspace w, params int[] numbers) => numbers.Select(n => w.Row(n)).ToList();

    private static void ImportLater(Workspace w, params Transaction[] rows) =>
        w.AddImport(new ImportRecord("later", "later.csv", "SEB", "", "2026-03-01", "2026-03-31", rows.Length, rows.Length, 0, []), rows.Select((r, i) => r.WithId($"later{i}")));

    [Theory]
    [InlineData("DECATHLON TALLINN 12", "Health & Beauty", "Sport")]
    [InlineData("Quibbleapteek", "Health & Beauty", "Pharmacy")]
    [InlineData("Maksu- ja Tolliamet", "Taxes", "Other taxes")]
    [InlineData("Quibble Toidukaubad OÜ", "Groceries", "Supermarket")]
    [InlineData("ZORBLE AUTOPESULA", "Transport", "Car maintenance")]
    [InlineData("Quibble jalatsikauplus", "Shopping", "Clothing")]
    [InlineData("Zorble mööblimaja", "Home", "Furniture & DIY")]
    [InlineData("Quibble Leasing AS", "Transport", "Car lease")]
    [InlineData("Zorble kodulaen", "Home loan & rent", "Home loan")]
    [InlineData("Quibble Söökla", "Eating out", "Everyday meal")]
    [InlineData("ZORBLE FERRIES", "Travel", "Flights & ferries")]
    public void A_known_chain_or_word_is_suggested_without_the_model(string name, string category, string subcategory)
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, name));
        Assert.Equal(CategoryTree.SeedId("Spending", category, subcategory), PlainWords.Suggest(w.Row(0).Tx, w.Tree)?.CategoryId);
        Assert.Null(PlainWords.Suggest(On(1, 2, 5m, name), w.Tree));
    }

    [Fact]
    public void A_word_finds_a_category_the_user_added_by_its_name()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "Verohallinto"));
        w.DeleteNode(CategoryTree.SeedId("Spending", "Taxes", "Other taxes"), null, keepRules: false);
        Assert.Null(w.Row(0).CategoryId);
        var (_, id) = w.AddNode(CategoryTree.SeedId("Spending", "Taxes"), "Other taxes");
        Assert.Equal(id, w.Row(0).CategoryId);
    }

    [Fact]
    public void A_plain_word_in_the_name_beats_the_models_guess()
    {
        var carwash = CategoryTree.SeedId("Spending", "Transport", "Car maintenance");
        using var w = TestWorkspace.With(On(1, 1, -5m, "Carwash By Quibble"), On(1, 2, -5m, "KINO ZORBLE JUUKSUR"), On(1, 3, -5m, "KINOVA"), On(1, 4, -5m, "ZORBLE CAR WASH 12"));
        var guess = new Suggestion(CategoryTree.SeedId("Spending", "Leisure", "Events & tickets"), Confidence.Medium, "Looks like: an event", []);
        w.SetSuggestions([("r0", guess), ("r1", guess), ("r2", guess), ("r3", guess with { Reason = "Similar to 4 rows filed as Leisure" })]);
        // Not where the name says two things, only holds the word inside another, or the user's own rows say something.
        Assert.Equal([carwash, guess.CategoryId, guess.CategoryId, guess.CategoryId], w.Rows.OrderBy(r => r.Id).Select(r => r.CategoryId));
        Assert.True(w.Row(0).NeedsReview);
        // What was approved stays: the word is written down, and a guess approved before it was known isn't replaced.
        w.MarkReviewed(["r0"]);
        w.SetSuggestions([("r0", guess)]);
        Assert.Equal((carwash, false), (w.Row(0).CategoryId, w.Row(0).NeedsReview));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal(Takeaway, w.Row(0).CategoryId);
    }

    // As a click in Review does it.
    private static UndoStep File(Workspace w, string id, string category) => w.SetCategory([id], category, onlyThese: true, keptToRow: true);
    private static UndoStep TagOne(Workspace w, string id, string tag) => w.SetTag([id], tag, onlyThese: true, keptToRow: true);
    private static LedgerRow Later(Workspace w, int i = 0) => w.Rows.Single(r => r.Id == $"later{i}");

    [Fact]
    public void Filing_one_row_changes_no_other_until_the_user_says_so()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"), On(1, 3, -5m, "QUIBBLE"), On(1, 4, -5m, "QUIBBLE"), On(2, 5, -5m, "QUIBBLE"));
        // As when the question under each is closed, or never answered. Three times is when the app would stop asking.
        foreach (var id in new[] { "r0", "r1", "r2" })
        {
            File(w, id, Takeaway);
            Assert.False(w.WouldRemember(id));
            Assert.Null(w.Remember(id).RuleId);
            Assert.All(Rows(w, 3, 4), r => Assert.Equal((null, RowSource.None, true), (r.CategoryId, r.Source, r.NeedsReview)));
        }
        Assert.DoesNotContain(w.Rules, r => r.Learned);
        // The tag and the kind of shared are about that row too.
        w.SetTag(["r0"], Tags.Shared, onlyThese: true);
        // It is still one tap away.
        Assert.Contains(Takeaway, w.Row(3).PastChoices.Select(c => c.CategoryId));
        Assert.True(w.Row(3).NeedsReview);

        // Ticked rows are about themselves as well, and a yes settles the rest.
        w.FileAlike([w.Row(3)], Takeaway, null, forLater: false, onlyThese: true);
        Assert.Null(w.Row(4).CategoryId);
        w.FileAlike(w.Rows.ToList(), Takeaway, null, forLater: true);
        Assert.False(w.Row(4).NeedsReview);
        Assert.Single(w.Rules, r => r.Learned && r.Kind == RuleKind.Category);
    }

    [Fact]
    public void One_payment_of_a_merchant_says_nothing_about_later_ones_until_the_user_does()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -9m, "ZORBLE"));
        File(w, "r0", Takeaway);
        TagOne(w, "r0", Tags.Private);
        Assert.DoesNotContain(w.Rules, r => r.Learned);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        Assert.Equal((null, true), (Later(w).CategoryId, Later(w).NeedsReview));

        // A yes makes the rule, and undoing that leaves the row as it was filed.
        File(w, "r1", Takeaway);
        Assert.True(w.WouldRemember("r1"));
        var (undo, ruleId) = w.Remember("r1");
        Assert.Contains(w.Rules, r => r.Id == ruleId);
        w.Undo(undo);
        Assert.DoesNotContain(w.Rules, r => r.Learned);
        Assert.Equal((Takeaway, true), (w.Row(1).CategoryId, w.Row(1).IsUserCategory));
    }

    [Fact]
    public void Another_yes_for_the_same_row_replaces_its_rule_and_a_change_alone_does_not()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        File(w, "r0", Takeaway);
        w.Remember("r0");
        File(w, "r0", Fuel);
        Assert.Equal(Takeaway, w.Rules.Single(r => r.Learned).CategoryId);
        w.Remember("r0");
        TagOne(w, "r0", Tags.Private);
        w.Remember("r0", isTagOnly: true);
        TagOne(w, "r0", Tags.Shared);
        w.Remember("r0");
        Assert.Equal((Fuel, 1), (w.Rules.Single(r => r.Learned && r.Kind == RuleKind.Category).CategoryId, w.Rules.Count(r => r.Learned && r.Kind == RuleKind.Tag)));
        ImportLater(w, On(3, 1, -7m, "QUIBBLE"));
        Assert.Equal((Fuel, Tags.Shared, false), (Later(w).CategoryId, Later(w).Tag, Later(w).NeedsReview));

        // Now that others go by it, one that goes elsewhere is an exception.
        File(w, "later0", Takeaway);
        Assert.False(w.WouldRemember("later0"));
        Assert.Equal(Fuel, w.Rules.Single(r => r.Learned && r.Kind == RuleKind.Category).CategoryId);
    }

    [Fact]
    public void One_payment_can_be_private_while_the_merchant_stays_shared()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        File(w, "r0", Fuel);
        w.Remember("r0");
        var usual = w.Row(0).Tag;
        var only = TagOne(w, "r0", Tags.Private);
        Assert.Equal((Fuel, Tags.Private), (w.Row(0).CategoryId, w.Row(0).Tag));
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"), On(3, 1, -5m, "QUIBBLE"));
        Assert.All([Later(w), Later(w, 1)], r => Assert.Equal((Fuel, Tags.Shared, false), (r.CategoryId, r.Tag, r.NeedsReview)));
        w.Undo(only);
        Assert.Equal((Fuel, usual), (w.Row(0).CategoryId, w.Row(0).Tag));
    }

    [Fact]
    public void Another_category_for_only_this_row_isnt_followed_by_the_same_amount_later()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        File(w, "r0", Fuel);
        w.Remember("r0");
        File(w, "r0", Takeaway);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        Assert.Equal((Takeaway, Fuel, false), (w.Row(0).CategoryId, Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void Nothing_is_offered_for_later_against_a_rule_or_out_of_spending()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -9m, "ZORBLE"), On(1, 3, -9m, "VOLTA"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, 1)]);
        foreach (var (id, category) in new[] { ("r0", Takeaway), ("r1", CategoryTree.OwnAccounts), ("r2", CategoryTree.Securities) })
        {
            File(w, id, category);
            Assert.Equal((false, false), (w.WouldRemember(id), w.CanFollowAmount(id)));
            Assert.Null(w.Remember(id).RuleId);
        }
        Assert.DoesNotContain(w.Rules, r => r.Learned);
    }

    [Fact]
    public void One_insurer_for_the_car_and_the_home_is_told_apart_by_the_amount_once_the_user_says_so_for_each()
    {
        var car = CategoryTree.SeedId("Spending", "Transport", "Car insurance");
        var home = CategoryTree.SeedId("Spending", "Home", "Home insurance");
        using var w = TestWorkspace.With(On(1, 6, -31.62m, "QUIBBLE"), On(1, 14, -21.89m, "Quibble"), On(1, 22, -28.91m, "Quibble"));
        foreach (var (id, category) in new[] { ("r0", car), ("r1", home), ("r2", home) })
            File(w, id, category);
        // Only the row that was asked about goes on.
        Assert.True(w.CanFollowAmount("r0"));
        w.FollowAmount("r0");
        ImportLater(w, On(2, 6, -31.62m, "QUIBBLE"), On(2, 14, -21.89m, "Quibble"), On(2, 22, -28.91m, "Quibble"), On(2, 25, -30.10m, "Quibble"));
        Assert.Equal((car, false), (Later(w).CategoryId, Later(w).NeedsReview));
        Assert.All(Enumerable.Range(1, 3), i => Assert.True(Later(w, i).NeedsReview));
        w.FollowAmount("r1");
        Assert.Equal((home, false, true), (Later(w, 1).CategoryId, Later(w, 1).NeedsReview, Later(w, 2).NeedsReview));
    }

    [Fact]
    public void An_amount_filed_otherwise_for_one_row_is_not_filed_the_usual_way_without_asking()
    {
        using var w = TestWorkspace.With(On(1, 6, -31m, "QUIBBLE"), On(1, 14, -28m, "QUIBBLE"), On(1, 22, -29m, "QUIBBLE"), On(1, 25, -30m, "QUIBBLE"));
        File(w, "r0", Fuel);
        w.SetCategory(["r1", "r2", "r3"], Takeaway);
        ImportLater(w, On(2, 6, -31m, "QUIBBLE"), On(2, 14, -28m, "QUIBBLE"));
        Assert.Equal((true, false), (Later(w).NeedsReview, Later(w, 1).NeedsReview));
    }

    [Fact]
    public void What_is_said_by_description_is_not_followed_by_the_same_amount_under_another()
    {
        Transaction Pay(int month, int day, decimal amount, string text) => On(month, day, amount, text, "QUIBBLE");
        using var w = TestWorkspace.With(Pay(1, 1, -5m, "Fuel card"), Pay(1, 2, -5.5m, "Fuel card 2"), Pay(1, 3, -7m, "Lunch"));
        File(w, "r2", Takeaway);
        File(w, "r0", Fuel);
        // One description has a number and the other hasn't, and a rule fits both.
        var (_, ruleId) = w.FileAlike(Rows(w, 0, 1).ToList(), Fuel, null, forLater: true, onlyThese: true, byText: true, keptToRow: true);
        Assert.NotNull(ruleId);
        ImportLater(w, Pay(2, 1, -5m, "Dinner"), Pay(2, 2, -6m, "Fuel card 3"));
        Assert.Equal((true, Fuel, false), (Later(w).NeedsReview, Later(w, 1).CategoryId, Later(w, 1).NeedsReview));
    }

    [Fact]
    public void An_amount_kept_to_its_row_since_stops_the_earlier_yes()
    {
        using var w = TestWorkspace.With(On(1, 1, -31m, "QUIBBLE"), On(1, 5, -7m, "QUIBBLE"), On(2, 1, -31m, "QUIBBLE"));
        File(w, "r1", Takeaway);
        File(w, "r0", Fuel);
        w.FollowAmount("r0");
        Assert.Equal((Fuel, false), (w.Row(2).CategoryId, w.Row(2).NeedsReview));
        File(w, "r2", Takeaway);
        ImportLater(w, On(3, 1, -31m, "QUIBBLE"));
        Assert.True(Later(w).NeedsReview);
    }

    [Fact]
    public void A_transfer_that_waits_does_not_stop_a_tag_from_being_used_for_later()
    {
        using var w = TestWorkspace.With(On(1, 1, -31m, "QUIBBLE"), On(1, 5, -7m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", CategoryTree.OwnAccounts, 1)]);
        w.SetCategory(["r0"], Fuel, onlyThese: true, keptToRow: true);
        TagOne(w, "r0", Tags.Private);
        Assert.Equal((true, true), (w.Row(1).IsTransfer, w.Row(1).NeedsReview));
        Assert.True(w.WouldRemember("r0", isTagOnly: true));
    }

    [Fact]
    public void An_amount_that_comes_all_the_time_is_not_offered_for_later()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m, "QUIBBLE"), On(1, 2, -60m, "QUIBBLE"), On(1, 3, -4m, "QUIBBLE"));
        File(w, "r1", Fuel);
        File(w, "r0", Takeaway);
        Assert.Equal((true, false), (w.CanFollowAmount("r1"), w.CanFollowAmount("r0")));
    }

    [Fact]
    public void A_new_price_close_to_both_waits_however_often_each_was_filed()
    {
        var home = CategoryTree.SeedId("Spending", "Home", "Home insurance");
        var car = CategoryTree.SeedId("Spending", "Transport", "Car insurance");
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 5).SelectMany(m => new[] { On(m, 6, -31.62m, "QUIBBLE"), On(m, 22, -28.91m, "QUIBBLE") }), On(6, 6, -30.10m, "QUIBBLE"), On(6, 22, -28.91m, "QUIBBLE")]);
        w.SetCategory(["r0", "r2", "r4", "r6", "r8"], car);
        w.SetCategory(["r1", "r3", "r5", "r7", "r9"], home);
        Assert.Equal((true, false, home), (w.Row(10).NeedsReview, w.Row(11).NeedsReview, w.Row(11).CategoryId));
    }

    [Fact]
    public void The_same_amount_goes_against_a_learned_rule_once_the_user_did_but_not_when_it_comes_all_the_time()
    {
        using var w = TestWorkspace.With(On(1, 1, -21.89m, "QUIBBLE"), On(2, 1, -21.89m, "QUIBBLE"), On(2, 5, -40m, "QUIBBLE"), On(1, 3, -4m, "ZORBLE"), On(1, 4, -60m, "ZORBLE"), On(2, 3, -4m, "ZORBLE"), On(2, 4, -4m, "ZORBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, 1) with { Learned = true }]);
        w.SetCategory(["r0"], Takeaway, onlyThese: true);
        Assert.Equal([Takeaway, Fuel], Rows(w, 1, 2).Select(r => r.CategoryId));
        w.SetCategory(["r3"], Takeaway, onlyThese: true);
        w.SetCategory(["r4"], Fuel, onlyThese: true);
        Assert.All(Rows(w, 5, 6), r => Assert.True(r.NeedsReview));
        // What is filed later doesn't file an earlier one.
        using var late = TestWorkspace.With(On(1, 1, -30m, "QUIBBLE"), On(2, 1, -30m, "QUIBBLE"), On(3, 1, -20m, "QUIBBLE"), On(4, 1, -30m, "QUIBBLE"));
        late.SetCategory(["r0"], Fuel, onlyThese: true);
        late.SetCategory(["r2"], Takeaway, onlyThese: true);
        Assert.Equal((true, false), (late.Row(1).NeedsReview, late.Row(3).NeedsReview));
    }

    [Fact]
    public void Finished_rows_stay_in_review_until_they_are_accepted()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -9m, "ZORBLE"));
        w.KeepInReview(["r0", "r1"]);
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal(["r0", "r1"], w.InReview.Order());
        w.AcceptReview(["r0"]);
        Assert.Equal(["r1"], w.InReview);
    }

    [Fact]
    public void Accepting_the_list_confirms_the_guesses_in_it_and_nothing_else()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -9m, "ZORBLE"), On(1, 3, -7m, "WIMBLE"), On(1, 4, -8m, "VOLTA"), On(1, 5, -6m, "SNARK"));
        w.SetSuggestions([("r0", new Suggestion(Takeaway, Confidence.Medium, "", [])), ("r1", new Suggestion(CategoryTree.Securities, Confidence.Medium, "", [])),
            ("r2", new Suggestion(CategoryTree.OwnAccounts, Confidence.Medium, "", []))]);
        w.SetCategory(["r4"], Fuel);
        string[] all = ["r0", "r1", "r2", "r3", "r4"];
        w.KeepInReview(all);
        Assert.Equal(["r0"], w.Rows.Where(r => r.IsGuessToAccept).Select(r => r.Id));
        var undo = w.AcceptReview(all);
        Assert.Equal((Takeaway, false), (w.Row(0).CategoryId, w.Row(0).NeedsReview));
        Assert.Equal(["r1", "r2", "r3"], w.Rows.Where(r => r.NeedsReview).Select(r => r.Id).Order());
        Assert.Empty(w.InReview);

        // One the app is sure of is confirmed as well, or it could still become something else.
        w.SetSuggestions([("r3", new Suggestion(Fuel, Confidence.High, "", []))]);
        Assert.False(w.Row(3).NeedsReview);
        var sure = w.AcceptReview(["r3"]);
        Assert.True(w.Row(3).IsReviewed);
        w.Undo(sure);
        Assert.False(w.Row(3).IsReviewed);

        // One undo takes back all of it: the finished ones are in the list again too.
        w.Undo(undo);
        Assert.True(w.Row(0).NeedsReview);
        Assert.Equal(all, w.InReview.Order());
        Assert.Equal(Fuel, w.Row(4).CategoryId);
        // Also when there was nothing left to confirm: Undo mustn't take back what was done before it.
        var finished = w.AcceptReview(["r4"]);
        Assert.Same(finished, w.LastChange);
        var isShownAgain = false;
        w.Changed += (_, _) => isShownAgain = w.InReview.Contains("r4");
        Assert.Equal(UndoResult.All, w.TakeBack(finished));
        Assert.True(isShownAgain);
        Assert.Contains("r4", w.InReview);
        Assert.Equal(Fuel, w.Row(4).CategoryId);
        Assert.True(w.AcceptReview(["nothing"]).IsEmpty);
    }

    [Fact]
    public void Filing_all_alike_covers_every_month_and_what_comes_later()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE 1"), On(2, 1, -60m, "QUIBBLE 2"), On(2, 2, 60m, "QUIBBLE 2"));
        w.SetCategoryAndTag(["r0"], Takeaway, Tags.Private);
        var similar = Teaching.Similar(w.Rows, w.Row(0), isMixed: false);
        // The money back as well, since it goes the same way.
        Assert.Equal(["r1", "r2"], similar.Select(r => r.Id).Order());

        var (undo, ruleId) = w.FileAlike([w.Row(0), .. similar], Takeaway, Tags.Private, forLater: true);
        Assert.NotNull(ruleId);
        ImportLater(w, On(3, 1, -7m, "QUIBBLE 3"));
        Assert.All(w.Rows.Where(r => r.Tx.Amount < 0), r => Assert.Equal((Takeaway, Tags.Private, false), (r.CategoryId, r.Tag, r.NeedsReview)));
        // Money back from the same shop goes there too, with the same tag.
        Assert.Equal((Takeaway, Tags.Private), (w.Row(2).CategoryId, w.Row(2).Tag));

        w.Undo(undo);
        Assert.True(w.Row(1).NeedsReview);
        Assert.False(w.Row(0).NeedsReview);
    }

    [Fact]
    public void Money_back_is_filed_by_a_shop_s_rule_and_not_by_one_about_bank_wording()
    {
        using var w = TestWorkspace.With(On(1, 1, 20m, "QUIBBLE"), On(1, 2, 30m, "MOBILE PAYMENT"), On(1, 3, 40m, "VOLTA"), On(1, 4, 500m, "QUIBBLE"));
        static AppRule Out(string text, string? category, double order) => TestWorkspace.Rule(text, category, order) with { Direction = "out" };
        w.SaveRules([Out("QUIBBLE", Takeaway, -10) with { AmountMax = 100 }, Out("MOBILE PAYMENT", Takeaway, -9), Out("VOLTA", CategoryTree.OwnAccounts, -8)]);
        // A shop, bank wording, a transfer, and more than the rule is for.
        Assert.Equal([Takeaway, null, null, null], Enumerable.Range(0, 4).Select(i => w.Row(i).CategoryId));
        Assert.Contains("money back", w.Row(0).Reason);
        Assert.Equal(1, RuleAnalysis.Analyse(w.Rows, w.Tree, w.Rules, RuleKind.Category)[w.Row(0).RuleId].Applies);

        // Anything that does match money coming in is asked first.
        var income = CategoryTree.SeedId("Income", "Income", "Other income");
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", income, 900) with { Direction = "in" }]);
        Assert.Equal(income, w.Row(0).CategoryId);
    }

    [Fact]
    public void Investing_counts_toward_a_goal_and_a_refund_lowers_its_category()
    {
        var clothes = CategoryTree.SeedId("Spending", "Shopping", "Clothing");
        var pension = CategoryTree.SeedId("Investments", "Investments", "Pension");
        using var w = TestWorkspace.With(On(11, 1, 3682.40m, "PAY"), On(11, 2, -3637.60m, "RENT"), On(11, 3, -60m, "SHIRT"), On(11, 4, 85m, "SHIRT"), On(11, 5, -400m, "FUND"), On(9, 5, -300m, "FUND"));
        w.SetCategoryAndTag(["r0"], CategoryTree.SeedId("Income", "Income", "Salary"), Tags.Private);
        w.SetCategoryAndTag(["r1"], CategoryTree.SeedId("Spending", "Home loan & rent", "Rent"), Tags.Shared);
        w.SetCategoryAndTag(["r2", "r3"], clothes, Tags.Private);
        w.SetCategoryAndTag(["r4", "r5"], pension, Tags.Private);

        var month = MonthSummary.For(w, w.Row(0).Month);
        Assert.Equal((3682.40m, -3612.60m, 400m, -330.20m), (month.Income, month.Spending, month.Invested, month.Net));
        var line = month.SpendingByCategory.Children.Single(c => c.Name == "Shopping").Children.Single();
        Assert.Equal((-25m, 85m), (line.Total, line.Refunded));

        var none = InvestingProgress.For(w, month);
        Assert.Equal((null, null, 700m), (none.Set, none.Goal, none.Total));
        // September, a month without any rows, and November.
        Assert.Equal([300m, null, 400m], none.Months.TakeLast(3).Select(m => m.Invested));

        w.InvestingGoal = InvestingGoal.OfIncome(15);
        var progress = InvestingProgress.For(w, month);
        Assert.Equal((552.36m, 152.36m), (progress.Goal, progress.Missing));
        Assert.Equal(0.724m, Math.Round(progress.Reached, 3));

        // An amount needs no income to count from.
        w.InvestingGoal = InvestingGoal.Of(612.5m, "EUR");
        Assert.Equal(InvestingGoal.Of(612.5m, "EUR"), w.InvestingGoal);
        Assert.Equal((612.5m, 212.5m), (InvestingProgress.For(w, month).Goal, InvestingProgress.For(w, month).Missing));
        Assert.Equal(612.5m, InvestingProgress.For(w, MonthSummary.For(w, new YearMonth(2026, 9))).Goal);
        w.InvestingGoal = null;
        Assert.Null(w.InvestingGoal);
    }

    [Fact]
    public void What_is_invested_outside_the_accounts_counts_toward_the_goal_and_nowhere_else()
    {
        using var w = TestWorkspace.With(On(11, 5, -400m, "FUND"), On(9, 5, -300m, "FUND"));
        w.SetCategoryAndTag(["r0", "r1"], CategoryTree.SeedId("Investments", "Investments", "Pension"), Tags.Private);
        w.InvestingGoal = InvestingGoal.Of(600, "EUR");
        YearMonth september = new(2026, 9), october = new(2026, 10), november = new(2026, 11);
        InvestingProgress In(YearMonth month) => InvestingProgress.For(w, MonthSummary.For(w, month));

        w.SetInvestedOutside(200, null);
        // A month without rows still has no data.
        Assert.Equal([500m, null, 600m], In(november).Months.TakeLast(3).Select(m => m.Invested));
        Assert.Equal((200m, 0m), (In(november).Outside, In(november).Missing));
        Assert.Equal((400m, 0m, -400m), (MonthSummary.For(w, november).Invested, MonthSummary.For(w, november).Income, MonthSummary.For(w, november).Net));

        // More from a month on leaves the ones before it alone.
        var more = w.SetInvestedOutside(250, october);
        Assert.Equal((200m, 250m, 250m), (w.InvestedOutsideIn(september), w.InvestedOutsideIn(october), w.InvestedOutsideIn(november)));
        w.SetInvestedOutside(260, october);
        w.SetInvestedOutside(0, november);
        Assert.Equal((200m, 260m, 0m), (w.InvestedOutsideIn(september), w.InvestedOutsideIn(october), w.InvestedOutsideIn(november)));
        var all = w.SetInvestedOutside(300, null);
        Assert.Equal((300m, 300m), (w.InvestedOutsideIn(september), w.InvestedOutsideIn(november)));
        w.Undo(all);
        Assert.Equal((200m, 260m, 0m), (w.InvestedOutsideIn(september), w.InvestedOutsideIn(october), w.InvestedOutsideIn(november)));
        Assert.NotNull(more);
    }

    [Fact]
    public void Amounts_typed_in_one_currency_never_count_as_another()
    {
        YearMonth november = new(2026, 11);
        using var w = TestWorkspace.With(On(11, 5, -400m, "FUND"));
        w.InvestingGoal = InvestingGoal.Of(600, "EUR");
        w.SetInvestedOutside(200, null);
        Assert.Equal((600m, 200m), (InvestingProgress.For(w, MonthSummary.For(w, november)).Goal, w.InvestedOutsideIn(november)));

        static Transaction Dollars(int day, string merchant) => new()
            { Date = new DateOnly(2026, 11, day), Bank = "Revolut", Account = "Dollars", Description = merchant, Amount = -10m, Currency = "USD", SourceFile = "t.csv" };

        // Most statements are in dollars from now on.
        ImportLater(w, Dollars(6, "A"), Dollars(7, "B"));
        Assert.Equal("USD", w.BaseCurrency);
        var progress = InvestingProgress.For(w, MonthSummary.For(w, november));
        Assert.Equal((InvestingGoal.Of(600, "EUR"), null, 0m), (progress.Set, progress.Goal, progress.Outside));

        // Before that month it stays what it was.
        w.SetInvestedOutside(250, november);
        Assert.Equal([(null, 200m, "EUR"), (november, 250m, "USD")], w.InvestedOutside);
        Assert.Equal((0m, 250m), (w.InvestedOutsideIn(new(2026, 10)), w.InvestedOutsideIn(november)));
        Assert.Equal((new Typed(200, "EUR"), new Typed(250, "USD")), (w.InvestedOutsideAsTyped(new(2026, 10)), w.InvestedOutsideAsTyped(november)));

        // Typed while the question still said euros.
        w.SetInvestedOutside(300, november, "EUR");
        Assert.Equal(0m, w.InvestedOutsideIn(november));
    }

    [Theory]
    [InlineData("Ann", false)]
    [InlineData("Anne-Marie", false)]
    [InlineData("O'Connor", false)]
    [InlineData("Anne-Marie Example", true)]
    [InlineData("Example, Ann", true)]
    public void A_name_needs_two_parts(string name, bool isUsable) => Assert.Equal(isUsable, new FinanceTracker.Matching.OwnName(name).IsUsable);

    [Theory]
    [InlineData("", "ANN EXAMPLE", true)]
    [InlineData("", "Example, Ann", true)]
    [InlineData("", "ÄNN EXAMPLE", true)]
    [InlineData("Payment from Ann Example", "", true)]
    [InlineData("To ANN EXAMPLE", "", true)]
    // A company, a relative, and part of the name.
    [InlineData("", "ANN EXAMPLE LTD", false)]
    [InlineData("", "EXAMPLE & ANN", false)]
    [InlineData("", "ANN+EXAMPLE", false)]
    [InlineData("", "TOM EXAMPLE", false)]
    [InlineData("", "ANN", false)]
    public void Only_the_user_s_whole_name_makes_a_transfer(string description, string counterparty, bool isOwn)
    {
        using var w = TestWorkspace.With(On(1, 1, -50m, description, counterparty));
        w.OwnNames = ["Ann"];
        Assert.Null(w.Row(0).CategoryId);
        w.OwnNames = ["Ann Example"];
        Assert.Equal(isOwn ? (CategoryTree.OwnAccounts, RowSource.OwnAccount) : (null, RowSource.None), (w.Row(0).CategoryId, w.Row(0).Source));
        // Its other side was never imported, which is for the user to look at.
        Assert.True(w.Row(0).NeedsReview);
        w.OwnNames = [];
        Assert.Null(w.Row(0).CategoryId);
    }

    [Fact]
    public void Banks_can_write_the_name_in_more_than_one_way()
    {
        using var w = TestWorkspace.With(On(1, 1, -50m, "", "ANN EXAMPLE"), On(1, 2, -60m, "", "SAMPLE, ANNA MARIA"), On(1, 3, -70m, "", "TOM EXAMPLE"));
        string?[] Categories() => w.Rows.OrderBy(r => r.Id).Select(r => r.CategoryId).ToArray();
        // A first name alone and the same name the other way round add nothing.
        w.OwnNames = ["Ann Example", " Anna Maria Sample ", "", "example ann", "Ann", "-"];
        Assert.Equal(["Ann", "Ann Example", "Anna Maria Sample"], w.OwnNames);
        Assert.Equal([CategoryTree.OwnAccounts, CategoryTree.OwnAccounts, null], Categories());

        w.OwnNames = ["Anna Maria Sample"];
        Assert.Equal(["Anna Maria Sample"], w.OwnNames);
        Assert.Equal([null, CategoryTree.OwnAccounts, null], Categories());
        Assert.Equal(["Ann Example", "Example Ann", "Anna Maria Sample", "Sample Anna Maria"], RuleAnalysis.OwnNameCondition(["Ann Example", "Anna Maria Sample", "ANN EXAMPLE"]).Values);
        // Of two spellings of one name, the one that can be used.
        w.OwnNames = ["A.Example", "A. Example"];
        Assert.Equal(["A. Example"], w.OwnNames);
        w.OwnNames = [];
        Assert.Empty(w.OwnNames);
        Assert.Equal([null, null, null], Categories());
    }

    [Fact]
    public void What_was_approved_stays_when_the_name_is_entered_or_changed()
    {
        using var w = TestWorkspace.With(On(1, 1, -50m, "", "ANN EXAMPLE"), On(1, 2, -60m, "", "EXAMPLE ANN"));
        w.SetSuggestions([("r0", new Suggestion(Takeaway, Confidence.High, "", []))]);
        w.MarkReviewed(["r0"]);
        w.OwnNames = ["Ann Example"];
        Assert.Equal([Takeaway, CategoryTree.OwnAccounts], Rows(w, 0, 1).Select(r => r.CategoryId));

        // Approved by the user as a transfer: another name doesn't take it back.
        var approved = w.MarkReviewed(["r1"]);
        Assert.Equal((CategoryTree.OwnAccounts, false), (w.Row(1).CategoryId, w.Row(1).NeedsReview));
        w.OwnNames = [];
        Assert.Equal((CategoryTree.OwnAccounts, false), (w.Row(1).CategoryId, w.Row(1).NeedsReview));
        w.Undo(approved);
        Assert.Null(w.Row(1).CategoryId);
    }

    [Fact]
    public void Money_to_an_investment_account_is_invested_unless_the_user_says_otherwise()
    {
        static Transaction Revolut(int day, decimal amount, string text) => Tx(amount, text, text, bank: "Revolut", date: new DateOnly(2026, 1, day));
        using var w = TestWorkspace.With(Revolut(1, -50m, "To investment account"), Revolut(2, 20m, "From investment account"),
            Revolut(3, -60m, "To investment account of a friend"), On(1, 4, -70m, "To investment account"));
        // The rule the app comes with is about the same rows, and only those.
        Assert.Equal([CategoryTree.Securities, CategoryTree.Securities, null, CategoryTree.Securities], Rows(w, 0, 1, 2, 3).Select(r => r.CategoryId));
        Assert.Equal([RowSource.Rule, RowSource.Rule], Rows(w, 0, 1).Select(r => r.Source));
        // As for somebody who brought rules of their own.
        foreach (var rule in w.Rules.ToList())
            w.DeleteRule(rule.Id);
        Assert.Equal([CategoryTree.Securities, CategoryTree.Securities, null, CategoryTree.Securities], Rows(w, 0, 1, 2, 3).Select(r => r.CategoryId));
        // To somebody who is named, it is a payment.
        using var other = TestWorkspace.With(Tx(-50m, "To investment account", "ZORBLE"));
        Assert.Null(other.Row(0).CategoryId);
        Assert.Equal((Tags.Private, false), (w.Row(0).Tag, w.Row(0).NeedsReview));
        w.MarkReviewed(["r1"]);
        Assert.Equal(CategoryTree.Securities, w.Row(1).CategoryId);

        w.SetCategoryAndTag(["r0"], Takeaway, Tags.Private);
        Assert.Equal(Takeaway, w.Row(0).CategoryId);
    }

    [Fact]
    public void A_rule_and_what_the_user_said_come_before_their_name()
    {
        var pension = CategoryTree.SeedId("Investments", "Investments", "Pension");
        using var w = TestWorkspace.With(On(1, 1, -50m, "SAVINGS", "ANN EXAMPLE"), On(1, 2, -60m, "", "ANN EXAMPLE"), On(1, 3, -70m, "", "ANN EXAMPLE"));
        w.OwnNames = ["Ann Example"];
        w.SetNotTransfer("r2");
        Assert.Equal([CategoryTree.OwnAccounts, null], Rows(w, 1, 2).Select(r => r.CategoryId));
        w.SetCategoryAndTag(["r1"], pension, Tags.Private);
        w.SaveRules([TestWorkspace.Rule("ANN EXAMPLE", pension, -10)]);
        Assert.Equal(pension, w.Row(0).CategoryId);
        Assert.Equal(pension, w.Row(1).CategoryId);
    }

    [Fact]
    public void A_merchant_taken_out_of_a_rule_leaves_the_others_and_what_was_chosen_since()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -6m, "VOLTA"), On(1, 3, -7m, "VOLTA"), On(2, 1, -8m, "VOLTA"));
        static string Money(decimal amount) => $"{amount}";
        w.SaveRules([TestWorkspace.Rule("QUIBBLE, VOLTA", Takeaway, -10)]);
        var rule = w.Rules.Single(r => r.Name == "QUIBBLE, VOLTA");
        // Two corrections after the rule was saved: the app files VOLTA by those.
        w.SetCategory(["r1", "r2"], Fuel);
        Assert.Equal(Fuel, w.Row(3).CategoryId);

        var chips = RuleChip.Of(rule, w.Tree, Money);
        Assert.Equal(["QUIBBLE", "VOLTA"], chips.Select(c => c.Label));
        var rest = chips[0].Without(rule)!;
        var change = Assert.Single(RuleAnalysis.Changes(w.Input, w.Rows, [.. w.Rules.Where(r => r.Id != rule.Id), rest]));
        Assert.Equal(("r0", Takeaway, null), (change.Before.Id, change.Before.CategoryId, change.After.CategoryId));

        var undo = w.TrimRules([rest], []);
        Assert.Equal((null, Fuel), (w.Row(0).CategoryId, w.Row(3).CategoryId));
        Assert.Null(chips[1].Without(rest));
        w.Undo(undo);
        Assert.Equal((Takeaway, Fuel), (w.Row(0).CategoryId, w.Row(3).CategoryId));
    }

    [Fact]
    public void A_rule_with_more_than_names_is_one_chip_that_says_it_all()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        var rule = TestWorkspace.Rule("QUIBBLE, VOLTA", Takeaway) with { AmountMax = 20 };
        var chip = Assert.Single(RuleChip.Of(rule, w.Tree, a => $"{a} EUR"));
        Assert.Null(chip.Word);
        Assert.EndsWith("contains any of QUIBBLE, VOLTA and amount is 20 EUR or less", chip.Label);
        Assert.Null(chip.Without(rule));
        Assert.Equal("out", RuleChip.RuleFor("QUIBBLE", Takeaway, w.Tree, 0).Direction);
        Assert.Null(RuleChip.RuleFor("QUIBBLE", CategoryTree.OwnAccounts, w.Tree, 0).Direction);
    }

    [Fact]
    public void Undo_also_takes_back_the_category_added_for_a_row()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        var (added, id) = w.AddNode(CategoryTree.SeedId("Spending", "Leisure"), "Motorcycling");
        w.Undo(w.After(added, () => w.SetCategory(["r0"], id)));
        Assert.Null(w.Row(0).CategoryId);
        Assert.Null(w.Tree.Find(id));
    }

    [Fact]
    public void Undo_leaves_an_added_category_that_another_row_is_filed_under_by_now()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -6m, "VOLTA"));
        var (added, id) = w.AddNode(CategoryTree.SeedId("Spending", "Leisure"), "Motorcycling");
        var undo = w.After(added, () => w.SetCategory(["r0"], id));
        w.SetCategory(["r1"], id);
        w.Undo(undo);
        Assert.Equal((null, id), (w.Row(0).CategoryId, w.Row(1).CategoryId));
    }

    [Fact]
    public void No_rule_is_learned_that_would_take_money_from_another_merchant_as_a_refund()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE 1"), On(1, 2, -6m, "QUIBBLE 2"), On(1, 3, 90m, "QUIBBLE NORTH"));
        Assert.False(w.WouldTeach(Rows(w, 0, 1), Takeaway, null));
        Assert.Null(w.FileAlike(Rows(w, 0, 1), Takeaway, null, forLater: true).RuleId);
        Assert.Null(w.Row(2).CategoryId);
    }

    [Fact]
    public void Money_back_in_another_month_counts_as_one_more_row_that_changes()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -6m, "QUIBBLE"), On(2, 1, 5m, "QUIBBLE"));
        var chosen = new HashSet<string> { "r0", "r1" };
        Assert.Equal(["r2"], Teaching.Others(w.Rows, w.Row(0).Tx, Takeaway, null, chosen, w.Tree).Select(r => r.Id));
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, CategoryTree.OwnAccounts, null, chosen, w.Tree));
        Assert.False(w.WouldTeach(Rows(w, 0, 1), Takeaway, null));
        Assert.True(w.WouldTeach(Rows(w, 0, 1, 2), Takeaway, null));
    }

    [Fact]
    public void A_refund_that_keeps_its_category_and_gets_another_tag_counts_as_changed()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(2, 1, 5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -10) with { Direction = "out" }]);
        var other = w.Row(1).Tag == Tags.Shared ? Tags.Private : Tags.Shared;
        var pension = CategoryTree.SeedId("Investments", "Investments", "Pension");
        var chosen = new HashSet<string> { "r0" };
        // The category alone doesn't reach a refund there, the tag does.
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, pension, null, chosen, w.Tree));
        Assert.Equal(["r1"], Teaching.Others(w.Rows, w.Row(0).Tx, pension, other, chosen, w.Tree).Select(r => r.Id));
    }

    [Fact]
    public void A_category_added_for_a_dropped_change_stays_when_a_tag_rule_looks_for_it()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        var parent = w.Tree.Find(Takeaway)!.ParentId!;
        var (unused, unusedId) = w.AddNode(parent, "Unused");
        w.UndoUnlessUsed(unused);
        Assert.Null(w.Tree.Find(unusedId));

        var (added, id) = w.AddNode(parent, "Looked for");
        w.SaveRules([new AppRule { Id = "t", Kind = RuleKind.Tag, Tag = Tags.Shared, Conditions = [new RuleCondition { Field = RuleFields.Category, Op = RuleOps.Is, Values = [id] }] }]);
        w.UndoUnlessUsed(added);
        Assert.NotNull(w.Tree.Find(id));
    }

    [Fact]
    public void What_is_said_of_a_payment_to_the_users_own_name_is_about_its_description()
    {
        const string me = "Your Name";
        using var w = TestWorkspace.With(On(1, 1, -67m, "Pocket money", me), On(1, 5, -40m, "Pocket money", me), On(1, 6, -90m, "Rent of a boat", me), On(1, 7, -12m, "Quibble", "Zorble"));
        w.OwnNames = [me];
        var child = w.Tree.LeavesUnder(CategoryTree.Investments).First().Id;
        w.SetCategory(["r0"], child, onlyThese: true);
        w.SetTag(["r0"], Tags.Private, onlyThese: true);
        Assert.True(w.GoesByText(w.Row(0)));
        Assert.True(w.GoesByText(w.Row(2)));
        Assert.False(w.GoesByText(w.Row(3)));
        Assert.Equal(["r1"], Teaching.Similar(w.Rows, w.Row(0), isMixed: false, byText: true).Select(r => r.Id));

        Assert.True(w.WouldTeach(Rows(w, 0, 1), child, Tags.Private, byText: true));
        var before = (w.Row(2).CategoryId, w.Row(2).Tag);
        var (undo, ruleId) = w.FileAlike(Rows(w, 0, 1), child, Tags.Private, forLater: true, onlyThese: true, byText: true);
        Assert.NotNull(ruleId);
        ImportLater(w, On(3, 1, -70m, "Pocket money", me), On(3, 2, -70m, "Something else", me));
        Assert.Equal((child, Tags.Private), (w.Row(1).CategoryId, w.Row(1).Tag));
        Assert.Equal((child, Tags.Private), Filed("later0"));
        Assert.NotEqual(child, Filed("later1").Item1);
        Assert.Equal(before, (w.Row(2).CategoryId, w.Row(2).Tag));
        w.Undo(undo);
        Assert.NotEqual(child, w.Row(1).CategoryId);

        (string?, string?) Filed(string id) => w.Rows.Where(r => r.Id == id).Select(r => (r.CategoryId, r.Tag)).Single();
    }

    [Fact]
    public void Filing_one_payment_to_the_users_name_leaves_the_others_transfers()
    {
        const string me = "Your Name";
        using var w = TestWorkspace.With(On(1, 1, -67m, "Pocket money", me), On(1, 5, -40m, "Pocket money", me), On(1, 6, -90m, "Own things", me));
        w.OwnNames = [me];
        Assert.All(w.Rows, r => Assert.Equal(CategoryTree.OwnAccounts, r.CategoryId));
        w.SetCategory(["r0"], Takeaway, onlyThese: true);
        // The same description can be the same thing, so that one waits for the user.
        Assert.Equal([Takeaway, null, CategoryTree.OwnAccounts], Rows(w, 0, 1, 2).Select(r => r.CategoryId));
        Assert.True(w.Row(1).NeedsReview);
        Assert.Equal(["r1"], Teaching.Similar(w.Rows, w.Row(0), isMixed: false, byText: true).Select(r => r.Id));
    }

    [Fact]
    public void A_shop_can_be_filed_by_its_name_and_the_description()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "Fuel card 1", "Zorble"), On(1, 2, -6m, "Fuel card 2", "Zorble"), On(1, 3, -7m, "Lunch", "Zorble"));
        Assert.True(Teaching.HasOtherTexts(w.Rows, w.Row(0).Tx));
        w.SetCategory(["r0"], Fuel, onlyThese: true);
        Assert.False(w.GoesByText(w.Row(0)));
        var similar = Teaching.Similar(w.Rows, w.Row(0), isMixed: false, byText: true);
        Assert.Equal(["r1"], similar.Select(r => r.Id));
        Assert.NotNull(w.FileAlike([w.Row(0), .. similar], Fuel, null, forLater: true, onlyThese: true, byText: true).RuleId);
        ImportLater(w, On(3, 1, -8m, "Fuel card 3", "Zorble"), On(3, 2, -9m, "Lunch", "Zorble"), On(3, 3, -9m, "Fuel card 4", "Quibble"));
        Assert.Equal([Fuel, null, null], new[] { "later0", "later1", "later2" }.Select(id => w.Rows.Single(r => r.Id == id).CategoryId));
        Assert.Null(w.Row(2).CategoryId);
    }

    [Fact]
    public void No_rule_is_made_from_what_a_bank_writes_for_any_payment()
    {
        const string me = "Your Name";
        using var w = TestWorkspace.With(On(1, 1, -67m, "Mobile payment", me), On(1, 5, -40m, "Mobile payment", me));
        w.OwnNames = [me];
        w.SetCategory(["r0"], Takeaway, onlyThese: true);
        Assert.False(w.WouldTeach(Rows(w, 0, 1), Takeaway, null, byText: true));
        Assert.Null(w.FileAlike(Rows(w, 0, 1), Takeaway, null, forLater: true, onlyThese: true, byText: true).RuleId);
        Assert.Equal(Takeaway, w.Row(1).CategoryId);
    }

    [Fact]
    public void A_transfer_has_no_tag_that_a_rule_for_tags_could_change()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -6m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.SetCategory(["r1"], CategoryTree.OwnAccounts);
        w.SetTag(["r0"], Tags.Private);
        var chosen = new HashSet<string> { "r0" };
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, null, Tags.Private, chosen, w.Tree));
        Assert.False(Teaching.IsMixed(w.Rows, w.Row(0).Tx, null, Tags.Private, chosen));
    }

    [Fact]
    public void Tagging_a_merchant_outside_spending_takes_its_refund_in_spending_along()
    {
        using var w = TestWorkspace.With(On(1, 1, -50m, "QUIBBLE"), On(1, 2, 20m, "QUIBBLE"));
        w.SetCategory(["r0"], w.Tree.LeavesUnder(CategoryTree.Investments).First().Id);
        w.SetCategory(["r1"], Takeaway);
        w.SetTag(["r0"], Tags.Private);
        w.SetTag(["r1"], null);
        Assert.NotEqual(CategoryTree.Spending, w.Row(0).SectionId);
        Assert.Equal(["r1"], Teaching.Similar(w.Rows, w.Row(0), isMixed: false, isTagOnly: true).Select(r => r.Id));
    }

    [Fact]
    public void A_refund_filed_by_the_old_rule_counts_among_what_a_new_one_changes()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(2, 1, 5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -10) with { Direction = "out" }]);
        Assert.Equal((Takeaway, true), (w.Row(1).CategoryId, w.Row(1).IsRefundByRule));
        Assert.Equal(["r1"], Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, null, new HashSet<string> { "r0" }, w.Tree).Select(r => r.Id));

        w.SetCategory(["r0"], Fuel);
        Assert.Equal(["r1"], Teaching.Similar(w.Rows, w.Row(0), isMixed: false).Select(r => r.Id));
        // Only the tag: the refund has one to change too.
        w.SetTag(["r0"], w.Row(1).Tag == Tags.Shared ? Tags.Private : Tags.Shared);
        Assert.Equal(["r1"], Teaching.Similar(w.Rows, w.Row(0), isMixed: false, isTagOnly: true).Select(r => r.Id));

        // One that a rule of its own files is left to that.
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", CategoryTree.SeedId("Income", "Income", "Refunds"), -20) with { Direction = "in" }]);
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, null, new HashSet<string> { "r0" }, w.Tree));
    }

    [Fact]
    public void A_preview_lists_a_refund_that_another_rule_takes()
    {
        using var w = TestWorkspace.With(On(1, 1, 5m, "QUIBBLE NORTH"));
        var first = TestWorkspace.Rule("QUIBBLE", Takeaway, -10) with { Direction = "out" };
        var second = TestWorkspace.Rule("NORTH", Fuel, -9) with { Direction = "out" };
        w.SaveRules([first]);
        var preview = RuleAnalysis.Preview(w.Input, w.Rows, [.. w.Rules, second], second.Id);
        Assert.Equal((1, 1, 0), (preview.Matches.Count, preview.Stats.Matches, preview.Stats.Applies));
    }

    [Fact]
    public void A_refund_shows_which_rule_took_it_from_another()
    {
        using var w = TestWorkspace.With(On(1, 1, 5m, "QUIBBLE NORTH"));
        AppRule[] rules = [TestWorkspace.Rule("QUIBBLE", Takeaway, -10) with { Direction = "out" }, TestWorkspace.Rule("NORTH", Fuel, -9) with { Direction = "out" }];
        w.SaveRules(rules);
        var stats = RuleAnalysis.Analyse(w.Rows, w.Tree, w.Rules, RuleKind.Category);
        Assert.Equal((1, 1), (stats[rules[0].Id].Matches, stats[rules[0].Id].Applies));
        Assert.Equal((true, rules[0].Id), (stats[rules[1].Id].NeverApplies, stats[rules[1].Id].BlockedBy));
    }

    [Fact]
    public void Questions_turned_off_stay_off_until_asked_for_again()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        Assert.True(w.IsAsked("a"));
        w.StopAsking("a");
        Assert.Equal((false, true), (w.IsAsked("a"), w.IsAsked("b")));
        w.AskAgain(["a", "b"]);
        Assert.True(w.IsAsked("a"));
    }

    [Fact]
    public void A_merchant_the_user_files_in_two_ways_is_mixed_and_one_a_rule_files_is_not()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE"), On(1, 2, -62m, "QUIBBLE"), On(2, 1, -4m, "QUIBBLE"), On(2, 2, -4.5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10)]);
        w.SetCategory(["r2"], Takeaway);
        Assert.False(Teaching.IsMixed(w.Rows, w.Row(2).Tx, Takeaway, null, new HashSet<string> { "r2" }));

        w.SetCategory(["r0"], Fuel);
        Assert.True(Teaching.IsMixed(w.Rows, w.Row(2).Tx, Takeaway, null, new HashSet<string> { "r2" }));
        // Only an amount like it then, and never one the user filed.
        Assert.Equal(["r3"], Teaching.Similar(w.Rows, w.Row(2), isMixed: true).Select(r => r.Id));
        var (_, ruleId) = w.FileAlike(Rows(w, 2, 3), Takeaway, null, forLater: false);
        Assert.Null(ruleId);
        Assert.Equal([Fuel, Fuel, Takeaway, Takeaway], Enumerable.Range(0, 4).Select(i => w.Row(i).CategoryId));
    }

    [Fact]
    public void A_rule_never_reaches_a_merchant_that_only_begins_the_same()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE 1"), On(2, 1, -5m, "QUIBBLE 2"), On(2, 1, -5m, "QUIBBLE NORTH"));
        var (_, ruleId) = w.FileAlike(Rows(w, 0, 1), Takeaway, null, forLater: true);
        Assert.Null(ruleId);
        Assert.Equal((Takeaway, Takeaway, null), (w.Row(0).CategoryId, w.Row(1).CategoryId, w.Row(2).CategoryId));
    }

    [Fact]
    public void A_merchant_written_two_ways_is_filed_all_the_same()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "card payment", "QUIBBLE"), On(2, 1, -5m, "QUIBBLE"));
        w.FileAlike(Rows(w, 0, 1), Takeaway, Tags.Private, forLater: true);
        Assert.All(w.Rows, r => Assert.Equal((Takeaway, Tags.Private), (r.CategoryId, r.Tag)));
    }

    [Fact]
    public void The_chosen_tag_wins_over_a_rule_and_over_one_on_a_row()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(2, 1, -5m, "QUIBBLE"), On(2, 2, -5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", null, -10) with { Kind = Rules.RuleKind.Tag, Tag = Tags.Private }]);
        w.SetTag(["r1"], Tags.Private);
        var usual = w.Tree.DefaultTag(Fuel)!;
        Assert.Equal(Tags.Shared, usual);
        w.FileAlike(Rows(w, 0, 1, 2), Fuel, usual, forLater: true);
        Assert.All(w.Rows, r => Assert.Equal((Fuel, usual), (r.CategoryId, r.Tag)));
        ImportLater(w, On(3, 1, -7m, "QUIBBLE"));
        Assert.All(w.Rows, r => Assert.Equal((Fuel, usual), (r.CategoryId, r.Tag)));
    }

    [Fact]
    public void Only_tagging_leaves_the_categories_to_the_rules()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "LIDL"), On(2, 1, -5m, "LIDL"));
        w.FileAlike(Rows(w, 0, 1), null, Tags.Private, forLater: true);
        Assert.All(w.Rows, r => Assert.Equal((TestWorkspace.Supermarket, Tags.Private, false), (r.CategoryId, r.Tag, r.IsUserCategory)));
    }

    [Fact]
    public void Tagging_keeps_a_category_from_past_choices()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"), On(2, 1, -5m, "QUIBBLE"), On(2, 2, -5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10)]);
        w.SetCategory(["r0", "r1"], Takeaway);
        Assert.True(w.Row(2) is { IsFromPastChoices: true } row && row.CategoryId == Takeaway);
        w.FileAlike(Rows(w, 2), null, Tags.Private, forLater: false);
        Assert.Equal((Takeaway, Tags.Private), (w.Row(2).CategoryId, w.Row(2).Tag));
    }

    [Fact]
    public void Rows_out_of_sight_that_a_rule_would_change_are_found()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m, "QUIBBLE"), On(2, 1, -60m, "QUIBBLE"), On(2, 2, -70m, "QUIBBLE"), On(2, 3, 5m, "QUIBBLE"), On(2, 4, -5m, "BOOKNOOK"));
        w.SetCategory(["r2"], Takeaway);
        var chosen = new HashSet<string> { "r0" };
        // The money back as well: a rule for the payments takes it along.
        Assert.Equal(["r1", "r3"], Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, null, chosen, w.Tree).Select(r => r.Id).Order());
        w.SetCategory(["r1", "r3"], Fuel);
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, null, chosen, w.Tree));
        Assert.NotEmpty(Teaching.Others(w.Rows, w.Row(0).Tx, null, "Other", chosen, w.Tree));
    }

    [Fact]
    public void No_rule_is_made_that_would_change_rows_that_were_not_chosen()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE"), On(2, 1, -4m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10) with { AmountMin = 50 }]);
        Assert.Equal((Fuel, null), (w.Row(0).CategoryId, w.Row(1).CategoryId));
        var (_, ruleId) = w.FileAlike(Rows(w, 1), Takeaway, null, forLater: true);
        Assert.Null(ruleId);
        Assert.Equal((Fuel, Takeaway), (w.Row(0).CategoryId, w.Row(1).CategoryId));
    }

    [Fact]
    public void A_tag_alone_goes_to_rows_of_every_category_and_leaves_the_categories()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE"), On(2, 1, -4m, "QUIBBLE"), On(2, 2, -61m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10) with { AmountMin = 50 }, TestWorkspace.Rule("QUIBBLE", Takeaway, -9)]);
        Assert.Equal([Fuel, Takeaway, Fuel], Enumerable.Range(0, 3).Select(i => w.Row(i).CategoryId));
        var tag = w.Row(0).Tag == Tags.Shared ? Tags.Private : Tags.Shared;
        w.SetTag(["r0"], tag);
        var similar = Teaching.Similar(w.Rows, w.Row(0), isMixed: false, isTagOnly: true);
        Assert.Equal(w.Rows.Count(r => r.Tag != tag), similar.Count);
        Assert.Contains(similar, r => r.Id == "r2");
        w.FileAlike([w.Row(0), .. similar], null, tag, forLater: true);
        Assert.Equal([Fuel, Takeaway, Fuel], Enumerable.Range(0, 3).Select(i => w.Row(i).CategoryId));
        Assert.All(w.Rows, r => Assert.Equal(tag, r.Tag));
    }

    [Fact]
    public void Tagging_a_whole_merchant_keeps_the_categories_past_choices_gave()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"), On(1, 3, -4.5m, "QUIBBLE"), On(1, 4, -60m, "QUIBBLE"), On(1, 5, -65m, "QUIBBLE"),
            On(1, 6, -62m, "QUIBBLE"), On(2, 1, -4.2m, "QUIBBLE"), On(2, 2, -61m, "QUIBBLE"));
        w.SetCategoryAndTag(["r0", "r1", "r2"], Takeaway, Tags.Private);
        w.SetCategoryAndTag(["r3", "r4", "r5"], Fuel, Tags.Shared);
        var before = Enumerable.Range(0, 8).Select(i => w.Row(i).CategoryId).ToList();
        Assert.Equal([Takeaway, Fuel], before.Skip(6));
        Assert.True(w.Row(6).IsFromPastChoices);
        w.FileAlike(Rows(w, 0, 1, 2, 3, 4, 5, 6, 7), null, Tags.Shared, forLater: true);
        Assert.Equal(before, Enumerable.Range(0, 8).Select(i => w.Row(i).CategoryId));
        Assert.All(w.Rows, r => Assert.Equal(Tags.Shared, r.Tag));
    }

    [Fact]
    public void A_merchant_that_goes_two_ways_gets_no_rule()
    {
        using var w = TestWorkspace.With(On(1, 1, -4m, "QUIBBLE"), On(2, 1, -60m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        var (_, ruleId) = w.FileAlike(Rows(w, 1), Fuel, null, forLater: true);
        Assert.Null(ruleId);
        Assert.Equal((Takeaway, Fuel), (w.Row(0).CategoryId, w.Row(1).CategoryId));
    }

    [Fact]
    public void Another_branch_of_a_shop_is_related_unless_the_word_means_different_things()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE NORTH"), On(1, 2, -5m, "QUIBBLE SOUTH"), On(1, 3, -5m, "BOOKNOOK"), On(1, 4, -5m, "QUIBBLE WEST"));
        w.SetCategory(["r0"], Fuel);
        Assert.Equal([("QUIBBLE SOUTH", true), ("QUIBBLE WEST", true)], Teaching.Related(w.Rows, w.Row(0)).Select(r => (r.Name, r.IsLikely)));
        w.SetCategory(["r3"], Takeaway);
        Assert.Equal([("QUIBBLE SOUTH", false)], Teaching.Related(w.Rows, w.Row(0)).Select(r => (r.Name, r.IsLikely)));
    }
}
