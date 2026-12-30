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
    [InlineData("AS G4S EESTI", "AS G4S EESTI")]
    [InlineData("AS G4S EESTI 123", "AS G4S EESTI")]
    [InlineData("QUIBBLE G4S 12", "QUIBBLE G4S")]
    [InlineData("AS G4S-123", "AS G4S")]
    [InlineData("QUIBBLE G4S/123", "QUIBBLE G4S")]
    [InlineData("OÜ T1/23", "OÜ T1")]
    [InlineData("OÜ T1 QUIBBLE-23", "OÜ T1 QUIBBLE")]
    [InlineData("OÜ T1 QUIBBLE", "OÜ T1 QUIBBLE")]
    [InlineData("CITYFUEL 112", "CITYFUEL")]
    [InlineData("AS CITYFUEL112", "AS CITYFUEL")]
    [InlineData("RIDE.EU/O/2411", "RIDE.EU/O")]
    [InlineData("QUIBBLE T12", "QUIBBLE T")]
    [InlineData("QUIBBLE*K2A", "QUIBBLE*K")]
    [InlineData("QUIBBLE X4F9", "QUIBBLE X")]
    [InlineData("BP 1234", "BP 1234")]
    public void A_name_is_cut_at_a_number_but_not_at_a_digit_of_its_own(string text, string stem) => Assert.Equal(stem, Merchant.Stem(text));

    [Theory]
    [InlineData("DECATHLON TALLINN 12", "Health & Beauty", "Sport")]
    [InlineData("Quibbleapteek", "Health & Beauty", "Pharmacy")]
    [InlineData("Maksu- ja Tolliamet", "Taxes", "Other taxes")]
    [InlineData("Quibble Toidukaubad OÜ", "Groceries", "Supermarket")]
    [InlineData("ZORBLE AUTOPESULA", "Transport", "Car maintenance")]
    [InlineData("Quibble jalatsikauplus", "Shopping", "Clothing")]
    [InlineData("Zorble mööblimaja", "Home", "Furniture & DIY")]
    [InlineData("QUIBBLE TAKSO 12", "Transport", "Taxi")]
    [InlineData("Zorble Taxi", "Transport", "Taxi")]
    [InlineData("Quibble Leasing AS", "Transport", "Car lease")]
    [InlineData("Zorble kodulaen", "Home loan & rent", "Home loan")]
    [InlineData("Quibble Söökla", "Eating out", "Everyday meal")]
    [InlineData("Quibble Kindlustus AS", "Financial", "Other insurance")]
    [InlineData("KÜ Quibble 12", "Utilities", "Housing association")]
    [InlineData("Zorble Korteriühistu", "Utilities", "Housing association")]
    [InlineData("QUIBBLE HOMEOWNERS' ASSOCIATION", "Utilities", "Housing association")]
    [InlineData("ZORBLE FERRIES", "Travel", "Flights & ferries")]
    [InlineData("Quibble Online Giving Foundation", "Gifts", "Charity")]
    [InlineData("ZORBLE CHARITY", "Gifts", "Charity")]
    [InlineData("Donation to Quibble", "Gifts", "Charity")]
    [InlineData("Quibble Heategevusfond", "Gifts", "Charity")]
    [InlineData("Zorble annetused", "Gifts", "Charity")]
    [InlineData("Quibble lahjoitukset", "Gifts", "Charity")]
    [InlineData("Selver ABC", "Groceries", "Supermarket")]
    [InlineData("QUIBBLE K-MARKET", "Groceries", "Supermarket")]
    [InlineData("Coop Eesti Zorble", "Groceries", "Supermarket")]
    [InlineData("R-KIOSKI ZORBLE", "Groceries", "Convenience")]
    [InlineData("CIRCLE K QUIBBLE", "Transport", "Fuel")]
    [InlineData("Zorble bensiinijaam", "Transport", "Fuel")]
    [InlineData("Quibble Tehnoülevaatus", "Transport", "Car maintenance")]
    [InlineData("ZORBLE ÜHISTRANSPORDIKAART", "Transport", "Public transport")]
    [InlineData("Quibble elektriarve", "Utilities", "Electricity")]
    [InlineData("Zorble Kaugküte", "Utilities", "Heating")]
    [InlineData("Quibble maagaas", "Utilities", "Gas")]
    [InlineData("Zorble Veevärk", "Utilities", "Water")]
    [InlineData("PRÜGIVEDU QUIBBLE", "Utilities", "Waste")]
    [InlineData("PRÜGIVEDU JÄÄTMED", "Utilities", "Waste")]
    [InlineData("Zorble Olmejäätmed", "Utilities", "Waste")]
    [InlineData("Quibble Waste Management", "Utilities", "Waste")]
    [InlineData("Zorble Plumbing", "Home", "Maintenance")]
    [InlineData("Quibble Valveteenused", "Home", "Security")]
    [InlineData("Zorble Aianduskeskus", "Home", "Garden")]
    [InlineData("Quibble Huonekalut", "Home", "Furniture & DIY")]
    [InlineData("Zorble Eelkool", "Kids", "Education")]
    [InlineData("Quibble Silmaarstid", "Health & Beauty", "Doctor")]
    [InlineData("ZORBLE NAIL SALON", "Health & Beauty", "Beauty")]
    [InlineData("SPORDIKLUBI KUUKAART", "Health & Beauty", "Sport")]
    [InlineData("Quibble MyFitness", "Health & Beauty", "Sport")]
    [InlineData("ZORBLE CAFÉ", "Eating out", "Restaurant")]
    [InlineData("Quibble Pizzeria", "Eating out", "Restaurant")]
    [InlineData("Zorble Kirjakauppa", "Leisure", "Books & games")]
    [InlineData("QUIBBLE GUESTHOUSE", "Travel", "Hotels")]
    [InlineData("Zorble autorent", "Travel", "Car rental")]
    [InlineData("HIPERDINO QUIBBLE", "Groceries", "Supermarket")]
    [InlineData("Dialprix Zorble", "Groceries", "Supermarket")]
    [InlineData("MERCADONA QUIBBLE", "Groceries", "Supermarket")]
    [InlineData("K-Ruoka", "Groceries", "Supermarket")]
    [InlineData("Repsol Quibble 12", "Transport", "Fuel")]
    [InlineData("ZORBLE GAS STATION", "Transport", "Fuel")]
    [InlineData("PARKNER", "Transport", "Parking")]
    [InlineData("Quibble Optika", "Health & Beauty", "Doctor")]
    [InlineData("Zorble Gelato", "Eating out", "Restaurant")]
    [InlineData("HELADERÍA QUIBBLE", "Eating out", "Restaurant")]
    [InlineData("Heladeria Zorble", "Eating out", "Restaurant")]
    [InlineData("Tiketti", "Leisure", "Events & tickets")]
    [InlineData("EVENTIM.DE", "Leisure", "Events & tickets")]
    [InlineData("GetYourGuide", "Travel", "Activities")]
    [InlineData("LORO PARQUE", "Travel", "Activities")]
    public void A_known_chain_or_word_is_suggested_without_the_model(string name, string category, string subcategory)
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, name));
        Assert.Equal(CategoryTree.SeedId("Spending", category, subcategory), PlainWords.Suggest(w.Row(0).Tx, w.Tree)?.CategoryId);
        Assert.Null(PlainWords.Suggest(On(1, 2, 5m, name), w.Tree));
    }

    [Theory]
    [InlineData("MTÜ Quibble Haldus")]
    [InlineData("Zorble Tarbijate Ühistu")]
    [InlineData("Quibble Charity Shop")]
    [InlineData("Quibble Charity-Shop")]
    [InlineData("Quibble Charity  Shop")]
    [InlineData("Zorble Foundation")]
    [InlineData("The Giving Zorble")]
    public void A_word_that_many_kinds_of_companies_have_files_nothing(string name)
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, name));
        Assert.Null(w.Row(0).CategoryId);
        Assert.False(Merchant.IsPerson(w.Row(0).Tx));
    }

    // Asked directly, as some of the built-in rules know these.
    [Theory]
    [InlineData("QUIBBLE ABC")]
    [InlineData("Joe's Market")]
    [InlineData("Coop Pank")]
    [InlineData("Coop Kindlustusmaakler")]
    [InlineData("Alexela")]
    [InlineData("Olerex Energia")]
    [InlineData("Repsol Comercializadora de Electricidad y Gas")]
    [InlineData("REPSOL BUTANO")]
    [InlineData("Quibble Elekter OÜ")]
    [InlineData("Quibble Water Park")]
    [InlineData("Zorble Loomakliinik")]
    [InlineData("Quibble Telefonide Remont")]
    [InlineData("Zero Waste Zorble")]
    [InlineData("Quibble jäätis")]
    [InlineData("Zorble Grill")]
    [InlineData("Quibble Pizza")]
    [InlineData("Zorble Huvikool")]
    [InlineData("Quibble Line")]
    public void A_word_that_can_mean_something_else_suggests_nothing(string name)
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, name));
        Assert.Null(PlainWords.Suggest(w.Row(0).Tx, w.Tree));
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
    private static LedgerRow Later(Workspace w, int i = 0) => w.Rows.Single(r => r.Id == $"later{i}");

    private const string Friend = "Friend Example", FriendIban = "EE000000000000000007";

    private static Transaction ToFriend(int month, int day, decimal amount, string text, string name = Friend, string iban = FriendIban) => new()
    {
        Date = new(2026, month, day), Bank = "SEB", Account = "Account A", Description = text, Counterparty = name, CounterpartyIban = iban, Amount = amount, Currency = "EUR",
    };

    [Fact]
    public void One_choice_files_what_comes_later_without_a_rule_or_a_question()
    {
        using var w = TestWorkspace.With(On(1, 5, -5m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        Assert.DoesNotContain(w.Rules, r => r.Learned);
        // One before it is only suggested, until the list is accepted.
        Assert.Equal((Takeaway, true), (w.Row(1).CategoryId, w.Row(1).NeedsReview));
        ImportLater(w, On(2, 1, -80m, "QUIBBLE"), On(2, 2, 5m, "QUIBBLE"), On(2, 3, -5m, "ZORBLE"));
        Assert.Equal((Takeaway, RowSource.Learned, false), (Later(w).CategoryId, Later(w).Source, Later(w).NeedsReview));
        // Money back goes where the shop's payments go.
        Assert.Equal((Takeaway, false), (Later(w, 1).CategoryId, Later(w, 1).NeedsReview));
        Assert.Null(Later(w, 2).CategoryId);
    }

    [Fact]
    public void The_most_frequent_category_is_suggested_and_waits_for_the_list_to_be_accepted()
    {
        using var w = TestWorkspace.With(On(1, 1, -20m, "QUIBBLE"), On(1, 2, -30m, "QUIBBLE"), On(1, 3, -25m, "QUIBBLE"));
        w.SetCategory(["r0", "r1"], Takeaway);
        w.SetCategory(["r2"], Fuel);
        ImportLater(w, On(2, 1, -26m, "QUIBBLE"));
        Assert.Equal((Takeaway, true), (Later(w).CategoryId, Later(w).NeedsReview));
        w.AcceptReview(["later0"]);
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void What_was_accepted_stays_when_an_earlier_choice_is_changed()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"), On(1, 3, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.AcceptReview(["r1"]);
        w.SetCategory(["r0"], Fuel);
        Assert.Equal(Takeaway, w.Row(1).CategoryId);
        // Between the two it can't be told any more.
        Assert.True(w.Row(2).NeedsReview);
    }

    [Fact]
    public void A_month_that_is_done_stays_as_it_was_when_an_earlier_choice_is_changed()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 9, -6m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        // Still in review, so it follows when the user changes their mind.
        Assert.Contains("r1", w.InReview);
        w.SetCategory(["r0"], Fuel);
        Assert.Equal(Fuel, w.Row(1).CategoryId);
        w.AcceptReview(["r0", "r1"]);
        // This one was filed as it came in and never waited for anybody.
        ImportLater(w, On(2, 1, -7m, "QUIBBLE"));
        Assert.Equal((Fuel, false), (Later(w).CategoryId, Later(w).NeedsReview));
        var undo = w.SetCategory(["r0", "r1"], Takeaway);
        Assert.Equal((Fuel, false), (Later(w).CategoryId, Later(w).NeedsReview));
        w.Undo(undo);
        Assert.Equal((Fuel, RowSource.Learned), (Later(w).CategoryId, Later(w).Source));
    }

    [Fact]
    public void An_accepted_row_goes_on_having_the_tag_of_its_category()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        w.AcceptReview(["r1"]);
        var usual = w.Row(1).Tag;
        var (_, id) = w.AddNode(w.Tree.Find(Fuel)!.ParentId!, "Own fuel");
        w.SetDefaultTag(id, usual == Tags.Private ? Tags.Shared : Tags.Private);
        w.SetCategory(["r1"], id);
        Assert.NotEqual(usual, w.Row(1).Tag);
    }

    [Fact]
    public void The_tag_comes_from_the_category_and_another_one_is_about_the_row_alone()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        var usual = w.Tree.DefaultTag(Fuel);
        var other = usual == Tags.Private ? Tags.Shared : Tags.Private;
        w.SetTag(["r0"], other);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"), On(3, 1, -9m, "QUIBBLE"));
        Assert.Equal((Fuel, other), (w.Row(0).CategoryId, w.Row(0).Tag));
        Assert.All([Later(w), Later(w, 1)], r => Assert.Equal((Fuel, usual, false), (r.CategoryId, r.Tag, r.NeedsReview)));
        // For good it takes a category with that tag.
        var (_, id) = w.AddNode(w.Tree.Find(Fuel)!.ParentId!, "Own fuel");
        w.SetDefaultTag(id, other);
        w.SetCategory(["r0", "later0"], id);
        ImportLater(w, On(4, 1, -9m, "QUIBBLE"));
        Assert.Equal((id, other), (Later(w).CategoryId, Later(w).Tag));
    }

    [Fact]
    public void One_choice_for_a_transfer_or_an_investment_is_only_offered_for_later_ones()
    {
        using var w = TestWorkspace.With(On(1, 1, -9m, "ZORBLE"), On(1, 3, -9m, "VOLTA"));
        w.SetCategory(["r0"], CategoryTree.OwnAccounts);
        w.SetCategory(["r1"], CategoryTree.Securities);
        ImportLater(w, On(2, 1, -9m, "ZORBLE"), On(2, 3, -9m, "VOLTA"));
        Assert.All([Later(w), Later(w, 1)], r => Assert.Equal((null, true, 1), (r.CategoryId, r.NeedsReview, r.PastChoices.Count)));
    }

    [Fact]
    public void One_insurer_for_the_car_and_the_home_is_told_apart_by_the_amount()
    {
        var car = CategoryTree.SeedId("Spending", "Transport", "Car insurance");
        var home = CategoryTree.SeedId("Spending", "Home", "Home insurance");
        using var w = TestWorkspace.With(On(1, 6, -31.62m, "QUIBBLE"), On(1, 14, -21.89m, "Quibble"), On(1, 22, -28.91m, "Quibble"));
        foreach (var (id, category) in new[] { ("r0", car), ("r1", home), ("r2", home) })
            w.SetCategory([id], category);
        ImportLater(w, On(2, 6, -31.62m, "QUIBBLE"), On(2, 14, -21.89m, "Quibble"), On(2, 22, -28.91m, "Quibble"), On(2, 25, -30.10m, "Quibble"));
        Assert.Equal([(car, false), (home, false), (home, false)], Enumerable.Range(0, 3).Select(i => (Later(w, i).CategoryId!, Later(w, i).NeedsReview)));
        Assert.True(Later(w, 3).NeedsReview);
    }

    [Fact]
    public void The_same_amount_filed_two_ways_waits()
    {
        using var w = TestWorkspace.With(On(1, 1, -31m, "QUIBBLE"), On(1, 5, -7m, "QUIBBLE"), On(2, 1, -31m, "QUIBBLE"));
        w.SetCategory(["r1"], Takeaway);
        w.SetCategory(["r0"], Fuel);
        Assert.Equal((Fuel, false), (w.Row(2).CategoryId, w.Row(2).NeedsReview));
        w.SetCategory(["r2"], Takeaway);
        ImportLater(w, On(3, 1, -31m, "QUIBBLE"));
        Assert.True(Later(w).NeedsReview);
    }

    [Theory]
    [InlineData(Friend, true)]
    [InlineData("Quibble Zorble-Wimble", true)]
    [InlineData("Quibble Zorble OÜ", false)]
    [InlineData("AS Quibble Zorble", false)]
    [InlineData("QUIBBLE", false)]
    [InlineData("Quibble 24 Zorble", false)]
    public void A_person_is_told_from_a_company(string name, bool isPerson)
    {
        Assert.Equal(isPerson, Merchant.IsPerson(ToFriend(1, 1, -5m, "Lunch", name)));
        // By card it is a shop.
        Assert.False(Merchant.IsPerson(ToFriend(1, 1, -5m, "Lunch", name, "")));
    }

    [Fact]
    public void What_a_person_is_paid_for_goes_by_the_description_too()
    {
        using var w = TestWorkspace.With(ToFriend(1, 1, -5m, "Lunch 1"), ToFriend(1, 2, -40m, "Fuel share"), ToFriend(1, 3, -9m, "Mobile payment"));
        w.SetCategory(["r0"], Takeaway);
        Assert.Null(w.Row(1).CategoryId);
        w.SetCategory(["r1"], Fuel);
        w.SetCategory(["r2"], Fuel);
        ImportLater(w, ToFriend(2, 1, -40m, "Lunch 2"), ToFriend(2, 2, -5m, "Fuel share"), ToFriend(2, 3, -5m, "Something else"), ToFriend(2, 4, -9m, "Mobile payment"), ToFriend(2, 5, 5m, "Lunch"));
        Assert.Equal([Takeaway, Fuel, null, Fuel, null], Enumerable.Range(0, 5).Select(i => Later(w, i).CategoryId));
        // Those words are on any payment, so that one is a guess.
        Assert.Equal([false, false, true, true, true], Enumerable.Range(0, 5).Select(i => Later(w, i).NeedsReview));
        // No rule by the name either, also not for all of it at once.
        Assert.False(w.WouldTeach([w.Row(0)], Takeaway));
        Assert.Null(w.FileAlike(w.Rows.Where(r => r.Tx.Amount < 0).ToList(), Takeaway, null, forLater: true).RuleId);
    }

    [Fact]
    public void A_tag_alone_says_nothing_about_the_category_until_the_row_is_accepted()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE"), On(1, 5, -4m, "ZORBLE"), On(1, 9, -4m, "ZORBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10) with { AmountMin = 50 }]);
        w.SetTag(["r0"], Tags.Private);
        w.SetCategory(["r2"], Takeaway);
        // Only suggested, as it is the earlier one.
        w.KeepInReview(["r1"]);
        w.SetTag(["r1"], Tags.Private);
        w.SetCategory(["r2"], Fuel);
        Assert.Equal((Takeaway, true), (w.Row(1).CategoryId, w.Row(1).IsKept));
        ImportLater(w, On(2, 1, -4m, "QUIBBLE"), On(2, 2, -4m, "ZORBLE"));
        Assert.Null(Later(w).CategoryId);
        Assert.Equal((Fuel, false), (Later(w, 1).CategoryId, Later(w, 1).NeedsReview));
        w.AcceptReview(["r1"]);
        Assert.False(w.Row(1).IsKept);
        Assert.Equal((Takeaway, Tags.Private), (w.Row(1).CategoryId, w.Row(1).Tag));
    }

    [Fact]
    public void What_was_kept_as_it_was_teaches_nothing()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(2, 1, -7m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal((Fuel, RowSource.Learned, false), (Later(w).CategoryId, Later(w).Source, Later(w).NeedsReview));
        TestWorkspace.Add(w, On(3, 1, -7m, "QUIBBLE").WithId("march"));
        var march = w.Rows.Single(r => r.Tx.Date.Month == 3);
        Assert.Equal((Takeaway, false), (march.CategoryId, march.NeedsReview));
    }

    [Fact]
    public void Cash_or_a_payment_left_out_changes_no_month_that_is_done()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(3, 1, -7m, "QUIBBLE"));
        var undo = w.AddByHand(new("cash", new(2026, 2, 1), "QUIBBLE", -7m, "EUR"), Takeaway);
        Assert.Equal((Fuel, false), (Later(w).CategoryId, Later(w).NeedsReview));
        w.Undo(undo);
        Assert.Equal(RowSource.Learned, Later(w).Source);
        w.SetLeftOut(["r0"], true);
        Assert.Equal((Fuel, false), (Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void Paying_back_or_the_same_amount_in_cash_changes_no_month_that_is_done()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -60m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.SetCategory(["r1"], Fuel);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        // Twice in a month is no amount that comes once a month.
        w.AddByHand(new("cash", new(2026, 2, 9), "QUIBBLE", -5m, "EUR"));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        var undo = w.SetPayingBack(["r0"], true);
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        Assert.Equal(UndoResult.All, w.Undo(undo));
        Assert.False(w.Row(0).IsPayingBack);
    }

    [Fact]
    public void The_users_own_choice_a_newer_rule_and_a_merged_category_all_count_for_a_row_kept_as_it_was()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(2, 1, -7m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal(Fuel, Later(w).CategoryId);
        var undo = w.SetCategory([Later(w).Id], Takeaway);
        Assert.Equal(Takeaway, Later(w).CategoryId);
        w.Undo(undo);
        Assert.Equal(Fuel, Later(w).CategoryId);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -10)]);
        Assert.Equal(Takeaway, Later(w).CategoryId);
    }

    [Fact]
    public void Another_tag_is_no_newer_word_on_the_category_than_a_rule()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -10)]);
        var decided = w.Row(0).DecidedAt;
        w.SetTag(["r0"], Tags.Private);
        Assert.Equal((Fuel, Tags.Private, decided, false), (w.Row(0).CategoryId, w.Row(0).Tag, w.Row(0).DecidedAt, w.Row(0).IsKept));
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void What_a_rule_filed_is_accepted_too_and_still_follows_the_rule()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10)]);
        w.KeepInReview(["r0"]);
        w.AcceptReview(["r0"]);
        Assert.Equal((Fuel, RowSource.Rule, false, false), (w.Row(0).CategoryId, w.Row(0).Source, w.Row(0).IsUserCategory, w.Row(0).NeedsReview));
        w.SaveRules([w.Rules.Single(r => r.CategoryId == Fuel && r.Conditions.Any(c => c.Values.Contains("QUIBBLE"))) with { CategoryId = Takeaway }]);
        Assert.Equal(Takeaway, w.Row(0).CategoryId);
        // Without the rule nothing says what it is any more.
        w.DeleteRule(w.Rules.Single(r => r.Conditions.Any(c => c.Values.Contains("QUIBBLE"))).Id);
        Assert.Equal((null, true), (w.Row(0).CategoryId, w.Row(0).NeedsReview));
    }

    [Fact]
    public void What_was_accepted_goes_by_the_rule_that_covers_it_now()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE SHOP"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE SHOP", Fuel, -10), TestWorkspace.Rule("QUIBBLE", Takeaway, -9)]);
        w.KeepInReview(["r0"]);
        w.AcceptReview(["r0"]);
        Assert.Equal(Fuel, w.Row(0).CategoryId);
        w.DeleteRule(w.Row(0).RuleId);
        Assert.Equal((Takeaway, RowSource.Rule), (w.Row(0).CategoryId, w.Row(0).Source));
    }

    [Fact]
    public void Deleting_the_category_a_rule_had_once_changes_nothing_about_what_was_accepted()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 4).Select(d => On(1, d, -5m, "QUIBBLE")), On(2, 1, -5m, "QUIBBLE")]);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10)]);
        w.KeepInReview(["r4"]);
        w.AcceptReview(["r4"]);
        w.SaveRules([w.Rules.Single(r => r.Id == w.Row(4).RuleId) with { CategoryId = Takeaway }]);
        w.DeleteNode(Fuel, null, keepRules: false);
        w.SetCategory(["r0", "r1", "r2", "r3"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        Assert.Equal((Takeaway, false), (w.Row(4).CategoryId, w.Row(4).NeedsReview));
    }

    [Fact]
    public void Without_its_rule_an_accepted_row_is_asked_about_and_not_refiled_by_other_choices()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(2, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10)]);
        w.KeepInReview(["r1"]);
        w.AcceptReview(["r1"]);
        Assert.Equal((Fuel, false), (w.Row(1).CategoryId, w.Row(1).NeedsReview));
        w.DeleteRule(w.Row(1).RuleId);
        Assert.True(w.Row(1).NeedsReview);
    }

    [Fact]
    public void A_tag_does_not_forget_that_a_rule_was_accepted_and_the_own_name_files_nothing_in_its_place()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(2, 1, -5m, "QUIBBLE"), On(2, 2, -7m, "Transfer", "Your Name"));
        w.SetCategory(["r0"], Takeaway);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE, Your Name", Fuel, -10)]);
        w.KeepInReview(["r1", "r2"]);
        w.AcceptReview(["r1", "r2"]);
        w.SetTag(["r1"], Tags.Private);
        w.OwnNames = ["Your Name"];
        Assert.Equal((Fuel, Fuel), (w.Row(1).CategoryId, w.Row(2).CategoryId));
        w.TrimRules([], [w.Row(1).RuleId]);
        Assert.Equal((true, true, false), (w.Row(1).NeedsReview, w.Row(2).NeedsReview, w.Row(2).IsTransfer));
    }

    [Fact]
    public void A_new_own_name_leaves_finished_rows_as_they_were()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "Lunch", "Zorble Quibble"));
        w.SetCategory(["r0"], Takeaway);
        ImportLater(w, On(2, 1, -5m, "Dinner", "Zorble Quibble"));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        w.OwnNames = ["Zorble Quibble"];
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void A_rule_that_takes_over_the_choice_leaves_what_was_filed_by_it()
    {
        using var w = TestWorkspace.With(On(1, 1, -60m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        Assert.Equal((Fuel, false), (Later(w).CategoryId, Later(w).NeedsReview));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -9) with { AmountMin = 50 }]);
        Assert.Equal((Fuel, false), (Later(w).CategoryId, Later(w).NeedsReview));
        // One that is about the row itself does say what it is.
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -10)]);
        Assert.Equal(Takeaway, Later(w).CategoryId);
    }

    [Fact]
    public void What_was_kept_goes_along_when_the_user_moves_its_category_to_investments()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal(Fuel, Later(w).CategoryId);
        w.DeleteNode(Fuel, CategoryTree.Securities, keepRules: false);
        Assert.Equal((CategoryTree.Securities, false), (Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void An_import_leaves_what_was_filed_as_it_was_and_undo_takes_back_both()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -60m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.SetCategory(["r1"], Fuel);
        ImportLater(w, On(2, 1, -5m, "QUIBBLE"));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        var undo = w.AddImport(new("more", "more.csv", "SEB", "", "2026-03-01", "2026-03-31", 2, 2, 0, []), [On(3, 1, -5m, "QUIBBLE").WithId("m0"), On(3, 2, -5m, "QUIBBLE").WithId("m1")]);
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        Assert.Equal(UndoResult.All, w.Undo(undo));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        w.SetCategory(["r0"], Fuel);
        Assert.Equal(3, w.Rows.Count);
    }

    [Fact]
    public void What_a_rule_filed_and_was_accepted_stands_against_later_choices()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 4).Select(d => On(1, d, -5m, "QUIBBLE")), On(2, 1, -5m, "QUIBBLE"), On(2, 2, -5m, "QUIBBLE")]);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fuel, -10)]);
        w.KeepInReview(["r4"]);
        w.AcceptReview(["r4"]);
        w.SetCategory(["r0", "r1", "r2", "r3"], Takeaway);
        Assert.Equal((Takeaway, Fuel), (w.Row(5).CategoryId, w.Row(4).CategoryId));
        Assert.False(w.Row(4).NeedsReview);
    }

    [Fact]
    public void A_decision_and_what_it_keeps_are_one_step_and_undo_shows_nothing_in_between()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(2, 1, -7m, "QUIBBLE"));
        var seen = new List<(string?, bool)>();
        w.Changed += (_, _) => seen.Add((Later(w).CategoryId, Later(w).NeedsReview));
        var undo = w.SetCategory(["r0"], Takeaway);
        w.Undo(undo);
        Assert.Equal([(Fuel, false), (Fuel, false)], seen);
        Assert.DoesNotContain(Later(w).Id, w.InReview);
    }

    [Fact]
    public void A_payment_kept_in_spending_does_not_become_a_transfer_by_the_users_name()
    {
        const string me = "Your Name";
        using var w = TestWorkspace.With(On(1, 1, -67m, "Pocket money", me));
        w.OwnNames = [me];
        w.SetCategory(["r0"], Takeaway);
        ImportLater(w, On(2, 1, -40m, "Pocket money", me));
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).NeedsReview));
        w.SetLeftOut(["r0"], true);
        Assert.Equal((Takeaway, false), (Later(w).CategoryId, Later(w).IsTransfer));
    }

    [Fact]
    public void Rows_filed_with_a_tag_follow_the_rule_that_was_made_of_them()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 5, -7m, "QUIBBLE"));
        var (_, ruleId) = w.FileAlike(w.Rows.ToList(), Fuel, Tags.Private, forLater: true);
        Assert.All(w.Rows, r => Assert.Equal((Fuel, Tags.Private, false), (r.CategoryId, r.Tag, r.IsUserCategory)));
        w.SaveRules([w.Rules.Single(r => r.Id == ruleId) with { CategoryId = Takeaway }]);
        Assert.All(w.Rows, r => Assert.Equal((Takeaway, Tags.Private), (r.CategoryId, r.Tag)));
    }

    [Fact]
    public void A_kept_row_whose_category_is_deleted_waits_for_review()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"));
        w.SetCategory(["r0"], Fuel);
        ImportLater(w, On(2, 1, -7m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.DeleteNode(Fuel, null, keepRules: false);
        Assert.Equal((null, true), (Later(w).CategoryId, Later(w).NeedsReview));
    }

    [Fact]
    public void The_same_amount_goes_by_no_earlier_month_when_it_went_elsewhere_this_month()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -60m, "QUIBBLE"), On(2, 1, -5m, "QUIBBLE"), On(2, 3, 5m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        w.SetCategory(["r1"], Fuel);
        w.SetCategory(["r2"], Fuel);
        Assert.True(w.Row(3).NeedsReview);
    }

    [Fact]
    public void Words_after_a_number_say_what_it_was_for()
    {
        using var w = TestWorkspace.With(ToFriend(1, 1, -5m, "Invoice 1 for food"), ToFriend(2, 1, -7m, "Invoice 2 for fuel"), ToFriend(1, 2, -5m, "Lunch 1"), ToFriend(2, 2, -7m, "Lunch 2"));
        w.SetCategory(["r0"], Takeaway);
        w.SetCategory(["r2"], Takeaway);
        Assert.Equal([null, Takeaway], Rows(w, 1, 3).Select(r => r.CategoryId));
    }

    [Fact]
    public void Rows_that_change_are_in_review_before_anybody_hears_of_it_and_undo_takes_them_out()
    {
        const string me = "Your Name";
        using var w = TestWorkspace.With(On(1, 1, -67m, "Pocket money", me), On(1, 5, -40m, "Pocket money", me));
        w.OwnNames = [me];
        var isThere = false;
        w.Changed += (_, _) => isThere = w.InReview.Contains("r1");
        var undo = w.SetCategory(["r0"], Takeaway);
        Assert.True(isThere);
        w.Undo(undo);
        Assert.False(isThere);
    }

    [Fact]
    public void Of_the_same_day_only_what_came_later_is_filed()
    {
        static Transaction At(int hour) => new() { Date = new(2026, 1, 5), BookedAt = new DateTime(2026, 1, 5, hour, 0, 0), Bank = "Revolut", Account = "Personal Account (EUR)", Description = "QUIBBLE", Amount = -5m - hour };
        using var w = TestWorkspace.With(At(9), At(12), At(18));
        w.SetCategory(["r1"], Takeaway);
        Assert.Equal([true, false], Rows(w, 0, 2).Select(r => r.NeedsReview));
        Assert.All(w.Rows, r => Assert.Equal(Takeaway, r.CategoryId));
    }

    [Fact]
    public void A_refund_goes_by_the_payments_also_where_other_money_came_in_and_not_by_an_amount_that_repeats()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -5m, "QUIBBLE"), On(1, 3, -60m, "QUIBBLE"), On(2, 1, 5m, "QUIBBLE"), On(2, 2, 5m, "QUIBBLE"));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal(Takeaway, w.Row(3).CategoryId);
        w.SetCategory(["r2"], Fuel);
        // Two at five euros in a month is no price that comes once a month.
        Assert.True(w.Row(3).NeedsReview);
    }

    [Theory]
    [InlineData(Friend, Friend, FriendIban)]
    [InlineData("To " + Friend, "", "")]
    [InlineData("Sent money to " + Friend, Friend, FriendIban)]
    [InlineData("Paid to " + Friend, Friend, FriendIban)]
    [InlineData("Transfer", Friend, FriendIban)]
    public void Without_a_word_on_what_it_was_for_a_payment_to_a_person_is_only_suggested(string text, string name, string iban)
    {
        using var w = TestWorkspace.With(ToFriend(1, 1, -5m, text, name, iban), ToFriend(2, 1, -7m, text, name, iban));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal((Takeaway, true), (w.Row(1).CategoryId, w.Row(1).NeedsReview));
        Assert.False(w.WouldTeach(w.Rows.ToList(), Takeaway));
    }

    [Fact]
    public void One_statement_that_shows_a_person_is_enough_for_all_and_Wise_does_without_a_number()
    {
        using var w = TestWorkspace.With(ToFriend(1, 1, -5m, "Lunch", iban: ""), ToFriend(1, 2, -40m, "Fuel share"));
        Assert.False(w.WouldTeach(w.Rows.ToList(), Takeaway));
        w.SetCategory(["r0"], Takeaway);
        Assert.Null(w.Row(1).CategoryId);
        var wise = new FinanceTracker.Parsing.WiseCsvParser().Read(Directory.GetFiles(Path.GetDirectoryName(TestData.Fixture("wise"))!, "wise*.csv").Order().First()).Transactions;
        Assert.True(Merchant.IsPerson(wise.Single(t => t.Description == "Lunch")));
        Assert.DoesNotContain(wise, t => t.Counterparty == "Example Books" && Merchant.IsPerson(t));
    }

    [Fact]
    public void Filing_one_payment_to_the_users_name_leaves_the_others_transfers()
    {
        const string me = "Your Name";
        using var w = TestWorkspace.With(On(1, 1, -67m, "Pocket money", me), On(1, 5, -40m, "Pocket money", me), On(1, 6, -90m, "Own things", me), On(1, 7, -12m, "Quibble", "Zorble"));
        w.OwnNames = [me];
        Assert.All(Rows(w, 0, 1, 2), r => Assert.Equal(CategoryTree.OwnAccounts, r.CategoryId));
        Assert.Equal([true, false], Rows(w, 0, 3).Select(w.GoesByText));
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal([Takeaway, Takeaway, CategoryTree.OwnAccounts], Rows(w, 0, 1, 2).Select(r => r.CategoryId));
        // An investment is never settled by an earlier choice, and no transfer any more either.
        w.SetCategory(["r0"], CategoryTree.Securities);
        Assert.Equal((null, true, CategoryTree.OwnAccounts), (w.Row(1).CategoryId, w.Row(1).NeedsReview, w.Row(2).CategoryId));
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
        w.SetCategory(["r0"], Takeaway);
        Assert.Equal([Takeaway, Fuel], Rows(w, 1, 2).Select(r => r.CategoryId));
        w.SetCategory(["r3"], Takeaway);
        w.SetCategory(["r4"], Fuel);
        Assert.All(Rows(w, 5, 6), r => Assert.True(r.NeedsReview));
        // What is filed later says nothing about an earlier one.
        using var late = TestWorkspace.With(On(1, 1, -30m, "QUIBBLE"), On(2, 1, -30m, "QUIBBLE"), On(3, 1, -20m, "QUIBBLE"), On(4, 1, -30m, "QUIBBLE"));
        late.SetCategory(["r0"], Fuel);
        late.SetCategory(["r2"], Takeaway);
        Assert.All(Rows(late, 1, 3), r => Assert.Equal((Fuel, false), (r.CategoryId, r.NeedsReview)));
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
        var (undo, ruleId) = w.FileAlike(w.Rows.ToList(), Takeaway, Tags.Private, forLater: true);
        Assert.NotNull(ruleId);
        ImportLater(w, On(3, 1, -7m, "QUIBBLE 3"));
        Assert.All(Rows(w, 0, 1), r => Assert.Equal((Takeaway, Tags.Private, false), (r.CategoryId, r.Tag, r.NeedsReview)));
        // The tag was for those, and later ones have the one of their category.
        Assert.Equal((Takeaway, w.Tree.DefaultTag(Takeaway), false), (Later(w).CategoryId, Later(w).Tag, Later(w).NeedsReview));
        // Money back from the same shop goes there too.
        Assert.Equal((Takeaway, Tags.Private), (w.Row(2).CategoryId, w.Row(2).Tag));

        w.Undo(undo);
        Assert.DoesNotContain(w.Rules, r => r.Id == ruleId);
        // The first one was filed before that, and what came later goes by it.
        Assert.Equal((Takeaway, RowSource.Learned), (w.Row(1).CategoryId, w.Row(1).Source));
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
        List<string?> Categories() => [.. w.Rows.OrderBy(r => r.Id).Select(r => r.CategoryId)];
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
        Assert.False(w.WouldTeach(Rows(w, 0, 1), Takeaway));
        Assert.Null(w.FileAlike(Rows(w, 0, 1), Takeaway, null, forLater: true).RuleId);
        Assert.Null(w.Row(2).CategoryId);
    }

    [Fact]
    public void Money_back_in_another_month_counts_as_one_more_row_that_changes()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(1, 2, -6m, "QUIBBLE"), On(2, 1, 5m, "QUIBBLE"));
        var chosen = new HashSet<string> { "r0", "r1" };
        Assert.Equal(["r2"], Teaching.Others(w.Rows, w.Row(0).Tx, Takeaway, chosen, w.Tree).Select(r => r.Id));
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, CategoryTree.OwnAccounts, chosen, w.Tree));
        Assert.False(w.WouldTeach(Rows(w, 0, 1), Takeaway));
        Assert.True(w.WouldTeach(Rows(w, 0, 1, 2), Takeaway));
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
    public void A_refund_filed_by_the_old_rule_counts_among_what_a_new_one_changes()
    {
        using var w = TestWorkspace.With(On(1, 1, -5m, "QUIBBLE"), On(2, 1, 5m, "QUIBBLE"));
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", Takeaway, -10) with { Direction = "out" }]);
        Assert.Equal((Takeaway, true), (w.Row(1).CategoryId, w.Row(1).IsRefundByRule));
        Assert.Equal(["r1"], Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, new HashSet<string> { "r0" }, w.Tree).Select(r => r.Id));

        // One that a rule of its own files is left to that.
        w.SaveRules([TestWorkspace.Rule("QUIBBLE", CategoryTree.SeedId("Income", "Income", "Tax refund"), -20) with { Direction = "in" }]);
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, new HashSet<string> { "r0" }, w.Tree));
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
        Assert.False(Teaching.IsMixed(w.Rows, w.Row(2).Tx, Takeaway, new HashSet<string> { "r2" }));

        w.SetCategory(["r0"], Fuel);
        Assert.True(Teaching.IsMixed(w.Rows, w.Row(2).Tx, Takeaway, new HashSet<string> { "r2" }));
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
        // The rule the user wrote is still there for later ones.
        ImportLater(w, On(3, 1, -7m, "QUIBBLE"));
        Assert.Equal((Fuel, Tags.Private), (Later(w).CategoryId, Later(w).Tag));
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
        Assert.Equal(["r1", "r3"], Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, chosen, w.Tree).Select(r => r.Id).Order());
        w.SetCategory(["r1", "r3"], Fuel);
        Assert.Empty(Teaching.Others(w.Rows, w.Row(0).Tx, Fuel, chosen, w.Tree));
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
        w.FileAlike(w.Rows.ToList(), null, tag, forLater: true);
        Assert.Equal([Fuel, Takeaway, Fuel], Enumerable.Range(0, 3).Select(i => w.Row(i).CategoryId));
        Assert.All(w.Rows, r => Assert.Equal(tag, r.Tag));
        // It is about those rows, and later ones have the tag of their category.
        Assert.DoesNotContain(w.Rules, r => r.Kind == RuleKind.Tag);
        ImportLater(w, On(3, 1, -5m, "QUIBBLE"));
        Assert.Equal((Takeaway, w.Tree.DefaultTag(Takeaway)), (Later(w).CategoryId, Later(w).Tag));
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
}
