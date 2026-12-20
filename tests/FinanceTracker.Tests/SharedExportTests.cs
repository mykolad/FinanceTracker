using ClosedXML.Excel;
using FinanceTracker.Categorization;
using FinanceTracker.Excel;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

/// <summary>What goes into the workbook of shared spending. That its formulas add up has to be tried in Excel.</summary>
public class SharedExportTests
{
    private static readonly DateOnly First = new(2026, 1, 1), Last = new(2026, 1, 31);

    private static Workspace Sample()
    {
        var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "SECRET"), Tx(-30, "ZORBLE", account: "Joint"), Tx(-7, "WIMBLE"), Tx(100, "SALARY"), Tx(-5, "KIOSK", currency: "SEK"),
            Tx(-50, "FRIEND EXAMPLE"), Tx(4, "QUIBBLE"), Tx(-9, "QUIBBLE", date: new(2026, 2, 1)));
        w.StartSharing("Partner", new Ratio(1, 3), new OweStart(First, 0));
        w.SetJoint("SEB", "Joint", true);
        w.SetCategoryAndTag(["r0", "r2", "r5", "r7", "r8"], Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r1"], Restaurant, Tags.Private);
        w.SetTag(["r3"], Tags.Shared);
        w.SetPayingBack(["r6"], true);
        w.SavePartnerPayment(new PartnerPayment("p", First, "Typed in", 99, null, Supermarket));
        return w;
    }

    [Fact]
    public void Only_shared_spending_is_in_it_and_in_full()
    {
        using var w = Sample();
        var export = SharedExport.For(w, First, Last);
        Assert.Equal([("QUIBBLE", 10m), ("ZORBLE", 30m), ("WIMBLE", 7m), ("KIOSK", 5m), ("QUIBBLE", -4m)], export.Payments.Select(p => (p.What, p.Amount)));
        Assert.Equal(["ZORBLE"], export.Payments.Where(p => p.IsJoint).Select(p => p.What));
        Assert.Equal((Categorizer.UncategorizedCategory, "Groceries", "Supermarket"), (export.Payments[2].Category, export.Payments[0].Category, export.Payments[0].Subcategory));
        Assert.Equal((43m, "EUR"), (export.Total, export.BaseCurrency));
        Assert.All(SharedExport.For(w, First, Last, withNames: false).Payments, p => Assert.Equal("", p.What));
    }

    [Fact]
    public void It_adds_up_to_the_shared_spending_on_Summary()
    {
        using var w = Sample();
        var summary = MonthSummary.For(w, new(2026, 1), mine: false).SpendingByCategory.Shared;
        // Summary leaves out what has no category, and has what was typed in for the partner.
        Assert.Equal(summary, SharedExport.For(w, First, Last).Total - 7 + 99);
    }

    [Fact]
    public void A_split_payment_brings_its_shared_part_and_one_payment_has_one_key()
    {
        using var w = Sample();
        w.Split(w.Row(2), [new SplitLine(Supermarket, Tags.Shared, -12), new SplitLine(Restaurant, Tags.Shared, -8), new SplitLine(Restaurant, Tags.Private, -10)]);
        var parts = SharedExport.For(w, First, Last).Payments.Where(p => p.IsJoint).ToList();
        Assert.Equal((2, 20m, 1), (parts.Count, parts.Sum(p => p.Amount), parts.Select(p => p.Key).Distinct().Count()));
    }

    [Fact]
    public void A_payment_has_the_same_key_in_both_of_Revoluts_layouts()
    {
        string Key(string file)
        {
            using var w = new Workspace(new StateStore(":memory:"));
            new Importing.StatementImporter(w).Import(file);
            w.SetTag(w.Rows.Select(r => r.Id), Tags.Shared);
            return string.Join(",", SharedExport.For(w, new(2000, 1, 1), new(2099, 12, 31)).Payments.Select(p => p.Key).Order(StringComparer.Ordinal));
        }
        // The one for a single account has a few of the same payments.
        var (full, brief) = (Key(RevolutSample).Split(','), Key(RevolutAccountSample).Split(','));
        Assert.NotEmpty(full.Intersect(brief));
        Assert.Equal(full.Length, full.Distinct().Count());
    }

    [Fact]
    public void Two_equal_payments_that_end_at_the_same_balance_keep_keys_of_their_own()
    {
        // The second follows a top-up of the same amount.
        Models.Transaction Coffee() => new() { Date = First, Bank = "Revolut", Account = "Revolut Personal Account (EUR)", Description = "QUIBBLE", Counterparty = "", Amount = -10, Currency = "EUR", BalanceAfter = 90 };
        string Key(string shared)
        {
            using var w = With(Coffee(), Coffee());
            w.SetTag([shared], Tags.Shared);
            return Assert.Single(SharedExport.For(w, First, Last).Payments).Key;
        }
        Assert.NotEqual(Key("r0"), Key("r1"));
        Assert.Equal(Key("r1"), Key("r1"));
    }

    [Fact]
    public void It_says_which_statements_are_missing()
    {
        using var w = Sample();
        Assert.Equal("December 2025, after 1 February 2026, March 2026", SharedExport.For(w, new(2025, 12, 1), new(2026, 3, 31)).MissingStatements);
        Assert.Equal("", SharedExport.For(w, First, Last).MissingStatements);
    }

    [Theory]
    [InlineData(1, "Shared spending January 2026.xlsx", 8)]
    [InlineData(12, "Shared spending January 2026 to December 2026.xlsx", 19)]
    [InlineData(36, "Shared spending January 2026 to December 2028.xlsx", 10)]
    public void The_workbook_has_both_lists_and_a_column_for_each_month_or_year(int months, string name, int lastColumn)
    {
        using var w = Sample();
        w.SetPartner("A \"quoted\" name");
        var export = SharedExport.For(w, First, First.AddMonths(months).AddDays(-1));
        Assert.Equal(name, export.FileName);
        var path = Path.Combine(Path.GetTempPath(), $"ft-shared-{Guid.NewGuid():N}.xlsx");
        try
        {
            export.Write(path);
            using var book = new XLWorkbook(path);
            var (yours, theirs) = (book.Worksheet(SharedExport.Yours), book.Worksheet(SharedExport.Theirs));
            for (var column = 1; column <= 12; column++)
                Assert.Equal(yours.Cell(1, column).GetString(), theirs.Cell(1, column).GetString());
            Assert.Equal(export.Payments.Count + 1, yours.LastRowUsed()!.RowNumber());
            Assert.Equal(1, theirs.LastRowUsed()!.RowNumber());
            Assert.Equal(lastColumn, book.Worksheet(SharedExport.Together).Row(19).LastCellUsed()!.Address.ColumnNumber);
            // Excel refuses a longer text inside a formula.
            foreach (var cell in book.Worksheet(SharedExport.Together).CellsUsed(c => c.HasFormula))
                Assert.DoesNotMatch("\"[^\"]{256,}\"", cell.FormulaA1);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
