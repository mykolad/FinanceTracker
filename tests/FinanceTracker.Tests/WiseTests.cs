using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Wise's CSV and XML of one balance, its fees, and money that goes to and from it.</summary>
public sealed class WiseTests : IDisposable
{
    private static readonly string Eur = Fixture("wise-eur-sample.csv"), Usd = Fixture("wise-usd-sample.csv"), EurXml = Fixture("wise-eur-camt053-10.xml"), UsdXml = Fixture("wise-usd-camt053-10.xml");
    private const string Iban = "BE00000000000005", Seb = "EE000000000000000001";

    private readonly Workspace _workspace = new(new StateStore(":memory:"));
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-wise").FullName;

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

    private LedgerRow Row(string reference) => _workspace.Rows.Single(r => r.Tx.Reference == reference && r.Tx.Account == "Wise (EUR)");

    private static object Facts(Transaction t) => (t.Date, t.Amount, t.Currency, t.Description, t.Counterparty, t.CounterpartyIban, t.Reference, t.Account, t.BankCategory);

    [Fact]
    public void Both_formats_give_the_same_rows()
    {
        Assert.True(new WiseCsvParser().CanParse(Eur));
        Assert.All(new[] { SebSample, RevolutSample, RevolutAccountSample, EurXml, Fixture("lhv-sample.csv") }, path => Assert.False(new WiseCsvParser().CanParse(path)));
        foreach (var (csv, xml) in new[] { (Eur, EurXml), (Usd, UsdXml) })
        {
            var (a, b) = (new WiseCsvParser().Read(csv), new Camt053Parser().Read(xml));
            Assert.Equal(a.Transactions.Select(Facts), b.Transactions.Select(Facts));
            Assert.Equal(TransactionId.ForFile(a.Transactions), TransactionId.ForFile(b.Transactions));
            Assert.True(a.BalanceChecks.Single().Passed && b.BalanceChecks.Single().Passed);
        }
        Assert.Equal([new DateOnly(2026, 1, 31)], new Camt053Parser().Read(EurXml).Until.Values);
    }

    [Fact]
    public void Importing_one_format_after_the_other_adds_nothing()
    {
        Assert.Equal((ImportStatus.Imported, "Wise", 10), (Import(Eur) is var f ? f.Status : default, f.Bank, f.NewRowIds.Count));
        Assert.Equal((ImportStatus.Imported, 0), (Import(EurXml) is var x ? x.Status : default, x.NewRowIds.Count));
        // Only the XML has the account's number.
        Assert.All(_workspace.Transactions, t => Assert.Equal(Iban, t.AccountIban));
        Assert.Empty(Import(Eur).NewRowIds);
        // Nor would one that names the bank by its BIC too.
        Assert.Empty(Import(Write("bic.xml", File.ReadAllText(EurXml).Replace("<Nm>Wise Europe SA</Nm>", "<BICFI>TRWIBEB1XXX</BICFI><Nm>Wise Europe SA</Nm>"))).NewRowIds);
    }

