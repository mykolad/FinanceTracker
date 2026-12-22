using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Revolut's single-account statement, and the same transactions in its consolidated one.</summary>
public sealed class RevolutAccountCsvParserTests : IDisposable
{
    private const string Header = "Type,Product,Started Date,Completed Date,Description,Amount,Fee,Currency,State,Balance\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("ft-revolut").FullName;
    private readonly Workspace _workspace = new(new StateStore(":memory:"));
    private readonly RevolutAccountCsvParser _parser = new();

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_folder, true);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private ImportedFile Import(string path) => new StatementImporter(_workspace).Import(path);

    [Fact]
    public void Each_layout_is_read_by_its_own_parser()
    {
        Assert.True(_parser.CanParse(RevolutAccountSample));
        Assert.False(_parser.CanParse(RevolutSample));
        Assert.False(_parser.CanParse(SebSample));
        Assert.False(new RevolutCsvParser().CanParse(RevolutAccountSample));
    }

    [Fact]
    public void Rows_have_the_booking_date_and_the_fee_taken_off_and_cancelled_ones_are_left_out()
    {
        var result = _parser.Read(RevolutAccountSample);
        Assert.Equal(7, result.Transactions.Count);
        Assert.Empty(result.Problems);
        Assert.DoesNotContain(result.Transactions, t => t.Description == "Circle K");
        Assert.Equal((new DateOnly(2026, 1, 10), -10.99m), result.Transactions.Where(t => t.Description == "Spotify").Select(t => (t.Date, t.Amount)).Single());
        Assert.Equal(["Revolut Personal Account (EUR)", "Revolut Pockets (EUR)"], result.Transactions.Select(t => t.Account).Distinct());
        Assert.All(result.BalanceChecks, c => Assert.True(c.Passed));
        Assert.Equal([(1000m, 2493.81m), (0m, 120m)], result.BalanceChecks.Select(c => (c.Opening, c.Closing)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_statements_together_have_each_transaction_once(bool consolidatedFirst)
    {
        string[] files = consolidatedFirst ? [RevolutSample, RevolutAccountSample] : [RevolutAccountSample, RevolutSample];
        Import(files[0]);
        var second = Import(files[1]);

        Assert.Equal(9, _workspace.Rows.Count);
        Assert.Equal(7, second.DuplicateRows);
        Assert.Equal(consolidatedFirst ? 0 : 2, second.NewRowIds.Count);
        // Only the consolidated statement knows the pocket's name, whichever came first.
        Assert.Equal(["Revolut Holiday (EUR)", "Revolut Personal Account (EUR)", "Revolut Personal Account (USD)"],
            _workspace.Rows.Select(r => r.Tx.Account).Distinct().Order());
    }

    [Fact]
    public void The_consolidated_statement_gives_the_banks_category_whichever_came_first()
    {
        Import(RevolutAccountSample);
        Assert.Equal("", _workspace.Rows.Single(r => r.Tx.Description == "Lidl").Tx.BankCategory);
        Assert.Equal("Top up", _workspace.Rows.Single(r => r.Tx.Description == "Top up by *0000").Tx.BankCategory);
        Import(RevolutSample);
        Assert.Equal("Groceries", _workspace.Rows.Single(r => r.Tx.Description == "Lidl").Tx.BankCategory);
    }

    [Fact]
    public void What_the_user_said_about_either_version_of_a_row_counts_and_can_be_undone()
    {
        Import(RevolutAccountSample);
        var id = _workspace.Rows.Single(r => r.Tx.Description == "Booking.com").Id;
        _workspace.SetTag([id], "Private");
        Import(RevolutSample);
        var row = _workspace.Rows.Single(r => r.Tx.Description == "Booking.com");
        Assert.Equal(("Revolut Holiday (EUR)", "Private"), (row.Tx.Account, row.Tag));

        var undo = _workspace.SetTag([row.Id], "Shared");
        Assert.Equal("Shared", Booking().Tag);
        _workspace.Undo(undo);
        Assert.Equal("Private", Booking().Tag);
        // Cleared means cleared: the older choice for the other version doesn't come back.
        _workspace.SetTag([row.Id], null);
        Assert.False(Booking().IsUserTag);

        LedgerRow Booking() => _workspace.Rows.Single(r => r.Tx.Description == "Booking.com");
    }

    private static Transaction Payment(string id, string account, bool isBrief = false, decimal? balance = null) => new()
    {
        BalanceAfter = balance,
        Id = id, Date = new DateOnly(2026, 1, 5), Bank = "Revolut", Account = $"Revolut {account} (EUR)", Description = "SHOP", Counterparty = "SHOP",
        Amount = -5m, Currency = "EUR", IsBrief = isBrief,
    };

    [Fact]
    public void Equal_payments_from_different_accounts_are_never_taken_for_one()
    {
        static string[] Covered(params Transaction[] rows) => RevolutAccounts.Pair(rows).Select(p => p.Brief.Id).ToArray();
        var (one, two) = (Payment("b1", "Pockets", isBrief: true), Payment("b2", "Pockets", isBrief: true));

        Assert.Equal(2, Parsing.TransactionId.ForFile([Payment("", "Holiday")]).Concat(Parsing.TransactionId.ForFile([Payment("", "Bills")])).Distinct().Count());
        Assert.Equal(["b1", "b2"], Covered(one, two, Payment("f1", "Holiday"), Payment("f2", "Bills")));
        // Only one pocket is known by name, so the other payment stays.
        Assert.Equal(["b1"], Covered(one, two, Payment("f1", "Holiday")));
        // A pocket can be called anything, "Holiday Account" included.
        Assert.Equal(["b1"], Covered(one, Payment("f1", "Holiday Account")));
        Assert.Empty(Covered(one, Payment("f1", "Personal Account"), Payment("f2", "Joint Account")));
        Assert.Empty(Covered(Payment("b3", "Personal Account", isBrief: true), Payment("f1", "Holiday")));
    }

    [Fact]
    public void Two_PCs_that_imported_different_layouts_agree_after_a_sync()
    {
        using var other = new Workspace(new StateStore(":memory:"));
        Import(RevolutSample);
        new StatementImporter(other).Import(RevolutAccountSample);
        _workspace.Sync.Connect(_folder);
        other.Sync.Connect(_folder);
        foreach (var w in new[] { _workspace, other, _workspace })
        {
            var job = w.Sync.Prepare()!;
            job.Run();
            w.FinishSync(job);
        }
        foreach (var w in new[] { _workspace, other })
        {
            Assert.Equal(9, w.Rows.Count);
            Assert.DoesNotContain(w.Rows, r => r.Tx.IsBrief);
        }
    }

    [Fact]
    public void A_missing_row_blocks_the_file()
    {
        var lines = File.ReadAllLines(RevolutAccountSample).Where(l => !l.Contains("Top up")).ToList();
        Assert.Equal(ImportStatus.Blocked, Import(Write("cut.csv", string.Join('\n', lines))).Status);
        Assert.Empty(_workspace.Rows);
    }

    [Fact]
    public void Rows_of_the_same_second_may_be_listed_either_way_round()
    {
        var path = Write("same-second.csv", Header
            + "Transfer,Current,2026-01-05 10:00:00,2026-01-05 10:00:00,B,-2.00,0.00,EUR,COMPLETED,7.00\n"
            + "Transfer,Current,2026-01-05 10:00:00,2026-01-05 10:00:00,A,-1.00,0.00,EUR,COMPLETED,9.00\n");
        Assert.Equal((10m, 7m, true), _parser.Read(path).BalanceChecks.Select(c => (c.Opening, c.Closing, c.Passed)).Single());
    }

    [Fact]
    public void What_is_not_booked_yet_or_not_known_is_reported()
    {
        var path = Write("odd.csv", Header
            + "Card Payment,Current,2026-01-05 10:00:00,,SHOP,-1.00,0.00,EUR,PENDING,\n"
            + "Interest,Deposit,2026-01-05 10:00:00,2026-01-05 10:00:00,Interest,1.00,0.00,EUR,COMPLETED,1.00\n"
            + "Card Payment,Current,2026-01-05 10:00:00,05/01/2026,SHOP,-1.00,0.00,EUR,COMPLETED,9.00\n"
            + "Card Payment,Current,2026-01-05 10:00:00,2026-01-05 10:00:00,SHOP,-1.00,x,EUR,COMPLETED,9.00\n"
            + "Card Payment,Current,2026-01-05 10:00:00,2026-01-05 10:00:00,SHOP,-1.00,0.00,,COMPLETED,9.00\n");
        var result = _parser.Read(path);
        Assert.Empty(result.Transactions);
        Assert.Equal([(2, "state"), (3, "product"), (4, "date"), (5, "fee"), (6, "currency")], result.Problems.Select(p => (p.Line, p.Field)));
    }

    [Fact]
    public void A_row_without_a_readable_balance_holds_the_file_back_even_at_the_end()
    {
        var text = File.ReadAllText(RevolutAccountSample).Replace("COMPLETED,2493.81", "COMPLETED,");
        var file = Import(Write("no-balance.csv", text));
        Assert.Equal(ImportStatus.Blocked, file.Status);
        Assert.Equal("balance", Assert.Single(file.Result.Problems).Field);
        Assert.Equal("Revolut Personal Account (EUR)", Assert.Single(file.Result.FailedChecks).Account);
    }

    [Fact]
    public void Equal_payments_from_one_account_are_told_apart_by_the_balance()
    {
        var pairs = RevolutAccounts.Pair([
            Payment("b1", "Personal Account", true, 90m), Payment("b2", "Personal Account", true, 95m),
            Payment("f1", "Personal Account", balance: 95m), Payment("f2", "Personal Account", balance: 90m)]);
        Assert.Equal([("b1", "f2", true), ("b2", "f1", true)], pairs.Select(p => (p.Brief.Id, p.Full.Id, p.IsSure)).Order());
        // From pockets it can't be told which is which.
        Assert.All(RevolutAccounts.Pair([Payment("b1", "Pockets", true), Payment("b2", "Pockets", true), Payment("f1", "Holiday"), Payment("f2", "Bills")]),
            p => Assert.False(p.IsSure));
    }

    [Fact]
    public void Equal_payments_of_one_day_in_two_files_are_two()
    {
        Import(Write("morning.csv", Header + "Card Payment,Current,2026-01-05 08:00:00,2026-01-05 08:00:00,SHOP,-5.00,0.00,EUR,COMPLETED,95.00\n"));
        var evening = Write("evening.csv", Header + "Card Payment,Current,2026-01-05 18:00:00,2026-01-05 18:00:00,SHOP,-5.00,0.00,EUR,COMPLETED,90.00\n");
        Assert.Single(Import(evening).NewRowIds);
        Assert.Empty(Import(evening).NewRowIds);
        Assert.Equal(2, _workspace.Rows.Count);
    }

    [Theory]
    [InlineData("Card Payment,Current,2026-01-21 10:00:00,2026-01-21 10:00", "currency")]
    [InlineData("Card Payment,Current,2026-01-21 10:00:00,2026-01-21 10:00:00,SHOP,-1.00,0.00,EUR,COMPL", "state")]
    [InlineData(",,,,", "currency")]
    [InlineData("Card Payment,,2026-01-21 10:00:00,2026-01-21 10:00:00,SHOP,-1.00,0.00,EUR,COMPLETED,2492.81", "product")]
    public void A_file_cut_off_in_its_last_row_is_held_back(string lastRow, string field)
    {
        var file = Import(Write("cut-off.csv", File.ReadAllText(RevolutAccountSample).TrimEnd() + "\n" + lastRow));
        Assert.Equal((ImportStatus.Blocked, field), (file.Status, Assert.Single(file.Result.Problems).Field));
    }

    [Fact]
    public void What_an_import_added_is_found_after_a_later_file_replaced_it()
    {
        Import(Consolidated("before.csv", ("Dec 5, 2025", "OLD", -1m)));
        var files = new[] { Import(RevolutAccountSample), Import(RevolutSample) };
        var added = _workspace.AddedBy(files.SelectMany(f => f.StoredRowIds));
        Assert.Equal(9, added.Count);
        Assert.Equal(_workspace.Rows.Where(r => r.Tx.Description != "OLD").Select(r => r.Id).Order(), added.Order());
    }

    [Fact]
    public void Importing_rows_again_in_the_other_layout_does_not_change_the_base_currency()
    {
        Import(RevolutSample);
        var dollars = Enumerable.Range(1, 8).Select(i => Payment($"u{i}", "Personal Account").WithId($"u{i}"));
        _workspace.AddImport(new ImportRecord("x", "x.csv", "Revolut", "", "", "", 8, 8, 0, []), dollars.Select(InDollars));
        Assert.Equal("USD", _workspace.BaseCurrency);
        Import(RevolutAccountSample);
        Assert.Equal("USD", _workspace.BaseCurrency);

        static Transaction InDollars(Transaction t) => new()
        {
            Id = t.Id, Date = t.Date, Bank = t.Bank, Account = "Revolut Personal Account (USD)", Description = t.Id, Amount = t.Amount, Currency = "USD",
        };
    }

    [Fact]
    public void Merging_a_category_reaches_the_version_of_a_row_that_is_not_shown()
    {
        LedgerRow Lidl() => _workspace.Rows.Single(r => r.Tx.Description == "Lidl");
        Import(RevolutAccountSample);
        _workspace.SetCategory([Lidl().Id], TestWorkspace.Takeaway);
        var full = Import(RevolutSample);
        _workspace.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);
        Assert.Equal(TestWorkspace.Restaurant, Lidl().CategoryId);
        _workspace.Undo(full.Undo!);
        Assert.Equal((true, TestWorkspace.Restaurant), (Lidl().Tx.IsBrief, Lidl().CategoryId));
    }

    [Fact]
    public void Merging_the_category_of_the_hidden_version_leaves_a_later_choice_alone()
    {
        LedgerRow Lidl() => _workspace.Rows.Single(r => r.Tx.Description == "Lidl");
        Import(RevolutAccountSample);
        _workspace.SetCategory([Lidl().Id], TestWorkspace.Takeaway);
        Import(RevolutSample);
        _workspace.SetCategory([Lidl().Id], TestWorkspace.Supermarket);
        var undo = _workspace.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);
        Assert.Equal(TestWorkspace.Supermarket, Lidl().CategoryId);
        _workspace.Undo(undo);
        Assert.Equal(TestWorkspace.Supermarket, Lidl().CategoryId);
    }

    // A consolidated statement of one account, starting from 1,000 euros.
    private string Consolidated(string name, params (string Date, string Description, decimal Amount)[] rows)
    {
        static string Money(decimal amount) => FormattableString.Invariant($"\"{(amount < 0 ? "-" : "")}€{Math.Abs(amount):#,0.00}\"");
        var balance = 1000m;
        var table = string.Concat(rows.Select(r => $"\"{r.Date}\",{r.Description},Merchant,{Money(r.Amount)},{Money(balance += r.Amount)}\n"));
        return Write(name, "Consolidated statement\n\nBalance summary\nProduct,Opening balance,Money out,Money in,Closing balance\n"
            + $"Personal Account (EUR),{Money(1000m)},,,{Money(balance)}\n\nCurrent Accounts Transaction Statements\n\nPersonal Account (EUR)\n"
            + $"Date,Description,Category,Amount,Balance\n{table}Total,,,,\n");
    }

    [Fact]
    public void A_statement_of_the_whole_year_adds_only_the_rows_that_are_new()
    {
        (string, string, decimal)[] january = [("Jan 5, 2026", "COFFEE", -3m), ("Jan 5, 2026", "COFFEE", -3m), ("Jan 31, 2026", "SHOP", -20m)];
        // The export of January was made before the day's last payment.
        (string, string, decimal)[] later = [("Jan 31, 2026", "SHOP", -20m), ("Feb 2, 2026", "COFFEE", -3m)];
        Import(Consolidated("january.csv", january));
        var id = _workspace.Rows.First(r => r.Tx.Description == "COFFEE").Id;
        _workspace.SetCategory([id], TestWorkspace.Takeaway);

        var year = Import(Consolidated("year.csv", [.. january, .. later]));
        Assert.Equal((ImportStatus.Imported, 2, 3), (year.Status, year.NewRowIds.Count, year.DuplicateRows));
        Assert.Equal(5, _workspace.Rows.Count);
        Assert.Equal(-49m, _workspace.Rows.Sum(r => r.Tx.Amount));
        Assert.Equal(TestWorkspace.Takeaway, _workspace.Rows.Single(r => r.Id == id).CategoryId);

        var again = Import(Consolidated("year-again.csv", [.. january, .. later]));
        Assert.Equal((ImportStatus.Imported, 0, 5), (again.Status, again.NewRowIds.Count, again.DuplicateRows));
    }

    [Fact]
    public void A_balance_the_consolidated_statement_left_out_is_worked_out_from_the_others()
    {
        var text = File.ReadAllText(RevolutSample).ReplaceLineEndings("\n").Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,");
        Import(Write("blank.csv", text));
        Assert.Equal(1243.81m, _workspace.Rows.Single(r => r.Tx.Description == "Spotify").Tx.BalanceAfter);
        Import(RevolutAccountSample);
        Assert.Equal(9, _workspace.Rows.Count);

        // Where the others don't confirm it, the file is held back rather than counted twice later.
        var unclear = Import(Write("unclear.csv", text.Replace("\"€1,254.80\"", "\"€1,255.80\"")));
        Assert.Equal(ImportStatus.Blocked, unclear.Status);
    }

    [Fact]
    public void Rows_of_a_single_account_are_stored_where_an_older_version_does_not_look()
    {
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        new StatementImporter(w).Import(RevolutAccountSample);
        Assert.Empty(store.Ids("tx"));
        Assert.Equal(7, w.Rows.Count);
    }

    [Fact]
    public void Two_currencies_with_as_many_rows_are_settled_by_name_not_by_order()
    {
        Transaction In(string id, string currency) => new()
        {
            Id = id, Date = new DateOnly(2026, 1, 5), Bank = "SEB", Account = "SEB", Description = id, Amount = -1m, Currency = currency,
        };
        _workspace.AddImport(new ImportRecord("x", "x.csv", "SEB", "", "", "", 2, 2, 0, []), [In("a", "USD"), In("b", "EUR")]);
        Assert.Equal("EUR", _workspace.BaseCurrency);
    }

    [Fact]
    public void Equal_payments_of_one_second_in_two_files_are_two()
    {
        const string row = "Transfer,Savings,2026-01-05 10:00:00,2026-01-05 10:00:00,SHOP,-5.00,0.00,EUR,COMPLETED,";
        Import(Write("one.csv", Header + row + "95.00\n"));
        Assert.Single(Import(Write("two.csv", Header + row + "90.00\n")).NewRowIds);
    }

    [Fact]
    public void Each_second_is_put_in_order_by_itself()
    {
        static string Row(int second, string amount, string balance) =>
            $"Transfer,Current,2026-01-05 10:00:0{second},2026-01-05 10:00:0{second},X,{amount},0.00,EUR,COMPLETED,{balance}\n";
        var path = Write("seconds.csv", Header + Row(1, "-1.00", "9.00") + Row(1, "-2.00", "7.00") + Row(2, "-1.00", "3.00") + Row(2, "-3.00", "4.00"));
        Assert.Equal((10m, 3m, true), _parser.Read(path).BalanceChecks.Select(c => (c.Opening, c.Closing, c.Passed)).Single());
    }

    [Fact]
    public void Undo_gives_a_row_back_the_choice_it_took_over_rather_than_one_of_its_own()
    {
        LedgerRow Lidl() => _workspace.Rows.Single(r => r.Tx.Description == "Lidl");
        Import(RevolutAccountSample);
        _workspace.SetTag([Lidl().Id], "Private");
        Import(RevolutSample);
        _workspace.Undo(_workspace.SetTag([Lidl().Id], "Shared"));
        Assert.Equal("Private", Lidl().Tag);
        Assert.Null(_workspace.Stored(Lidl().Id).Tag);
    }

    [Fact]
    public void A_merged_category_is_not_copied_to_the_other_version()
    {
        LedgerRow Lidl() => _workspace.Rows.Single(r => r.Tx.Description == "Lidl");
        Import(RevolutAccountSample);
        _workspace.SetCategory([Lidl().Id], TestWorkspace.Takeaway);
        Import(RevolutSample);
        _workspace.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);
        Assert.Equal((TestWorkspace.Restaurant, null), (Lidl().CategoryId, _workspace.Stored(Lidl().Id).Category));
    }

    [Fact]
    public void A_payment_from_another_pocket_counts_as_new_even_when_it_takes_over_a_match()
    {
        // Whichever of the two the flat row is matched with, one payment has been added.
        var (flat, known) = (Payment("b1", "Pockets", isBrief: true), Payment("f5", "Holiday"));
        Assert.Equal(["f1"], RevolutAccounts.Added([flat, known], [Payment("f1", "Bills")]));
        Assert.Equal(["f9"], RevolutAccounts.Added([flat, known], [Payment("f9", "Bills")]));
        // Two flat rows, one of them named by now: naming the other adds nothing.
        Assert.Empty(RevolutAccounts.Added([flat, Payment("b2", "Pockets", isBrief: true), known], [Payment("f1", "Bills")]));
        Assert.Empty(RevolutAccounts.Added([known], [flat]));
    }

    [Fact]
    public void A_missing_balance_is_worked_out_in_a_statement_that_runs_newest_first_too()
    {
        static string Statement(string rows) => "Consolidated statement\n\nBalance summary\nProduct,Opening balance,Money out,Money in,Closing balance\n"
            + "Personal Account (EUR),€10.00,,,€4.00\n\nCurrent Accounts Transaction Statements\n\nPersonal Account (EUR)\nDate,Description,Category,Amount,Balance\n" + rows;
        var newestFirst = new RevolutCsvParser().Read(Write("newest.csv", Statement("\"Jan 3, 2026\",C,X,-€3.00,€4.00\n\"Jan 2, 2026\",B,X,-€2.00,\n\"Jan 1, 2026\",A,X,-€1.00,€9.00\n")));
        Assert.Equal([4m, 7m, 9m], newestFirst.Transactions.Select(t => t.BalanceAfter));
        Assert.Empty(newestFirst.FailedChecks);

        // All on one day and no balance to go by: either order would do, so neither is chosen.
        var unclear = new RevolutCsvParser().Read(Write("unclear.csv", Statement("\"Jan 1, 2026\",C,X,-€3.00,\n\"Jan 1, 2026\",B,X,-€2.00,\n\"Jan 1, 2026\",A,X,-€1.00,\n")));
        Assert.True(Assert.Single(unclear.FailedChecks) is { HasGap: true, IsUnclear: true });

        // For a pocket that does no harm, unless no order fits.
        static string Pocket(string statement) => statement.Replace("Personal Account", "Holiday");
        var sameDay = "\"Jan 1, 2026\",C,X,-€3.00,\n\"Jan 1, 2026\",B,X,-€2.00,\n\"Jan 1, 2026\",A,X,-€1.00,\n";
        Assert.Empty(new RevolutCsvParser().Read(Write("pocket.csv", Pocket(Statement(sameDay)))).FailedChecks);
        Assert.Single(new RevolutCsvParser().Read(Write("wrong.csv", Pocket(Statement(sameDay.Replace("-€2.00,", "-€2.00,€1.00"))))).FailedChecks);
        // One missing in the middle shows in the balances as well as in the total. One at the end only in the total.
        var middle = "\"Jan 3, 2026\",C,X,-€1.00,€4.00\n\"Jan 1, 2026\",A,X,-€1.00,€9.00\n";
        Assert.True(Assert.Single(new RevolutCsvParser().Read(Write("middle.csv", Pocket(Statement(middle)))).FailedChecks).HasGap);
        var end = "\"Jan 2, 2026\",B,X,-€1.00,€8.00\n\"Jan 1, 2026\",A,X,-€1.00,€9.00\n";
        Assert.False(Assert.Single(new RevolutCsvParser().Read(Write("end.csv", Pocket(Statement(end)))).FailedChecks).HasGap);
        // Two rows missing that cancel out: the total is right and the balances are not.
        var gap = "\"Jan 2, 2026\",B,X,-€3.00,€74.00\n\"Jan 1, 2026\",A,X,-€3.00,€97.00\n";
        Assert.True(Assert.Single(new RevolutCsvParser().Read(Write("gap.csv", Pocket(Statement(gap)))).FailedChecks).HasGap);
    }

    [Fact]
    public void Importing_again_adds_a_balance_the_stored_row_was_missing()
    {
        var text = File.ReadAllText(RevolutSample).ReplaceLineEndings("\n").Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,");
        // As a version that didn't work balances out would have stored it.
        var rows = new RevolutCsvParser().Read(RevolutSample).Transactions;
        var ids = TransactionId.ForFile(rows);
        _workspace.AddImport(new ImportRecord("old", "old.csv", "Revolut", "", "", "", rows.Count, rows.Count, 0, []), rows.Select((t, i) => new Transaction
        {
            Id = ids[i], Date = t.Date, Bank = t.Bank, Account = t.Account, Description = t.Description, Counterparty = t.Counterparty, Amount = t.Amount, Currency = t.Currency,
            BalanceAfter = t.Description == "Spotify" ? null : t.BalanceAfter,
        }));
        var again = Import(Write("again.csv", text));
        Assert.Empty(again.NewRowIds);
        Import(RevolutAccountSample);
        Assert.Equal(9, _workspace.Rows.Count);
    }

    [Fact]
    public void Rows_of_a_second_are_put_in_order_when_a_balance_comes_back()
    {
        static string Row(string amount, string balance) => $"Transfer,Current,2026-01-05 10:00:00,2026-01-05 10:00:00,X,{amount},0.00,EUR,COMPLETED,{balance}\n";
        static string Before(string balance) => $"Transfer,Current,2026-01-04 10:00:00,2026-01-04 10:00:00,X,-1.00,0.00,EUR,COMPLETED,{balance}\n";
        // 10 to 8 fits first, and only works last.
        var path = Write("loop.csv", Header + Before("10.00") + Row("-2.00", "8.00") + Row("-1.00", "9.00") + Row("1.00", "10.00"));
        var check = _parser.Read(path).BalanceChecks.Single();
        Assert.Equal((11m, 8m, true), (check.Opening, check.Closing, check.Passed));
        Assert.Equal([10m, 9m, 10m, 8m], check.Rows!.Select(r => r.BalanceAfter));
    }

    [Fact]
    public void A_file_imported_without_its_unreadable_rows_says_so_in_the_summary()
    {
        var file = Import(Write("cut-off.csv", File.ReadAllText(RevolutAccountSample).TrimEnd() + "\nCard Payment,Current,2026-01-21 10:00:00,2026-01-21 10:00:00,SHOP,x,0.00,EUR,COMPLETED,1.00"));
        new StatementImporter(_workspace).ImportAnyway(file);
        var accepted = Assert.Single(MonthSummary.For(_workspace, new YearMonth(2026, 1)).AcceptedDifferences);
        Assert.Equal((0m, true), (accepted.Amount, accepted.HasUnreadRows));
        // Nothing to point at between the rows that were read.
        Assert.All(file.RowsAroundGap(file.Result.FailedChecks.Single()), r => Assert.Null(r.Missing));
    }

    [Fact]
    public void A_choice_that_arrives_later_is_not_outranked_by_a_merge_or_an_undo()
    {
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        LedgerRow Row() => w.Rows.Single(r => r.Tx.Description == "Lidl");
        new StatementImporter(w).Import(RevolutAccountSample);
        var flat = Row().Id;
        w.SetCategoryAndTag([flat], TestWorkspace.Takeaway, "Private");
        new StatementImporter(w).Import(RevolutSample);

        // Made on another PC after the choice here and before the merge and the undo, and synced after them.
        string After(string field) => string.Concat(store.StampOf(new Entry("assign", flat, field))!.AsSpan(0, 15), "-99999-other");
        var (category, tag) = (new Change("assign", flat, "category", $"\"{TestWorkspace.Supermarket}\"", After("category")), new Change("assign", flat, "tag", "\"Shared\"", After("tag")));
        w.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);
        w.Undo(w.SetTag([Row().Id], "Shared"));
        Assert.Equal((TestWorkspace.Restaurant, "Private"), (Row().CategoryId, Row().Tag));

        store.Apply([category, tag]);
        using var again = new Workspace(store);
        var row = again.Rows.Single(r => r.Tx.Description == "Lidl");
        Assert.Equal((TestWorkspace.Supermarket, "Shared"), (row.CategoryId, row.Tag));
    }

    [Fact]
    public void A_payment_from_another_bank_is_never_taken_for_the_copy_of_a_pocket_payment()
    {
        var other = new Transaction { Id = "seb", Date = new DateOnly(2026, 1, 5), Bank = "SEB", Account = "SEB", Description = "SHOP", Amount = -5m, Currency = "EUR" };
        Assert.Equal(["seb"], RevolutAccounts.Added([Payment("b1", "Pockets", isBrief: true)], [other, Payment("f1", "Holiday")]));
    }

    [Fact]
    public void A_wrong_balance_in_an_account_matched_by_it_holds_the_file_back()
    {
        var text = File.ReadAllText(RevolutSample);
        var wrong = text.Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"");
        Assert.NotEqual(text, wrong);
        Assert.Equal(ImportStatus.Blocked, Import(Write("wrong-balance.csv", wrong)).Status);
        Assert.Equal(ImportStatus.Imported, Import(RevolutSample).Status);
    }

    [Fact]
    public void Equal_rows_are_counted_from_the_oldest_whichever_way_a_file_runs()
    {
        static Transaction Coffee(int day, decimal balance) => new()
        {
            Date = new DateOnly(2026, 1, day), Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = "COFFEE", Counterparty = "COFFEE",
            Amount = -3m, Currency = "EUR", BalanceAfter = balance,
        };
        var (before, first, second) = (Coffee(4, 10m), Coffee(5, 7m), Coffee(5, 4m));
        var early = TransactionId.ForFile([first, before]);
        var late = TransactionId.ForFile([second, first, before]);
        Assert.Equal(early, late.Skip(1));
        Assert.Equal(TransactionId.ForFile([before, first, second]), late.AsEnumerable().Reverse());
    }

    [Fact]
    public void Equal_payments_in_exports_of_parts_of_a_day_are_told_apart_by_the_balance()
    {
        static Transaction Coffee(decimal balance, string account) => new()
        {
            Date = new DateOnly(2026, 1, 5), Bank = "Revolut", Account = account, Description = "COFFEE", Counterparty = "COFFEE",
            Amount = -3m, Currency = "EUR", BalanceAfter = balance,
        };
        // One day, newest first, so no date says so. And an account of its own ahead of it, the other way round.
        var (first, second, other) = (Coffee(7m, "A"), Coffee(4m, "A"), Coffee(7m, "B"));
        var stored = first.WithId(TransactionId.ForFile([first])[0]);
        var ids = TransactionId.ForFile([other, second, first], [stored]);
        Assert.Equal(stored.Id, ids[2]);
        Assert.Equal(3, ids.Distinct().Count());

        // Two more than are stored, and one left behind a gap by an undone import.
        var both = new[] { first, second }.Zip(TransactionId.ForFile([first, second]), (t, id) => t.WithId(id)).ToList();
        var more = TransactionId.ForFile([Coffee(1m, "A"), Coffee(-2m, "A")], both);
        Assert.Equal(4, more.Concat(both.Select(t => t.Id)).Distinct().Count());
        Assert.Equal([both[1].Id], TransactionId.ForFile([second], [both[1]]));
    }

    [Fact]
    public void A_balance_that_was_wrong_is_put_right_by_a_statement_that_adds_up()
    {
        var importer = new StatementImporter(_workspace);
        var wrong = Import(Write("wrong-balance.csv", File.ReadAllText(RevolutSample).Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"")));
        importer.ImportAnyway(wrong);
        var rows = _workspace.Rows.Count;
        Assert.Empty(Import(RevolutSample).NewRowIds);
        Assert.Empty(Import(RevolutAccountSample).NewRowIds);
        Assert.Equal(rows, _workspace.Rows.Count);
        Assert.Equal(1243.81m, _workspace.Rows.Single(r => r.Tx.Description == "Spotify").Tx.BalanceAfter);
    }

    [Fact]
    public void A_wrong_balance_on_the_last_day_is_put_right_too_and_a_wrong_one_never_fills_a_gap()
    {
        static string Statement(string last) => "Consolidated statement\n\nBalance summary\nProduct,Opening balance,Money out,Money in,Closing balance\n"
            + "Personal Account (EUR),€10.00,,,€7.00\n\nCurrent Accounts Transaction Statements\n\nPersonal Account (EUR)\nDate,Description,Category,Amount,Balance\n"
            + $"\"Jan 1, 2026\",A,X,-€1.00,€9.00\n\"Jan 2, 2026\",B,X,-€2.00,{last}\n";
        var importer = new StatementImporter(_workspace);
        importer.ImportAnyway(Import(Write("bad.csv", Statement("€5.00"))));
        var id = _workspace.Rows.Single(r => r.Tx.Description == "B").Id;
        Assert.Empty(Import(Write("good.csv", Statement("€7.00"))).NewRowIds);
        Assert.Equal((id, 7m), (_workspace.Rows.Single(r => r.Tx.Description == "B").Id, _workspace.Rows.Single(r => r.Tx.Description == "B").Tx.BalanceAfter));
        importer.ImportAnyway(Import(Write("bad-again.csv", Statement("€5.00"))));
        Assert.Equal(7m, _workspace.Transaction(id)!.BalanceAfter);
        Assert.Equal(2, _workspace.Rows.Count);
    }

    [Fact]
    public void Taking_an_import_back_leaves_what_another_file_has_too()
    {
        var importer = new StatementImporter(_workspace);
        var wrong = Import(Write("wrong.csv", File.ReadAllText(RevolutSample).Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"")));
        importer.ImportAnyway(wrong);
        var rows = _workspace.Rows.Count;
        var clean = Import(RevolutSample);
        Assert.Empty(clean.StoredRowIds);
        importer.UndoImportAnyway(wrong, [wrong, clean]);
        Assert.Equal((rows, rows), (_workspace.Rows.Count, clean.StoredRowIds.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_row_one_forced_import_put_right_for_another_goes_with_both(bool laterFirst)
    {
        // The first has the EUR balance wrong. The second has it right, and the total of another account wrong.
        static string Statement(string last, string other) => "Consolidated statement\n\nBalance summary\nProduct,Opening balance,Money out,Money in,Closing balance\n"
            + "Personal Account (EUR),€10.00,,,€7.00\nPersonal Account (USD),$10.00,,," + other + "\n\nCurrent Accounts Transaction Statements\n\n"
            + $"Personal Account (EUR)\nDate,Description,Category,Amount,Balance\n\"Jan 1, 2026\",A,X,-€1.00,€9.00\n\"Jan 2, 2026\",B,X,-€2.00,{last}\n"
            + "\nPersonal Account (USD)\nDate,Description,Category,Amount,Balance\n\"Jan 1, 2026\",C,X,-$1.00,$9.00\n";
        var importer = new StatementImporter(_workspace);
        ImportedFile[] files = [Import(Write("eur.csv", Statement("€5.00", "$9.00"))), Import(Write("usd.csv", Statement("€7.00", "$1.00")))];
        foreach (var file in files)
            importer.ImportAnyway(file);
        Assert.Equal(7m, _workspace.Rows.Single(r => r.Tx.Description == "B").Tx.BalanceAfter);
        // Its balances follow from each other, so nothing is known to be missing.
        Assert.False(Assert.Single(files[1].Result.FailedChecks).HasGap);
        foreach (var file in laterFirst ? files.Reverse() : files)
            importer.UndoImportAnyway(file, files);
        Assert.Empty(_workspace.Rows);

        // With a good file after them, the balance stays right.
        var good = Write("good.csv", Statement("€7.00", "$9.00"));
        importer.ImportAnyway(files[0]);
        importer.ImportAnyway(files[1]);
        var clean = Import(good);
        importer.UndoImportAnyway(files[1], [.. files, clean]);
        Assert.Equal(7m, _workspace.Rows.Single(r => r.Tx.Description == "B").Tx.BalanceAfter);
        // With that one gone as well, the first import still knows the row as its own.
        importer.UndoImportAnyway(clean, [.. files, clean]);
        importer.UndoImportAnyway(files[0], [.. files, clean]);
        Assert.Empty(_workspace.Rows);
    }

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 2, 0)]
    [InlineData(2, 0, 1)]
    [InlineData(2, 1, 0)]
    public void The_warning_stays_until_the_last_of_three_copies_is_taken_back(params int[] order)
    {
        var importer = new StatementImporter(_workspace);
        var text = File.ReadAllText(RevolutSample).Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"");
        var files = Enumerable.Range(0, 3).Select(i => Import(Write($"copy{i}.csv", text))).ToList();
        files.ForEach(importer.ImportAnyway);
        foreach (var at in order)
        {
            Assert.Single(_workspace.Imports);
            Assert.NotEmpty(_workspace.Rows);
            importer.UndoImportAnyway(files[at], files);
        }
        Assert.Empty(_workspace.Imports);
        Assert.Empty(_workspace.Rows);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rows_of_two_imports_go_when_both_are_taken_back(bool laterFirst)
    {
        var importer = new StatementImporter(_workspace);
        var text = File.ReadAllText(RevolutSample).Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"");
        var (first, second) = (Import(Write("one.csv", text)), Import(Write("two.csv", text)));
        importer.ImportAnyway(first);
        importer.ImportAnyway(second);
        var rows = _workspace.Rows.Count;
        if (laterFirst)
            (first, second) = (second, first);
        importer.UndoImportAnyway(first, [first, second]);
        Assert.Equal(rows, _workspace.Rows.Count);
        // The Summary goes on saying that it didn't add up, for as long as the rows are there.
        Assert.Single(_workspace.Imports);
        importer.UndoImportAnyway(second, [first, second]);
        Assert.Empty(_workspace.Rows);
        Assert.Empty(_workspace.Imports);
    }

    [Fact]
    public void Taking_an_import_back_leaves_the_rows_a_later_one_put_right()
    {
        var importer = new StatementImporter(_workspace);
        var wrong = Import(Write("wrong.csv", File.ReadAllText(RevolutSample).Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"")));
        importer.ImportAnyway(wrong);
        Import(RevolutSample);
        importer.UndoImportAnyway(wrong);
        Assert.Contains(_workspace.Rows, r => r.Tx is { Description: "Spotify", BalanceAfter: 1243.81m });
    }

    [Fact]
    public void A_wrong_balance_in_a_single_account_statement_is_put_right_under_the_same_id()
    {
        static string Row(int second, string balance) => $"Card Payment,Current,2026-01-05 10:00:0{second},2026-01-05 10:00:0{second},SHOP,-5.00,0.00,EUR,COMPLETED,{balance}\n";
        var importer = new StatementImporter(_workspace);
        var wrong = Import(Write("typo.csv", Header + Row(1, "95.00") + Row(2, "99.00") + Row(3, "85.00")));
        Assert.Equal(ImportStatus.Blocked, wrong.Status);
        importer.ImportAnyway(wrong);
        var ids = _workspace.Rows.Select(r => r.Id).Order().ToList();
        var right = Write("right.csv", Header + Row(1, "95.00") + Row(2, "90.00") + Row(3, "85.00"));
        Assert.Empty(Import(right).NewRowIds);
        Assert.Equal(ids, _workspace.Rows.Select(r => r.Id).Order());
        Assert.Equal([85m, 90m, 95m], _workspace.Rows.Select(r => r.Tx.BalanceAfter!.Value).Order());
        // And stays the same row the next time, also when the wrong file comes back.
        Assert.Empty(Import(right).NewRowIds);
        importer.ImportAnyway(Import(Write("typo-again.csv", Header + Row(1, "95.00") + Row(2, "99.00") + Row(3, "85.00"))));
        Assert.Equal(ids, _workspace.Rows.Select(r => r.Id).Order());
        Assert.Equal([85m, 90m, 95m], _workspace.Rows.Select(r => r.Tx.BalanceAfter!.Value).Order());

        // The id it keeps was made with the old balance, and isn't given to a payment that has that one.
        var both = TransactionId.ForFile([Flat(99m), Flat(90m)], _workspace.Transactions);
        Assert.Equal(2, both.Distinct().Count());
        Assert.Contains(both[1], ids);

        static Transaction Flat(decimal balance) => new()
        {
            Date = new DateOnly(2026, 1, 5), BookedAt = new DateTime(2026, 1, 5, 10, 0, 2), Bank = "Revolut", Account = "Revolut Personal Account (EUR)",
            Description = "SHOP", Counterparty = "SHOP", Amount = -5m, Currency = "EUR", BalanceAfter = balance, IsBrief = true,
        };
    }

    [Fact]
    public void A_row_stored_without_its_balance_is_still_matched_to_its_copy()
    {
        var full = Payment("f1", "Personal Account");
        var brief = Payment("b1", "Personal Account", isBrief: true, balance: 10m);
        Assert.True(Assert.Single(RevolutAccounts.Pair([brief, full])) is { IsSure: true });
        Assert.Empty(RevolutAccounts.Added([full], [brief]));
        Assert.Empty(RevolutAccounts.Added([brief], [full]));
        // Another equal payment is still one more, and the one with the right balance goes first.
        var second = Payment("b2", "Personal Account", isBrief: true, balance: 5m);
        Assert.Equal(2, RevolutAccounts.Counted([brief, second, full]).Count);
        Assert.Equal("f2", RevolutAccounts.Pair([brief, full, Payment("f2", "Personal Account", balance: 10m)]).Single().Full.Id);
        Assert.Single(RevolutAccounts.Added([full], [brief, second]));
    }

    private const string RenamedCsv = Header
        + "Card Payment,Current,2026-01-04 10:00:00,2026-01-05 10:00:00,The Quibble Shop,-5.00,0.00,EUR,COMPLETED,995.00\n"
        + "Card Payment,Current,2026-01-06 10:00:00,2026-01-06 10:00:00,BOOKNOOK,-20.00,0.00,EUR,COMPLETED,975.00\n";

    private static readonly (string, string, decimal)[] Renamed = [("Jan 5, 2026", "Quibble Shop", -5m), ("Jan 6, 2026", "Booknook", -20m)];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_payment_whose_merchant_has_another_name_in_the_other_layout_counts_once(bool consolidatedFirst)
    {
        var files = new[] { Consolidated("full.csv", Renamed), Write("flat.csv", RenamedCsv) };
        if (!consolidatedFirst)
            Array.Reverse(files);
        Import(files[0]);
        _workspace.SetTag([_workspace.Rows.Single(r => r.Tx.Amount == -5m).Id], "Private");
        var second = Import(files[1]);

        Assert.Equal((0, 2), (second.NewRowIds.Count, second.DuplicateRows));
        Assert.Equal(["Booknook", "Quibble Shop"], _workspace.Rows.Select(r => r.Tx.Description).Order());
        // What was said about the row before it was replaced still counts.
        Assert.Equal("Private", _workspace.Rows.Single(r => r.Tx.Amount == -5m).Tag);
    }

    [Fact]
    public void A_merchant_with_another_name_in_a_later_export_is_the_same_payment()
    {
        Import(Consolidated("first.csv", Renamed));
        var id = _workspace.Rows.Single(r => r.Tx.Amount == -5m).Id;
        var later = Import(Consolidated("later.csv", [.. Renamed.Select(r => (r.Item1, r.Item2.ToUpperInvariant(), r.Item3)), ("Jan 7, 2026", "NEW", -5m)]));
        Assert.Single(later.NewRowIds);
        Assert.Equal((3, true), (_workspace.Rows.Count, _workspace.HasTransaction(id)));
        // And the first one again brings nothing either.
        Assert.Empty(Import(Consolidated("first-again.csv", Renamed)).NewRowIds);

        using var flat = new Workspace(new StateStore(":memory:"));
        new StatementImporter(flat).Import(Write("flat.csv", RenamedCsv));
        Assert.Empty(new StatementImporter(flat).Import(Write("flat-later.csv", RenamedCsv.Replace("The Quibble", "Quibble"))).NewRowIds);
    }

    [Fact]
    public void Payments_with_other_names_are_only_one_when_the_balance_says_so()
    {
        static Transaction Named(string id, string name, string account, bool isBrief, decimal? balance, decimal amount = -5m) => new()
        {
            Id = id, Date = new DateOnly(2026, 1, 5), Bank = "Revolut", Account = $"Revolut {account} (EUR)", Description = name, Counterparty = name,
            Amount = amount, Currency = "EUR", IsBrief = isBrief, BalanceAfter = balance,
        };
        // With the payment before it in both, or only in one.
        static List<StatementPair> Pair(params Transaction[] rows) => RevolutAccounts.Pair([.. rows, Named("b0", "SAME", rows[0].Account[8..^6], true, 95m, -1m), Named("f0", "SAME", rows[0].Account[8..^6], false, 95m, -1m)])
            .Where(p => p.Brief.Id != "b0").ToList();
        var brief = Named("b1", "The Shop", "Personal Account", true, 90m);
        var full = Named("f1", "Shop", "Personal Account", false, 90m);
        Assert.True(Assert.Single(Pair(brief, full)) is { IsSure: true });
        Assert.Empty(RevolutAccounts.Pair([brief, full]));
        Assert.Empty(RevolutAccounts.Pair([brief, full, Named("b0", "SAME", "Personal Account", true, 95m, -1m)]));
        Assert.Empty(Pair(brief, Named("f1", "Shop", "Personal Account", false, 85m)));
        Assert.Empty(Pair(brief, Named("f1", "Shop", "Personal Account", false, null)));
        Assert.Empty(Pair(brief, Named("f1", "Shop", "Joint Account", false, 90m)));
        Assert.Empty(Pair(brief, full.AsDoubtful()));
        // One partner for two that leave the same balance: it can't be told whose it is, so neither goes.
        var other = Named("b2", "Booknook", "Personal Account", true, 90m);
        Assert.Empty(Pair(brief, other, full));
        Assert.Empty(Pair(brief, other, full, Named("f2", "The Booknook", "Personal Account", false, 90m)));
        // A pocket's balance is of all pockets together in the other layout.
        Assert.Empty(Pair(Named("b1", "The Shop", "Pockets", true, 90m), Named("f1", "Shop", "Holiday", false, 90m)));
    }

    [Fact]
    public void A_renamed_payment_never_shares_an_id_with_another_one_of_its_file()
    {
        static Transaction Row(int day, string name, decimal amount, decimal balance, DateTime? bookedAt = null) => new()
        {
            Date = new DateOnly(2026, 1, day), Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = name, Counterparty = name,
            Amount = amount, Currency = "EUR", BalanceAfter = balance, BookedAt = bookedAt, IsBrief = bookedAt is not null,
        };
        static List<Transaction> Stored(params Transaction[] rows) => rows.Zip(TransactionId.ForFile(rows), (t, id) => t.WithId(id)).ToList();

        // In the middle of the file, where a stored one with another balance counts as the same.
        var one = Stored(Row(4, "A", -1m, 1000m), Row(5, "SHOP", -5m, 995m));
        var ids = TransactionId.ForFile([Row(4, "A", -1m, 1000m), Row(5, "The Shop", -5m, 995m), Row(5, "SHOP", -5m, 990m), Row(6, "B", -1m, 989m)], one);
        Assert.Equal((one[1].Id, 4), (ids[1], ids.Distinct().Count()));

        // Two of one name that leave the same balance, and only one of them renamed. The other stays what it is.
        Transaction[] twice = [Row(5, "SHOP", -5m, 995m), Row(5, "FRIEND EXAMPLE", 5m, 1000m), Row(5, "SHOP", -5m, 995m)];
        var two = Stored(twice);
        var again = TransactionId.ForFile([Row(5, "The Shop", -5m, 995m), twice[1], twice[2]], two);
        Assert.Equal((3, 2), (again.Distinct().Count(), again.Intersect(two.Select(t => t.Id)).Count()));

        // More of them on one side than on the other: which is the renamed one can't be told, so all stay.
        Assert.DoesNotContain(one[1].Id, TransactionId.ForFile([Row(5, "BOOKNOOK", -5m, 995m), Row(5, "FRIEND EXAMPLE", 5m, 1000m), Row(5, "The Shop", -5m, 995m)], one));
        Assert.DoesNotContain(TransactionId.ForFile([Row(5, "The Shop", -5m, 995m)], two)[0], two.Select(t => t.Id));

        // A payment whose balance doesn't add up doesn't say that both are of the same time.
        Transaction[] renamed = [Row(4, "A", -1m, 1000m), Row(5, "The Shop", -5m, 995m)];
        Assert.Contains(one[1].Id, TransactionId.ForFile(renamed, one));
        Assert.DoesNotContain(one[1].Id, TransactionId.ForFile(renamed, [one[0].AsDoubtful(), one[1]]));

        // The new one has the old name of the renamed one, at another time.
        var (morning, noon) = (new DateTime(2026, 1, 5, 8, 0, 0), new DateTime(2026, 1, 5, 10, 0, 0));
        var brief = Stored(Row(5, "SHOP", -5m, 995m, morning));
        var later = TransactionId.ForFile([Row(5, "The Shop", -5m, 995m, morning), Row(5, "FRIEND EXAMPLE", 5m, 1000m, noon), Row(5, "SHOP", -5m, 995m, noon)], brief);
        Assert.Equal((brief[0].Id, 3), (later[0], later.Distinct().Count()));
    }

    [Fact]
    public void Two_payments_that_leave_the_same_balance_stay_two()
    {
        // The money that came in between brings the second one to the balance of the first.
        (string, string, decimal)[] day = [("Jan 5, 2026", "QUIBBLE", -5m), ("Jan 5, 2026", "FRIEND EXAMPLE", 5m), ("Jan 5, 2026", "BOOKNOOK", -5m)];
        var flat = Write("flat.csv", Header + "Card Payment,Current,2026-01-05 08:00:00,2026-01-05 08:00:00,QUIBBLE,-5.00,0.00,EUR,COMPLETED,995.00\n"
            + "Transfer,Current,2026-01-05 09:00:00,2026-01-05 09:00:00,FRIEND EXAMPLE,5.00,0.00,EUR,COMPLETED,1000.00\n"
            + "Card Payment,Current,2026-01-05 10:00:00,2026-01-05 10:00:00,BOOKNOOK,-5.00,0.00,EUR,COMPLETED,995.00\n");
        Import(Consolidated("day.csv", day));
        Assert.Equal(3, _workspace.Rows.Count);
        Assert.Empty(Import(flat).NewRowIds);
        Assert.Empty(Import(Consolidated("day-again.csv", day)).NewRowIds);
        Assert.Equal(["BOOKNOOK", "FRIEND EXAMPLE", "QUIBBLE"], _workspace.Rows.Select(r => r.Tx.Description).Order());

        // An export that ends before the second one, and a later one that has both.
        using var other = new Workspace(new StateStore(":memory:"));
        new StatementImporter(other).Import(Consolidated("morning.csv", day[..2]));
        Assert.Single(new StatementImporter(other).Import(Consolidated("whole-day.csv", day)).NewRowIds);
        Assert.Equal(3, other.Rows.Count);
    }

    [Fact]
    public void Taking_all_files_of_an_import_back_leaves_what_was_there_before()
    {
        Import(Consolidated("before.csv", Renamed));
        var before = _workspace.Rows.Select(r => (r.Id, r.Tx.BalanceAfter)).Order().ToList();
        // One that has the earlier rows too, the same in the other layout, one file twice and one that can't be read.
        ImportedFile[] files = [Import(Consolidated("more.csv", [.. Renamed, ("Jan 7, 2026", "NEW", -5m)])), Import(Write("flat.csv", RenamedCsv)),
            Import(SebSample), Import(SebSample), Import(Write("other.csv", "nothing"))];
        Assert.True(_workspace.Rows.Count > before.Count);

        new StatementImporter(_workspace).UndoImports(files);
        Assert.Equal(before, _workspace.Rows.Select(r => (r.Id, r.Tx.BalanceAfter)).Order());
        Assert.Equal(before.Count, _workspace.Transactions.Count);
        Assert.Equal("before.csv", Assert.Single(_workspace.Imports).FileName);
    }

    [Fact]
    public void Taking_an_import_back_takes_a_row_that_a_later_file_added_the_account_number_to()
    {
        var text = File.ReadAllText(RevolutSample).ReplaceLineEndings("\n");
        var numbered = text.Replace("Balance summary\n", "Current Accounts Summaries\n\nPersonal Account (EUR)\nAccount Number (IBAN),LT000000000000000000\n\nBalance summary\n");
        ImportedFile[] files = [Import(RevolutSample), Import(Write("numbered.csv", numbered)), Import(Write("numbered.csv", numbered))];
        Assert.Contains(_workspace.Transactions, t => t.AccountIban != "");
        Assert.Empty(files[1].StoredRowIds);
        new StatementImporter(_workspace).UndoImports(files);
        Assert.Empty(_workspace.Transactions);
        Assert.Empty(_workspace.Imports);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Payments_in_exports_of_different_parts_of_a_day_stay_two(bool isOtherLayout)
    {
        // The money that came in between is in one of the files, or in each is another, or it is in neither.
        static Transaction Row(string id, string name, decimal amount, decimal balance, bool isBrief = false) => new()
        {
            Id = id, Date = new DateOnly(2026, 1, 5), Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = name, Counterparty = name,
            Amount = amount, Currency = "EUR", BalanceAfter = balance, IsBrief = isBrief,
        };
        var (shop, back, other) = (Row("f1", "SHOP", -5m, 995m), Row("f2", "FRIEND EXAMPLE", 5m, 1000m), Row("f3", "BOOKNOOK", -5m, 995m));
        foreach (var (morning, afternoon) in new[] { (new[] { shop }, new[] { back, other }), ([shop, back], [other]), ([Row("f4", "YOUR NAME", 5m, 1000m), shop], [back, other]),
            ([Row("f5", "EARLIER", -1m, 1000m), shop], [other, Row("f6", "LATER", -1m, 994m)]) })
        {
            if (isOtherLayout)
                Assert.Empty(RevolutAccounts.Pair([.. morning.Select(t => Row("b" + t.Id, t.Description, t.Amount, t.BalanceAfter!.Value, true)), .. afternoon]));
            else
            {
                var stored = morning.Zip(TransactionId.ForFile(morning), (t, id) => t.WithId(id)).ToList();
                Assert.Empty(TransactionId.ForFile(afternoon, stored).Intersect(stored.Select(t => t.Id)));
            }
        }
    }

    [Fact]
    public void Money_back_within_a_second_or_in_the_other_layout_keeps_payments_apart()
    {
        static Transaction Row(string name, decimal amount, decimal balance, bool isBrief) => new()
        {
            Date = new DateOnly(2026, 1, 5), Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = name, Counterparty = name,
            Amount = amount, Currency = "EUR", BalanceAfter = balance, IsBrief = isBrief, BookedAt = isBrief ? new DateTime(2026, 1, 5, 10, 0, 0) : null,
        };
        static List<Transaction> Stored(params Transaction[] rows) => rows.Zip(TransactionId.ForFile(rows), (t, id) => t.WithId(id)).ToList();

        var second = Stored(Row("SHOP", -5m, 995m, true));
        Assert.DoesNotContain(second[0].Id, TransactionId.ForFile([Row("FRIEND EXAMPLE", 5m, 1000m, true), Row("BOOKNOOK", -5m, 995m, true)], second));

        // Two of one second, and the money in between is only in the other layout, which has no times.
        var untimed = Stored(Row("SHOP", -5m, 995m, true), Row("FRIEND EXAMPLE", 5m, 1000m, false));
        Assert.DoesNotContain(untimed[0].Id, TransactionId.ForFile([Row("BOOKNOOK", -5m, 995m, true)], untimed));

        var both = Stored(Row("SHOP", -5m, 995m, false), Row("FRIEND EXAMPLE", 5m, 1000m, true));
        Assert.DoesNotContain(both[0].Id, TransactionId.ForFile([Row("BOOKNOOK", -5m, 995m, false)], both));
    }

    [Fact]
    public void A_row_that_is_shown_again_is_not_counted_as_new_in_the_file_that_did_it()
    {
        Import(Consolidated("shop.csv", ("Jan 4, 2026", "SAME", -1m), ("Jan 5, 2026", "SHOP", -5m)));
        Import(Write("flat.csv", Header + "Card Payment,Current,2026-01-04 08:00:00,2026-01-04 08:00:00,SAME,-1.00,0.00,EUR,COMPLETED,999.00\n"
            + "Card Payment,Current,2026-01-05 08:00:00,2026-01-05 08:00:00,The Shop,-5.00,0.00,EUR,COMPLETED,994.00\n"));
        Assert.Equal(2, _workspace.Rows.Count);
        var day = Import(Consolidated("day.csv", ("Jan 4, 2026", "SAME", -1m), ("Jan 5, 2026", "SHOP", -5m), ("Jan 5, 2026", "FRIEND EXAMPLE", 5m), ("Jan 5, 2026", "BOOKNOOK", -5m)));
        Assert.Equal((2, 2), (day.NewRowIds.Count, day.DuplicateRows));
        // Which of the two "The Shop" is can't be told, so it is there as well.
        Assert.Equal(5, _workspace.Rows.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Files_imported_in_another_order_than_they_are_listed_all_go(bool rightIsLast)
    {
        var importer = new StatementImporter(_workspace);
        var text = File.ReadAllText(RevolutSample);
        // Both held back: one for a balance, the other for the total of another account. Each has the balance of Spotify differently.
        var wrong = Import(Write("wrong.csv", text.Replace("Entertainment,-€10.99,\"€1,243.81\"", "Entertainment,-€10.99,\"€1,243.18\"")));
        var right = Import(Write("right.csv", text.Replace("$35.00", "$36.00")));
        Assert.All([wrong, right], f => Assert.Equal(ImportStatus.Blocked, f.Status));
        foreach (var file in rightIsLast ? new[] { wrong, right } : [right, wrong])
            importer.ImportAnyway(file);
        importer.UndoImports([right, wrong]);
        Assert.Empty(_workspace.Transactions);
        Assert.Empty(_workspace.Imports);
    }

    [Fact]
    public void A_file_without_one_readable_row_stays_blocked()
    {
        var file = Import(Write("none.csv", Header + "Card Payment,Current,2026-01-21 10:00:00,2026-01-21 10:00:00,SHOP,x,0.00,EUR,COMPLETED,1.00\n"));
        new StatementImporter(_workspace).ImportAnyway(file);
        Assert.Equal((ImportStatus.Blocked, false, 0), (file.Status, file.WasForced, _workspace.Imports.Count));
    }

    [Fact]
    public void A_gap_is_shown_in_the_order_the_rows_were_booked_in()
    {
        static string Row(int second, string amount, string balance) =>
            $"Transfer,Current,2026-01-05 10:00:0{second},2026-01-05 10:00:0{second},X,{amount},0.00,EUR,COMPLETED,{balance}\n";
        // Read the other way round, these balances would fit.
        var file = Import(Write("gap-order.csv", Header + Row(1, "-5.00", "10.00") + Row(2, "-5.00", "15.00")));
        Assert.Equal(ImportStatus.Blocked, file.Status);
        Assert.Contains(file.RowsAroundGap(file.Result.FailedChecks.Single()), r => r.Missing is not null);
    }

    [Fact]
    public void Balances_without_a_summary_are_checked_against_each_other()
    {
        static string Statement(string second) => "Consolidated statement\n\nCurrent Accounts Transaction Statements\n\nPersonal Account (EUR)\nDate,Description,Category,Amount,Balance\n"
            + $"\"Jan 2, 2026\",B,X,-€2.00,{second}\n\"Jan 1, 2026\",A,X,-€1.00,€9.00\n";
        Assert.Empty(new RevolutCsvParser().Read(Write("fits.csv", Statement("€7.00"))).FailedChecks);
        var jump = Assert.Single(new RevolutCsvParser().Read(Write("jumps.csv", Statement("€6.00"))).FailedChecks);
        Assert.Equal((true, -1m), (jump.HasGap, jump.Difference));
        // A blank one follows from any other.
        var blank = new RevolutCsvParser().Read(Write("blank.csv", Statement("€7.00").Replace("€9.00", "")));
        Assert.Empty(blank.FailedChecks);
        Assert.Equal([7m, 9m], blank.Transactions.Select(t => t.BalanceAfter));
    }

    [Fact]
    public void Undo_leaves_what_was_said_about_the_row_since()
    {
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        TestWorkspace.Add(w, TestData.Tx(-1m, "QUIBBLE"));
        var first = w.SetTag(["r0"], "Shared");
        var second = w.SetTag(["r0"], "Private");
        w.Undo(first);
        Assert.Equal("Private", w.Row(0).Tag);
        // One after the other goes all the way back.
        w.Undo(second);
        Assert.Equal("Shared", w.Row(0).Tag);
        w.Undo(first);
        Assert.False(w.Row(0).IsUserTag);
    }

    [Fact]
    public void Undo_of_a_choice_for_the_hidden_version_leaves_a_later_one_for_the_shown_one()
    {
        var brief = Import(RevolutAccountSample).Rows.Single(r => r.Description == "Lidl").Id;
        var undo = _workspace.SetTag([brief], "Private");
        Import(RevolutSample);
        LedgerRow Lidl() => _workspace.Rows.Single(r => r.Tx.Description == "Lidl");
        _workspace.SetTag([Lidl().Id], "Shared");
        _workspace.Undo(undo);
        Assert.Equal(("Shared", true), (Lidl().Tag, Lidl().IsUserTag));
    }

    [Fact]
    public void Undo_leaves_a_choice_for_the_other_version_that_came_in_since()
    {
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        new StatementImporter(w).Import(RevolutSample);
        var brief = new StatementImporter(w).Import(RevolutAccountSample).Rows.Single(r => r.Description == "Lidl").Id;
        LedgerRow Lidl() => w.Rows.Single(r => r.Tx.Description == "Lidl");
        w.SetCategory([Lidl().Id], TestWorkspace.Takeaway);
        var undo = w.SetCategory([Lidl().Id], TestWorkspace.Restaurant);
        w.SetCategory([brief], TestWorkspace.Supermarket);
        w.Undo(undo);
        Assert.Equal((TestWorkspace.Supermarket, true), (Lidl().CategoryId, Lidl().IsUserCategory));
    }

    [Fact]
    public void A_choice_that_says_the_same_as_the_other_version_is_kept_when_the_two_come_apart()
    {
        TestWorkspace.Add(_workspace, Payment("", "Pockets", isBrief: true), Payment("", "Holiday"));
        _workspace.SetTag(["r0"], "Private");
        Assert.Equal(("r1", "Private"), (_workspace.Rows.Single().Id, _workspace.Rows.Single().Tag));
        _workspace.SetTag(["r1"], "Private");
        Assert.Equal("Private", _workspace.Stored("r1").Tag);
        // Another equal one, so nothing says any more which is which.
        _workspace.AddImport(new ImportRecord("i2", "", "Revolut", "", "", "", 1, 1, 0, []), [Payment("r2", "Bills")]);
        Assert.Equal("Private", _workspace.Rows.Single(r => r.Id == "r1").Tag);
    }

    [Fact]
    public void A_row_moved_off_a_deleted_rule_stays_where_it_was_put_whatever_the_other_version_says()
    {
        new StatementImporter(_workspace).Import(RevolutSample);
        var brief = Import(RevolutAccountSample).Rows.Single(r => r.Description == "Lidl").Id;
        LedgerRow Lidl() => _workspace.Rows.Single(r => r.Tx.Description == "Lidl");
        _workspace.SetCategory([Lidl().Id], TestWorkspace.Takeaway);
        _workspace.SetCategory([brief], TestWorkspace.Takeaway);
        _workspace.SetCategory([brief], null);
        Assert.Equal((TestWorkspace.Supermarket, false), (Lidl().CategoryId, Lidl().IsUserCategory));
        var undo = _workspace.DeleteNode(TestWorkspace.Supermarket, TestWorkspace.Restaurant, keepRules: false);
        Assert.Equal(TestWorkspace.Restaurant, Lidl().CategoryId);
        _workspace.Undo(undo);
        Assert.Equal((TestWorkspace.Supermarket, false), (Lidl().CategoryId, Lidl().IsUserCategory));
    }

    [Fact]
    public void What_follows_says_where_a_second_that_comes_back_to_its_balance_began()
    {
        static string Row(int second, string amount, string balance) =>
            $"Transfer,Current,2026-01-05 10:00:0{second},2026-01-05 10:00:0{second},X,{amount},0.00,EUR,COMPLETED,{balance}\n";
        var path = Write("first-loop.csv", Header + Row(1, "1.00", "11.00") + Row(1, "-1.00", "10.00") + Row(2, "-2.00", "9.00"));
        var check = _parser.Read(path).BalanceChecks.Single();
        Assert.Equal((11m, 9m, true), (check.Opening, check.Closing, check.Passed));
    }

    [Fact]
    public void Undo_keeps_the_tag_a_row_had_of_its_own_under_the_one_it_took_over()
    {
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        LedgerRow Lidl() => w.Rows.Single(r => r.Tx.Description == "Lidl");
        new StatementImporter(w).Import(RevolutSample);
        var full = Lidl().Id;
        w.SetTag([full], "Shared");
        var flat = new StatementImporter(w).Import(RevolutAccountSample);
        var brief = flat.Rows.Single(r => r.Description == "Lidl").Id;
        store.Apply([new Change("assign", brief, "tag", "\"Private\"", $"{DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds():D15}-00000-other")]);
        using var again = new Workspace(store);
        Assert.Equal("Private", again.Rows.Single(r => r.Id == full).Tag);
        again.Undo(again.SetTag([full], null));
        Assert.Equal(("Private", "Shared"), (again.Rows.Single(r => r.Id == full).Tag, again.Stored(full).Tag));
    }

    [Fact]
    public void Undoing_a_merge_leaves_a_choice_that_came_in_after_it()
    {
        var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        TestWorkspace.Add(w, TestData.Tx(-1m, "QUIBBLE"), TestData.Tx(-2m, "BOOKNOOK"));
        w.SetCategory(["r0", "r1"], TestWorkspace.Takeaway);
        var chosen = store.StampOf(new Entry("assign", "r0", "category"))!;
        var undo = w.DeleteNode(TestWorkspace.Takeaway, TestWorkspace.Restaurant, keepRules: true);

        // Chosen on another PC after the choice here, and before the merge. No other version of the row is known.
        store.Apply([new Change("assign", "r0", "category", $"\"{TestWorkspace.Supermarket}\"", string.Concat(chosen.AsSpan(0, 15), "-99999-other"))]);
        w.Undo(undo);
        using var again = new Workspace(store);
        Assert.Equal((TestWorkspace.Supermarket, TestWorkspace.Takeaway), (again.Row(0).CategoryId, again.Row(1).CategoryId));
    }
}
