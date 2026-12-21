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

    private static Transaction Repayment(decimal amount, int month = 2, int day = 5, string agreement = "0000") =>
        Tx(-amount, $"Krediitkaardi leping {agreement}/põhiosa/L0000", account: "SEB …0001", date: new DateOnly(2026, month, day));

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

        _workspace.SetCategory(["r5"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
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
        // While nobody has filed the card's payments they are in no total.
        using var open = TestWorkspace.With([Card[1], Repayment(100m)]);
        open.SetCategory(["r1"], LoanPrincipal);
        Assert.Empty(MonthSummary.For(open, new YearMonth(2026, 2)).CardCountedTwice);
        open.SetCategory(["r0"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        Assert.Single(MonthSummary.For(open, new YearMonth(2026, 2)).CardCountedTwice);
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
        Add(TopUp(12), TopUp(13), Tx(50m, "Payment from FRIEND EXAMPLE", account: "Personal Account (EUR)", bank: "Revolut", date: new DateOnly(2026, 1, 13)));
        Assert.All(new[] { 2, 3, 6, 7 }, i => Assert.Equal((true, false), (_workspace.Row(i).IsTransfer, _workspace.Row(i).IsOneSided)));
        Assert.False(_workspace.Row(8).IsTransfer);
    }

    [Fact]
    public void Where_more_left_than_arrived_or_days_apart_it_is_only_offered()
    {
        Add(TopUp(12));
        Assert.All(new[] { 2, 3 }, i => Assert.Equal((false, true), (_workspace.Row(i).IsTransfer, _workspace.Row(i).LikelyTransfer is not null)));
        Assert.False(_workspace.Row(6).IsTransfer);
        using var later = TestWorkspace.With([.. Card, TopUp(15), TopUp(15)]);
        Assert.All(new[] { 2, 3, 6, 7 }, i => Assert.False(later.Row(i).IsTransfer));
    }

    [Fact]
    public void Both_sides_of_a_top_up_are_transfers_or_neither()
    {
        Add(TopUp(12), TopUp(13));
        _workspace.SaveRules([TestWorkspace.Rule("top-up", CategoryTree.SeedId("Income", "Salary", "Salary"), 1)]);
        Assert.All(new[] { 2, 3, 6, 7 }, i => Assert.False(_workspace.Row(i).IsTransfer));
    }

    [Fact]
    public void Repayments_of_two_agreements_are_not_added_up()
    {
        Assert.All(CreditCards.Repayments([.. Card, Repayment(100m), Repayment(22m, agreement: "0001")]), r => Assert.False(r.IsProven));
        Assert.All(CreditCards.Repayments([.. Card, Repayment(100m), Repayment(22m)]), r => Assert.True(r.IsProven));
        // Two of the same amount, and nothing says which of them is for this card.
        Assert.All(CreditCards.Repayments([.. Card, Repayment(122m), Repayment(122m, agreement: "0001")]), r => Assert.False(r.IsProven));
        Assert.All(CreditCards.Repayments([.. Card, Repayment(2m), Repayment(2m, agreement: "0001")]), r => Assert.False(r.IsProven));
        // Each card under an agreement of its own.
        Assert.All(CreditCards.Repayments([.. Card, Repayment(2m), Repayment(120m, agreement: "0001")]), r => Assert.True(r.IsProven));
    }

    [Fact]
    public void A_rule_does_not_settle_one_that_does_not_add_up()
    {
        Add(Repayment(100m));
        _workspace.SaveRules([TestWorkspace.Rule("Krediitkaardi", LoanPrincipal, -1)]);
        Assert.Equal((LoanPrincipal, true), (_workspace.Row(6).CategoryId, _workspace.Row(6).NeedsReview));
        _workspace.SetCategory(["r6"], LoanPrincipal);
        Assert.False(_workspace.Row(6).NeedsReview);
    }

    [Fact]
    public void Rows_from_before_the_app_knew_cards_are_put_right_and_stay_the_same_rows()
    {
        // As the parser read them then: an account like any other, money back as a payment, and the merchant with its price.
        var before = Card.Select(t =>
        {
            var text = DelimitedReader.Parse(t.RawLine, ';')[0][4];
            return new Transaction
            {
                Date = t.Date, Bank = t.Bank, Account = t.Account.Replace(" card", ""), Description = t.Description, Counterparty = text,
                Amount = -Math.Abs(t.Amount), Currency = t.Currency, Reference = t.Reference, SourceFile = t.SourceFile, SourceLine = t.SourceLine, RawLine = t.RawLine,
            };
        }).ToList();
        var ids = TransactionId.ForFile(before);
        Assert.Equal(ids, TransactionId.ForFile(Card));
        var stored = before.Zip(ids, (t, id) => Workspace.StoredTransaction.From(t).ToTransaction(id, false)).ToList();
        Assert.Equal(Card.Select(t => (t.Account, t.Counterparty, t.Amount, t.IsCard)), stored.Select(t => (t.Account, t.Counterparty, t.Amount, t.IsCard)));
        Assert.Equal(ids, TransactionId.ForFile(Card, stored));
        // Reading a row that is right already changes nothing.
        Assert.Equal(Card.Select(t => t.Amount), Card.Zip(ids, (t, id) => Workspace.StoredTransaction.From(t).ToTransaction(id, false).Amount));
    }

    [Fact]
    public void A_card_is_one_whatever_the_order_of_the_columns()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, File.ReadLines(Fixture("seb-card-sample.csv")).Where(l => l != "").Select(l =>
            {
                var cut = l.IndexOf(';');
                return l[(cut + 1)..] + ";" + l[..cut];
            }));
            Assert.All(new SebCsvParser().Read(path).Transactions, t => Assert.True(t.IsCard));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Without_a_card_statement_the_repayment_is_left_to_the_user()
    {
        TestWorkspace.Add(_workspace, Repayment(122m));
        Assert.Equal((null, true, null), (_workspace.Row(0).CategoryId, _workspace.Row(0).NeedsReview, _workspace.Row(0).RepaysCard));
        Assert.Empty(CreditCards.Repayments([Repayment(122m)]));
    }
}
