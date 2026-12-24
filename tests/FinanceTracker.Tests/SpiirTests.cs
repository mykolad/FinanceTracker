using System.Text;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Spiir's two exports. The layouts are those of a forum post from 2021, the payments are invented.</summary>
public sealed class SpiirTests : IDisposable
{
    private static readonly string Advanced = Fixture("spiir-advanced-sample.csv"), Simple = Fixture("spiir-simple-sample.csv");
    private const string Account = "Spiir Example account";

    private readonly Workspace _workspace = new(new StateStore(":memory:"));
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-spiir").FullName;

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_folder, true);
    }

    private string Write(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private ImportedFile Import(string path) => new StatementImporter(_workspace).Import(path);

    private static string Row(string date, string amount, string what = "QUIBBLE", string account = "Example account", string category = "\"Husholdning\";\"Dagligvarer\"", string currency = "DKK") =>
        $"\"{account}\";\"{date}\";\"{what}\";{category};\"Forbrug\";\"{amount}\";;\"\";\"{currency}\"";

    // A bank the user described, whose statement has these payments.
    private string BankFile(string name, params (string Date, string Amount)[] rows)
    {
        if (_workspace.Formats.Count == 0)
            _workspace.SaveFormat("bank", new CsvFormat { Bank = "Example Bank", Account = "Everyday", Header = "Day;Text;Sum", DateFormat = "dd-MM-yyyy", DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2, Currency = "DKK" });
        return Write(name, string.Join('\n', rows.Select(r => $"{r.Date};BANK TEXT;{r.Amount}").Prepend("Day;Text;Sum")));
    }

    private ImportedFile ImportBank(string path) => new StatementImporter(_workspace).Import(path, "Everyday");

    [Fact]
    public void The_advanced_export_is_read_by_its_header()
    {
        Assert.True(new SpiirCsvParser().CanParse(Advanced));
        var result = new SpiirCsvParser().Read(Advanced);
        Assert.Empty(result.Problems);
        Assert.Equal([21500.5m, -245.75m, -245.75m, -1899m, -1000m, 1000m], result.Transactions.Select(t => t.Amount));
        Assert.Equal([Account, "Spiir Example savings"], result.Transactions.Select(t => t.Account).Distinct());
        var salary = result.Transactions[0];
        Assert.Equal((new DateOnly(2025, 11, 1), "QUIBBLE SALARY", "DKK", "Indkomst › Løn", 2), (salary.Date, salary.Description, salary.Currency, salary.BankCategory, salary.SourceLine));
    }

    [Fact]
    public void Columns_can_be_in_another_order()
    {
        var path = Write("other.csv", "Currency;CategoryName;MainCategoryName;Amount;Description;Date;AccountName\nDKK;Dagligvarer;Husholdning;-1.234,5;QUIBBLE;2025-11-30 00:00:00;Example account\n");
        var row = Assert.Single(new SpiirCsvParser().Read(path).Transactions);
        Assert.Equal((new DateOnly(2025, 11, 30), -1234.5m, "QUIBBLE", Account), (row.Date, row.Amount, row.Description, row.Account));
    }

    [Fact]
    public void Both_exports_give_a_payment_only_once()
    {
        Assert.Equal((ImportStatus.Imported, 4), (Import(Simple) is var first ? first.Status : default, first.NewRowIds.Count));
        // The simple one leaves out what Spiir didn't show, such as transfers.
        Assert.Equal((ImportStatus.Imported, 2, 4), (Import(Advanced) is var second ? second.Status : default, second.NewRowIds.Count, second.DuplicateRows));
        Assert.Equal(6, _workspace.Rows.Count);
    }

    [Fact]
    public void Other_files_are_not_taken_for_Spiirs()
    {
        foreach (var path in new[] { SebSample, RevolutSample, RevolutAccountSample, Fixture("lhv-sample.csv") })
            Assert.False(new SpiirCsvParser().CanParse(path));
        Assert.False(new SpiirCsvParser().CanParse(Write("empty.csv", "\n")));
        Assert.False(new SpiirCsvParser().CanParse(Write("ten.csv", "a;b;c;d;e;f;g;h;i;j\n")));
        Assert.Equal(ImportStatus.Unrecognised, Import(Write("header.csv", "AccountName;Date;Description;Amount;Currency\nA;01-11-2025;B;-1;DKK\n")).Status);
    }

    [Theory]
    [InlineData("31-13-2025", "-5,00", "DKK", "date")]
    [InlineData("11/30/2025", "-5,00", "DKK", "date")]
    [InlineData("30-11-2025", "-45.50", "DKK", "amount")]
    // One krone or a thousand.
    [InlineData("30-11-2025", "-1.234", "DKK", "amount")]
    [InlineData("30-11-2025", "", "DKK", "amount")]
    [InlineData("30-11-2025", "-999999999999999999999999999999999", "DKK", "amount")]
    [InlineData("30-11-2025", "-5,00", "kr.", "currency")]
    public void What_does_not_fit_is_reported_and_not_guessed(string date, string amount, string currency, string field)
    {
        var file = Import(Write("bad.csv", Row("29-11-2025", "-1,00") + "\n" + Row(date, amount, currency: currency) + "\n"));
        var problem = Assert.Single(file.Result.Problems);
        Assert.Equal((ImportStatus.ImportedWithWarnings, field, 2, 1), (file.Status, problem.Field, problem.Line, file.Rows.Count));
    }

    [Theory]
    // In both of the columns that have the name, as the export has it, and in one.
    [InlineData("ZORBLE MARKET", "ZORBLE 12\" MARKET")]
    [InlineData(";ZORBLE MARKET;", ";ZORBLE 12\" MARKET;")]
    public void A_quotation_mark_in_a_name_hides_nothing(string name, string withMark)
    {
        var lines = File.ReadAllLines(Advanced);
        lines[2] = lines[2].Replace(name, withMark);
        var result = new SpiirCsvParser().Read(Write("quote.csv", string.Join("\r\n", lines)));
        Assert.Empty(result.Problems);
        Assert.Equal((6, "ZORBLE 12\" MARKET", 3), (result.Transactions.Count, result.Transactions[1].Description, result.Transactions[1].SourceLine));
    }

    [Fact]
    public void A_name_in_quotation_marks_is_the_same_payment_in_both_exports()
    {
        Import(Write("advanced.csv", File.ReadAllText(Advanced).Replace("ZORBLE MARKET", "ZORBLE \"MARKET\"").Replace("QUIBBLE TRAVEL", "\"QUIBBLE\" TRAVEL")));
        Assert.Equal(2, _workspace.Rows.Count(r => r.Tx.Description == "ZORBLE \"MARKET\""));
        Assert.Empty(Import(Write("simple.csv", File.ReadAllText(Simple).Replace("ZORBLE MARKET", "ZORBLE \"\"MARKET\"\"").Replace("QUIBBLE TRAVEL", "\"\"QUIBBLE\"\" TRAVEL"))).NewRowIds);
        // Excel quotes only what needs it.
        Assert.Empty(Import(Write("excel.csv", File.ReadAllText(Advanced).Replace("ZORBLE MARKET", "\"ZORBLE \"\"MARKET\"\"\"").Replace("DK 1234 \"ZORBLE", "\"DK 1234 ZORBLE").Replace("QUIBBLE TRAVEL", "\"\"\"QUIBBLE\"\" TRAVEL\""))).NewRowIds);
    }

    [Fact]
    public void Quotation_marks_in_two_rows_do_not_make_them_one()
    {
        var lines = File.ReadAllLines(Advanced);
        // In one column of each, so that they would close each other.
        lines[2] = lines[2].Replace(";ZORBLE MARKET;", ";ZORBLE 12\" MARKET;");
        lines[3] = lines[3].Replace(";ZORBLE MARKET;", ";\"QUIBBLE 12 MARKET;").Replace("-245,75", "-99,5");
        var result = new SpiirCsvParser().Read(Write("two.csv", string.Join("\r\n", lines)));
        Assert.Empty(result.Problems);
        Assert.Equal([21500.5m, -245.75m, -99.5m, -1899m, -1000m, 1000m], result.Transactions.Select(t => t.Amount));
        Assert.Equal(["ZORBLE 12\" MARKET", "\"QUIBBLE 12 MARKET"], result.Transactions.Skip(1).Take(2).Select(t => t.Description));
        Assert.Equal([2, 3, 4, 5, 6, 7], result.Transactions.Select(t => t.SourceLine));
    }

    [Fact]
    public void Another_field_in_quotation_marks_changes_nothing_in_the_name()
    {
        var text = File.ReadAllText(Advanced).Replace("ZORBLE MARKET", "ZORBLE \"MARKET\"").Replace("second trip", "\"second trip\"");
        Assert.Equal(["ZORBLE \"MARKET\"", "ZORBLE \"MARKET\""], new SpiirCsvParser().Read(Write("comment.csv", text)).Transactions.Skip(1).Take(2).Select(t => t.Description));
    }

    [Fact]
    public void A_line_break_in_the_simple_export_stays_in_its_row()
    {
        var text = File.ReadAllText(Simple).Replace("second trip", "second\r\n\"\"trip\"\"; again");
        var result = new SpiirCsvParser().Read(Write("break.csv", text));
        Assert.Empty(result.Problems);
        Assert.Equal([1, 2, 3, 5], result.Transactions.Select(t => t.SourceLine));
    }

    [Fact]
    public void A_row_with_a_column_too_many_is_reported()
    {
        var lines = File.ReadAllLines(Advanced);
        lines[2] = lines[2].Replace(";ZORBLE MARKET;", ";ZORBLE; MARKET;");
        var result = new SpiirCsvParser().Read(Write("columns.csv", string.Join('\n', lines)));
        Assert.Equal((5, "row", 3), (result.Transactions.Count, Assert.Single(result.Problems).Field, result.Problems[0].Line));
    }

    [Fact]
    public void Danish_letters_are_read_in_both_character_sets()
    {
        var text = Row("30-11-2025", "-5,00", "SMØRREBRØD") + "\n";
        foreach (var encoding in new[] { new UTF8Encoding(true), new UTF8Encoding(false), Encoding.Latin1 })
            Assert.Equal("SMØRREBRØD", Assert.Single(new SpiirCsvParser().Read(Write("letters.csv", text, encoding)).Transactions).Description);
    }

    [Fact]
    public void What_a_payment_was_in_Spiir_is_suggested_and_never_beats_a_rule()
    {
        Import(Advanced);
        var market = _workspace.Rows.First(r => r.Tx.Description == "ZORBLE MARKET");
        Assert.Equal((TestWorkspace.Supermarket, RowSource.Suggested, true), (market.CategoryId, market.Source, market.IsGuessToAccept));
        // "Hotel" in the name of Spiir's category isn't a hotel's name.
        Assert.Null(_workspace.Rows.Single(r => r.Tx.Description == "QUIBBLE TRAVEL").CategoryId);
        // A transfer is never filed on a suggestion alone.
        Assert.All(_workspace.Rows.Where(r => r.Tx.BankCategory.EndsWith("Kontooverførsel", StringComparison.Ordinal)), r => Assert.NotEqual(CategoryTree.Transfers, r.SectionId));

        _workspace.SaveRules([TestWorkspace.Rule("ZORBLE", TestWorkspace.Takeaway)]);
        Assert.All(_workspace.Rows.Where(r => r.Tx.Description == "ZORBLE MARKET"), r => Assert.Equal(TestWorkspace.Takeaway, r.CategoryId));
    }

    [Fact]
    public void Every_category_that_is_suggested_exists() =>
        Assert.All(SpiirCategories.CategoryIds, id => Assert.NotNull(_workspace.Tree.Leaf(id)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Months_that_the_bank_has_too_count_once(bool isBankFirst)
    {
        var spiir = Write("spiir.csv", string.Join('\n', Row("10-04-2026", "-10,00"), Row("02-05-2026", "-20,00"), Row("03-05-2026", "-30,00"), Row("04-05-2026", "-40,00"), Row("05-05-2026", "-50,00")));
        var bank = BankFile("bank.csv", ("02-05-2026", "-20,00"), ("03-05-2026", "-30,00"), ("04-05-2026", "-40,00"), ("05-05-2026", "-50,00"), ("20-05-2026", "-60,00"));
        var files = isBankFirst ? new[] { ImportBank(bank), Import(spiir) } : [Import(spiir), ImportBank(bank)];
        Assert.All(files, f => Assert.Equal(ImportStatus.Imported, f.Status));
        Assert.Equal([5, 1], files.Select(f => f.NewRowIds.Count));
        Assert.Equal(-210m, _workspace.Rows.Sum(r => r.Tx.Amount));
        Assert.Equal(Account, Assert.Single(_workspace.Rows, r => r.Tx.Bank == "Spiir").Tx.Account);
        // Taken back, the other one's rows are there again.
        new StatementImporter(_workspace).UndoImports([files[1]]);
        Assert.Equal(5, _workspace.Rows.Count);
    }

    [Fact]
    public void What_was_said_of_Spiirs_row_counts_for_the_banks()
    {
        Import(Write("spiir.csv", string.Join('\n', Row("02-05-2026", "-20,00"), Row("03-05-2026", "-30,00"), Row("04-05-2026", "-40,00"))));
        var row = _workspace.Rows.Single(r => r.Tx.Amount == -30m);
        _workspace.SetCategory([row.Id], TestWorkspace.Restaurant);
        ImportBank(BankFile("bank.csv", ("02-05-2026", "-20,00"), ("03-05-2026", "-30,00"), ("04-05-2026", "-40,00")));
        var shown = _workspace.Rows.Single(r => r.Tx.Amount == -30m);
        Assert.Equal(("Example Bank", TestWorkspace.Restaurant, true), (shown.Tx.Bank, shown.CategoryId, shown.IsUserCategory));
    }

    [Fact]
    public void Another_account_is_not_taken_for_the_same()
    {
        ImportBank(BankFile("bank.csv", ("02-05-2026", "-20,00"), ("03-05-2026", "-30,00"), ("04-05-2026", "-40,00"), ("20-05-2026", "-60,00")));
        // Two of five are the same, by chance.
        Import(Write("spiir.csv", string.Join('\n', Row("02-05-2026", "-20,00"), Row("03-05-2026", "-30,00"), Row("04-05-2026", "-41,00"), Row("05-05-2026", "-51,00"), Row("06-05-2026", "-61,00"))));
        Assert.Equal(9, _workspace.Rows.Count);
    }

    [Fact]
    public void A_month_without_the_banks_statement_keeps_Spiirs()
    {
        ImportBank(BankFile("march.csv", ("02-03-2026", "-20,00"), ("03-03-2026", "-30,00"), ("04-03-2026", "-40,00")));
        ImportBank(BankFile("may.csv", ("02-05-2026", "-21,00")));
        var file = Import(Write("spiir.csv", string.Join('\n', Row("02-03-2026", "-20,00"), Row("03-03-2026", "-30,00"), Row("04-03-2026", "-40,00"),
            Row("02-04-2026", "-1,00"), Row("03-04-2026", "-2,00"), Row("04-04-2026", "-3,00"), Row("02-05-2026", "-21,00"))));
        Assert.Equal((ImportStatus.Imported, 3), (file.Status, file.NewRowIds.Count));
        Assert.Equal(-117m, _workspace.Rows.Sum(r => r.Tx.Amount));
    }

    [Fact]
    public void Equal_payments_of_one_day_pair_one_for_one()
    {
        ImportBank(BankFile("bank.csv", ("02-05-2026", "-20,00"), ("02-05-2026", "-20,00"), ("04-05-2026", "-40,00"), ("05-05-2026", "-50,00")));
        Import(Write("spiir.csv", string.Join('\n', Row("02-05-2026", "-20,00"), Row("02-05-2026", "-20,00"), Row("02-05-2026", "-20,00"), Row("04-05-2026", "-40,00"), Row("05-05-2026", "-50,00"))));
        Assert.Equal(3, _workspace.Rows.Count(r => r.Tx.Amount == -20m));
    }

    [Fact]
    public void A_row_that_stands_for_two_others_is_fine()
    {
        // A payment in both of Revolut's layouts and in Spiir's export.
        Import(RevolutSample);
        Import(RevolutAccountSample);
        var before = _workspace.Rows.Count;
        var account = _workspace.Rows.GroupBy(r => (r.Tx.Account, r.Tx.Currency)).MaxBy(g => g.Count())!.ToList();
        var file = Import(Write("spiir.csv", string.Join('\n', account.Select(r => Row(r.Tx.Date.ToString("dd-MM-yyyy"), r.Tx.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture).Replace('.', ','), currency: r.Tx.Currency)))));
        Assert.Equal((ImportStatus.Imported, 0, before), (file.Status, file.NewRowIds.Count, _workspace.Rows.Count));
        _workspace.SetLeftOut([account[0].Id], true);
        Assert.Equal(before - 1, _workspace.Rows.Count);
    }

    [Fact]
    public void Where_two_accounts_fit_the_payments_count_once_and_choices_stay()
    {
        var days = new[] { ("02-05-2026", "-20,00"), ("03-05-2026", "-30,00"), ("04-05-2026", "-40,00") };
        Import(Write("spiir.csv", string.Join('\n', days.Select(d => Row(d.Item1, d.Item2)))));
        _workspace.SetCategory([_workspace.Rows.Single(r => r.Tx.Amount == -30m).Id], TestWorkspace.Restaurant, onlyThese: true);
        var bank = BankFile("bank.csv", days);
        new StatementImporter(_workspace).Import(bank, "Mine");
        Assert.Equal((3, 1), (_workspace.Rows.Count, _workspace.Rows.Count(r => r.IsUserCategory)));
        var second = new StatementImporter(_workspace).Import(bank, "Theirs");
        // The user has them from the bank already, whatever Spiir has.
        Assert.Equal((ImportStatus.Repeated, 3), (second.Status, _workspace.Rows.Count));
        new StatementImporter(_workspace).ImportAnyway(second);
        // Whose it was can't be told any more, so neither account's payment gets it.
        Assert.Equal((6, 0), (_workspace.Rows.Count, _workspace.Rows.Count(r => r.IsUserCategory)));
        Assert.DoesNotContain(_workspace.Rows, r => r.Tx.Bank == "Spiir");
    }

    [Fact]
    public void A_choice_made_in_Spiirs_row_survives_both_of_Revoluts_layouts()
    {
        Import(RevolutAccountSample);
        var account = _workspace.Rows.GroupBy(r => (r.Tx.Account, r.Tx.Currency)).MaxBy(g => g.Count())!.Select(r => r.Tx).ToList();
        // One that nothing else is equal to.
        var one = account.First(t => account.Count(o => (o.Date, o.Amount) == (t.Date, t.Amount)) == 1 && t.Amount < 0);
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        importer.Import(Write("spiir.csv", string.Join('\n', account.Select(t => Row(t.Date.ToString("dd-MM-yyyy"), t.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture).Replace('.', ','), currency: t.Currency)))));
        var id = w.Rows.First(r => (r.Tx.Date, r.Tx.Amount) == (one.Date, one.Amount)).Id;
        w.SetCategory([id], TestWorkspace.Restaurant, onlyThese: true);
        foreach (var path in new[] { RevolutSample, RevolutAccountSample })
        {
            importer.Import(path);
            var shown = Assert.Single(w.Rows, r => (r.Tx.Date, r.Tx.Amount, r.Tx.Currency) == (one.Date, one.Amount, one.Currency) && r.CategoryId == TestWorkspace.Restaurant);
            Assert.Equal(("Revolut", true), (shown.Tx.Bank, shown.IsUserCategory));
        }
        // Said of the row that is shown, it is the later one.
        var last = w.Rows.Single(r => r.CategoryId == TestWorkspace.Restaurant && r.IsUserCategory);
        w.SetCategory([last.Id], TestWorkspace.Takeaway, onlyThese: true);
        Assert.Equal(TestWorkspace.Takeaway, w.Rows.Single(r => r.Id == last.Id).CategoryId);
        var count = w.Rows.Count;
        w.SetLeftOut([last.Id], true);
        Assert.Equal(count - 1, w.Rows.Count);
        w.SetLeftOut([last.Id], false);
        Assert.Equal(count, w.Rows.Count);
    }

    [Fact]
    public void A_note_put_back_by_undo_survives_another_statement()
    {
        Import(RevolutAccountSample);
        var account = _workspace.Rows.GroupBy(r => (r.Tx.Account, r.Tx.Currency)).MaxBy(g => g.Count())!.Select(r => r.Tx).ToList();
        var one = account.First(t => account.Count(o => (o.Date, o.Amount) == (t.Date, t.Amount)) == 1 && t.Amount < 0);
        using var w = new Workspace(new StateStore(":memory:"));
        var importer = new StatementImporter(w);
        LedgerRow Shown() => w.Rows.Single(r => (r.Tx.Date, r.Tx.Amount, r.Tx.Currency, r.Tx.Account) == (one.Date, one.Amount, one.Currency, w.Rows.Any(o => o.Tx.Bank == "Revolut") ? one.Account : Account));
        importer.Import(Write("spiir.csv", string.Join('\n', account.Select(t => Row(t.Date.ToString("dd-MM-yyyy"), t.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture).Replace('.', ','), currency: t.Currency)))));
        w.SetNoteAndFiles(Shown().Id, "first", [], [], new DateOnly(2026, 6, 1));
        w.SetCategory([Shown().Id], TestWorkspace.Restaurant, onlyThese: true);
        importer.Import(RevolutAccountSample);
        Assert.Equal("first", w.NoteOf(Shown().Id));
        w.Undo(w.SetNoteAndFiles(Shown().Id, "second", [], [], new DateOnly(2026, 6, 1)));
        w.Undo(w.SetCategory([Shown().Id], TestWorkspace.Takeaway, onlyThese: true));
        Assert.Equal(("first", TestWorkspace.Restaurant), (w.NoteOf(Shown().Id), Shown().CategoryId));
        importer.Import(RevolutSample);
        Assert.False(Shown().Tx.IsBrief);
        Assert.Equal(("first", TestWorkspace.Restaurant), (w.NoteOf(Shown().Id), Shown().CategoryId));
    }

    [Fact]
    public void A_pension_payment_is_offered_and_not_filed()
    {
        Import(Write("pension.csv", Row("02-05-2026", "-20,00", category: "\"Pension & Opsparing\";\"Pensionsopsparing\"")));
        var row = Assert.Single(_workspace.Rows);
        Assert.Equal((null, CategoryTree.SeedId("Investments", "Investments", "Pension")), (row.CategoryId, row.Suggestion?.CategoryId));
    }
}
