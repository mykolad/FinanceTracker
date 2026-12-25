using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

public class InvestingAccountTests
{
    private const string Main = "EE000000000000000001", Invest = "EE000000000000000002", Robot = "EE000000000000000003", Child = "EE000000000000000004";
    private static readonly string Savings = CategoryTree.SeedId("Investments", "Investments", "Child savings");
    private static readonly string Fees = TestWorkspace.Supermarket;

    private static Transaction Row(decimal amount, string account, string iban, string to, string text, int day, string name = "Your Name") => new()
    {
        Date = new(2026, 1, day), Bank = "QUIBBLE", Account = account, AccountIban = iban, CounterpartyIban = to, Description = text, Counterparty = name, Amount = amount, Currency = "EUR",
    };

    // 102 goes in, of which 100 is invested by way of a third account and the rest is the fee.
    private static readonly Transaction[] MainRows = [Row(-102, "Main", Main, Invest, "Monthly", 1), Row(-60, "Main", Main, Child, "For the child", 3), Row(-9, "Main", Main, "", "ZORBLE", 4, "ZORBLE")];
    private static readonly Transaction[] InvestRows = [Row(102, "Invest", Invest, Main, "Monthly", 1), Row(-1.64m, "Invest", Invest, Robot, "Fee", 1), Row(-100, "Invest", Invest, Robot, "Regular", 2)];
    private static readonly Transaction[] RobotRows = [Row(1.64m, "Robot", Robot, Invest, "Fee", 1), Row(-1.64m, "Robot", Robot, "", "Fee", 2, ""), Row(100, "Robot", Robot, Invest, "Regular", 2),
        Row(-60, "Robot", Robot, "", "ABC/1/60/Buy", 5, ""), Row(-38, "Robot", Robot, "", "XYZ/2/19/Buy", 5, ""), Row(3, "Robot", Robot, "", "Dividend", 6, "")];

    private static readonly Dictionary<string, string?> All = new() { [Invest] = CategoryTree.Securities, [Robot] = CategoryTree.Securities, [Child] = Savings };

    private static decimal Sum(Workspace w, string section) => w.Rows.SelectMany(r => r.Parts).Where(p => p.SectionId == section).Sum(p => p.Amount);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void What_goes_in_is_counted_once_with_and_without_the_statements(bool withInvest, bool withRobot)
    {
        using var w = TestWorkspace.With([.. MainRows, .. withInvest ? InvestRows : [], .. withRobot ? RobotRows : []]);
        w.OwnNames = ["Your Name"];
        w.SaveRules([TestWorkspace.Rule("Fee", Fees, 1), TestWorkspace.Rule("Dividend", CategoryTree.SeedId("Income", "Income", "Salary"), 2), TestWorkspace.Rule("Buy", CategoryTree.Securities, 3), TestWorkspace.Rule("Monthly", CategoryTree.OwnAccounts, 4), TestWorkspace.Rule("ZORBLE", Fees, 5)]);
        w.SetInvestingAccounts(All);

        Assert.Equal((-162m, -9m, 0m), (Sum(w, CategoryTree.Investments), Sum(w, CategoryTree.Spending), Sum(w, CategoryTree.Income)));
        Assert.Equal((CategoryTree.Securities, Savings), (w.Row(0).CategoryId, w.Row(1).CategoryId));
        Assert.DoesNotContain(w.Rows, r => r.NeedsReview);
        // Only what moved between the two is a pair.
        Assert.Equal(withRobot ? 4 : 0, w.Rows.Count(r => r.PairId is not null));
    }

    [Fact]
    public void What_comes_back_takes_from_what_was_invested()
    {
        using var w = TestWorkspace.With(Row(-100, "Main", Main, Child, "In", 1), Row(30, "Main", Main, Child, "Back", 9));
        w.SetInvestingAccounts(All);
        Assert.Equal((-70m, 0m), (Sum(w, CategoryTree.Investments), Sum(w, CategoryTree.Income)));
    }

