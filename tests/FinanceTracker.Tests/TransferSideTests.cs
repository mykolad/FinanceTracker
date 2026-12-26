using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class TransferSideTests
{
    [Fact]
    public void A_transfer_with_both_sides_is_there_once()
    {
        using var w = TestWorkspace.With(Move(50, "SEB", "SEB Savings", Savings, Main, 3), Move(-50, "SEB", "SEB Main", Main, Savings, 2), Move(-20, "SEB", "SEB Main", Main, Unknown, 1));
        w.SetCategory(["r0", "r1", "r2"], CategoryTree.OwnAccounts);
        var all = new[] { w.Row(0), w.Row(1), w.Row(2) };
        string Ids(IEnumerable<LedgerRow> rows) => string.Join(" ", rows.Select(r => r.Id));
        // As the side the money left, also when only the other one is in view. A side that has no other stays as it is.
        Assert.Equal("r1 r2", Ids(TransferSides.Once(all)));
        Assert.Equal("r1", Ids(TransferSides.Once([w.Row(0)])));
        Assert.Equal("r0 r1", Ids(TransferSides.WithOtherSides([w.Row(0)])));
        Assert.Equal("r0 r1 r2", Ids(TransferSides.WithOtherSides(all)));
        // Filed as something else, it is no transfer any more.
        w.SetCategory(["r1"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        Assert.Equal("r0", Ids(TransferSides.Once([w.Row(0)])));
    }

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
        TransferSide lhv = new("LHV", "LHV", Other), main = new("SEB", "SEB Main", Main), savings = new("SEB", "SEB Savings", Savings), unknown = new("", "", Unknown);
        string Left(TransferSide[] from, TransferSide[] to) => string.Join(" ", w.Rows.Except(sides.HiddenOf(w.Rows, new(from, to))).Select(r => r.Id).Order());

        Assert.Equal([lhv, main], sides.AllFrom(w.Rows));
        Assert.Equal([lhv, main, savings, unknown], sides.AllTo(w.Rows));
        // Both statements of a transfer say the same of where it came from and went.
        Assert.Equal("r2 r3 r6 r7", Left([main], []));
        Assert.Equal("r0 r1 r2 r3 r7", Left([savings], [savings]));
        Assert.Equal("r4 r5", Left([lhv], [lhv, unknown]));
        // Hidden when its statement wasn't there yet.
        Assert.Equal("r0 r1 r2 r3 r7", Left([], [new("", "", Savings)]));
        Assert.Equal(8, w.Rows.Except(sides.HiddenOf(w.Rows, HiddenSides.None)).Count());
        Assert.Equal("", Left([lhv, main], []));
    }

    [Fact]
    public void Moves_to_a_pocket_can_be_hidden_without_those_to_another_bank_and_cash_is_no_other_account()
    {
        using var w = TestWorkspace.With(
            Move(-10, "Revolut", "Personal (EUR)", Main, "", 1), Move(10, "Revolut", "Pocket", "", "", 1),
            Move(-20, "SEB", "SEB Main", Other, Main, 3), Move(20, "Revolut", "Personal (EUR)", Main, "", 3),
            Move(-30, "SEB", "SEB Main", Other, "", 5), Move(-40, "", "Cash", "", "", 7), Move(-50, "", "My other account", "", "", 9));
        w.SetCategory(["r0", "r1", "r4", "r5", "r6"], CategoryTree.OwnAccounts);
        var sides = new TransferSides(w.Input);
        TransferSide pocket = new("Revolut", "Pocket"), cash = new("", "Cash");
        Assert.Equal(["r0", "r1"], sides.HiddenOf(w.Rows, new([pocket], [pocket])).Select(r => r.Id).Order());
        Assert.Equal(["r5"], sides.HiddenOf(w.Rows, new([cash], [cash])).Select(r => r.Id));
        Assert.Equal(["r4", "r5", "r6"], sides.HiddenOf(w.Rows, new([], [TransferSide.NotKnown])).Select(r => r.Id).Order());
    }

    [Fact]
    public void What_is_hidden_is_kept_and_what_cannot_be_read_hides_nothing()
    {
        HiddenSides hidden = new([new("SEB", "SEB Main", Main)], [TransferSide.NotKnown]);
        var read = HiddenSides.Read(hidden.Write());
        Assert.Equal((hidden.From[0], hidden.To[0]), (Assert.Single(read.From), Assert.Single(read.To)));
        Assert.Null(HiddenSides.None.Write());
        Assert.All([null, "", "x", "null", "{}", "[]", "{\"From\":[null],\"To\":[]}"], s => Assert.True(HiddenSides.Read(s).IsNone));
    }

    [Fact]
    public void Two_accounts_of_one_name_are_told_apart_and_one_whose_payments_are_left_out_is_still_known()
    {
        using var w = TestWorkspace.With(Move(-10, "SEB", "SEB 01", Main, Other, 1), Move(-20, "SEB", "SEB 01", Savings, Other, 3), Move(10, "LHV", "LHV", Other, Main, 1));
        w.SetCategory(["r0", "r1", "r2"], CategoryTree.OwnAccounts);
        w.SetLeftOut(["r2"], true);
        var sides = new TransferSides(w.Input);
        Assert.Equal([new("SEB", "SEB 01", Main), new("SEB", "SEB 01", Savings)], sides.AllFrom(w.Rows));
        Assert.Equal([new("LHV", "LHV", Other)], sides.AllTo(w.Rows));
        Assert.Equal("r1", Assert.Single(sides.HiddenOf(w.Rows, new([new("SEB", "SEB 01", Savings)], []))).Id);
    }

    [Fact]
    public void A_number_that_several_accounts_have_only_says_which_bank_it_is()
    {
        using var w = TestWorkspace.With(Move(-5, "Revolut", "Pocket A", Savings, "", 1), Move(-6, "Revolut", "Pocket B", Savings, "", 2), Move(-40, "LHV", "LHV", Other, Savings, 7));
        w.SetCategory(["r2"], CategoryTree.OwnAccounts);
        Assert.Equal([new("Revolut", "")], new TransferSides(w.Input).To(w.Rows.Single(r => r.Id == "r2")));
    }

    [Fact]
    public void An_account_chosen_by_name_is_the_same_once_a_statement_says_its_number()
    {
        TransferSide chosen = new("SEB", "SEB Main");
        using var one = TestWorkspace.With(Move(-10, "SEB", "SEB Main", Main, Other, 1));
        one.SetCategory(["r0"], CategoryTree.OwnAccounts);
        Assert.Single(new TransferSides(one.Input).HiddenOf(one.Rows, new([chosen], [])));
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
        Assert.Equal([new("My bank", "Wise (EUR)"), new("Wise", "Wise (EUR)", Main)], sides.AllFrom(w.Rows));
        Assert.Equal(["r0", "r2"], sides.HiddenOf(w.Rows, new([new("", "", Main)], [])).Select(r => r.Id).Order());
    }

    [Fact]
    public void A_statement_that_names_its_own_account_on_the_other_side_says_nothing_of_another_one()
    {
        using var w = TestWorkspace.With(Move(-10, "SEB", "SEB Main", "", Main, 1), Move(-20, "SEB", "SEB Main", Main, Other, 2));
        w.SetCategory(["r0", "r1"], CategoryTree.OwnAccounts);
        Assert.Equal([TransferSide.NotKnown], new TransferSides(w.Input).To(w.Row(0)));
    }
}
