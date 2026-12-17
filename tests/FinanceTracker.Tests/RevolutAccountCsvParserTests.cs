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

    private static Transaction Payment(string id, string account, bool isBrief = false) => new()
    {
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
}