    [Fact]
    public void What_the_user_says_of_a_row_stands_but_not_a_transfer_accepted_before()
    {
        using var w = TestWorkspace.With(Row(-1, "Main", Main, Child, "a", 1), Row(-2, "Main", Main, Child, "b", 2), Row(-3, "Main", Main, Child, "c", 3), Row(-4, "Main", Main, Child, "d", 4));
        w.SetCategory(["r0"], Fees);
        w.SetCategory(["r1"], CategoryTree.OwnAccounts);
        w.SetInvestingAccounts(All);
        Assert.Equal([Fees, Savings, Savings, Savings], w.Rows.OrderBy(r => r.Id).Select(r => r.CategoryId));
        w.SetCategory(["r2"], CategoryTree.OwnAccounts, onlyThese: true);
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Child] = CategoryTree.Securities });
        Assert.Equal([Fees, CategoryTree.Securities, CategoryTree.OwnAccounts, CategoryTree.Securities], w.Rows.OrderBy(r => r.Id).Select(r => r.CategoryId));
    }

    [Fact]
    public void Undo_and_unmarking_bring_the_transfers_back()
    {
        using var w = TestWorkspace.With(MainRows);
        w.OwnNames = ["Your Name"];
        var before = w.Rows.Select(r => (r.Id, r.CategoryId)).ToList();
        w.Undo(w.SetInvestingAccounts(All));
        Assert.Equal(before, w.Rows.Select(r => (r.Id, r.CategoryId)));
        w.SetInvestingAccounts(All);
        w.SetInvestingAccounts(All.ToDictionary(a => a.Key, _ => (string?)null));
        Assert.Equal(before, w.Rows.Select(r => (r.Id, r.CategoryId)));
    }

    [Fact]
    public void A_category_that_goes_takes_the_account_along()
    {
        var pension = CategoryTree.SeedId("Investments", "Investments", "Pension");
        using var w = TestWorkspace.With(MainRows);
        w.SetInvestingAccounts(All);
        w.MergeInto(Savings, pension);
        Assert.Equal(pension, w.Row(1).CategoryId);
        w.DeleteNode(pension, null, keepRules: false);
        Assert.Equal(CategoryTree.Securities, w.Row(1).CategoryId);
    }

    [Fact]
    public void A_payment_from_a_statement_that_names_nobody_counts_when_the_other_one_names_it()
    {
        using var w = TestWorkspace.With(Row(-102, "Main", Main, "", "To savings", 1, ""), InvestRows[0]);
        w.SetInvestingAccounts(All);
        Assert.Equal((CategoryTree.Securities, true), (w.Row(0).CategoryId, w.Row(1).IsTransfer));
    }

    [Fact]
    public void Money_from_an_own_account_that_is_not_here_says_so()
    {
        using var w = TestWorkspace.With(InvestRows);
        w.OwnNames = ["Your Name"];
        w.SetInvestingAccounts(All);
        Assert.Equal((true, false), (w.Row(0).IsSideMissing, w.Row(2).IsSideMissing));
    }

    [Fact]
    public void Accounts_are_found_by_their_statement_and_by_the_transfers_that_name_them()
    {
        using var w = TestWorkspace.With([.. MainRows, .. InvestRows, Row(-5, "Main", Main, "EE000000000000000008", "Shoes", 8, "GRUMBLE")]);
        w.OwnNames = ["Your Name"];
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Child] = Savings });
        var seen = AccountSeen.All(w.Rows, w.InvestingAccounts);
        Assert.Equal([(Child, "", "For the child", 1, Savings), (Robot, "", "Regular", 2, null), (Main, "Main", "Monthly", 1, null), (Invest, "Invest", "Monthly", 1, null)],
            seen.Select(a => (a.Number, a.Name, a.Example, a.Payments, a.CategoryId)));
    }
}
