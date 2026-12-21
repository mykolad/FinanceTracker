using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public sealed class CreditCardTests : IDisposable
{
    private static readonly string LoanPrincipal = CategoryTree.SeedId("Spending", "Financial", "Loan principal");

    private readonly Workspace _workspace = new(new StateStore(":memory:"));

    public void Dispose() => _workspace.Dispose();

    // January's payments are 122.00 with the fee and the money back.
    private static readonly List<Transaction> Card = new SebCsvParser().Read(Fixture("seb-card-sample.csv")).Transactions.ToList();

    private static Transaction Repayment(decimal amount, int month = 2, int day = 5) =>
        Tx(-amount, "Krediitkaardi leping 0000/põhiosa/L0000", account: "SEB …0001", date: new DateOnly(2026, month, day));

    private static Transaction TopUp(int day, string text = "Apple Pay top-up by *0000", decimal amount = 50m) =>
        Tx(amount, text, account: "Personal Account (EUR)", bank: "Revolut", date: new DateOnly(2026, 1, day));

    /// <summary>The card's rows are r0 to r5, and the others follow.</summary>
    private void Add(params Transaction[] others) => TestWorkspace.Add(_workspace, [.. Card, .. others]);

    [Fact]
    public void Reads_a_card_as_an_account_with_money_back_as_money_in()
    {
        Assert.Equal(6, Card.Count);
        Assert.All(Card, t => Assert.True(t.IsCard));
        Assert.Equal(["SEB card …0001", "SEB card …0002"], Card.Select(t => t.Account).Distinct().Order());
        Assert.Equal([-2m, -1234.5m, -50m, -50m, 1234.5m, -20m], Card.Select(t => t.Amount));
        Assert.Equal(["Kaardi..**0001 hooldustasu kuus (01/2026)/", "QUIBBLE TOURS", "Revolut**0000*", "Revolut**0000*", "QUIBBLE TOURS", "RIMI/SM SAMPLE RIMI"], Card.Select(t => t.Counterparty));
        Assert.DoesNotContain(new SebCsvParser().Parse(SebSample), t => t.IsCard);
    }

    [Fact]
    public void Equal_payments_on_one_day_both_come_in_once()
    {
        var importer = new StatementImporter(_workspace);
        Assert.Equal((ImportStatus.Imported, 6), (importer.Import(Fixture("seb-card-sample.csv")) is var f ? f.Status : default, f.NewRowIds.Count));
        Assert.Empty(importer.Import(Fixture("seb-card-sample.csv")).NewRowIds);
        Assert.All(_workspace.Rows, r => Assert.True(r.Tx.IsCard));
    }

    [Fact]
    public void The_repayment_is_a_transfer_when_it_is_what_the_card_adds_up_to()
    {
        Add(Repayment(122m), Repayment(122.01m, month: 3), Repayment(2m, day: 6));
        // Two repayments in February: 122.00 isn't one card's total, nor are both together all of it. The fee's card alone is.
        Assert.Equal((false, true), (_workspace.Row(6).IsTransfer, _workspace.Row(8).IsTransfer));
        using var other = TestWorkspace.With([.. Card, Repayment(122m), Repayment(122m, month: 3)]);
        var row = other.Row(6);
        // Also with the rule that leaves repayments for the user, and without asking for a missing statement.
        Assert.Equal((CategoryTree.CardPayment, RowSource.OwnAccount, false, false), (row.CategoryId, row.Source, row.IsOneSided, row.NeedsReview));
        // Of February the card has no rows, so nothing is known of March's.
        Assert.Equal((null, true, null), (other.Row(7).CategoryId, other.Row(7).NeedsReview, other.Row(7).RepaysCard));
    }

    [Fact]
    public void It_beats_a_rule_but_not_the_user_who_is_told()
    {
        Add(Repayment(122m));
        _workspace.SaveRules([TestWorkspace.Rule("Krediitkaardi", LoanPrincipal, -1)]);
        Assert.True(_workspace.Row(6).IsTransfer);
        Assert.Empty(MonthSummary.For(_workspace, new YearMonth(2026, 2)).CardCountedTwice);

        _workspace.SetCategory(["r6"], LoanPrincipal);
        Assert.Equal((LoanPrincipal, RowSource.You), (_workspace.Row(6).CategoryId, _workspace.Row(6).Source));
        Assert.Equal(["r6"], MonthSummary.For(_workspace, new YearMonth(2026, 2)).CardCountedTwice.Select(r => r.Id));
    }

    [Fact]
    public void One_that_does_not_add_up_stays_open_and_counts_twice_as_spending()
    {
        Add(Repayment(100m));
        Assert.Equal((null, true), (_workspace.Row(6).CategoryId, _workspace.Row(6).NeedsReview));
        _workspace.SetCategory(["r6"], LoanPrincipal);
        Assert.Single(MonthSummary.For(_workspace, new YearMonth(2026, 2)).CardCountedTwice);
    }

    [Fact]
    public void A_repayment_never_pairs_with_an_equal_amount()
    {
        Add(Repayment(122m), Tx(122m, "Transfer to own account", account: "SEB …0002", date: new DateOnly(2026, 2, 6)));
        Assert.Null(_workspace.Row(6).PairId);
        Assert.True(_workspace.Row(7).IsOneSided);
    }

    [Fact]
    public void Money_put_on_Revolut_is_a_transfer_only_where_it_arrived_by_card()
    {
        Add(TopUp(12), Tx(50m, "Payment from FRIEND EXAMPLE", account: "Personal Account (EUR)", bank: "Revolut", date: new DateOnly(2026, 1, 13)));
        var toRevolut = new[] { _workspace.Row(2), _workspace.Row(3) };
        Assert.Equal("T001", Assert.Single(toRevolut, r => r.IsTransfer).PairId);
        Assert.Equal("T001", _workspace.Row(6).PairId);
        using var both = TestWorkspace.With([.. Card, TopUp(12), TopUp(13)]);
        Assert.All(new[] { 2, 3, 6, 7 }, i => Assert.Equal((true, false), (both.Row(i).IsTransfer, both.Row(i).IsOneSided)));
    }

    [Fact]
    public void Without_a_card_statement_the_repayment_is_left_to_the_user()
    {
        TestWorkspace.Add(_workspace, Repayment(122m));
        Assert.Equal((null, true, null), (_workspace.Row(0).CategoryId, _workspace.Row(0).NeedsReview, _workspace.Row(0).RepaysCard));
        Assert.Empty(CreditCards.Repayments([Repayment(122m)]));
    }
}
