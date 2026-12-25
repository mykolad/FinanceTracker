using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class TransferSideTests
{
    private const string Main = "EE000000000000000001", Savings = "EE000000000000000002", Other = "EE000000000000000003", Unknown = "EE000000000000000009";

    private static Transaction Move(decimal amount, string bank, string account, string iban, string to, int day) => new()
    {
        Date = new(2026, 1, day), Bank = bank, Account = account, AccountIban = iban, CounterpartyIban = to, Description = "Transfer", Counterparty = "YOUR NAME", Amount = amount,
    };

    [Fact]
    public void Transfers_are_found_between_two_banks_or_accounts_whichever_way_the_money_went()
    {
        using var w = TestWorkspace.With(
            Move(-10, "SEB", "SEB Main", Main, Other, 1), Move(10, "LHV", "LHV", Other, Main, 1),
            Move(-20, "LHV", "LHV", Other, Main, 3), Move(20, "SEB", "SEB Main", Main, Other, 3),
            Move(-30, "SEB", "SEB Main", Main, Savings, 5), Move(30, "SEB", "SEB Savings", Savings, Main, 5),
            // The other side's statement isn't there: for one the account is known, for the other only its number.
            Move(-40, "LHV", "LHV", Other, Savings, 7), Move(-50, "LHV", "LHV", Other, Unknown, 9));
        w.SetCategory(["r7"], CategoryTree.OwnAccounts);
        Assert.All(w.Rows, r => Assert.True(r.IsTransfer));
        var sides = new TransferSides(w.Input);
        TransferSide seb = new("SEB", ""), lhv = new("LHV", ""), main = new("SEB", "SEB Main", Main), savings = new("SEB", "SEB Savings", Savings), unknown = new("", "", Unknown);
        string Found(TransferSide? one, TransferSide? two) => string.Join(" ", w.Rows.Where(r => sides.IsBetween(r, one, two)).Select(r => r.Id).Order());

        Assert.Equal([lhv, new("LHV", "LHV", Other), seb, main, savings, unknown], sides.In(w.Rows));
        Assert.Equal("r0 r1 r2 r3 r6", Found(seb, lhv));
        Assert.Equal(Found(seb, lhv), Found(lhv, seb));
        Assert.Equal("r0 r1 r2 r3", Found(main, lhv));
        Assert.Equal("r6", Found(lhv, savings));
        Assert.Equal("r4 r5", Found(seb, seb));
        Assert.Equal("r7", Found(unknown, null));
        Assert.Equal("r4 r5 r6", Found(null, savings));
        // Chosen when its statement wasn't there yet.
        Assert.Equal("r4 r5 r6", Found(new("", "", Savings), null));
        Assert.Equal(8, w.Rows.Count(r => sides.IsBetween(r, null, null)));
    }

    [Fact]
    public void Two_accounts_of_one_name_are_told_apart_and_one_whose_payments_are_left_out_is_still_known()
    {
        using var w = TestWorkspace.With(Move(-10, "SEB", "SEB 01", Main, Other, 1), Move(-20, "SEB", "SEB 01", Savings, Other, 3), Move(10, "LHV", "LHV", Other, Main, 1));
        w.SetCategory(["r0", "r1", "r2"], CategoryTree.OwnAccounts);
        w.SetLeftOut(["r2"], true);
        var sides = new TransferSides(w.Input);
        Assert.Equal([new("LHV", ""), new("LHV", "LHV", Other), new("SEB", ""), new("SEB", "SEB 01", Main), new("SEB", "SEB 01", Savings)], sides.In(w.Rows));
        Assert.Equal("r1", Assert.Single(w.Rows, r => sides.IsBetween(r, new("SEB", "SEB 01", Savings), new("LHV", ""))).Id);
    }

    [Fact]
    public void A_number_that_several_accounts_have_only_says_which_bank_it_is()
    {
        using var w = TestWorkspace.With(Move(-5, "Revolut", "Pocket A", Savings, "", 1), Move(-6, "Revolut", "Pocket B", Savings, "", 2), Move(-40, "LHV", "LHV", Other, Savings, 7));
        w.SetCategory(["r2"], CategoryTree.OwnAccounts);
        var sides = new TransferSides(w.Input);
        bool Is(TransferSide side) => sides.IsBetween(w.Rows.Single(r => r.Id == "r2"), side, new("LHV", ""));
        Assert.True(Is(new("Revolut", "")));
        Assert.True(Is(new("", "", Savings)));
        Assert.DoesNotContain(sides.In(w.Rows), s => s.Bank == "Revolut" && (s.Account != "" || s.Number != "") && Is(s));
    }

    [Fact]
    public void An_account_chosen_by_name_is_the_same_once_a_statement_says_its_number()
    {
        TransferSide chosen = new("SEB", "SEB Main");
        using var one = TestWorkspace.With(Move(-10, "SEB", "SEB Main", Main, Other, 1));
        one.SetCategory(["r0"], CategoryTree.OwnAccounts);
        Assert.True(new TransferSides(one.Input).IsBetween(one.Rows[0], chosen, null));
        // With two of that name nobody can tell which was meant.
        using var two = TestWorkspace.With(Move(-10, "SEB", "SEB Main", Main, Other, 1), Move(-20, "SEB", "SEB Main", Savings, Other, 2));
        two.SetCategory(["r0", "r1"], CategoryTree.OwnAccounts);
        Assert.Equal(chosen, new TransferSides(two.Input).Now(chosen));
        // The same for one chosen by its number, before there was a statement.
        Assert.Equal(new("SEB", "SEB Main", Main), new TransferSides(one.Input).Now(new("", "", Main)));
        Assert.Equal(new("", "", Unknown), new TransferSides(one.Input).Now(new("", "", Unknown)));
    }

    [Fact]
    public void Another_banks_account_of_the_same_name_has_no_part_in_the_number()
    {
        using var w = TestWorkspace.With(Move(-10, "Wise", "Wise (EUR)", Main, Other, 1), Move(-20, "My bank", "Wise (EUR)", "", Other, 2), Move(-30, "Wise", "Wise (EUR)", "", Other, 3));
        w.SetCategory(["r0", "r1", "r2"], CategoryTree.OwnAccounts);
        var sides = new TransferSides(w.Input);
        Assert.Equal(["r0", "r2"], w.Rows.Where(r => sides.IsBetween(r, new("", "", Main), null)).Select(r => r.Id).Order());
        Assert.Contains(new("My bank", "Wise (EUR)"), sides.In(w.Rows));
    }

    [Fact]
    public void A_statement_that_names_its_own_account_on_the_other_side_says_nothing_of_another_one()
    {
        using var w = TestWorkspace.With(Move(-10, "SEB", "SEB Main", "", Main, 1), Move(-20, "SEB", "SEB Main", Main, Other, 2));
        w.SetCategory(["r0", "r1"], CategoryTree.OwnAccounts);
        var sides = new TransferSides(w.Input);
        TransferSide main = new("SEB", "SEB Main", Main);
        Assert.Equal((true, false), (sides.IsBetween(w.Row(0), main, null), sides.IsBetween(w.Row(0), main, main)));
    }
}