    [Fact]
    public void A_fee_is_a_row_of_its_own_however_Wise_lists_it()
    {
        var rows = new WiseCsvParser().Read(Eur).Transactions;
        Assert.Equal([(-49.77m, "BALANCE-1000007"), (-0.23m, "FEE-BALANCE-1000007")], rows.Take(2).Select(t => (t.Amount, t.Reference)));
        // "Fees shown separately", with and without the fee also still named at the payment.
        var xml = File.ReadAllText(EurXml);
        var from = xml.IndexOf("<Ntry>", StringComparison.Ordinal);
        var entry = xml[from..(xml.IndexOf("</Ntry>", StringComparison.Ordinal) + 7)];
        var fee = entry.Replace("50.00</Amt>", "0.23</Amt>").Replace(">BALANCE-", ">FEE-BALANCE-").Replace(">0.23</Ttl", ">0.00</Ttl").Replace("Converted 50.00 EUR to 53.90 USD", "Wise Charges for: BALANCE-1000007");
        var apart = xml.Replace(entry, fee + entry.Replace("50.00</Amt>", "49.77</Amt>"));
        foreach (var text in new[] { apart, apart.Replace(">0.23</Ttl", ">0.00</Ttl") })
            Assert.Equal(rows.Select(Facts).ToHashSet(), new Camt053Parser().Read(Write("apart.xml", text)).Transactions.Select(Facts).ToHashSet());
        // An entry that lists two payments has the fee once.
        var two = entry.Replace("</Ntry>", "<NtryDtls><TxDtls><Amt Ccy=\"EUR\">20.00</Amt></TxDtls><TxDtls><Amt Ccy=\"EUR\">30.00</Amt></TxDtls></NtryDtls></Ntry>");
        two = System.Text.RegularExpressions.Regex.Replace(two, "<NtryDtls>(?!<TxDtls><Amt Ccy=\"EUR\">20.00).*?</NtryDtls>", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Equal(rows.Take(2).Select(t => (t.Amount, t.Reference)), new Camt053Parser().Read(Write("two.xml", xml.Replace(entry, two))).Transactions.Take(2).Select(t => (t.Amount, t.Reference)));
        // Taken off what came in, but not on the arriving side of a conversion, whose other side has it.
        var income = new WiseCsvParser().Read(Write("in.csv", File.ReadAllText(Eur).Replace(",0.00,,CREDIT,DEPOSIT", ",0.30,,CREDIT,DEPOSIT"))).Transactions;
        Assert.Equal([25.30m, -0.30m], income.Where(t => t.Reference.EndsWith("TRANSFER-1000005")).Select(t => t.Amount));
        Assert.Equal([53.90m], new WiseCsvParser().Read(Write("usd.csv", File.ReadAllText(Usd).Replace(",0.00,53.90", ",0.23,53.90"))).Transactions.Select(t => t.Amount));
        Import(Eur);
        Assert.Equal(CategoryTree.Spending, Row("FEE-TRANSFER-1000003").SectionId);
    }

    [Fact]
    public void Names_and_references_are_taken_from_what_Wise_says()
    {
        var rows = new Camt053Parser().Read(EurXml).Transactions.Where(t => !t.Reference.StartsWith("FEE")).ToDictionary(t => t.Reference);
        Assert.Equal(("Example Books LONDON", -9m), (rows["CARD-1000006"].Counterparty, rows["CARD-1000006"].Amount));
        Assert.Equal(("FRIEND EXAMPLE", "Lunch"), (rows["TRANSFER-1000005"].Counterparty, rows["TRANSFER-1000005"].Description));
        Assert.Equal(Seb, rows["TRANSFER-1000004"].CounterpartyIban);
    }

    [Fact]
    public void Money_to_and_from_an_own_account_pairs_without_the_fee()
    {
        Import(EurXml);
        TestWorkspace.Add(_workspace, Tx(-200m, "QUIBBLE", account: "SEB …0001", date: new DateOnly(2026, 1, 7)).WithIbans(Seb, Iban), Tx(60m, "QUIBBLE", account: "SEB …0001", date: new DateOnly(2026, 1, 11)).WithIbans(Seb, ""));
        Assert.Equal(-200m, Row("TRANSFER-1000002").OtherSide?.Tx.Amount);
        Assert.Equal(60m, Row("TRANSFER-1000004").OtherSide?.Tx.Amount);
        Assert.False(Row("TRANSFER-1000003").IsTransfer);
    }

    [Fact]
    public void A_payment_to_Wise_that_names_no_account_is_only_asked_about()
    {
        Import(Eur);
        TestWorkspace.Add(_workspace, Tx(-200m, "P100", "Wise Europe SA", "SEB …0001", date: new DateOnly(2026, 1, 7)));
        var row = _workspace.Rows.Single(r => r.Tx.Bank == "SEB");
        Assert.Equal((null, true), (row.CategoryId, row.LikelyTransfer is not null));
    }

    [Fact]
    public void A_conversion_between_two_balances_is_one_transfer()
    {
        Import(Eur);
        Assert.True(Row("BALANCE-1000007").IsSideMissing);
        Import(Usd);
        var row = Row("BALANCE-1000007");
        Assert.Equal((53.90m, "USD", false), (row.OtherSide!.Tx.Amount, row.OtherSide.Tx.Currency, row.IsSideMissing));
        // Another bank's numbers can be the same by chance.
        using var other = TestWorkspace.With(new[] { row.Tx, row.OtherSide.Tx }.Select(t => new Transaction { Date = t.Date, Bank = "LHV", Account = t.Account, Amount = t.Amount, Currency = t.Currency, Reference = t.Reference, Description = t.Description, BankCategory = t.BankCategory }).ToArray());
        Assert.All(other.Rows, r => Assert.Equal((true, null), (r.IsTransfer, r.OtherSide)));
        // The two amounts don't cancel out, so the report can't call them a pair.
        Assert.All(FinanceTracker.Excel.MonthExport.ToTransactions([row, row.OtherSide], _workspace.Tree), t => Assert.Equal(TransferMatcher.Unmatched, t.Transfer));
        // Nor does either side go with an equal amount that moved between other accounts, as in the console app, which knows no conversions.
        var (left, arrived) = (Tx(-49.77m, "QUIBBLE", account: "SEB …0001", date: row.Tx.Date.AddDays(3)), Tx(49.77m, "QUIBBLE", account: "SEB …0002", date: row.Tx.Date));
        Assert.Equal([(left, arrived)], new TransferMatcher().Pair([row.Tx, row.OtherSide.Tx, arrived, left]));
    }

    [Fact]
    public void A_statement_without_payments_is_no_unknown_file()
    {
        var csv = Import(Write("empty.csv", File.ReadLines(Eur).First() + "\n"));
        Assert.Equal((ImportStatus.Imported, "Wise", 0), (csv.Status, csv.Bank, csv.Rows.Count));
        var text = File.ReadAllText(UsdXml).Replace(">53.90<", ">0.00<");
        var empty = text.Remove(text.IndexOf("<Ntry>", StringComparison.Ordinal), text.IndexOf("</Ntry>", StringComparison.Ordinal) + 7 - text.IndexOf("<Ntry>", StringComparison.Ordinal));
        var xml = Import(Write("empty.xml", empty));
        Assert.Equal((ImportStatus.Imported, "Wise", "Wise (USD)"), (xml.Status, xml.Bank, xml.Result.Empty?.Account));
        // One that isn't booked yet is no payment either.
        Assert.NotNull(new Camt053Parser().Read(Write("pending.xml", text.Replace("<Cd>BOOK</Cd>", "<Cd>PDNG</Cd>"))).Empty);
        // It still says that there was nothing until its end.
        Import(Usd);
        Assert.Equal(new DateOnly(2026, 1, 31), _workspace.Coverage.EndOf(_workspace.Transactions.First()));
        // The balance changed, so there was something.
        Assert.Equal(ImportStatus.Blocked, Import(Write("lost.xml", empty.Replace("<Amt Ccy=\"USD\">0.00", "<Amt Ccy=\"USD\">5.00").Replace("<Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy=\"USD\">5.00", "<Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy=\"USD\">0.00"))).Status);
    }

    [Fact]
    public void A_missing_or_unreadable_row_stops_the_import()
    {
        var lines = File.ReadAllLines(Eur);
        Assert.Equal(ImportStatus.Blocked, Import(Write("gap.csv", string.Join("\n", lines.Where((_, i) => i != 3)))).Status);
        var bad = Import(Write("bad.csv", File.ReadAllText(Eur).Replace("-9.05,EUR", "nine,EUR")));
        Assert.Equal((ImportStatus.Blocked, "amount"), (bad.Status, bad.Result.Problems.Single().Field));
        // The balances add up without the fee, so nothing else would show it.
        foreach (var (name, text, good) in new[] { ("fee.csv", File.ReadAllText(Eur), ",0.23,"), ("fee.xml", File.ReadAllText(EurXml), ">0.23</Ttl") })
        {
            var file = Import(Write(name, text.Replace(good, good.Replace("0.23", "some"))));
            Assert.Equal((ImportStatus.Blocked, "fee"), (file.Status, file.Result.Problems.Single().Field));
        }
        // So are a row without its number and a statement without balances.
        Assert.Equal(ImportStatus.Blocked, Import(Write("id.csv", File.ReadAllText(Eur).Replace("CARD-1000006", ""))).Status);
        Assert.Equal(ImportStatus.Blocked, Import(Write("id.xml", File.ReadAllText(EurXml).Replace("CARD-1000006", ""))).Status);
        Assert.Equal(ImportStatus.Blocked, Import(Write("none.xml", File.ReadAllText(EurXml).Replace(">CLBD<", ">XXXX<").Replace(">OPBD<", ">XXXX<"))).Status);
        Assert.Empty(_workspace.Rows);
    }

    [Fact]
    public void The_same_payment_with_another_balance_is_the_same_one()
    {
        // Money that Wise invests is worth something else at each export, and all balances move with it.
        Import(Eur);
        var lines = File.ReadAllLines(Eur);
        var moved = lines.Skip(1).Select(l => l.Split(',')).Select(f => string.Join(',', f.Select((v, i) => i == 7 ? (decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture) + 0.07m).ToString(System.Globalization.CultureInfo.InvariantCulture) : v)));
        Assert.Equal((ImportStatus.Imported, 0), (Import(Write("later.csv", string.Join("\n", moved.Prepend(lines[0])))) is var f ? f.Status : default, f.NewRowIds.Count));
    }

    [Fact]
    public void The_example_rules_file_top_ups_conversions_and_fees()
    {
        var rows = new WiseCsvParser().Read(Eur).Transactions.ToList();
        Categorizer.FromFile(ExampleConfig("rules")).Apply(rows);
        string Of(string id) => rows.Single(t => t.Reference == id).Subcategory;
        Assert.Equal(["Between own accounts", "Between own accounts", "Bank fees"], new[] { "TRANSFER-1000002", "BALANCE-1000007", "FEE-CARD-1000006" }.Select(Of));
    }
}
