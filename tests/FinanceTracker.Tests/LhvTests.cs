using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>LHV's CSV and the standard XML (CAMT.053), and what account numbers in statements say about transfers.</summary>
public sealed class LhvTests : IDisposable
{
    private static readonly string Csv = Fixture("lhv-sample.csv"), Xml02 = Fixture("lhv-camt053-02.xml"), Xml08 = Fixture("lhv-camt053-08.xml");
    private const string Lhv = "EE007700000000000001", Seb = "EE000000000000000001", Revolut = "LT000000000000000003";

    private readonly Workspace _workspace = new(new StateStore(":memory:"));
    private readonly string _folder = Directory.CreateTempSubdirectory("ft-lhv").FullName;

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

    private static (DateOnly, decimal, string, string, string, string, string, string, string) Facts(Transaction t) =>
        (t.Date, t.Amount, t.Currency, t.Description, t.Counterparty, t.Reference, t.Account, t.AccountIban, t.CounterpartyIban);

    [Fact]
    public void All_three_files_give_the_same_payments()
    {
        var csv = new LhvCsvParser().Read(Csv);
        Assert.Equal((5, 0), (csv.Transactions.Count, csv.Problems.Count));
        Assert.All(csv.Transactions, t => Assert.Equal(("LHV", "LHV …0001"), (t.Bank, t.Account)));
        Assert.Equal([1500m, -45.20m, -200m, -61.35m, 12m], csv.Transactions.Select(t => t.Amount));
        Assert.Equal(Seb, csv.Transactions[2].CounterpartyIban);
        foreach (var path in new[] { Xml02, Xml08 })
        {
            Assert.True(new Camt053Parser().CanParse(path));
            var xml = new Camt053Parser().Read(path);
            Assert.Equal(csv.Transactions.Select(Facts), xml.Transactions.Select(Facts));
            Assert.Equal((1305.45m, true), (xml.BalanceChecks.Single().Closing, xml.BalanceChecks.Single().Passed));
        }
    }

    [Fact]
    public void Importing_the_other_formats_after_one_adds_nothing()
    {
        Assert.Equal(("LHV", 5), (Import(Xml08).Bank, _workspace.Rows.Count));
        Assert.All(new[] { Csv, Xml02 }, path => Assert.Equal((ImportStatus.Imported, 0, 5), (Import(path) is var f ? f.Status : default, f.NewRowIds.Count, f.DuplicateRows)));
        Assert.Equal(5, _workspace.Rows.Count);
    }

    [Fact]
    public void Only_LHV_files_are_taken_for_LHV()
    {
        var parser = new LhvCsvParser();
        Assert.All(new[] { SebSample, RevolutSample, RevolutAccountSample, Xml02 }, path => Assert.False(parser.CanParse(path)));
        Assert.All(new[] { SebSample, RevolutSample, Csv }, path => Assert.False(new Camt053Parser().CanParse(path)));
        Assert.False(new SebCsvParser().CanParse(Csv));
        Assert.False(new RevolutCsvParser().CanParse(Csv));
    }

