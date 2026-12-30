using FinanceTracker.Categorization;
using FinanceTracker.Importing;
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
    public void Buying_shares_leads_to_the_account_it_is_in_and_shopping_to_none()
    {
        using var w = TestWorkspace.With([Row(2000, "Main", Main, "", "Salary", 1, "QUIBBLE"), .. MainRows, .. RobotRows]);
        w.OwnNames = ["Your Name"];
        string? Of(string text) => AccountSeen.NumberFor(w.Rows.First(r => r.Tx.Description == text), w.Rows);
        Assert.Equal((Robot, Robot, Child, null), (Of("ABC/1/60/Buy"), Of("Dividend"), Of("For the child"), Of("ZORBLE")));
        // Also when what comes in is filed as an investment.
        var before = w.SetCategory(w.Rows.Where(r => r.Tx.AccountIban == Robot && r.IsTransfer).Select(r => r.Id), Savings);
        Assert.Equal(Robot, Of("ABC/1/60/Buy"));
        w.Undo(before);
        // Marked, it can be found the same way to change it.
        w.SetInvestingAccounts(All);
        Assert.Equal(Robot, Of("ABC/1/60/Buy"));
    }

    private const string ForSavings = "To my other account, for savings";

    private static Workspace WithRule(params Transaction[] rows)
    {
        var w = TestWorkspace.With(rows);
        w.OwnNames = ["Your Name"];
        w.SaveRules([TestWorkspace.Rule("for savings", Savings, 1)]);
        return w;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Money_on_its_way_to_savings_is_a_transfer(bool withSender, bool isMarked)
    {
        using var w = WithRule([Row(67, "Second", Invest, Main, ForSavings, 1), Row(-67, "Second", Invest, Child, "To the child", 2),
            .. withSender ? [Row(-67, "Main", Main, Invest, ForSavings, 1)] : Array.Empty<Transaction>()]);
        if (isMarked)
            w.SetInvestingAccounts(new Dictionary<string, string?> { [Child] = Savings });

        Assert.Equal(isMarked ? -67 : 0, Sum(w, CategoryTree.Investments));
        Assert.True(w.Row(0).IsTransfer);
        Assert.Equal(withSender, w.Row(0).PairId is not null);
        if (withSender)
            Assert.Equal((true, w.Row(0).PairId), (w.Row(2).IsTransfer, w.Row(2).PairId));
        // Accepted, it stays so.
        w.MarkReviewed(["r0"]);
        Assert.True(w.Row(0).IsTransfer);
    }

    [Fact]
    public void A_payment_to_a_third_account_is_not_the_other_side()
    {
        using var w = WithRule(Row(-67, "Main", Main, Child, ForSavings, 1), Row(67, "Second", Invest, Main, ForSavings, 1), Row(-67, "Main", Main, Invest, ForSavings, 3));
        Assert.Equal((false, true, true), (w.Row(0).IsTransfer, w.Row(1).IsTransfer, w.Row(2).IsTransfer));
        Assert.Equal((-67m, w.Row(1).PairId), (Sum(w, CategoryTree.Investments), w.Row(2).PairId));
    }

    [Fact]
    public void A_row_accepted_as_the_rule_had_it_becomes_a_transfer_once_both_sides_are_here()
    {
        using var w = TestWorkspace.With(Row(67, "Second", Invest, Main, ForSavings, 1));
        w.SaveRules([TestWorkspace.Rule("for savings", Savings, 1)]);
        w.KeepInReview(["r0"]);
        w.AcceptReview(["r0"]);
        w.OwnNames = ["Your Name"];
        Assert.Equal((false, 67m), (w.Row(0).IsTransfer, Sum(w, CategoryTree.Investments)));

        w.AddImport(new ImportRecord("j", "main.csv", "QUIBBLE", "", "2026-01-01", "2026-01-31", 1, 1, 0, []), [Row(-67, "Main", Main, Invest, ForSavings, 1).WithId("s0")]);
        Assert.Equal((true, 0m), (w.Row(0).IsTransfer, Sum(w, CategoryTree.Investments)));
        // What the user said themselves stays.
        w.SetCategory(["r0"], Savings);
        Assert.False(w.Row(0).IsTransfer);
    }

    [Fact]
    public void The_sides_of_a_move_stay_together_next_to_an_equal_transfer()
    {
        using var w = WithRule(Row(-67, "Main", Main, "EE000000000000000097", "Transfer", 2), Row(67, "Second", Invest, Main, ForSavings, 2), Row(-67, "Main", Main, Invest, ForSavings, 4));
        w.SetCategory(["r0"], CategoryTree.OwnAccounts);
        Assert.NotNull(w.Row(1).PairId);
        Assert.Equal((null, w.Row(1).PairId), (w.Row(0).PairId, w.Row(2).PairId));
    }

    [Fact]
    public void What_the_other_side_is_decides_and_not_a_payment_to_a_third_account()
    {
        using var w = WithRule(Row(-67, "Main", Main, Child, ForSavings, 1), Row(67, "Second", Invest, Main, ForSavings, 1), Row(-67, "Main", Main, Invest, "Transfer", 1));
        Assert.Equal((true, -67m), (w.Row(1).IsTransfer, Sum(w, CategoryTree.Investments)));
    }

    [Fact]
    public void Money_back_is_also_found_where_the_payment_was_split()
    {
        using var w = WithRule(Row(-100, "Main", Main, Child, "To the bank", 1), Row(20, "Main", Main, Child, ForSavings, 20));
        w.Split(w.Row(0), [new(Savings, null, -70), new(Fees, null, -30)]);
        Assert.Equal(-50, Sum(w, CategoryTree.Investments));
    }

    [Fact]
    public void A_name_alone_makes_no_money_back_and_what_was_accepted_by_it_stays()
    {
        using var w = WithRule(Row(-100, "Main", Main, "", ForSavings, 1), Row(30, "Main", Main, "", ForSavings, 20));
        Assert.Equal((true, -100m), (w.Row(1).IsTransfer, Sum(w, CategoryTree.Investments)));
        w.MarkReviewed(["r1"]);
        w.OwnNames = [];
        Assert.Equal((true, -100m), (w.Row(1).IsTransfer, Sum(w, CategoryTree.Investments)));
    }

    [Fact]
    public void Two_moves_of_the_same_amount_each_find_their_other_side()
    {
        using var w = WithRule(Row(-100, "Main", Main, Child, ForSavings, 1), Row(-100, "Second", Invest, Child, ForSavings, 2), Row(100, "Third", Child, "", ForSavings, 2), Row(100, "Third", Child, Main, ForSavings, 3));
        Assert.Equal(0, Sum(w, CategoryTree.Investments));
        Assert.Equal((w.Row(3).PairId, w.Row(2).PairId), (w.Row(0).PairId, w.Row(1).PairId));
        // Where neither names the other, it is the days that leave one choice only.
        using var days = WithRule(Row(-100, "Main", Main, Child, ForSavings, 6), Row(-100, "Second", Invest, Child, ForSavings, 9), Row(100, "Third", Child, "", ForSavings, 7), Row(100, "Third", Child, "", ForSavings, 2));
        Assert.Equal((0m, 4), (Sum(days, CategoryTree.Investments), days.Rows.Count(r => r.PairId is not null)));
    }

    private static void Import(Workspace w, Transaction row) =>
        w.AddImport(new ImportRecord("j", "main.csv", "QUIBBLE", "", "2026-01-01", "2026-01-31", 1, 1, 0, []), [row.WithId("s0")]);

    [Fact]
    public void An_approved_arrival_stays_a_transfer_whatever_is_imported_later()
    {
        using var w = WithRule(Row(30, "Main", Main, Child, ForSavings, 20));
        w.MarkReviewed(["r0"]);
        Import(w, Row(-100, "Main", Main, Child, ForSavings, 1));
        Assert.Equal((true, -100m), (w.Row(0).IsTransfer, Sum(w, CategoryTree.Investments)));
        // Its own other side doesn't count as saved then.
        using var both = WithRule(Row(67, "Second", Invest, Main, ForSavings, 1));
        both.MarkReviewed(["r0"]);
        Import(both, Row(-67, "Main", Main, Invest, ForSavings, 1));
        Assert.Equal((true, 0m), (both.Row(0).IsTransfer, Sum(both, CategoryTree.Investments)));
        Assert.NotNull(both.Row(0).PairId);
    }

    [Fact]
    public void An_arrival_approved_as_savings_stays_so_when_a_name_is_added()
    {
        using var w = TestWorkspace.With(Row(67, "Second", Invest, Main, ForSavings, 1));
        w.SaveRules([TestWorkspace.Rule("for savings", Savings, 1)]);
        w.MarkReviewed(["r0"]);
        w.OwnNames = ["Your Name"];
        Assert.Equal(67, Sum(w, CategoryTree.Investments));
        // Once the user says of its other side that it is a transfer, so is this one.
        Import(w, Row(-67, "Main", Main, Invest, ForSavings, 1));
        w.SetCategory(["s0"], CategoryTree.OwnAccounts);
        Assert.Equal((0m, true), (Sum(w, CategoryTree.Investments), w.Row(0).IsTransfer));
    }

    [Fact]
    public void Savings_that_only_one_side_calls_so_still_count()
    {
        using var w = WithRule(Row(-50, "Main", Main, Invest, ForSavings, 1), Row(50, "Second", Invest, Main, "Something else", 1));
        Assert.Equal(-50, Sum(w, CategoryTree.Investments));
        // The user said of one side what it is, so the other isn't changed behind their back.
        using var other = WithRule(Row(-50, "Main", Main, Invest, ForSavings, 1), Row(50, "Second", Invest, Main, ForSavings, 1));
        other.SetCategory(["r1"], Savings);
        Assert.Equal(0, Sum(other, CategoryTree.Investments));
        // Said to be a transfer, one is no use without the other.
        other.SetCategory(["r1"], CategoryTree.OwnAccounts);
        Assert.Equal((0m, true, true), (Sum(other, CategoryTree.Investments), other.Row(0).IsTransfer, other.Row(0).PairId is not null));
        using var sender = WithRule(Row(-50, "Main", Main, Invest, ForSavings, 1), Row(50, "Second", Invest, Main, ForSavings, 1));
        sender.SetCategory(["r0"], CategoryTree.OwnAccounts);
        Assert.Equal((0m, true), (Sum(sender, CategoryTree.Investments), sender.Row(1).PairId is not null));
    }

    [Fact]
    public void Money_back_from_where_it_was_saved_takes_from_savings()
    {
        using var w = WithRule(Row(-100, "Main", Main, Child, ForSavings, 1), Row(30, "Main", Main, Child, "Back, for savings", 20));
        Assert.Equal(-70, Sum(w, CategoryTree.Investments));
        // From a bank it isn't the user's own money on its way.
        using var bank = WithRule(Row(30, "Main", Main, Child, ForSavings, 20, "EXAMPLE BANK"));
        Assert.Equal(30, Sum(bank, CategoryTree.Investments));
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
        w.SetCategory(["r2"], CategoryTree.OwnAccounts);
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

    [Fact]
    public void Money_that_came_in_a_month_the_other_account_has_no_statement_for_says_so()
    {
        using var w = TestWorkspace.With(InvestRows[0], Row(-9, "Main", Main, "", "ZORBLE", 28, "ZORBLE"));
        w.SetInvestingAccounts(All);
        Assert.True(w.Row(0).IsSideMissing);
    }

    [Fact]
    public void A_number_that_several_accounts_turn_out_to_have_marks_none_of_them()
    {
        using var w = TestWorkspace.With(Row(-9, "Pocket A", Invest, "", "ZORBLE", 1, "ZORBLE"), Row(-8, "Pocket B", Invest, "", "ZORBLE", 2, "ZORBLE"));
        w.SaveRules([TestWorkspace.Rule("ZORBLE", Fees, 1)]);
        w.SetInvestingAccounts(All);
        Assert.Equal(-17m, Sum(w, CategoryTree.Spending));
        // It can still be taken away.
        Assert.Contains(AccountSeen.All(w.Rows, w.InvestingAccounts), a => a.Number == Invest && a.CategoryId is not null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_mark_beats_a_rule_and_an_earlier_yes_also_where_only_the_other_statement_names_it(bool isRule)
    {
        using var w = TestWorkspace.With(Row(-102, "Main", Main, "", "QUIBBLE", 1, ""), InvestRows[0]);
        if (isRule)
            w.SaveRules([TestWorkspace.Rule("QUIBBLE", Fees, 1)]);
        else
            w.SetCategory(["r0"], CategoryTree.OwnAccounts);
        w.SetInvestingAccounts(All);
        Assert.Equal(CategoryTree.Securities, w.Row(0).CategoryId);
        w.SetCategory(["r0"], Fees);
        Assert.Equal(Fees, w.Row(0).CategoryId);
    }

    [Fact]
    public void One_payment_that_could_be_with_two_accounts_of_different_categories_waits()
    {
        using var w = TestWorkspace.With(Row(-102, "Main", Main, "", "To savings", 1, ""), InvestRows[0], Row(102, "Child", Child, Main, "Monthly", 1));
        w.SetInvestingAccounts(All);
        Assert.Null(w.Row(0).CategoryId);
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Child] = CategoryTree.Securities });
        Assert.Equal(CategoryTree.Securities, w.Row(0).CategoryId);
    }

    [Fact]
    public void Who_is_paid_from_an_account_for_investing_is_no_account_of_the_users()
    {
        using var w = TestWorkspace.With(InvestRows[0], Row(-1, "Invest", Invest, "EE000000000000000008", "Fee", 2, "GRUMBLE"));
        w.SetInvestingAccounts(All);
        Assert.DoesNotContain(AccountSeen.All(w.Rows, w.InvestingAccounts), a => a.Number == "EE000000000000000008");
    }

    [Fact]
    public void Every_row_of_a_marked_account_says_so_however_it_was_filed()
    {
        using var w = TestWorkspace.With([.. MainRows, .. InvestRows, .. RobotRows, Row(5, "Invest", "", "", "Without the number", 8, "Your Name"),
            new Transaction { Date = new(2026, 1, 8), Bank = "ZORBLE BANK", Account = "Invest", Description = "Same name", Amount = -5, Currency = "EUR" }, Row(-7, "Everyday", "EE000000000000000008", "", "Own name", 9, "Your Name")]);
        w.OwnNames = ["Your Name"];
        void Check(string marked) => Assert.All(w.Rows, r => Assert.Equal((r.Tx.Bank == "QUIBBLE" && r.Tx.Account is "Invest" or "Robot" && marked != "", r.Tx.Bank == "ZORBLE BANK"), (r.IsAccountForInvesting, r.AccountNumber == "")));
        Check("");
        w.SetInvestingAccounts(All);
        Check("both");
        // What was learned files later ones anew, and that is another row.
        w.SetCategory([w.Rows.First(r => r.Tx.Description == "ZORBLE").Id], Fees);
        w.SetCategory([w.Rows.First(r => r.Tx.Description == "Dividend").Id], Fees);
        Check("both");
        var month = new YearMonth(2026, 1);
        // The other bank's account of that name is in the same line.
        Assert.Equal([("Everyday", false), ("Invest", false), ("Main", false), ("Robot", true)], HistorySummary.For(w, month, month).Accounts(null, "EUR").Select(a => (a.Account, a.IsForInvesting)).Order());
        var sides = new TransferSides(w.Input);
        Assert.Equal((true, false), (sides.IsForInvesting(new("QUIBBLE", "Invest", Invest)), sides.IsForInvesting(new("QUIBBLE", "Main", Main))));
    }

    [Fact]
    public void What_happens_inside_says_nothing_about_a_shop_of_the_same_name()
    {
        Transaction Shop(int month, int day, decimal amount, string account, string iban) => new()
        {
            Date = new(2026, month, day), Bank = "QUIBBLE", Account = account, AccountIban = iban, Description = "ZORBLE", Counterparty = "ZORBLE", Amount = amount, Currency = "EUR",
        };
        string? Filed(params Transaction[] more)
        {
            using var w = TestWorkspace.With([Shop(1, 1, -31, "Main", Main), Shop(1, 5, -7, "Main", Main), Shop(2, 1, -31, "Main", Main), .. more]);
            w.SetInvestingAccounts(All);
            w.SetCategory(["r0"], Fees);
            w.SetCategory(["r1"], TestWorkspace.Takeaway);
            return w.Row(2).CategoryId;
        }
        Assert.Equal(Filed(), Filed(Shop(1, 20, -31, "Invest", Invest), Shop(2, 20, -31, "Invest", Invest)));
    }

    [Fact]
    public void Another_tag_or_a_yes_to_the_row_is_no_word_against_the_mark()
    {
        using var w = TestWorkspace.With(Row(-1, "Main", Main, Child, "a", 1), Row(-102, "Main", Main, "", "To savings", 1, ""), InvestRows[0]);
        w.SetCategory(["r0", "r1"], CategoryTree.OwnAccounts);
        w.SetInvestingAccounts(All);
        w.SetTag(["r0", "r1"], Tags.Private);
        w.MarkReviewed(["r0", "r1"]);
        Assert.Equal((Savings, CategoryTree.Securities), (w.Row(0).CategoryId, w.Row(1).CategoryId));
        // Saying the same category again is one.
        w.SetCategory(["r0", "r1"], CategoryTree.OwnAccounts);
        Assert.All([w.Row(0), w.Row(1)], r => Assert.Equal(CategoryTree.OwnAccounts, r.CategoryId));
    }

    [Fact]
    public void A_receipt_that_names_nobody_takes_no_payment_that_another_one_needs()
    {
        // Both payments name the account. The first receipt could go with either, the second only with the one from Main.
        const string second = "EE000000000000000005";
        using var w = TestWorkspace.With(Row(-100, "Main", Main, Invest, "a", 1), Row(-100, "Second", second, Invest, "b", 2),
            Row(100, "Invest", Invest, "", "Payment", 2), Row(100, "Invest", Invest, Main, "a", 3));
        w.OwnNames = ["Your Name"];
        w.SetInvestingAccounts(All);
        Assert.Equal((-200m, false), (Sum(w, CategoryTree.Investments), w.Rows.Any(r => r.NeedsReview)));
    }

    [Fact]
    public void Without_a_category_for_transfers_what_happens_inside_is_still_in_no_total()
    {
        using var w = TestWorkspace.With([.. MainRows, .. InvestRows, .. RobotRows]);
        w.SaveRules([TestWorkspace.Rule("Fee", Fees, 1), TestWorkspace.Rule("Buy", CategoryTree.Securities, 2), TestWorkspace.Rule("ZORBLE", Fees, 3)]);
        w.SetInvestingAccounts(All);
        foreach (var leaf in w.Tree.LeavesUnder(CategoryTree.Transfers).ToList())
            w.DeleteNode(leaf.Id, null, keepRules: false);
        Assert.Empty(w.Tree.LeavesUnder(CategoryTree.Transfers));
        Assert.Equal((-162m, -9m, 0m), (Sum(w, CategoryTree.Investments), Sum(w, CategoryTree.Spending), Sum(w, CategoryTree.Income)));
    }

    [Fact]
    public void A_category_stays_once_an_account_for_investing_uses_it()
    {
        using var w = TestWorkspace.With(MainRows);
        var parent = CategoryTree.SeedId("Investments", "Investments");
        var (undo, used) = w.AddNode(parent, "Zorble fund");
        var (undoOther, unused) = w.AddNode(parent, "Quibble fund");
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Invest] = used });
        w.UndoUnlessUsed(undo);
        w.UndoUnlessUsed(undoOther);
        Assert.Equal((true, false), (w.Tree.Leaf(used) is not null, w.Tree.Leaf(unused) is not null));
    }

    [Fact]
    public void No_statement_is_missing_where_the_other_one_names_the_account()
    {
        using var w = TestWorkspace.With(MainRows[0], Row(102, "Invest", Invest, "", "Payment from Your Name", 1));
        w.OwnNames = ["Your Name"];
        w.SetInvestingAccounts(All);
        Assert.Equal((-102m, false), (Sum(w, CategoryTree.Investments), w.Rows.Any(r => r.NeedsReview)));
    }

    // As banks write it: money comes into one account, goes on to another, and shares are bought there.
    private static readonly Transaction[] Broker =
    [
        .. new[] { 1, 11, 21 }.SelectMany(d => new[]
        {
            Row(-102, "Main", Main, Invest, "Transfer to investment account", d), Row(102, "Invest", Invest, Main, "Transfer to investment account", d),
            Row(-100, "Invest", Invest, Robot, "Quibble regular investment", d + 1), Row(-2, "Invest", Invest, Robot, "Quibble regular investment fee", d + 1),
            Row(100, "Robot", Robot, Invest, "Quibble regular investment", d + 1), Row(-50, "Robot", Robot, "", "1234/ABC/1/50/Buy/ Stock exchange", d + 2, ""),
        }),
        .. Enumerable.Range(1, 8).Select(d => Row(-9, "Main", Main, "", "ZORBLE", d, "ZORBLE")), Row(2000, "Main", Main, "", "Salary", 1, "QUIBBLE"),
    ];

    private static List<string> Hints(Workspace w) => w.InvestingHints(w.Rows.Select(r => r.Id).ToHashSet()).Select(h => h.Number).ToList();

    [Fact]
    public void Accounts_that_hold_investments_are_suggested_and_the_one_the_money_comes_from_is_not()
    {
        using var w = TestWorkspace.With(Broker);
        w.OwnNames = ["Your Name"];
        Assert.Equal([Invest, Robot], Hints(w));
        Assert.All(w.InvestingHints(w.Rows.Select(r => r.Id).ToHashSet()), h => Assert.Equal(CategoryTree.Securities, h.CategoryId));
        // Only accounts that this import is about.
        Assert.Empty(w.InvestingHints(w.Rows.Where(r => r.Tx.Description == "ZORBLE" && r.Tx.CounterpartyIban == "").Select(r => r.Id).ToHashSet()));
        Assert.Empty(w.InvestingAccounts);

        // A no is kept, and a yes that is undone asks again.
        w.SayNotForInvesting(Invest);
        Assert.Equal([Robot], Hints(w));
        var marked = w.SetInvestingAccounts(new Dictionary<string, string?> { [Robot] = CategoryTree.Securities });
        Assert.Empty(Hints(w));
        w.Undo(marked);
        Assert.Equal([Robot], Hints(w));
        // Marked and taken off again is a no as well.
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Robot] = CategoryTree.Securities });
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Robot] = null });
        Assert.Empty(Hints(w));
    }

    [Fact]
    public void An_account_without_a_statement_is_suggested_by_what_all_payments_to_it_say()
    {
        using var w = TestWorkspace.With([.. Broker.Where(t => t.Account == "Main"), Row(-60, "Main", Main, Child, "Transfer to child growth account", 3), Row(-70, "Main", Main, Robot, "Investment", 4), Row(-70, "Main", Main, Robot, "Rainy day", 5)]);
        w.OwnNames = ["Your Name"];
        var hints = w.InvestingHints(w.Rows.Select(r => r.Id).ToHashSet());
        Assert.Equal([(Invest, CategoryTree.Securities, ""), (Child, Savings, "")], hints.Select(h => (h.Number, h.CategoryId, h.Name)));
    }

    [Fact]
    public void Every_payment_to_an_account_counts_and_only_a_category_under_investments_is_offered()
    {
        using var w = TestWorkspace.With([.. Broker.Where(t => t.Account == "Main"), Row(-60, "Main", Main, Child, "Transfer to child growth account", 3)]);
        w.OwnNames = ["Your Name"];
        Assert.Equal([Invest, Child], Hints(w));
        // One of them went on something else.
        using var mixed = TestWorkspace.With([.. Broker.Where(t => t.Account == "Main"), Row(-20, "Main", Main, Invest, "Groceries", 6)]);
        mixed.OwnNames = ["Your Name"];
        mixed.SetCategory([mixed.Rows.First(r => r.Tx.Description == "Groceries").Id], mixed.Tree.LeavesUnder(CategoryTree.Spending).First().Id);
        Assert.Empty(Hints(mixed));

        w.MoveNode(Savings, w.Tree.Children(CategoryTree.Spending).First().Id);
        Assert.All(w.InvestingHints(w.Rows.Select(r => r.Id).ToHashSet()), h => Assert.Contains(h.CategoryId, w.Tree.LeavesUnder(CategoryTree.Investments).Select(l => l.Id)));
    }

    [Fact]
    public void What_only_seems_to_be_an_account_for_investing_is_not_suggested()
    {
        // Only sent there, so nothing was bought here.
        using var sends = TestWorkspace.With([.. Enumerable.Range(1, 3).Select(d => Row(-50, "Main", Main, "", "Transfer to securities account", d, "QUIBBLE"))]);
        Assert.Empty(Hints(sends));

        // Who gets the fees of a marked account is no account of the user's.
        using var w = TestWorkspace.With([.. Broker, Row(-3, "Robot", Robot, Child, "Investment management fee", 15, "QUIBBLE FUNDS")]);
        w.OwnNames = ["Your Name"];
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Robot] = CategoryTree.Securities, [Invest] = CategoryTree.Securities });
        Assert.Empty(Hints(w));

        // Another account of the user's that the money goes on to is still suggested once the first is marked, also without a statement.
        using var chain = TestWorkspace.With([.. Broker.Where(t => t.Account != "Robot")]);
        chain.OwnNames = ["Your Name"];
        Assert.Equal([Invest, Robot], Hints(chain));
        chain.SetInvestingAccounts(new Dictionary<string, string?> { [Invest] = CategoryTree.Securities });
        Assert.Equal([Robot], Hints(chain));

        // Only the statement of the account for investing is there, and money went back from it to the everyday one.
        using var back = TestWorkspace.With([.. Broker.Where(t => t.Account == "Invest" && t.Amount < 0), Row(-40, "Invest", Invest, Main, "Transfer from investment account", 25), Row(-3, "Invest", Invest, "", "Dividend in kind", 26, "")]);
        back.OwnNames = ["Your Name"];
        var hint = back.InvestingHints(back.Rows.Select(r => r.Id).ToHashSet());
        Assert.DoesNotContain(hint, h => h.Number == Main);
        Assert.Equal(CategoryTree.Securities, hint.Single(h => h.Number == Invest).CategoryId);

        // A number that another account has too can't be marked, also while all of that one's payments are left out.
        using var pockets = TestWorkspace.With([.. Broker, Row(-7, "Pocket", Robot, "", "ZORBLE", 3, "ZORBLE")]);
        pockets.OwnNames = ["Your Name"];
        Assert.Equal([Invest], Hints(pockets));
        pockets.SetLeftOut(pockets.Rows.Where(r => r.Tx.Account == "Pocket").Select(r => r.Id).ToList(), true);
        Assert.Equal([Invest], Hints(pockets));

        // Rows of the same account that lack its number, as another format of the bank gives them, count as well.
        using var mixed = TestWorkspace.With([.. Broker, .. Enumerable.Range(1, 20).Select(d => Row(-8, "Robot", "", "", "QUIBBLE", d, "QUIBBLE"))]);
        mixed.OwnNames = ["Your Name"];
        Assert.Equal([Invest], Hints(mixed));
    }

    [Fact]
    public void An_account_has_one_role_and_changing_it_is_undone_at_once()
    {
        using var w = TestWorkspace.With(MainRows);
        w.StartSharing("Anna", new Ratio(3, 5));
        AccountRole Role() => w.RoleOf("QUIBBLE", "Main", Main);
        Assert.Equal(AccountRole.Mine, Role());
        w.SetRole("QUIBBLE", "Main", Main, AccountRole.Joint);
        Assert.Equal((AccountRole.Joint, 0), (Role(), w.InvestingAccounts.Count));

        var undo = w.SetRole("QUIBBLE", "Main", Main, AccountRole.Investing);
        Assert.Equal((AccountRole.Investing, CategoryTree.Securities, 0), (Role(), w.InvestingAccounts[Main].CategoryId, w.Sharing.JointAccounts.Count));
        Assert.True(w.SetRole("QUIBBLE", "Main", Main, AccountRole.Investing).IsEmpty);
        w.Undo(undo);
        Assert.Equal((AccountRole.Joint, 0), (Role(), w.InvestingAccounts.Count));

        // Marked both ways it counts both ways, and stays so while nothing is shared.
        w.SetInvestingAccounts(new Dictionary<string, string?> { [Main] = Savings });
        Assert.Equal(AccountRole.Joint, Role());
        w.SharesCosts = false;
        Assert.Equal(AccountRole.Investing, Role());
        w.SetRole("QUIBBLE", "Main", Main, AccountRole.Mine);
        Assert.Equal((AccountRole.Mine, 0), (Role(), w.InvestingAccounts.Count));
        w.SharesCosts = true;
        Assert.Equal(AccountRole.Joint, Role());
    }

    [Fact]
    public void An_account_marked_for_investing_counts_under_Investments_or_keeps_its_role()
    {
        using var w = TestWorkspace.With(MainRows);
        w.StartSharing("Anna", new Ratio(3, 5));
        w.SetRole("QUIBBLE", "Main", Main, AccountRole.Joint);
        // Securities is somewhere else now, so it isn't what money for investing counts in.
        w.MoveNode(CategoryTree.Securities, w.Tree.Leaf(Fees)!.ParentId!);
        Assert.Equal(CategoryTree.Investments, w.Tree.SectionOf(w.InvestingLeaf!));
        foreach (var leaf in w.Tree.LeavesUnder(CategoryTree.Investments).ToList())
            w.MoveNode(leaf.Id, w.Tree.Leaf(Fees)!.ParentId!);
        Assert.Null(w.InvestingLeaf);
        Assert.True(w.SetRole("QUIBBLE", "Main", Main, AccountRole.Investing).IsEmpty);
        Assert.Equal(AccountRole.Joint, w.RoleOf("QUIBBLE", "Main", Main));
    }

    [Fact]
    public void A_number_two_accounts_have_is_not_offered_when_the_payments_of_one_are_left_out()
    {
        using var w = TestWorkspace.With([Row(-9, "Main", Main, "", "ZORBLE", 4, "ZORBLE"), Row(-5, "Pocket", Main, "", "ZORBLE", 5, "ZORBLE")]);
        w.SetLeftOut([w.Rows.Single(r => r.Tx.Account == "Pocket").Id], true);
        Assert.Single(w.Rows);
        Assert.Contains(Main, w.SharedNumbers);
        Assert.DoesNotContain(w.AccountsSeen, a => a.Number == Main);
    }

    [Theory]
    // Everyday accounts, one of which only passes money on, one that got money back, and one for savings.
    [InlineData(false, "Salary", "Transfer to investment account", "Transfer to investment account")]
    [InlineData(false, "Transfer from investment account", "ZORBLE", "Transfer from my investment account")]
    [InlineData(false, "Transfer from investment account (dividend)", "Transfer to investment account", "Transfer to investment account")]
    [InlineData(false, "Übertrag vom Investmentkonto", "Übertrag von meinem Wertpapierkonto", "Übertrag vom Investmentkonto")]
    [InlineData(false, "Överföring från investeringskonto", "Överföring från mitt värdepapperskonto", "Överföring från investeringskonto")]
    [InlineData(false, "Transfer from brokerage account", "Transfer to securities account", "Transfer to brokerage account")]
    [InlineData(false, "Security deposit refund", "Security deposit", "Return of security deposit")]
    [InlineData(false, "Interest", "Income tax on interest", "Interest")]
    [InlineData(false, "AKTSIASELTS QUIBBLE", "AS Zorble", "AKTSIASELTS ZORBLE")]
    // In other languages.
    [InlineData(true, "Igakuine investeering", "Väärtpaberite ost", "Dividendid")]
    [InlineData(true, "Sijoitustilille", "Osakkeiden osto", "Osinko")]
    [InlineData(true, "Kasvukontole", "Ost/ Börs", "Ost/ Börs")]
    public void It_goes_by_what_most_payments_of_the_account_say(bool isSuggested, string first, string second, string third)
    {
        using var w = TestWorkspace.With(Row(100, "Quiet", Robot, "", first, 1, "QUIBBLE"), Row(-50, "Quiet", Robot, "", second, 2, "QUIBBLE"), Row(third.StartsWith("Transfer to", StringComparison.Ordinal) ? -5 : 5, "Quiet", Robot, "", third, 3, "QUIBBLE"));
        Assert.Equal(isSuggested ? [Robot] : [], Hints(w));
    }
}
