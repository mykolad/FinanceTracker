using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using FinanceTracker.Excel;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class CurrencyTests
{
    private static readonly YearMonth January = new(2026, 1);
    private static readonly string Transfer = CategoryTree.SeedId("Transfers", "Transfer", "Between own accounts");

    // The 9th is a Friday. Invented rates, in the file's own form: newest first and a comma at the end.
    private const string File = """
        Date,USD,JPY,EEK,PLN,
        2026-01-12,1.25,160,N/A,4.4,
        2026-01-09,1.2,150,N/A,4,
        2026-01-08,1.6,150,N/A,4,
        """;

    private static EcbRates Rates(string text = File) => EcbRates.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));

    private static Transaction On(int day, decimal amount, string text = "SHOP", string currency = "EUR", string account = "Account A") =>
        Tx(amount, text, date: new DateOnly(2026, 1, day), currency: currency, account: account);

    /// <summary>Two euro payments, one of $24 on a Saturday and one of zł40 on the Monday after, all groceries.</summary>
    private static Workspace With(params Transaction[] more)
    {
        var w = TestWorkspace.With([On(5, -10m), On(6, -20m), On(10, -24m, currency: "USD"), On(12, -44m, currency: "PLN"), On(7, -1m, "OTHER"), .. more]);
        w.SetCategoryAndTag(["r0", "r1", "r2", "r3", "r4"], TestWorkspace.Supermarket, Tags.Private);
        return w;
    }

    [Fact]
    public void A_day_without_a_rate_gets_the_last_one_before_it()
    {
        var rates = Rates();
        Assert.Equal(new EuroRate(1.2m, new(2026, 1, 9)), rates.Find("USD", new(2026, 1, 11)));
        Assert.Equal(1.25m, rates.Find("USD", new(2026, 1, 12))!.PerEuro);
        Assert.Null(rates.Find("USD", new(2026, 1, 7)));
        // Later than the file goes there is a rate of that day, which this file doesn't have.
        Assert.Null(rates.Find("USD", new(2026, 1, 13)));
        // Not quoted any more on a day the file has.
        Assert.Null(Rates("Date,USD,RUB,\n2026-01-12,1.2,N/A,\n2026-01-09,1.2,117,").Find("RUB", new(2026, 1, 12)));
        Assert.Null(rates.Find("EEK", new(2026, 1, 9)));
        Assert.Null(rates.Find("UAH", new(2026, 1, 9)));
        Assert.Equal((new DateOnly(2026, 1, 8), new DateOnly(2026, 1, 12)), (rates.First, rates.Last));
    }

    [Fact]
    public void After_the_files_last_day_only_weekends_and_holidays_have_a_rate()
    {
        EuroRate? Find(string last, string day) => Rates($"Date,USD,\n{last},1.2,").Find("USD", DateOnly.Parse(day));
        Assert.Equal(new DateOnly(2026, 4, 5), EcbRates.EasterSunday(2026));
        Assert.Equal(new DateOnly(2024, 3, 31), EcbRates.EasterSunday(2024));
        // From the Thursday before Easter to its Monday, over Christmas, and at New Year.
        Assert.NotNull(Find("2026-04-02", "2026-04-06"));
        Assert.Null(Find("2026-04-02", "2026-04-07"));
        Assert.NotNull(Find("2026-12-24", "2026-12-27"));
        Assert.Null(Find("2026-12-24", "2026-12-28"));
        Assert.NotNull(Find("2026-12-31", "2027-01-03"));
        Assert.Null(Find("2026-12-30", "2027-01-01"));
    }

    [Fact]
    public void The_file_is_read_as_it_is_published_and_nothing_else_is_taken_for_it()
    {
        var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        using (var csv = new StreamWriter(zip.CreateEntry("eurofxref-hist.csv").Open()))
            csv.Write(File);
        zipped.Position = 0;
        Assert.Equal(1.2m, EcbRates.Read(zipped).Find("USD", new(2026, 1, 9))!.PerEuro);

        Assert.All(new[] { "", "Date,Description,Amount\n2026-01-09,Shop,1.00", "Date,USD,\n2026-01-09,N/A,", "<html>Not found</html>", "PK but no zip" },
            t => Assert.Throws<InvalidDataException>(() => Rates(t)));
    }

    [Fact]
    public void Totals_count_another_currency_once_there_is_a_rate()
    {
        using var w = With();
        var before = MonthSummary.For(w, January);
        Assert.Equal((-31m, 2, 0), (before.Spending, before.OtherCurrency.Count, before.Converted.Count));
        Assert.Equal(2, w.WithoutRate.Count);

        w.UseRates(Rates());
        // $24 at 1.2 and zł44 at 4.4.
        var after = MonthSummary.For(w, January);
        Assert.Equal((-61m, 0, 2), (after.Spending, after.OtherCurrency.Count, after.Converted.Count));
        Assert.Equal(-61m, HistorySummary.For(w, January, January).Spending);
        Assert.Equal(20m, MonthCalendar.For(w, after).Days[9].Spent);
        Assert.Empty(w.WithoutRate);

        // The payment itself stays what the bank says, wherever it is shown or edited.
        var row = w.Row(2);
        Assert.Equal((-24m, "USD", -24m), (row.Tx.Amount, row.Tx.Currency, row.Parts[0].Amount));
        var part = after.SpendingByCategory.Parts.Single(p => p.Row.Id == "r2");
        Assert.Equal((-20m, -24m, new DateOnly(2026, 1, 9)), (part.Amount, part.Original, part.Converted!.Published));
        Assert.Contains(new AccountLine("Account A", "USD", 1, 0m, -24m), HistorySummary.For(w, January, January).Accounts(null, "EUR"));
        Assert.Contains(new AccountLine("Account A", "USD", 1, 0m, -24m), HistorySummary.For(w, January, January, leaveOutEvents: true).Accounts(null, "EUR"));
        Assert.Equal(-24m, new RowSearch { Text = "SHOP" }.Find(w).Totals.Single(t => t.Currency == "USD").Out);
    }

    [Fact]
    public void An_older_file_gives_no_rate_for_a_later_day_and_takes_none_away()
    {
        using var w = With();
        // From before Monday's rates were out.
        w.UseRates(Rates("Date,USD,PLN,\n2026-01-09,1.2,4,"));
        Assert.Null(w.RateOf("PLN", new(2026, 1, 12)));
        Assert.Equal(["r3"], w.WithoutRate.Select(r => r.Id));
        w.UseRates(Rates());
        Assert.Equal(new EuroRate(4.4m, new(2026, 1, 12)), w.RateOf("PLN", new(2026, 1, 12)));
        w.UseRates(Rates("Date,USD,PLN,\n2026-01-09,1.2,4,"));
        Assert.Equal(4.4m, w.RateOf("PLN", new(2026, 1, 12))!.PerEuro);
        // Nothing of it is for the user to undo.
        Assert.DoesNotContain(w.Changes, c => c.Text.Contains("rate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_later_payment_waits_for_a_rate_of_its_own()
    {
        using var w = With();
        w.UseRates(Rates());
        w.AddImport(new ImportRecord("j", "later.csv", "SEB", "", "2026-01-13", "2026-01-13", 1, 1, 0, []), [On(13, -12m, currency: "USD").WithId("later")]);
        Assert.Equal(["later"], w.WithoutRate.Select(r => r.Id));
    }

    [Fact]
    public void Totals_in_another_currency_than_the_euro_go_by_both_rates()
    {
        using var w = TestWorkspace.With(On(9, -10m, currency: "USD"), On(9, -10m, currency: "USD"), On(9, -10m), On(9, -40m, currency: "PLN"));
        w.SetCategory(["r0", "r1", "r2", "r3"], TestWorkspace.Supermarket);
        Assert.Equal("USD", w.BaseCurrency);
        w.UseRates(Rates());
        // €10 are $12, and zł40 are €10.
        Assert.Equal(-44m, MonthSummary.For(w, January).Spending);
    }

    [Fact]
    public void What_the_statement_says_wins_over_a_rate()
    {
        var parsed = new RevolutCsvParser().Parse(RevolutSample).ToList();
        var dollars = parsed.Where(t => t.Currency == "USD").ToList();
        Assert.Equal([(-18.40m, "EUR"), (4.60m, "EUR")], dollars.Select(t => t.BankValue!.Value));
        Assert.All(parsed.Where(t => t.Currency == "EUR"), t => Assert.Null(t.BankValue));

        using var w = TestWorkspace.With([.. parsed]);
        w.UseRates(Rates());
        var id = w.Rows.Single(r => r.Tx.Amount == -20m && r.Tx.Currency == "USD").Id;
        w.SetCategory([id], TestWorkspace.Supermarket);
        Assert.Equal(new Conversion("EUR", -18.40m, null), w.RowsAs(false).Single(r => r.Id == id).Converted);
        // In the store too, so another PC has it.
        Assert.Equal((-18.40m, "EUR"), w.Transaction(id)!.BankValue);
    }

    [Theory]
    [InlineData("\"Jan 8, 2026\",Amazon,Shopping,-$20.00 (-€18.40),$30.00 (€27.60)", -18.40)]
    [InlineData("\"Jan 8, 2026\",Dinner 2 (€7.00),Shopping,-$20.00 (-€18.40),$30.00 (€27.60)", -18.40)]
    [InlineData("\"Jan 8, 2026\",Dinner 20 (€7.00),Shopping,-$20.00 (-€18.40),$30.00 (€27.60)", -18.40)]
    [InlineData("\"Jan 8, 2026\",Amazon,Shopping,-$20.00,$30.00", null)]
    public void Rows_from_before_have_it_in_the_banks_own_line(string line, double? value) =>
        Assert.Equal((decimal?)value, RevolutCsvParser.ValueInLine(line, -20m, "USD")?.Item1);

    [Fact]
    public void Two_amount_columns_are_told_apart()
    {
        var path = Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, """
                Consolidated statement
                Current Accounts Transaction Statements
                "Personal Account (USD)",,,,,,,
                Date,Description,Category,"Money in/out","Money in/out",Balance,"Tax withheld","Tax withheld","Other taxes","Other taxes",Fees,Fees
                "Jan 8, 2026",Amazon,Shopping,-€18.40,-$20.00,$30.00,,,,,,
                "Jan 9, 2026",Refund,Shopping,€4.60,$5.00,$35.00,,,,,,
                "Personal Account (EUR)",,,,,,,
                Date,Description,Category,"Money in/out",Balance,"Tax withheld","Other taxes",Fees
                "Jan 8, 2026",Shop,Shopping,-€3.00,€7.00,,,
                """);
            var rows = new RevolutCsvParser().Parse(path).ToList();
            Assert.Equal([(-20m, "USD", 30m, (-18.40m, "EUR")), (5m, "USD", 35m, (4.60m, "EUR"))], rows.Take(2).Select(t => (t.Amount, t.Currency, t.BalanceAfter!.Value, t.BankValue!.Value)));
            Assert.Equal((-3m, "EUR", 7m, null), (rows[2].Amount, rows[2].Currency, rows[2].BalanceAfter, rows[2].BankValue));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void Transfers_stay_in_their_own_currency()
    {
        // The two sides are of days with different rates, and still cancel out.
        using var w = With(On(8, -48m, "MOVE", "USD"), On(9, 48m, "MOVE", "USD", "Account B"));
        w.SetCategory(["r5", "r6"], Transfer);
        w.UseRates(Rates());
        Assert.All(w.RowsAs(false).Where(r => r.IsTransfer), r => Assert.Null(r.Converted));
        Assert.Equal(-61m, MonthSummary.For(w, January).Spending);
        Assert.Empty(MonthSummary.For(w, January).OtherCurrency);
    }

    [Fact]
    public void A_line_of_a_split_that_is_a_transfer_stays_too()
    {
        using var w = With(On(9, -102m, "CASH", "USD"), On(9, -12m, "CASH", "USD"));
        w.Split(w.Row(5), [new(Transfer, null, -100m), new(TestWorkspace.Supermarket, Tags.Private, -2m)]);
        w.Split(w.Row(6), [new(Transfer, null, -10m), new(CategoryTree.PocketTransfer, null, -2m)]);
        Assert.DoesNotContain("r6", w.WithoutRate.Select(r => r.Id));
        w.UseRates(Rates());
        var parts = w.RowsAs(false).Single(r => r.Id == "r5").Parts;
        Assert.Equal([(-100m, "USD"), (-1.67m, "EUR")], parts.Select(p => (p.Amount, p.Currency)));
        var month = MonthSummary.For(w, January);
        Assert.Equal((-62.67m, 0m, 3), (month.Spending, month.PocketTransfers, month.Converted.Count));
        Assert.Equal(-62.67m, HistorySummary.For(w, January, January).Spending);
        Assert.Equal(["USD", "EUR"], MonthExport.ToTransactions([w.RowsAs(false).Single(r => r.Id == "r5")], w.Tree).Select(t => t.Currency));
    }

    [Fact]
    public void The_banks_value_in_a_third_currency_is_converted_and_not_the_amount()
    {
        var zloty = On(9, -40m, currency: "PLN");
        using var w = TestWorkspace.With(On(9, -10m, currency: "USD"), On(9, -10m, currency: "USD"),
            new Transaction { Date = zloty.Date, Bank = "Revolut", Account = "Account B", Description = "SHOP", Amount = -40m, Currency = "PLN", BankValue = (-9m, "EUR") });
        w.SetCategory(["r0", "r1", "r2"], TestWorkspace.Supermarket);
        w.UseRates(Rates());
        // The bank's €9 at 1.2, and not €10 as zł40 would be.
        Assert.Equal(-10.80m, w.Counted(w.Row(2)).Parts[0].Amount);
    }

    [Fact]
    public void The_lines_of_a_split_payment_add_up_to_what_all_of_it_comes_to()
    {
        using var w = With(On(9, -10m, "SPLIT", "USD"));
        w.Split(w.Row(5), [new(TestWorkspace.Supermarket, Tags.Private, -3.33m), new(TestWorkspace.Takeaway, Tags.Private, -3.33m), new(TestWorkspace.Restaurant, Tags.Private, -3.34m)]);
        w.UseRates(Rates());
        var parts = w.RowsAs(false).Single(r => r.Id == "r5").Parts;
        Assert.Equal(-8.33m, parts.Sum(p => p.Amount));
        Assert.Equal([-3.33m, -3.33m, -3.34m], parts.Select(p => p.Original));
    }

    [Theory]
    [InlineData(-0.01, -83.33, 83.32)]
    [InlineData(0, -83.33, 83.33)]
    public void Lines_that_almost_cancel_out_go_by_the_rate_and_not_by_the_rounded_whole(double whole, double spent, double back)
    {
        using var w = With(On(9, (decimal)whole, "SPLIT", "USD"));
        w.Split(w.Row(5), [new(TestWorkspace.Supermarket, Tags.Private, -100m), new(TestWorkspace.Takeaway, Tags.Private, 100m + (decimal)whole)]);
        w.UseRates(Rates());
        Assert.Equal([(decimal)spent, (decimal)back], w.RowsAs(false).Single(r => r.Id == "r5").Parts.Select(p => p.Amount));
    }

    [Fact]
    public void The_banks_value_of_a_few_cents_does_not_set_the_rate_of_larger_lines()
    {
        var day = On(9, -0.10m, currency: "USD").Date;
        Transaction Worth(decimal amount, decimal value) => new() { Date = day, Bank = "Revolut", Account = "Account B", Description = "SHOP", Amount = amount, Currency = "USD", BankValue = (value, "EUR") };
        using var w = TestWorkspace.With(On(9, -1m), On(9, -1m), On(9, -1m), Worth(-0.10m, -0.09m), Worth(0m, 0m));
        w.Split(w.Row(3), [new(TestWorkspace.Supermarket, Tags.Private, -100m), new(TestWorkspace.Takeaway, Tags.Private, 99.90m)]);
        w.Split(w.Row(4), [new(TestWorkspace.Supermarket, Tags.Private, -12m), new(TestWorkspace.Takeaway, Tags.Private, 12m)]);
        // Nothing says yet what the $12 are, and too little what the $100 are.
        Assert.Equal(["r3", "r4"], w.WithoutRate.Select(r => r.Id).Order());
        w.UseRates(Rates());
        // The whole stays what the bank says, and the largest line takes the cent.
        Assert.Equal([-83.34m, 83.25m], w.Counted(w.Row(3)).Parts.Select(p => p.Amount));
        Assert.Equal([-10m, 10m], w.Counted(w.Row(4)).Parts.Select(p => p.Amount));
    }

    [Fact]
    public void A_shared_cost_is_converted_and_then_divided()
    {
        using var w = With();
        w.SharesCosts = true;
        w.SetCategoryAndTag(["r2"], TestWorkspace.Supermarket, Tags.Shared);
        w.StartSharing("Anna", new Ratio(1, 4));
        w.UseRates(Rates());
        var part = w.RowsAs(true).Single(r => r.Id == "r2").Parts[0];
        Assert.Equal((-5m, -20m, -24m, "EUR"), (part.Amount, part.Whole, part.Original, part.Currency));
        Assert.Equal(-46m, MonthSummary.For(w, January, mine: true).Spending);
    }

    [Fact]
    public void An_event_counts_it_too()
    {
        using var w = With();
        var id = w.AddEvent("Trip").Id;
        w.SetEvent(["r1", "r2"], id);
        Assert.Equal((20m, 1), (EventSummary.For(w, id)!.Total, EventSummary.For(w, id)!.OtherCurrency.Count));
        w.UseRates(Rates());
        var trip = EventSummary.For(w, id)!;
        Assert.Equal((40m, 0), (trip.Total, trip.OtherCurrency.Count));
        Assert.Equal((-20m, "EUR", -24m, true), (trip.Payments[1].Amount, trip.Payments[1].Currency, trip.Payments[1].Original, trip.Payments[1].IsConverted));
    }

    [Fact]
    public void One_without_a_rate_is_in_the_report_but_not_in_its_totals()
    {
        using var w = With(On(9, -45m, "SHOP", "PLN"), On(9, -10m, "MOVE", "PLN"));
        w.SetCategory(["r5"], TestWorkspace.Supermarket);
        w.SetCategory(["r6"], Transfer);
        w.UseRates(Rates("Date,USD,\n2026-01-09,1.2,"));
        var rows = MonthExport.ToTransactions(w.RowsAs(false), w.Tree, currency: w.BaseCurrency);
        var shop = rows.Single(t => t is { OriginalAmount: -45m, OriginalCurrency: "PLN", Subcategory: "Supermarket" });
        Assert.Equal((0m, "PLN", "PLN"), (shop.Amount, shop.Currency, shop.OriginalCurrency));
        // Transfers cancel out in their own currency.
        Assert.Equal(-10m, rows.Single(t => t is { Transfer: not "", Currency: "PLN" }).Amount);
        Assert.DoesNotContain(rows, t => t.Transfer == "" && t.Currency != "EUR" && t.Amount != 0);
    }

    [Fact]
    public void One_without_a_rate_keeps_the_banks_amount_and_counts_nothing_as_your_share()
    {
        using var w = With(On(9, -24m, "ORCHARD", "PLN"));
        w.SharesCosts = true;
        w.StartSharing("Anna", Ratio.Half);
        w.SetCategoryAndTag(["r5"], TestWorkspace.Supermarket, Tags.Shared);
        w.UseRates(Rates("Date,USD,\n2026-01-09,1.2,"));
        var row = MonthExport.ToTransactions(w.RowsAs(true), w.Tree, w.Events, w.Sharing, w.BaseCurrency).Single(t => t.Description == "ORCHARD");
        // The report works the share out from the whole amount.
        Assert.Equal((0m, 0m, -24m, "1/2"), (row.Amount, row.WholeAmount, row.OriginalAmount, row.Ratio));
    }

    [Fact]
    public void Only_conversions_that_are_in_the_totals_are_counted()
    {
        using var w = With(On(9, -12m, "SHOP", "USD"));
        w.SetCategory(["r2", "r3", "r5"], TestWorkspace.Supermarket);
        w.UseRates(Rates());
        w.SetTag(["r2"], Tags.Private);
        w.SetTag(["r3", "r5"], Tags.Shared);
        w.SetEvent(["r5"], w.AddEvent("Trip").Item2);
        var month = new YearMonth(2026, 1);
        int[] Counts(string? tag, bool leaveOutEvents) => [MonthSummary.For(w, month, tag, leaveOutEvents).Converted.Count, HistorySummary.For(w, month, month, tag, leaveOutEvents: leaveOutEvents).Converted.Count];
        Assert.Equal([3, 3], Counts(null, false));
        Assert.Equal([2, 2], Counts(null, true));
        Assert.Equal([2, 2], Counts(Tags.Shared, false));
        Assert.Equal([1, 1], Counts(Tags.Shared, true));
    }

    [Fact]
    public void Between_two_currencies_that_are_not_the_euro_half_a_cent_is_kept()
    {
        using var w = TestWorkspace.With(On(9, -10m, currency: "PLN"), On(9, -20m, currency: "PLN"), On(9, -30m, currency: "PLN"), On(9, -1.21m, "ORCHARD", "USD"));
        Assert.Equal("PLN", w.BaseCurrency);
        w.SetCategory(["r3"], TestWorkspace.Supermarket);
        w.UseRates(Rates("Date,USD,PLN,\n2026-01-09,1.2,4.2,"));
        // 4.235, and through euros first it is a little less.
        var row = w.RowsAs(false).Single(r => r.Id == "r3");
        Assert.Equal((-4.24m, -4.24m), (row.Converted!.Amount, row.Parts[0].Amount));
    }

    [Theory]
    [InlineData(-4.05, -3.38)]
    [InlineData(4.05, 3.38)]
    public void A_single_amount_is_the_rounded_conversion(decimal amount, decimal worth)
    {
        using var w = With(On(9, amount, "SHOP", "USD"));
        w.SetCategory(["r5"], TestWorkspace.Supermarket);
        w.UseRates(Rates());
        var row = w.RowsAs(false).Single(r => r.Id == "r5");
        Assert.Equal((worth, worth), (row.Converted!.Amount, row.Parts[0].Amount));
        // Also as what is left of a payment that is a transfer otherwise.
        using var split = With(On(9, amount - 100, "SHOP", "USD"));
        split.Split(split.Row(5), [new(Transfer, null, -100m), new(TestWorkspace.Supermarket, null, amount)]);
        split.UseRates(Rates());
        Assert.Equal(worth, split.RowsAs(false).Single(r => r.Id == "r5").Parts[1].Amount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_report_has_both_amounts(bool hasRatio)
    {
        using var w = With();
        if (hasRatio)
        {
            w.SharesCosts = true;
            w.StartSharing("Anna", Ratio.Half);
        }
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        List<string> Headers()
        {
            MonthExport.Write(path, w.RowsAs(false), w.Tree, January, w.Events, w.Sharing);
            using var book = new XLWorkbook(path);
            return book.Worksheet("Transactions").Row(1).CellsUsed().Select(c => c.GetString()).ToList();
        }
        try
        {
            var usual = Headers();
            Assert.DoesNotContain("Original amount", usual);
            w.UseRates(Rates());
            Assert.Equal([.. usual, "Original amount", "Original currency"], Headers());
            using var book = new XLWorkbook(path);
            var row = book.Worksheet("Transactions").RowsUsed().Single(r => r.Cell(usual.Count + 2).GetString() == "USD");
            Assert.Equal((-20m, "EUR", -24m), (row.Cell(7).GetValue<decimal>(), row.Cell(8).GetString(), row.Cell(usual.Count + 1).GetValue<decimal>()));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