    [Fact]
    public void The_language_and_the_separators_are_the_customers_choice()
    {
        // Another language, semicolons between fields and a comma in amounts.
        var lines = File.ReadAllLines(Csv);
        var header = string.Join(';', Enumerable.Range(1, 16).Select(i => $"\"Veerg {i}\""));
        var rows = DelimitedReader.ReadFile(Csv, ',').Skip(1).Where(r => r.Length == 16)
            .Select(r => string.Join(';', r.Select((v, i) => $"\"{(i == 6 ? v.Replace('.', ',') : v.Replace("\"", "\"\""))}\"")));
        var path = Write("ee.csv", string.Join("\r\n", rows.Prepend(header)));
        Assert.True(new LhvCsvParser().CanParse(path));
        Assert.Equal(new LhvCsvParser().Read(Csv).Transactions.Select(Facts), new LhvCsvParser().Read(path).Transactions.Select(Facts));
    }

    [Fact]
    public void An_entry_that_cannot_be_read_or_is_missing_stops_the_import()
    {
        var text = File.ReadAllText(Xml02);
        var bad = new Camt053Parser().Read(Write("bad.xml", text.Replace("<Amt Ccy=\"EUR\">61.35</Amt>", "<Amt Ccy=\"EUR\">sixty</Amt>")));
        Assert.Equal(("Entry 4: amount 'sixty' could not be read, row skipped.", 4), (bad.Problems.Single().Message, bad.Transactions.Count));
        Assert.DoesNotContain("xmlns", bad.Problems.Single().RawLine);
        var from = text.IndexOf("<Ntry>", StringComparison.Ordinal);
        var missing = Import(Write("missing.xml", text.Remove(from, text.IndexOf("</Ntry>", StringComparison.Ordinal) + 7 - from)));
        Assert.Equal((ImportStatus.Blocked, 1500m), (missing.Status, missing.Result.FailedChecks.Single().Difference));
        Assert.Equal(ImportStatus.Unrecognised, Import(Write("cut.xml", text[..^200])).Status);
        Assert.Equal(ImportStatus.Unrecognised, Import(Write("other.xml", "<?xml version=\"1.0\"?><note>hello</note>")).Status);
    }

    [Fact]
    public void Pending_entries_wait_and_a_batch_gives_its_payments()
    {
        const string start = """<Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02"><BkToCstmrStmt><Stmt><Acct><Id><Othr><Id>12-345678901</Id></Othr></Id><Svcr><FinInstnId><Nm>Some Bank</Nm></FinInstnId></Svcr></Acct>""";
        const string pending = """<Ntry><Amt Ccy="SEK">5.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>PDNG</Sts><BookgDt><Dt>2026-01-03</Dt></BookgDt></Ntry>""";
        const string batch = """
            <Ntry><Amt Ccy="SEK">30.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><DtTm>2026-01-02T23:30:00+02:00</DtTm></BookgDt><AcctSvcrRef>B1</AcctSvcrRef><NtryDtls>
            <TxDtls><AmtDtls><TxAmt><Amt Ccy="SEK">10.00</Amt></TxAmt></AmtDtls><RltdPties><Cdtr><Nm>First</Nm></Cdtr></RltdPties></TxDtls>
            <TxDtls><AmtDtls><TxAmt><Amt Ccy="SEK">20.00</Amt></TxAmt></AmtDtls><RltdPties><Cdtr><Nm>Second</Nm></Cdtr></RltdPties></TxDtls></NtryDtls></Ntry>
            """;
        const string end = "</Stmt></BkToCstmrStmt></Document>";
        var rows = new Camt053Parser().Read(Write("batch.xml", start + pending + batch + end)).Transactions;
        Assert.Equal([("First", -10m, "B1/1"), ("Second", -20m, "B1/2")], rows.Select(r => (r.Description, r.Amount, r.Reference)));
        Assert.Equal([(true, false), (false, true)], rows.Select(r => (r.RawLine.Contains("First"), r.RawLine.Contains("Second"))));
        Assert.All(rows, r => Assert.Contains("<AcctSvcrRef>B1</AcctSvcrRef>", r.RawLine));
        Assert.All(rows, r => Assert.Equal(("Some Bank", "Some Bank …8901", "SEK", new DateOnly(2026, 1, 2)), (r.Bank, r.Account, r.Currency, r.Date)));
        // Another account there, whose number ends the same.
        var twin = new Camt053Parser().Read(Write("twin.xml", start.Replace("12-345678901", "98-765678901") + batch + end)).Transactions;
        Assert.Equal(rows.Select(r => r.Account), twin.Select(r => r.Account));
        Assert.Empty(TransactionId.ForFile(rows).Intersect(TransactionId.ForFile(twin)));
        // Without a reference the payments go by what they say.
        Assert.All(new Camt053Parser().Read(Write("noref.xml", start + batch.Replace("<AcctSvcrRef>B1</AcctSvcrRef>", "") + end)).Transactions, r => Assert.Equal("", r.Reference));
        // On its own in the next statement, a payment is still the one that was in the batch.
        var named = batch.Replace("<TxDtls><AmtDtls><TxAmt><Amt Ccy=\"SEK\">10", "<TxDtls><Refs><AcctSvcrRef>P1</AcctSvcrRef></Refs><AmtDtls><TxAmt><Amt Ccy=\"SEK\">10");
        // Whether or not the entry has the same reference as one of them.
        var shared = named.Replace(">P1<", ">B1<").Replace("<TxDtls><AmtDtls>", "<TxDtls><Refs><AcctSvcrRef>P2</AcctSvcrRef></Refs><AmtDtls>");
        Assert.Equal(["B1", "P2"], new Camt053Parser().Read(Write("shared.xml", start + shared + end)).Transactions.Select(r => r.Reference));
        Assert.Equal(["B1/1", "B1/2"], new Camt053Parser().Read(Write("same.xml", start + shared.Replace(">P2<", ">B1<") + end)).Transactions.Select(r => r.Reference));
        var inBatch = new Camt053Parser().Read(Write("inbatch.xml", start + named + end)).Transactions;
        var alone = named.Replace("30.00", "10.00");
        alone = alone.Remove(alone.LastIndexOf("<TxDtls>", StringComparison.Ordinal)) + "</NtryDtls></Ntry>";
        var single = new Camt053Parser().Read(Write("single.xml", start + alone + end)).Transactions;
        Assert.Equal(TransactionId.ForFile(inBatch)[0], Assert.Single(TransactionId.ForFile(single)));
        // Parts that don't add up, in another currency say, leave the entry whole.
        var whole = new Camt053Parser().Read(Write("whole.xml", start + batch.Replace("20.00", "21.00") + end)).Transactions;
        Assert.Equal([(-30m, "B1", "Batch of 2 payments", "")], whole.Select(r => (r.Amount, r.Reference, r.Description, r.Counterparty)));
        var foreign = new Camt053Parser().Read(Write("foreign.xml", start + batch.Replace("<TxAmt><Amt Ccy=\"SEK\">", "<TxAmt><Amt Ccy=\"USD\">") + end)).Transactions;
        Assert.Equal([(-30m, "SEK")], foreign.Select(r => (r.Amount, r.Currency)));
    }

    [Fact]
    public void The_same_month_in_another_kind_of_file_is_not_counted_twice()
    {
        // A bank whose CSV and XML call a payment differently, so no id agrees.
        var rows = new LhvCsvParser().Read(Csv).Transactions;
        TestWorkspace.Add(_workspace, rows.Select(t => Tx(t.Amount, t.Description, account: "My account", bank: "Example Bank", date: t.Date)).ToArray());
        var file = Import(Xml02);
        Assert.Equal((ImportStatus.Repeated, "My account", 5, 5), (file.Status, file.Repeats!.Account, file.Repeats.Rows, _workspace.Rows.Count));
        new StatementImporter(_workspace).ImportAnyway(file);
        Assert.Equal(10, _workspace.Rows.Count);
        new StatementImporter(_workspace).UndoImportAnyway(file);
        Assert.Equal((ImportStatus.Repeated, 5), (file.Status, _workspace.Rows.Count));
    }

    [Fact]
    public void Another_account_with_the_same_amounts_is_not_a_repeat()
    {
        var xml = File.ReadAllText(Xml02);
        Import(Csv);
        Assert.Equal((ImportStatus.Imported, 5), (Import(Write("second.xml", xml.Replace(Lhv, "EE007700000000000002"))) is var f ? f.Status : default, f.NewRowIds.Count));
    }

    [Fact]
    public void Equal_payments_with_other_references_in_the_same_kind_of_file_are_new()
    {
        var lines = File.ReadAllLines(Csv);
        string Day(string name, string end) => Write(name, string.Join("\r\n", Enumerable.Range(1, 3).Select(i => lines[2].Replace("\"" + 2.ToString("X32") + "\"", $"\"{end}{i}\"")).Prepend(lines[0])));
        Assert.Equal((3, 3), (Import(Day("a.csv", "A")).NewRowIds.Count, Import(Day("b.csv", "B")).NewRowIds.Count));
    }

    [Fact]
    public void Rows_from_a_file_the_user_described_before_are_known_again()
    {
        // As the column mapper stored them: no account number.
        var rows = new LhvCsvParser().Read(Csv).Transactions.Select(t => t.WithIbans("", "")).ToList();
        var ids = TransactionId.ForFile(rows);
        // Another PC that only ever had the new version gives them the same ids, so a sync doesn't make two of each.
        Assert.Equal(ids, TransactionId.ForFile(new LhvCsvParser().Read(Csv).Transactions));
        _workspace.AddImport(new ImportRecord("i", "old", "LHV", "", "2026-01-01", "2026-01-31", 5, 5, 0, []), rows.Select((t, i) => t.WithId(ids[i])));
        Assert.Equal((ImportStatus.Imported, 0), (Import(Csv) is var f ? f.Status : default, f.NewRowIds.Count));
        Assert.Equal(0, Import(Xml02).NewRowIds.Count);
        Assert.All(_workspace.Transactions, t => Assert.Equal(Lhv, t.AccountIban));
        // Two such accounts in one file don't both get the same row.
        var both = new[] { Lhv, "EE117700000099990001" }.Select(n => rows[0].WithIbans(n, "")).ToList();
        Assert.Equal(2, TransactionId.ForFile(both, [rows[0].WithId(ids[0])]).Distinct().Count());
        // They belong to that account now, so another one whose number ends the same doesn't find them.
        Assert.Equal(5, Import(Write("twin.xml", File.ReadAllText(Xml02).Replace(Lhv, "EE117700000099990001").Replace("<AcctSvcrRef>000", "<AcctSvcrRef>ABC"))).NewRowIds.Count);
    }

    [Fact]
    public void A_file_described_without_its_references_is_a_repeat()
    {
        var rows = new LhvCsvParser().Read(Csv).Transactions;
        TestWorkspace.Add(_workspace, rows.Select(t => Tx(t.Amount, t.Description, account: t.Account, bank: "LHV", date: t.Date)).ToArray());
        Assert.Equal(ImportStatus.Repeated, Import(Csv).Status);
    }

    [Fact]
    public void A_Revolut_file_the_user_described_is_compared_like_any_other()
    {
        new StatementImporter(_workspace).Import(RevolutSample);
        var rows = _workspace.Transactions.Where(t => t.Account == _workspace.Transactions.GroupBy(x => x.Account).MaxBy(g => g.Count())!.Key).ToList();
        var described = rows.Select((t, i) => Tx(t.Amount, t.Description, account: "Mine", bank: "Revolut", currency: t.Currency, date: t.Date).WithId($"d{i}")).ToList();
        Assert.True(rows.Count >= 3);
        Assert.NotNull(RepeatedStatement.Find(described, _workspace.Transactions));
        // The app's own two layouts still go together.
        var brief = new RevolutAccountCsvParser().Read(RevolutAccountSample).Transactions;
        var ids = TransactionId.ForFile(brief);
        Assert.Null(RepeatedStatement.Find(brief.Select((t, i) => t.WithId(ids[i])).ToList(), _workspace.Transactions));
    }

    [Fact]
    public void A_statement_that_does_not_add_up_says_nothing_of_how_far_it_goes()
    {
        var file = Import(Write("wrong.xml", File.ReadAllText(Xml02).Replace("1305.45", "1300.45")));
        Assert.NotEqual(ImportStatus.Imported, file.Status);
        new StatementImporter(_workspace).ImportAnyway(file);
        Assert.Equal((5, new DateOnly(2026, 1, 9)), (_workspace.Rows.Count, _workspace.Coverage.End));
        // The same period from one that does counts.
        Import(Xml02);
        Assert.Equal(new DateOnly(2026, 1, 31), _workspace.Coverage.End);
        Assert.Equal(new DateOnly(2026, 1, 31), _workspace.Coverage.EndOf(_workspace.Transactions.First()));
    }

    [Fact]
    public void The_XML_says_how_far_it_goes()
    {
        Assert.All([Xml02, Xml08], file => Assert.Equal([new DateOnly(2026, 1, 31)], new Camt053Parser().Read(file).Until.Values));
        Assert.Empty(new LhvCsvParser().Read(Csv).Until);
        // Made on a day of its own period, which the file says once for all its statements.
        var early = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xml");
        File.WriteAllText(early, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Xml02), "<CreDtTm>[^<]*", "<CreDtTm>2026-01-20T10:00:00"));
        Assert.Equal([new DateOnly(2026, 1, 19)], new Camt053Parser().Read(early).Until.Values);
        File.Delete(early);
        Assert.Equal([new DateOnly(2026, 1, 31)], new RevolutCsvParser().Read(TestData.RevolutSample).Until.Values.Distinct());
    }

    [Fact]
    public void Revoluts_XML_never_stands_for_a_pocket_row()
    {
        var brief = new RevolutAccountCsvParser().Read(RevolutAccountSample).Transactions.Select((t, i) => t.WithId($"b{i}")).ToList();
        var xml = brief.Select((t, i) => new Transaction { Id = $"x{i}", Date = t.Date, Bank = "Revolut", Account = "Revolut …0003", Description = t.Description, Amount = t.Amount, Currency = t.Currency, BalanceAfter = t.BalanceAfter, RawLine = "<Ntry></Ntry>" });
        Assert.Empty(RevolutAccounts.Pair([.. brief, .. xml]));
    }

    [Fact]
    public void Revoluts_XML_after_its_CSV_is_a_repeat()
    {
        var rows = new LhvCsvParser().Read(Csv).Transactions;
        TestWorkspace.Add(_workspace, rows.Select(t => Tx(t.Amount, t.Description, account: "Personal Account (EUR)", bank: "Revolut", date: t.Date)).ToArray());
        Assert.Equal(ImportStatus.Repeated, Import(Write("revolut.xml", File.ReadAllText(Xml02).Replace("LHVBEE22", "REVOLT21"))).Status);
    }

    [Fact]
    public void A_blank_line_does_not_upset_the_search_for_the_format()
    {
        Assert.False(new LhvCsvParser().CanParse(Write("blank.csv", "\n\na;b")));
        Assert.Equal(("LHV", 5), (Import(Write("blank.xml", File.ReadAllText(Xml02).Replace("?><Document", "?>\n\n<Document"))) is var f ? f.Bank : "", f.Rows.Count));
    }

    [Fact]
    public void What_a_newer_version_stored_with_a_row_survives_a_new_import()
    {
        using var store = new StateStore(":memory:");
        var workspace = new Workspace(store);
        var rows = new LhvCsvParser().Read(Csv).Transactions;
        var id = TransactionId.ForFile(rows)[0];
        workspace.AddImport(new ImportRecord("i", "old", "LHV", "", "2026-01-01", "2026-01-31", 1, 1, 0, []), [rows[0].WithId(id).WithIbans("", "")]);
        var newer = System.Text.Json.Nodes.JsonNode.Parse(store.Get(new Entry("tx", id, "doc"))!)!.AsObject();
        newer["purpose"] = "SALA";
        store.Apply([new Change("tx", id, "doc", newer.ToJsonString(), $"{DateTimeOffset.UtcNow.AddSeconds(1).ToUnixTimeMilliseconds():D15}-00000-newer")]);
        using var again = new Workspace(store);
        new StatementImporter(again).Import(Csv);
        Assert.Equal(Lhv, again.Transaction(id)!.AccountIban);
        Assert.Contains("\"purpose\":\"SALA\"", store.Get(new Entry("tx", id, "doc")));
    }

    [Fact]
    public void Two_accounts_whose_numbers_end_the_same_stay_two()
    {
        const string twin = "EE117700000099990001";
        Transaction[] same = [Of("LHV …0001", Lhv, "", -5m, 5, "KIOSK"), Of("LHV …0001", twin, "", -5m, 5, "KIOSK")];
        Assert.NotEqual(TransactionId.ForFile([same[0]]), TransactionId.ForFile([same[1]]));
        // Only LHV is known to number payments across all accounts, so a long reference at another bank isn't enough.
        var elsewhere = new Camt053Parser().Read(Write("a.xml", File.ReadAllText(Xml02).Replace("LHVBEE22", "HABAEE2X"))).Transactions;
        var twins = new Camt053Parser().Read(Write("b.xml", File.ReadAllText(Xml02).Replace("LHVBEE22", "HABAEE2X").Replace(Lhv, twin))).Transactions;
        Assert.Empty(TransactionId.ForFile(elsewhere).Intersect(TransactionId.ForFile(twins)));
        var one = File.ReadAllText(Xml02).Replace(new string('0', 31), "");
        Assert.Empty(TransactionId.ForFile(new Camt053Parser().Read(Write("one.xml", one)).Transactions).Intersect(TransactionId.ForFile(new Camt053Parser().Read(Write("twin.xml", one.Replace(Lhv, twin))).Transactions)));
        TestWorkspace.Add(_workspace, Of("LHV …0001", Lhv, twin, -50m, 5, "QUIBBLE"), Of("LHV …0001", twin, Lhv, 50m, 5, "QUIBBLE"));
        Assert.Equal(("T001", "T001"), (_workspace.Row(0).PairId, _workspace.Row(1).PairId));
        // Ids of rows from before numbers were kept don't change.
        var seb = new SebCsvParser().Read(SebSample).Transactions;
        Assert.Equal(TransactionId.ForFile(seb.Select(t => t.WithIbans("", "")).ToList()), TransactionId.ForFile(seb));
    }

    [Theory]
    [InlineData(">1305.45<", ">lots<")]
    [InlineData(">100.00<", "><")]
    [InlineData("<Amt Ccy=\"EUR\">1305.45<", "<Amt Ccy=\"USD\">1305.45<")]
    public void A_balance_that_is_there_but_cannot_be_used_stops_the_import(string stated, string instead)
    {
        var text = File.ReadAllText(Xml02);
        Assert.Contains(stated, text);
        var file = Import(Write("balance.xml", text.Replace(stated, instead)));
        Assert.Equal((ImportStatus.Blocked, true), (file.Status, file.Result.FailedChecks.Single().IsUnclear));
        // Nor can one without the other. A statement that gives none has nothing to check.
        var one = new Camt053Parser().Read(Write("one.xml", text.Replace("<Cd>CLBD</Cd>", "<Cd>XXXX</Cd>")));
        Assert.True(one.FailedChecks.Single().IsUnclear);
        Assert.Empty(new Camt053Parser().Read(Write("none.xml", text.Replace("<Cd>CLBD</Cd>", "<Cd>XXXX</Cd>").Replace("<Cd>OPBD</Cd>", "<Cd>XXXX</Cd>"))).BalanceChecks);
    }

    [Fact]
    public void A_description_with_a_line_break_is_no_obstacle()
    {
        var path = Write("break.csv", File.ReadAllText(Csv).Replace("Salary January", "Salary\r\nJanuary"));
        Assert.Equal(("LHV", 5), (Import(path) is var f ? f.Bank : "", f.Rows.Count));
    }

    // ------------------------------------------------------------------ own accounts

    private static Transaction Of(string account, string iban, string other, decimal amount, int day, string text) =>
        Tx(amount, text, account: account, bank: account.Split(' ')[0], date: new DateOnly(2026, 1, day)).WithIbans(iban, other);

    [Fact]
    public void A_payment_to_an_account_that_was_imported_too_is_a_transfer()
    {
        TestWorkspace.Add(_workspace, Of("SEB …0001", Seb, Lhv, -50m, 5, "QUIBBLE"), Of("LHV …0001", Lhv, Seb, 50m, 5, "QUIBBLE"), Of("SEB …0001", Seb, "EE000000000000000097", -50m, 6, "QUIBBLE"));
        Assert.Equal((CategoryTree.OwnAccounts, RowSource.OwnAccount, "T001", false), (_workspace.Row(0).CategoryId, _workspace.Row(0).Source, _workspace.Row(0).PairId, _workspace.Row(0).NeedsReview));
        Assert.Equal("T001", _workspace.Row(1).PairId);
        Assert.Null(_workspace.Row(2).CategoryId);
        // The user's word and a rule both come first.
        _workspace.SetNotTransfer("r0");
        Assert.Null(_workspace.Row(0).CategoryId);
        _workspace.SaveRules([TestWorkspace.Rule("QUIBBLE", CategoryTree.SeedId("Investments", "Investments", "Pension"))]);
        Assert.Equal(CategoryTree.Investments, _workspace.Row(1).SectionId);
    }

    [Fact]
    public void The_other_side_is_a_transfer_too_when_only_one_row_can_be_it()
    {
        // Revolut's rows don't name an account, but the statement says which number the account has.
        TestWorkspace.Add(_workspace, Of("SEB …0001", Seb, Revolut, -50m, 5, "TOP UP"), Of("Revolut", Revolut, "", 50m, 6, "QUIBBLE"), Of("Revolut", Revolut, "", 50m, 25, "QUIBBLE"));
        Assert.Equal((RowSource.OwnAccount, "T001"), (_workspace.Row(1).Source, _workspace.Row(1).PairId));
        Assert.Null(_workspace.Row(2).CategoryId);
    }

    [Fact]
    public void A_rule_without_a_name_or_a_category_moved_to_Spending_keeps_rows_out_of_transfers()
    {
        TestWorkspace.Add(_workspace, Of("SEB …0001", Seb, Revolut, -50m, 5, "SNORKEL"), Of("Revolut", Revolut, "", 50m, 5, "QUIBBLE"));
        _workspace.SaveRules([TestWorkspace.Rule("QUIBBLE", null) with { Name = "" }]);
        Assert.Equal((RowSource.OwnAccount, RowSource.None, null), (_workspace.Row(0).Source, _workspace.Row(1).Source, _workspace.Row(1).CategoryId));
        _workspace.SaveRules([TestWorkspace.Rule("SNORKEL", _workspace.Tree.Children(_workspace.Tree.Find(CategoryTree.OwnAccounts)!.ParentId!).First(c => c.Id != CategoryTree.OwnAccounts).Id)]);
        _workspace.MoveNode(CategoryTree.OwnAccounts, CategoryTree.SeedId("Spending", "Home"), 0);
        Assert.Equal((true, null), (_workspace.Row(0).IsTransfer, _workspace.Row(1).CategoryId));
        using var other = TestWorkspace.With(_workspace.Transactions.ToArray());
        other.MoveNode(CategoryTree.OwnAccounts, CategoryTree.SeedId("Spending", "Home"), 0);
        Assert.All(other.Rows, r => Assert.Null(r.CategoryId));
    }

    [Fact]
    public void With_two_rows_it_can_be_the_user_is_asked()
    {
        TestWorkspace.Add(_workspace, Of("SEB …0001", Seb, Revolut, -50m, 5, "TOP UP"), Of("Revolut", Revolut, "", 50m, 5, "QUIBBLE"), Of("Revolut", Revolut, "", 50m, 6, "FRIEND EXAMPLE"));
        Assert.All(new[] { 1, 2 }, i => Assert.Equal((null, true), (_workspace.Row(i).CategoryId, _workspace.Row(i).LikelyTransfer is not null)));
    }

    [Fact]
    public void A_row_too_many_leaves_all_open_until_the_user_rules_it_out()
    {
        Transaction In(int day) => Of("Revolut", Revolut, "", 50m, day, "QUIBBLE " + day);
        Transaction Out(int day) => Of("SEB …0001", Seb, Revolut, -50m, day, "TOP UP");
        // Days 6 and 11 could be the two that arrived, so day 1 isn't certain.
        TestWorkspace.Add(_workspace, Out(1), Out(6), In(1), In(6), In(11));
        Assert.All(new[] { 2, 3, 4 }, i => Assert.Null(_workspace.Row(i).CategoryId));
        _workspace.SetNotTransfer("r4");
        Assert.All(new[] { 2, 3 }, i => Assert.Equal(RowSource.OwnAccount, _workspace.Row(i).Source));
        // As many as were sent: all of them are, whichever goes with which.
        Transaction[] legs = [Out(1), Out(6)], rows = [In(5), In(6)];
        Assert.Equal(rows, OtherSides.Find(legs, rows, new OwnAccounts([.. legs, .. rows])).Select(p => p.Other).OrderBy(t => t.Date));
    }

    [Fact]
    public void Pairs_go_by_the_account_that_is_named()
    {
        var (toLhv, toRevolut) = (Of("SEB …0001", Seb, Lhv, -50m, 5, "a"), Of("SEB …0001", Seb, Revolut, -50m, 5, "b"));
        var (atRevolut, atLhv) = (Of("Revolut", Revolut, "", 50m, 5, "c"), Of("LHV …0001", Lhv, Seb, 50m, 7, "d"));
        Transaction[] all = [toLhv, toRevolut, atRevolut, atLhv];
        var pairs = new TransferMatcher(own: new OwnAccounts(all)).Pair(all);
        Assert.Equal([(toLhv, atLhv), (toRevolut, atRevolut)], pairs.OrderBy(p => p.Out.Description));
        Assert.False(new TransferMatcher(own: new OwnAccounts(all)).IsOtherSide(toLhv, atRevolut));
    }

    [Fact]
    public void Account_numbers_are_found_in_rows_stored_before_they_were_kept()
    {
        using var store = new StateStore(":memory:");
        var workspace = new Workspace(store);
        new StatementImporter(workspace).Import(SebSample);
        var row = workspace.Transactions.First(t => t.CounterpartyIban == Revolut);
        // As the version before wrote it.
        var entry = store.Get(new Entry("tx", row.Id, "doc"))!;
        var older = System.Text.Json.Nodes.JsonNode.Parse(entry)!.AsObject();
        Assert.True(older.Remove("iban") && older.Remove("otherIban"));
        store.Apply([new Change("tx", row.Id, "doc", older.ToJsonString(), $"{DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds():D15}-00000-older")]);
        using var again = new Workspace(store);
        // A file the user described can have the other side's account first.
        var line = row.RawLine;
        Assert.Equal((Seb, Revolut), SebCsvParser.Ibans(line, row.Account, row.Reference));
        Assert.Equal(("", ""), SebCsvParser.Ibans(line.Replace(Seb, "X").Replace(Revolut, Seb).Replace("X", Revolut), row.Account, row.Reference));
        Assert.Equal(("", ""), SebCsvParser.Ibans(line, row.Account, "other"));
        Assert.Equal((Seb, Revolut), (again.Transaction(row.Id)!.AccountIban, again.Transaction(row.Id)!.CounterpartyIban));
    }

    [Fact]
    public void Importing_again_adds_account_numbers_to_rows_without_them()
    {
        var rows = new Camt053Parser().Read(Xml02).Transactions;
        var ids = TransactionId.ForFile(rows);
        _workspace.AddImport(new ImportRecord("i", "old", "LHV", "", "2026-01-01", "2026-01-31", 5, 5, 0, []), rows.Select((t, i) => t.WithId(ids[i]).WithIbans("", "")));
        Assert.All(_workspace.Transactions, t => Assert.Equal("", t.AccountIban));
        Import(Csv);
        Assert.All(_workspace.Transactions, t => Assert.Equal(Lhv, t.AccountIban));
        Assert.Equal(5, _workspace.Rows.Count);
    }
}
