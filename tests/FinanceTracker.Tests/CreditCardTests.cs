using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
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
        Assert.Equal(["SEB card …000001", "SEB card …000002"], Card.Select(t => t.Account).Distinct().Order());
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
        // Two repayments in February: both together aren't all of it, and the first can be for the card that the second is the total of.
        Assert.Equal((false, false), (_workspace.Row(6).IsTransfer, _workspace.Row(8).IsTransfer));
        using var other = TestWorkspace.With([.. Card, Repayment(122m), Repayment(122m, month: 3)]);
        var row = other.Row(6);
        // Also with the rule that leaves repayments for the user, and without asking for a missing statement.
        Assert.Equal((CategoryTree.OwnAccounts, RowSource.OwnAccount, false, false), (row.CategoryId, row.Source, row.IsOneSided, row.NeedsReview));
        // Of February the card has no rows, so nothing is known of March's.
        Assert.Equal((null, true, null), (other.Row(7).CategoryId, other.Row(7).NeedsReview, other.Row(7).RepaysCard));
    }

    [Fact]
    public void Only_a_repayment_that_adds_up_says_which_cards_a_transfer_is_for()
    {
        Add(Repayment(122m));
        using var other = TestWorkspace.With([.. Card, Repayment(100m)]);
        other.SetCategory(["r6"], CategoryTree.OwnAccounts);
        TransferSide card = new("SEB", Card[0].Account), bank = new("SEB", "");
        Assert.Contains(card, new TransferSides(_workspace.Input).To(_workspace.Row(6)));
        Assert.Equal([bank], new TransferSides(other.Input).To(other.Row(6)));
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
    public void It_keeps_a_rule_for_another_transfer()
    {
        using var other = TestWorkspace.With([.. Card, Repayment(122m)]);
        other.SaveRules([TestWorkspace.Rule("Krediitkaardi", CategoryTree.OwnAccounts, -1)]);
        Assert.Equal(CategoryTree.OwnAccounts, other.Row(6).CategoryId);
    }

    [Fact]
    public void What_an_event_leaves_out_does_not_count_twice()
    {
        Add(Repayment(100m));
        _workspace.SetCategory(["r5"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        _workspace.SetCategory(["r6"], LoanPrincipal);
        int Twice(bool leaveOutEvents) => MonthSummary.For(_workspace, new YearMonth(2026, 2), leaveOutEvents: leaveOutEvents).CardCountedTwice.Count;
        Assert.Equal((1, 1), (Twice(false), Twice(true)));
        // Either side of it. The card's fee is spending too, by a rule.
        foreach (string[] ids in new string[][] { ["r0", "r5"], ["r6"] })
        {
            var step = _workspace.SetEvent(ids, _workspace.AddEvent("Trip").Item2);
            Assert.Equal((1, 0), (Twice(false), Twice(true)));
            _workspace.Undo(step);
        }
    }

    [Fact]
    public void A_top_up_by_card_does_not_stand_in_for_a_transfer_of_the_same_amount()
    {
        const string seb = "EE000000000000000001", revolut = "LT000000000000000002";
        // The card has two of the day, and both came in.
        Add(TopUp(12).WithIbans(revolut, ""), TopUp(12).WithIbans(revolut, ""), TopUp(12, "Payment from Your Name").WithIbans(revolut, ""),
            Tx(-50m, "To Revolut", account: "SEB …0001", date: new DateOnly(2026, 1, 12)).WithIbans(seb, revolut));
        Assert.All(new[] { 2, 3, 6, 7, 8, 9 }, i => Assert.True(_workspace.Row(i).IsTransfer));
    }

    [Fact]
    public void A_top_up_into_an_account_for_investing_counts_as_invested()
    {
        const string revolut = "LT000000000000000002";
        Add(TopUp(12).WithIbans(revolut, ""), TopUp(12).WithIbans(revolut, ""));
        Assert.All(new[] { 2, 3, 6, 7 }, i => Assert.True(_workspace.Row(i).IsTransfer));
        _workspace.SetInvestingAccounts(new Dictionary<string, string?> { [revolut] = CategoryTree.Securities });
        Assert.All(new[] { 2, 3 }, i => Assert.Equal((CategoryTree.Securities, false), (_workspace.Row(i).CategoryId, _workspace.Row(i).NeedsReview)));
        Assert.All(new[] { 6, 7 }, i => Assert.Equal((true, false), (_workspace.Row(i).IsInsideInvesting, _workspace.Row(i).NeedsReview)));
        // The mark beats a rule for spending, and needs no category for transfers.
        var rule = _workspace.SaveRules([TestWorkspace.Rule("Revolut", TestWorkspace.Supermarket)]);
        Assert.All(new[] { 2, 3 }, i => Assert.Equal(CategoryTree.Securities, _workspace.Row(i).CategoryId));
        var deleted = _workspace.DeleteNode(CategoryTree.OwnAccounts, null, keepRules: true);
        Assert.All(new[] { 2, 3 }, i => Assert.Equal(CategoryTree.Securities, _workspace.Row(i).CategoryId));
        _workspace.Undo(deleted);
        _workspace.Undo(rule);
        // What the user says of the row itself goes above the mark.
        _workspace.SetCategory(["r2"], CategoryTree.OwnAccounts);
        Assert.Equal((CategoryTree.OwnAccounts, CategoryTree.Securities), (_workspace.Row(2).CategoryId, _workspace.Row(3).CategoryId));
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
    public void It_still_counts_twice_when_it_is_filed_as_earlier_ones_were()
    {
        Add(Repayment(100m), Repayment(90m, month: 1));
        _workspace.SetCategory(["r1"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        _workspace.SetCategory(["r7"], LoanPrincipal);
        Assert.NotEmpty(_workspace.Row(6).PastChoices);
        Assert.NotEmpty(_workspace.Row(6).RepaidCards);
        _workspace.SetCategory(["r6"], LoanPrincipal);
        Assert.Equal(["r6"], MonthSummary.For(_workspace, new YearMonth(2026, 2)).CardCountedTwice.Select(r => r.Id));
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
        _workspace.SaveRules([TestWorkspace.Rule("top-up", CategoryTree.SeedId("Income", "Income", "Salary"), 1)]);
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
                Date = t.Date, Bank = t.Bank, Account = SebCsvParser.LabelBefore(t.Account), Description = t.Description, Counterparty = text,
                Amount = -Math.Abs(t.Amount), Currency = t.Currency, Reference = t.Reference, SourceFile = t.SourceFile, SourceLine = t.SourceLine, RawLine = t.RawLine,
            };
        }).ToList();
        var ids = TransactionId.ForFile(before);
        Assert.Equal(ids, TransactionId.ForFile(Card));
        var stored = before.Zip(ids, (t, id) => Workspace.StoredTransaction.From(t).ToTransaction(id, false)).ToList();
        Assert.Equal(Card.Select(t => (t.Account, t.Counterparty, t.Description, t.Amount, t.IsCard)), stored.Select(t => (t.Account, t.Counterparty, t.Description, t.Amount, t.IsCard)));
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
            var rows = new SebCsvParser().Read(path).Transactions;
            Assert.All(rows, t => Assert.True(t.IsCard));
            Assert.Equal(TransactionId.ForFile(Card), TransactionId.ForFile(rows));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_mark_is_told_by_its_column_also_when_another_one_has_a_letter()
    {
        var lines = File.ReadLines(Fixture("seb-card-sample.csv")).Where(l => l != "").Select(l => l.Replace("\"\";\"\";\"d\"", "\"\";\"C\";\"d\"")).ToList();
        Assert.Contains(lines, l => l.Contains("\"C\";\"d\""));
        var ids = Read(lines, r => TransactionId.ForFile(r.Transactions));
        Assert.Equal(ids, Read(lines.Select(l => l[(l.IndexOf(';') + 1)..] + ";" + l[..l.IndexOf(';')]), r => TransactionId.ForFile(r.Transactions)));
    }

    // SEB lists a debit card's payments under the account, and again under the card with everything else the same.
    private static readonly string Header = File.ReadLines(Fixture("seb-card-sample.csv")).First();
    private const string DebitCard = "**** **** **** 0003", CurrentAccount = "EE000000000000000001";

    private static string[] DebitRows(string account) =>
    [
        Line(account, "05.01.2026", "LIDL", "40,63", "RO01", "04/01/2026 18:43 kaart...000003 LIDL/LIDL SAMPLE/EST #1"),
        Line(account, "07.01.2026", "Circle K", "9,00", "RO02", "06/01/2026 19:30 kaart...000003 Circle K/Tallinn/EST #2"),
        // Two equal ones on a day.
        Line(account, "07.01.2026", "Circle K", "9,00", "RO03", "06/01/2026 19:30 kaart...000003 Circle K/Tallinn/EST #2"),
        Line(account, "09.01.2026", "SAMPLE ATM", "60,00", "RO04", "VÄLJAMAKSE 09/01/2026 09:10 kaart...0003 #4"),
        Line(account, "12.01.2026", "RIMI", "3,50", "RO05", "RIMI/SM SAMPLE/EST #5", "C"),
    ];

    private static string Line(string account, string date, string name, string amount, string reference, string text, string mark = "D") =>
        $"\"{account}\";\"\";\"{date}\";\"\";\"{name}\";\"\";\"MK\";\"{mark}\";{amount};\"\";\"{reference}\";\"{text}\";0;\"EUR\";";

    private static ImportedFile Import(Workspace workspace, params IEnumerable<string> lines)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, lines.Prepend(Header));
            return new StatementImporter(workspace).Import(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertCountsOnce(Workspace workspace)
    {
        Assert.Equal((5, -115.13m), (workspace.Rows.Count, workspace.Rows.Sum(r => r.Tx.Amount)));
        Assert.All(workspace.Rows, r => Assert.Equal((false, CurrentAccount), (r.Tx.IsCard, r.Tx.AccountIban)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_debit_card_listed_under_its_account_too_counts_once(bool isAccountFirst)
    {
        string[] account = DebitRows(CurrentAccount), card = DebitRows(DebitCard);
        string[] both = isAccountFirst ? [.. account, .. card] : [.. card, .. account];
        var file = Import(_workspace, both);
        Assert.Equal((ImportStatus.Imported, 5, 0, 5), (file.Status, file.NewRowIds.Count, file.DuplicateRows, file.RowsListedTwice));
        AssertCountsOnce(_workspace);
        var again = Import(_workspace, both);
        Assert.Equal((ImportStatus.Imported, 0, 5, 5), (again.Status, again.NewRowIds.Count, again.DuplicateRows, again.RowsListedTwice));
        AssertCountsOnce(_workspace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_debit_card_and_its_account_can_come_in_separate_files(bool isAccountFirst)
    {
        string[] account = DebitRows(CurrentAccount), card = DebitRows(DebitCard);
        Assert.Equal(5, Import(_workspace, isAccountFirst ? account : card).NewRowIds.Count);
        var first = _workspace.Rows.Single(r => r.Tx.Amount == -40.63m);
        _workspace.SetCategory([first.Id], TestWorkspace.Restaurant);
        // It isn't stopped as a statement whose payments are there already, and brings nothing new.
        var second = Import(_workspace, isAccountFirst ? card : account);
        Assert.Equal((ImportStatus.Imported, 0, 5, 0), (second.Status, second.NewRowIds.Count, second.DuplicateRows, second.RowsListedTwice));
        AssertCountsOnce(_workspace);
        // What the user said of the copy that came first holds.
        Assert.Equal((TestWorkspace.Restaurant, true), (_workspace.Rows.Single(r => r.Tx.Amount == -40.63m) is var row ? row.CategoryId : null, row.IsUserCategory));
    }

    [Fact]
    public void A_credit_card_still_counts_next_to_a_debit_card()
    {
        // Its payments are 122.00 in January. The debit card's are no part of that.
        Import(_workspace, [.. DebitRows(CurrentAccount), .. DebitRows(DebitCard), .. File.ReadLines(Fixture("seb-card-sample.csv")).Skip(1),
            Line(CurrentAccount, "05.02.2026", "", "122,00", "RO09", "Krediitkaardi leping 0000/põhiosa/L0000")]);
        Assert.Equal((12, 6), (_workspace.Rows.Count, _workspace.Rows.Count(r => r.Tx.IsCard)));
        Assert.Equal((true, false), (_workspace.Rows.Single(r => r.Tx.Amount == -122m) is var repayment && repayment.IsTransfer, repayment.NeedsReview));
    }

    [Fact]
    public void A_debit_card_payment_read_later_leaves_no_gap()
    {
        string[] credit = [.. File.ReadLines(Fixture("seb-card-sample.csv")).Skip(1), Line(CurrentAccount, "05.02.2026", "", "122,00", "RO09", "Krediitkaardi leping 0000/põhiosa/L0000")];
        bool IsProven() => _workspace.Rows.Single(r => r.Tx.Amount == -122m).IsTransfer;
        Import(_workspace, [.. DebitRows(CurrentAccount).Select(l => l.Replace("40,63", "?")), .. DebitRows(DebitCard).Select(l => l.Replace("40,63", "?")), .. credit]);
        Assert.False(IsProven());
        Import(_workspace, [.. DebitRows(CurrentAccount), .. DebitRows(DebitCard)]);
        Assert.True(IsProven());
    }

    [Fact]
    public void A_debit_card_payment_that_was_read_under_its_account_is_no_gap()
    {
        Import(_workspace, [.. DebitRows(CurrentAccount), .. DebitRows(DebitCard).Select(l => l.Replace("40,63", "?")), .. File.ReadLines(Fixture("seb-card-sample.csv")).Skip(1),
            Line(CurrentAccount, "05.02.2026", "", "122,00", "RO09", "Krediitkaardi leping 0000/põhiosa/L0000")]);
        Assert.True(_workspace.Rows.Single(r => r.Tx.Amount == -122m).IsTransfer);
    }

    [Fact]
    public void A_debit_card_can_end_in_the_same_digits_as_its_account()
    {
        string[] account = DebitRows(CurrentAccount), card = DebitRows("**** **** **** 0001");
        foreach (string[][] files in new[] { new[] { (string[])[.. account, .. card] }, [[.. card, .. account]], [account, card], [card, account] })
        {
            using var workspace = new Workspace(new StateStore(":memory:"));
            foreach (var file in files)
                Import(workspace, file);
            AssertCountsOnce(workspace);
            Assert.Equal(10, workspace.Transactions.Count);
            foreach (var file in files)
                Assert.Empty(Import(workspace, file).NewRowIds);
            Assert.Equal(10, workspace.Transactions.Count);
        }
    }

    [Fact]
    public void Only_the_banks_reference_pairs_a_card_with_an_account()
    {
        Import(_workspace, [.. DebitRows(CurrentAccount).Take(1), .. DebitRows(DebitCard).Take(1).Select(l => l.Replace("RO01", "RO77"))]);
        Assert.Equal(2, _workspace.Rows.Count);
    }

    private static T Read<T>(IEnumerable<string> lines, Func<StatementParseResult, T> use)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, lines);
            return use(new SebCsvParser().Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_payment_that_could_not_be_read_leaves_the_repayment_open()
    {
        var lines = File.ReadLines(Fixture("seb-card-sample.csv")).Where(l => l != "").ToList();
        // What the rows that are left add up to.
        var broken = lines.Select((l, i) => i == 3 ? l.Replace("50,00;", "?;") : l).ToList();
        bool IsProven(IEnumerable<string> file, decimal amount) => Read(file, r => Assert.Single(CreditCards.Repayments([.. r.Transactions, Repayment(amount)])).IsProven);
        Assert.True(IsProven(lines, 122m));
        Assert.False(IsProven(broken, 72m));
        Assert.False(IsProven(lines.Select((l, i) => i == 3 ? l.Replace("12.01.2026", "?") : l), 72m));
        // Nor without the number of a card.
        Assert.False(IsProven(lines.Select((l, i) => i == 3 ? l.Replace("**** **** **00 0002", "") : l), 72m));
        Assert.False(IsProven(lines.Select((l, i) => i == 3 ? l.Replace("**** **** **00 0002", "?") : l), 72m));
        // Without anything that tells which payment it is, also not when it looks like a line of an account's balance.
        Assert.False(IsProven(lines.Select((l, i) => i == 3 ? l.Replace("12.01.2026", "").Replace("\"9000000003\";\"(50", "\"\";\"(50") : l), 72m));
        // Only its own month.
        Assert.True(IsProven(broken.Select((l, i) => i == 3 ? l.Replace("12.01.2026", "12.02.2026") : l), 72m));

        // In a month of which this file has nothing else, but another one does.
        Assert.False(Read(broken.Select(l => l.Replace("21.01.2026", "21.02.2026")), r => CreditCards.Repayments([.. r.Transactions.Where(t => t.Date.Month != 1), .. Card.Where(t => t.Date.Month == 1 && t.Reference != "9000000003"), Repayment(72m)]).Single(p => p.Month.Month == 1).IsProven));
    }

    [Fact]
    public void Only_the_payment_itself_closes_the_gap_it_left()
    {
        var folder = Directory.CreateTempSubdirectory("card").FullName;
        try
        {
            var lines = File.ReadLines(Fixture("seb-card-sample.csv")).Where(l => l != "").ToList();
            var importer = new StatementImporter(_workspace);
            void Import(string name, IEnumerable<string> file)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllLines(path, file);
                importer.Import(path);
            }
            bool IsProven(decimal amount) => Assert.Single(CreditCards.Repayments([.. _workspace.Rows.Select(r => r.Tx), Repayment(amount)])).IsProven;
            var others = lines.Where((_, i) => i != 3).ToList();
            // First without a sign of it.
            Import("part.csv", others);
            Assert.True(IsProven(72m));
            // One that was left out isn't in the total, so the repayment that has it stays open.
            var step = _workspace.SetLeftOut([_workspace.Rows.First(r => r.Tx.IsCard && r.Tx.Amount < 0).Id], true);
            Assert.False(IsProven(72m));
            _workspace.Undo(step);
            Assert.True(IsProven(72m));
            Import("broken.csv", lines.Select((l, i) => i == 3 ? l.Replace("50,00;", "?;") : l));
            Assert.False(IsProven(72m));
            // One that has all the others, and not this one.
            Import("again.csv", others);
            Assert.Equal((5, false), (_workspace.Rows.Count, IsProven(72m)));
            Import("all.csv", lines);
            Assert.Equal((6, true), (_workspace.Rows.Count, IsProven(122m)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_repayment_that_does_not_add_up_is_not_offered_as_the_other_side_of_an_equal_amount()
    {
        Add(Repayment(77m), Tx(77m, "FRIEND EXAMPLE", account: "Account B", date: new DateOnly(2026, 2, 5)), Tx(-88m, "QUIBBLE", account: "SEB …0001", date: new DateOnly(2026, 2, 5)), Tx(88m, "FRIEND EXAMPLE", account: "Account B", date: new DateOnly(2026, 2, 5)));
        Assert.NotNull(_workspace.Row(6).RepaysCard);
        Assert.Equal([true, true, false, false], new[] { 6, 7, 8, 9 }.Select(i => _workspace.Row(i).LikelyTransfer is null));
    }

    [Fact]
    public void On_an_account_the_mark_alone_says_which_way_it_went()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, File.ReadLines(Fixture("seb-card-sample.csv")).Select(l => l.Replace("**** **** **00 0001", "EE000000000000000001")));
            var rows = new SebCsvParser().Read(path).Transactions;
            Assert.All(rows.Where(t => !t.IsCard), t => Assert.True(t.Amount < 0));
            Assert.Contains(rows, t => t.IsCard && t.Amount > 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_payment_without_number_and_text_keeps_the_id_it_had()
    {
        // The bank's line with both left out. Then the name stood in for the text, price and town included.
        var card = Card[1];
        var fields = DelimitedReader.Parse(card.RawLine, ';')[0];
        (fields[10], fields[11]) = ("", "");
        Transaction Row(string account, string name) => new()
        {
            Date = card.Date, Bank = card.Bank, Account = account, Description = name, Counterparty = name, Amount = card.Amount, Currency = card.Currency,
            RawLine = string.Join(';', fields.Select(f => $"\"{f}\"")),
        };
        var (before, now) = (Row(SebCsvParser.LabelBefore(card.Account), fields[4]), Row(card.Account, "QUIBBLE TOURS"));
        var id = Assert.Single(TransactionId.ForFile([before]));
        var stored = Workspace.StoredTransaction.From(before).ToTransaction(id, false);
        Assert.Equal(("QUIBBLE TOURS", "QUIBBLE TOURS"), (stored.Description, stored.Counterparty));
        Assert.Equal(id, Assert.Single(TransactionId.ForFile([now], [stored])));
    }

    [Fact]
    public void A_split_from_when_money_back_was_read_as_a_payment_is_turned_round()
    {
        var groceries = CategoryTree.SeedId("Spending", "Groceries", "Supermarket");
        // Row 4 is 1234.50 back.
        Add();
        _workspace.Split(_workspace.Row(4), [new(groceries, null, 1000m), new(LoanPrincipal, null, 234.5m)]);
        var input = _workspace.Input;
        var old = new Dictionary<string, Assignment>(input.Assignments) { ["r4"] = new Assignment { Split = [new(groceries, null, -1000m), new(LoanPrincipal, null, -234.5m)] } };
        var row = LedgerBuilder.Build(input with { Assignments = old }).Single(r => r.Id == "r4");
        Assert.Equal([(groceries, 1000m), (LoanPrincipal, 234.5m)], row.Parts.Select(p => (p.CategoryId!, p.Amount)));
    }

    [Fact]
    public void Filing_one_side_does_not_prove_which_the_other_is()
    {
        Add(TopUp(12));
        _workspace.SetCategory(["r2"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        Assert.False(_workspace.Row(3).IsTransfer);
        Assert.False(_workspace.Row(6).IsTransfer);
    }

    [Fact]
    public void A_top_up_keeps_its_other_side_from_an_equal_transfer()
    {
        Add(TopUp(13), TopUp(13), Tx(50m, "Own", account: "SEB …0002", date: Card[2].Date));
        _workspace.SetCategory(["r8"], CategoryTree.OwnAccounts);
        Assert.Equal(["Personal Account (EUR)", "Personal Account (EUR)"], new[] { 2, 3 }.Select(i => _workspace.Row(i).OtherSide!.Tx.Account));
        Assert.True(_workspace.Row(8).IsOneSided);
    }

    [Fact]
    public void Top_ups_go_by_the_order_of_their_dates()
    {
        Transaction Left(int day) => Tx(-7m, "", "Revolut**0000*", "SEB card …0001", date: new DateOnly(2026, 1, day));
        Assert.Equal(2, CreditCards.TopUps([Left(2), Left(3), TopUp(1, amount: 7m), TopUp(2, amount: 7m)]).Count);
        Assert.Empty(CreditCards.TopUps([Left(2), Left(4), TopUp(1, amount: 7m), TopUp(2, amount: 7m)]));
    }

    [Fact]
    public void Only_the_card_a_repayment_is_for_can_count_twice()
    {
        // The repayment is all of the second card, whose payment nobody has filed. Only the first one's fee is.
        TestWorkspace.Add(_workspace, Card[0], Card[1], Repayment(1234.5m));
        _workspace.SetCategory(["r0"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        _workspace.SetCategory(["r2"], LoanPrincipal);
        Assert.Equal([Card[1].Account], _workspace.Row(2).RepaidCards);
        Assert.Empty(MonthSummary.For(_workspace, new YearMonth(2026, 2)).CardCountedTwice);
        // One that adds up to nothing can be for either.
        using var open = TestWorkspace.With(Card[0], Card[1], Repayment(100m));
        open.SetCategory(["r0"], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
        open.SetCategory(["r2"], LoanPrincipal);
        Assert.Single(MonthSummary.For(open, new YearMonth(2026, 2)).CardCountedTwice);
    }

    [Fact]
    public void A_third_agreement_does_not_settle_what_two_leave_open()
    {
        Assert.All(CreditCards.Repayments([.. Card, Repayment(122m), Repayment(2m, agreement: "0001")]), r => Assert.False(r.IsProven));
        Assert.All(CreditCards.Repayments([.. Card, Repayment(122m), Repayment(2m, agreement: "0001"), Repayment(2m, agreement: "0002")]), r => Assert.False(r.IsProven));
    }

    [Fact]
    public void Without_a_card_statement_the_repayment_is_left_to_the_user()
    {
        TestWorkspace.Add(_workspace, Repayment(122m));
        Assert.Equal((null, true, null), (_workspace.Row(0).CategoryId, _workspace.Row(0).NeedsReview, _workspace.Row(0).RepaysCard));
        Assert.Empty(CreditCards.Repayments([Repayment(122m)]));
    }

    private static Transaction Paid(decimal amount, string card) => Tx(-amount, "SHOP", account: "SEB card …" + card, date: new DateOnly(2026, 1, 9));

    [Fact]
    public void Another_agreement_that_can_be_for_some_of_the_cards_leaves_it_open()
    {
        Transaction[] cards = [Paid(30m, "000001"), Paid(70m, "000002"), Paid(120m, "000003")];
        bool[] Proven(params Transaction[] repayments) => CreditCards.Repayments([.. cards, .. repayments]).Select(r => r.IsProven).ToArray();
        Assert.Equal([true], Proven(Repayment(220m)));
        Assert.Equal([false, false], Proven(Repayment(220m), Repayment(100m, agreement: "0001")));
        Assert.Equal([false, false, false], Proven(Repayment(220m), Repayment(50m, agreement: "0001"), Repayment(70.0m, agreement: "0001")));
        Assert.Equal([true, false], Proven(Repayment(220m), Repayment(55m, agreement: "0001")));
        Assert.Equal([false, false], Proven(Repayment(30m), Repayment(100m, agreement: "0001")));
        Assert.Equal([true, true, true], Proven(Repayment(30m), Repayment(70m, agreement: "0001"), Repayment(120m, agreement: "0002")));
        // The first can be a part of the second card's, however the bank writes the agreement.
        Assert.Equal([false, false], CreditCards.Repayments([Paid(30m, "000001"), Paid(120m, "000002"), Repayment(30m),
            Tx(-90m, "KREDIITKAARDI LEPING 0000/PÕHIOSA/L0000", account: "SEB …0001", date: new DateOnly(2026, 2, 5))]).Select(r => r.IsProven));
        Assert.Equal([false, false], CreditCards.Repayments([Paid(30m, "000001"), Paid(120m, "000002"), Repayment(30m), Repayment(90m)]).Select(r => r.IsProven));
        // Two agreements are never added up, so they can't be for the first card together.
        Assert.Equal([true, false, false], Proven(Repayment(30m), Repayment(10m, agreement: "0001"), Repayment(20m, agreement: "0002")));
        // Nor is one payment for a card when it is what two others add up to.
        Assert.Equal([false], CreditCards.Repayments([Paid(30m, "000001"), Paid(90m, "000002"), Paid(120m, "000003"), Repayment(120m)]).Select(r => r.IsProven));
        Assert.Equal([true, true], CreditCards.Repayments([Paid(30m, "000001"), Paid(30m, "000002"), Repayment(30m), Repayment(30m, agreement: "0001")]).Select(r => r.IsProven));
        // One card's total, which two others add up to as well.
        Assert.Equal([false, false, false], Proven(Repayment(120m), Repayment(80m, agreement: "0001"), Repayment(40m, agreement: "0001")));
    }

    [Fact]
    public void A_repayment_that_two_cards_come_to_is_not_shown_as_either()
    {
        using var w = TestWorkspace.With(Paid(30m, "000001"), Paid(30m, "000002"), Repayment(30m), Repayment(30m, agreement: "0001"));
        var sides = new TransferSides(w.Input);
        Assert.All(new[] { w.Row(2), w.Row(3) }, r =>
        {
            Assert.True(r.IsTransfer);
            Assert.Equal([new("SEB", "")], sides.To(r));
        });
        using var one = TestWorkspace.With(Paid(30m, "000001"), Paid(70m, "000002"), Repayment(30m), Repayment(70m, agreement: "0001"));
        sides = new TransferSides(one.Input);
        Assert.Equal([true, false], one.Rows.Where(r => r.IsTransfer).Select(r => sides.To(r).Contains(new("SEB", "SEB card …000001"))));
        // Two payments under one agreement cover both cards, but not each of them both.
        using var together = TestWorkspace.With(Paid(30m, "000001"), Paid(30m, "000002"), Repayment(30m), Repayment(30m));
        sides = new TransferSides(together.Input);
        Assert.Equal([true, true], together.Rows.Where(r => r.Tx.Account == "SEB …0001").Select(r => r.IsTransfer && sides.To(r) is [("SEB", "", "")]));
        Assert.DoesNotContain(together.Rows, r => r.IsTransfer && sides.To(r).Contains(new("SEB", "SEB card …000001")));
        // A card that comes to nothing, as what was bought with it went back, can have had no part in it.
        using var nothing = TestWorkspace.With(Paid(60m, "000001"), Paid(30m, "000002"), Paid(-30m, "000002"), Repayment(60m));
        sides = new TransferSides(nothing.Input);
        Assert.True(nothing.Row(3).IsTransfer);
        Assert.Equal([new("SEB", "")], sides.To(nothing.Row(3)));
        // One payment for all of them is known, equal or not.
        using var all = TestWorkspace.With(Paid(30m, "000001"), Paid(30m, "000002"), Repayment(60m));
        Assert.Contains(new("SEB", "SEB card …000002"), new TransferSides(all.Input).To(all.Row(2)));
    }

    [Fact]
    public void The_users_own_name_does_not_settle_a_repayment()
    {
        Add(Tx(-100m, "Krediitkaardi leping 0000/põhiosa/L0000", "FRIEND EXAMPLE", "SEB …0001", date: new DateOnly(2026, 2, 5)), Tx(-7m, "Move", "FRIEND EXAMPLE", "SEB …0001", date: new DateOnly(2026, 2, 5)));
        _workspace.OwnNames = ["Friend Example"];
        Assert.Equal((false, true, true), (_workspace.Row(6).IsTransfer, _workspace.Row(6).NeedsReview, _workspace.Row(7).IsTransfer));
    }

    [Fact]
    public void An_approved_suggestion_is_not_filed_as_a_top_up_later()
    {
        Add(TopUp(12), TopUp(13));
        var input = _workspace.Input;
        var groceries = CategoryTree.SeedId("Spending", "Groceries", "Supermarket");
        var approved = new Dictionary<string, Assignment>(input.Assignments) { ["r2"] = new Assignment { Suggestion = new Suggestion(groceries, Confidence.High, "", []), Reviewed = true } };
        Assert.Equal(groceries, LedgerBuilder.Build(input with { Assignments = approved }).Single(r => r.Id == "r2").CategoryId);
    }

    [Fact]
    public void Interest_is_no_repayment()
    {
        Assert.Empty(CreditCards.Repayments([.. Card, Tx(-122m, "Krediitkaardi leping 0000/intress/L0000", account: "SEB …0001", date: new DateOnly(2026, 2, 5))]));
    }

    [Fact]
    public void A_transfer_rule_neither_settles_nor_pairs_one_that_does_not_add_up()
    {
        Add(Repayment(100m), Tx(100m, "Transfer to own account", account: "SEB …0002", date: new DateOnly(2026, 2, 6)));
        _workspace.SaveRules([TestWorkspace.Rule("Krediitkaardi", CategoryTree.OwnAccounts, -1)]);
        _workspace.SetCategory(["r7"], CategoryTree.OwnAccounts);
        Assert.Equal((true, true, null), (_workspace.Row(6).IsTransfer, _workspace.Row(6).NeedsReview, _workspace.Row(6).PairId));
        Assert.True(_workspace.Row(7).IsOneSided);
        _workspace.SetCategory(["r6"], CategoryTree.OwnAccounts);
        Assert.Equal((false, null), (_workspace.Row(6).NeedsReview, _workspace.Row(6).PairId));
    }

    [Fact]
    public void One_split_as_earlier_ones_were_still_needs_review()
    {
        var groceries = CategoryTree.SeedId("Spending", "Groceries", "Supermarket");
        Add(Repayment(100m), Repayment(100m, month: 1, day: 5), Repayment(100m, month: 1, day: 6));
        _workspace.SaveRules([TestWorkspace.Rule("Krediitkaardi", LoanPrincipal, -1)]);
        foreach (var i in new[] { 7, 8 })
            _workspace.Split(_workspace.Row(i), [new(groceries, null, -60m), new(LoanPrincipal, null, -40m)]);
        Assert.Equal((true, true), (_workspace.Row(6).IsSplit, _workspace.Row(6).NeedsReview));
        Assert.False(_workspace.Row(7).NeedsReview);
    }

    [Fact]
    public void What_the_partner_paid_back_is_no_side_of_a_top_up()
    {
        Add(TopUp(12), TopUp(13));
        _workspace.StartSharing("Sam", Ratio.Half);
        Assert.True(_workspace.Row(2).IsTransfer);
        _workspace.SetPayingBack(["r6"], true);
        // Nothing says which of the two that left was the other one's.
        Assert.All(new[] { 2, 3, 6, 7 }, i => Assert.False(_workspace.Row(i).IsTransfer));
    }

    [Fact]
    public void A_top_up_from_a_statement_with_gaps_proves_nothing()
    {
        Assert.Equal(2, CreditCards.TopUps([.. Card, TopUp(12), TopUp(13)]).Count);
        Assert.Empty(CreditCards.TopUps([.. Card, TopUp(12), TopUp(13).AsDoubtful()]));
    }

    [Fact]
    public void A_top_up_that_names_another_card_is_not_from_this_one()
    {
        var card = Card.Where(t => t.Counterparty == "Revolut**0000*").Take(1).ToList();
        var end = card[0].Account[^4..];
        Assert.Single(CreditCards.TopUps([.. card, TopUp(12, $"Top-up by *{end}")]));
        Assert.Empty(CreditCards.TopUps([.. card, TopUp(12, "Top-up by *9999")]));
        Assert.False(CreditCards.CanBeTopUp(card[0], TopUp(12, "Top-up by *9999")));
        // It isn't one of those that this payment could be either.
        Assert.Single(CreditCards.TopUps([.. card, TopUp(12), TopUp(12, "Top-up by *9999")]));
    }

    [Fact]
    public void A_phones_number_for_a_card_is_of_one_card()
    {
        Transaction Out(int day, decimal amount, string account) => Tx(-amount, counterparty: "Revolut**0000*", account: account, date: new DateOnly(2026, 1, day));
        Transaction[] rows = [Out(2, 10m, "SEB card …000001"), TopUp(2, amount: 10m), Out(8, 20m, "SEB card …000001"), TopUp(8, amount: 20m), Out(15, 30m, "SEB card …000002"), TopUp(15, amount: 30m)];
        Assert.Equal([10m, 20m], CreditCards.TopUps(rows).Select(p => p.Arrived.Amount).Order());
        Assert.Equal(3, CreditCards.TopUps([.. rows[..5], TopUp(15, "Google Pay top-up by *1111", 30m)]).Count);
        Assert.Empty(CreditCards.TopUps([.. rows[2..]]));
        // Seen twice with each of the two, it can be of either.
        Assert.Empty(CreditCards.TopUps([.. rows, Out(22, 40m, "SEB card …000002"), TopUp(22, amount: 40m)]));
    }

    [Fact]
    public void A_payment_missing_in_the_next_month_can_be_the_one_that_arrived()
    {
        Transaction Out(int month, int day, decimal amount, string unread = "") => Tx(-amount, counterparty: "Revolut**0000*", account: "SEB card …000001", date: new DateOnly(2026, month, day)).WithUnread(unread);
        var arrived = Tx(50m, "Apple Pay top-up by *0000", account: "Personal Account (EUR)", bank: "Revolut", date: new DateOnly(2026, 2, 1));
        Assert.Single(CreditCards.TopUps([Out(1, 31, 50m), arrived]));
        Assert.Empty(CreditCards.TopUps([Out(1, 31, 50m), Out(2, 20, 7m, "2026-02|1"), arrived]));
        Assert.Single(CreditCards.TopUps([Out(1, 31, 50m), Out(3, 20, 7m, "2026-03|1"), arrived]));
    }

    [Fact]
    public void Repayments_of_one_agreement_belong_together_however_it_is_spaced()
    {
        Transaction Spent(decimal amount, string card) => Tx(-amount, "PLUMFIELD", account: card, date: new DateOnly(2026, 1, 12));
        Transaction Paid(decimal amount, string agreement) => Tx(-amount, $"Krediitkaardi leping {agreement}/põhiosa/L0000", account: "SEB …0001", date: new DateOnly(2026, 2, 5));
        var cards = new[] { Spent(30m, "SEB card …000001"), Spent(120m, "SEB card …000002") };
        foreach (var second in new[] { "0000", "0000 " })
            Assert.DoesNotContain(CreditCards.Repayments([.. cards, Paid(30m, "0000"), Paid(90m, second)]), r => r.IsProven);
    }

    [Fact]
    public void Another_card_with_the_same_amounts_is_not_the_same_statement()
    {
        List<Transaction> Of(string card) => Enumerable.Range(1, 4).Select(d => Tx(-10m * d, "PLUMFIELD", account: card, date: new DateOnly(2026, 1, d)).WithId($"{card}{d}")).ToList();
        Assert.Null(FinanceTracker.Importing.RepeatedStatement.Find(Of("SEB card …000002"), Of("SEB card …000001")));
        Assert.NotNull(FinanceTracker.Importing.RepeatedStatement.Find(Of("SEB …0002"), Of("SEB …0001")));
    }

    [Fact]
    public void Two_transfers_of_different_cards_are_no_pair()
    {
        var card = Tx(-50m, counterparty: "Revolut**0000*", account: "SEB card …001111", date: new DateOnly(2026, 1, 12));
        Assert.Empty(new TransferMatcher().Pair([card, TopUp(12, "Top-up by *2222")]));
        Assert.Single(new TransferMatcher().Pair([card, TopUp(12, "Top-up by *1111")]));
    }

    [Fact]
    public void Equal_top_ups_of_a_day_go_by_the_card_they_name()
    {
        Transaction Out(string account) => Tx(-50m, counterparty: "Revolut**0000*", account: account, date: new DateOnly(2026, 1, 12));
        var pairs = CreditCards.TopUps([Out("SEB card …001111"), Out("SEB card …002222"), TopUp(12, "Top-up by *2222"), TopUp(12, "Top-up by *1111")]);
        Assert.Equal(2, pairs.Count);
        Assert.All(pairs, p => Assert.Equal(p.Card.Account[^4..], p.Arrived.Description[^4..]));
    }

    [Fact]
    public void What_was_sent_to_an_account_did_not_arrive_by_card()
    {
        var sent = Tx(-50m, "OWN", account: "SEB …0001", date: new DateOnly(2026, 1, 12)).WithIbans("EE000000000000000001", "LT000000000000000002");
        var byCard = TopUp(12).WithIbans("LT000000000000000002", "");
        var arrived = TopUp(12, "Payment from me").WithIbans("LT000000000000000002", "");
        Assert.Empty(OtherSides.Find([sent], [byCard], new OwnAccounts([sent, byCard])));
        Assert.Single(OtherSides.Find([sent], [arrived], new OwnAccounts([sent, arrived])));
        Assert.Same(arrived, Assert.Single(OtherSides.Find([sent], [byCard, arrived], new OwnAccounts([sent, byCard, arrived]))).Other);
    }

    [Fact]
    public void A_statement_without_a_row_that_could_be_read_still_leaves_its_month_open()
    {
        var path = Path.GetTempFileName();
        try
        {
            var lines = File.ReadLines(Fixture("seb-card-sample.csv")).Where(l => l != "").ToList();
            var importer = new StatementImporter(_workspace);
            File.WriteAllLines(path, lines.Where((_, i) => i != 3));
            importer.Import(path);
            bool IsProven() => Assert.Single(CreditCards.Repayments([.. _workspace.Rows.Select(r => r.Tx), Repayment(72m)])).IsProven;
            Assert.True(IsProven());
            File.WriteAllLines(path, [lines[0], lines[3].Replace("50,00;", "?;")]);
            var file = importer.Import(path);
            Assert.Equal((0, false, true), (file.Rows.Count, IsProven(), file.HasCardGaps));
            importer.UndoImports([file]);
            Assert.Equal((true, false), (IsProven(), file.HasCardGaps));
            // Without a month nothing is known of any.
            File.WriteAllLines(path, [lines[0], lines[3].Replace("12.01.2026", "?")]);
            importer.Import(path);
            Assert.True(IsProven());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Money_back_on_one_card_leaves_the_repayment_of_another_open()
    {
        Transaction On(string account, decimal amount) => Tx(amount, "QUIBBLE", account: account, date: new DateOnly(2026, 1, 10));
        bool IsProven(params Transaction[] cards) => Assert.Single(CreditCards.Repayments([.. cards, Repayment(50m)])).IsProven;
        Assert.True(IsProven(On("SEB card …000001", -50m), On("SEB card …000002", -80m)));
        Assert.False(IsProven(On("SEB card …000001", -50m), On("SEB card …000002", 80m)));
        // Both together are what was repaid.
        Assert.True(IsProven(On("SEB card …000001", -130m), On("SEB card …000002", 80m)));
    }

    [Fact]
    public void What_two_PCs_could_not_read_is_missing_on_both()
    {
        var folder = Directory.CreateTempSubdirectory("card").FullName;
        try
        {
            var lines = File.ReadLines(Fixture("seb-card-sample.csv")).Where(l => l != "").ToList();
            string Without(string name, int row)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllLines(path, lines.Where((_, i) => i is not (3 or 4) || i == row).Select((l, i) => i == 3 ? l.Replace("50,00;", "?;") : l));
                return path;
            }
            var (first, second) = (Without("a.csv", 3), Without("b.csv", 4));
            using var other = new Workspace(new StateStore(":memory:"));
            new StatementImporter(_workspace).Import(first);
            new StatementImporter(other).Import(second);
            // The rows are the same, so of those only what the second one wrote is left.
            var rows = other.Rows.Select(r => other.Transaction(r.Id)!).ToList();
            _workspace.AddImport(other.Imports.Single(), rows);
            Assert.Equal(4, _workspace.Rows.Count);
            var missing = _workspace.Rows.Select(r => r.Tx).Where(t => t.Unread != "").SelectMany(t => t.Unread.Split('\n')).Distinct();
            Assert.Equal(["2026-01|9000000003", "2026-01|9000000004"], missing.Order());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Only_a_card_payment_to_Revolut_can_be_the_other_side_of_a_filed_top_up()
    {
        var shop = Tx(-50m, "SHOP", account: "SEB …0002", date: new DateOnly(2026, 1, 12));
        Add(TopUp(12), shop);
        _workspace.SaveRules([TestWorkspace.Rule("top-up", CategoryTree.SeedId("Income", "Income", "Salary"), 1)]);
        Assert.Null(_workspace.Row(7).LikelyTransfer);
        Assert.NotNull(_workspace.Row(2).LikelyTransfer);
    }

    [Fact]
    public void Two_cards_that_end_the_same_are_two()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, File.ReadLines(Fixture("seb-card-sample.csv")).Select(l => l.Replace("**00 0002", "**01 0001")));
            var rows = new SebCsvParser().Read(path).Transactions;
            Assert.Equal(["SEB card …000001", "SEB card …010001"], rows.Select(t => t.Account).Distinct().Order(StringComparer.Ordinal));
            Assert.All(rows, t => Assert.Equal("SEB …0001", SebCsvParser.LabelBefore(t.Account)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Equal_payments_of_two_cards_that_end_the_same_are_two()
    {
        var ids = TransactionId.ForFile([Paid(30m, "000001"), Paid(30m, "010001")]);
        Assert.Equal(2, ids.Distinct().Count());
        // Also in separate files.
        Assert.Equal(ids[1], Assert.Single(TransactionId.ForFile([Paid(30m, "010001")], [Paid(30m, "000001").WithId(ids[0])])));
    }

    [Fact]
    public void An_unproven_repayment_is_no_side_of_a_move_between_accounts()
    {
        const string One = "EE000000000000000001", Two = "EE000000000000000002";
        var repayment = Repayment(100m).WithIbans(One, Two);
        var back = Tx(100m, "Move", account: "SEB …0002", date: new DateOnly(2026, 2, 6)).WithIbans(Two, One);
        Add(repayment, back);
        _workspace.SetCategory(["r7"], CategoryTree.OwnAccounts);
        Assert.Equal((false, true, true), (_workspace.Row(6).IsTransfer, _workspace.Row(6).NeedsReview, _workspace.Row(6).IsDoubtfulRepayment));
    }

    [Fact]
    public void A_card_that_was_joint_before_the_app_knew_cards_still_is()
    {
        TestWorkspace.Add(_workspace, Paid(30m, "000001"), Paid(70m, "010001"), Paid(20m, "000002"));
        _workspace.StartSharing("Sam", Ratio.Half);
        _workspace.SetJoint("SEB", "SEB …0001", true);
        bool[] Joint() => Enumerable.Range(0, 3).Select(i => _workspace.Sharing.IsJoint(_workspace.Row(i).Tx)).ToArray();
        Assert.Equal([true, true, false], Joint());
        var undo = _workspace.SetJoint("SEB", "SEB card …000001", false);
        Assert.Equal([false, true, false], Joint());
        // An older version takes any value of this for joint.
        Assert.Null(_workspace.GetSetting("joint:SEB|SEB card …000001"));
        // Each card is said for itself, so that two PCs can each change one.
        var both = _workspace.SetJoint("SEB", "SEB card …010001", false);
        // Also when the old name's setting only arrives later.
        _workspace.SetJoint("SEB", "SEB …0001", false);
        _workspace.SetJoint("SEB", "SEB …0001", true);
        Assert.Equal([false, false, false], Joint());
        _workspace.Undo(both);
        _workspace.Undo(undo);
        Assert.Equal([true, true, false], Joint());
        // Not when there is an account of that name, which it is about.
        using var account = TestWorkspace.With(Paid(30m, "000001"), Tx(-5m, "SHOP", account: "SEB …0001"));
        account.StartSharing("Sam", Ratio.Half);
        account.SetJoint("SEB", "SEB …0001", true);
        Assert.Equal((false, true), (account.Sharing.IsJoint(account.Row(0).Tx), account.Sharing.IsJoint(account.Row(1).Tx)));
    }
}
