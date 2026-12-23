using FinanceTracker.Categorization;
using FinanceTracker.Models;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class CategorizerTests
{
    private static Transaction Categorise(IEnumerable<Rule> rules, Transaction tx)
    {
        new Categorizer(rules).Apply([tx]);
        return tx;
    }

    private static Rule R(string name, string category, params string[] any) =>
        new() { Name = name, Any = [.. any], Category = category, Subcategory = category };

    [Fact]
    public void First_matching_rule_wins()
    {
        Rule[] rules = [R("specific", "Canteen", "Staff restaurant"), R("general", "Restaurant", "restaurant")];

        var tx = Categorise(rules, Tx(-8m, "Staff restaurant lunch"));

        Assert.Equal("Canteen", tx.Category);
        Assert.Equal("specific", tx.MatchedRule);
    }

    [Fact]
    public void Swapping_the_order_changes_the_outcome()
    {
        Rule[] rules = [R("general", "Restaurant", "restaurant"), R("specific", "Canteen", "Staff restaurant")];

        Assert.Equal("Restaurant", Categorise(rules, Tx(-8m, "Staff restaurant lunch")).Category);
    }

    [Fact]
    public void No_match_falls_back_to_uncategorized()
    {
        var tx = Categorise([R("x", "Groceries", "Lidl")], Tx(-5m, "Unknown merchant"));

        Assert.Equal(Categorizer.UncategorizedCategory, tx.Category);
        Assert.Equal(Categorizer.UncategorizedSubcategory, tx.Subcategory);
        Assert.Equal("", tx.MatchedRule);
    }

    [Fact]
    public void A_rule_with_no_conditions_matches_nothing()
    {
        // Otherwise one empty rule at the top would swallow the whole file.
        var tx = Categorise([new Rule { Name = "empty", Category = "Oops" }], Tx(-5m, "anything"));

        Assert.Equal(Categorizer.UncategorizedCategory, tx.Category);
    }

    [Fact]
    public void Every_specified_condition_must_hold()
    {
        var rule = new Rule
        {
            Name = "small insurance out", Any = ["Insurance"], Direction = "out", AmountMax = 200,
            Category = "Transport", Subcategory = "Car insurance",
        };

        Assert.Equal("Transport", Categorise([rule], Tx(-150m, "Insurance")).Category);
        Assert.Equal("Uncategorized", Categorise([rule], Tx(150m, "Insurance")).Category);   // wrong direction
        Assert.Equal("Uncategorized", Categorise([rule], Tx(-250m, "Insurance")).Category);  // over amountMax
    }

    [Fact]
    public void Matching_is_case_insensitive_and_searches_counterparty_and_bank_category()
    {
        Rule[] rules = [R("groceries", "Groceries", "lidl"), R("by bank cat", "Leisure", "Entertainment")];

        Assert.Equal("Groceries", Categorise(rules, Tx(-5m, "card payment", counterparty: "LIDL EESTI")).Category);

        var tx = Tx(-5m, "Some app", bank: "Revolut", bankCategory: "Entertainment");
        Assert.Equal("Leisure", Categorise(rules, tx).Category);
    }

    // ---- The load-bearing orderings in the shipped template (config/rules.example.json). ----

    [Fact]
    public void Template_investment_rules_precede_between_own_accounts()
    {
        var tx = Categorise(ExampleRules(), Tx(-100m, "Transfer to own account for child savings"));

        Assert.Equal("Investments", tx.Category);
        Assert.Equal("Child savings", tx.Subcategory);
    }

    [Fact]
    public void Template_without_ordering_would_swallow_savings_as_transfer()
    {
        // Demonstrates why the order matters: move the generic rule to the top and
        // the saving disappears into a neutral Transfer.
        var rules = ExampleRules();
        var generic = rules.Single(r => r.Name == "Between own accounts");
        rules.Remove(generic);
        rules.Insert(0, generic);

        Assert.Equal("Transfer", Categorise(rules, Tx(-100m, "Transfer to own account for child savings")).Category);
    }

    [Theory]
    [InlineData("Lep. 0000/põhiosa/L0000", "Home loan & rent", "Home loan")]
    [InlineData("Lep. 0000/intress/L0000", "Home loan & rent", "Home loan")]
    [InlineData("AS QUIBBLE LIISING", "Transport", "Car lease")]
    [InlineData("Autolaen 0000/põhiosa/", "Transport", "Car lease")]
    public void Template_keeps_a_home_loan_and_a_car_lease_out_of_financial(string text, string category, string subcategory)
    {
        var tx = Categorise(ExampleRules(), Tx(-300m, text));

        Assert.Equal((category, subcategory), (tx.Category, tx.Subcategory));
    }

    [Fact]
    public void Template_card_repayment_stays_uncategorized_not_loan_principal()
    {
        var tx = Categorise(ExampleRules(), Tx(-300m, "Krediitkaardi leping 0000/põhiosa/"));

        Assert.Equal(Categorizer.UncategorizedCategory, tx.Category);
        Assert.Equal("Credit card repayment (assign manually)", tx.MatchedRule);
    }

    [Fact]
    public void Template_card_repayment_rule_is_what_keeps_it_off_the_loan()
    {
        var rules = ExampleRules();
        rules.RemoveAll(r => r.Name == "Credit card repayment (assign manually)");

        var tx = Categorise(rules, Tx(-300m, "Krediitkaardi leping 0000/põhiosa/"));

        Assert.Equal("Home loan & rent", tx.Category);
        Assert.Equal("Home loan", tx.Subcategory);
    }

    [Fact]
    public void Template_mobile_payment_needs_the_users_own_name()
    {
        var own = Categorise(ExampleRules(), Tx(-50m, "Mobile payment", counterparty: "YOUR FULL NAME"));
        var friend = Categorise(ExampleRules(), Tx(-50m, "Mobile payment", counterparty: "FRIEND EXAMPLE"));

        Assert.Equal(Categorizer.TransferCategory, own.Category);
        // Paying a friend must stay visible as spending, never a neutral Transfer.
        Assert.NotEqual(Categorizer.TransferCategory, friend.Category);
    }

    [Fact]
    public void Template_canteen_precedes_restaurants()
    {
        var tx = Categorise(ExampleRules(), Tx(-7m, "Staff restaurant"));

        Assert.Equal("Everyday meal", tx.Subcategory);
    }
}
