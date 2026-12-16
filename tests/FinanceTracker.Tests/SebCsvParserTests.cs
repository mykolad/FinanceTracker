using FinanceTracker.Parsing;

namespace FinanceTracker.Tests;

public class SebCsvParserTests
{
    private readonly SebCsvParser _parser = new();

    [Fact]
    public void Sniffs_seb_but_not_revolut()
    {
        Assert.True(_parser.CanParse(TestData.SebSample));
        Assert.False(_parser.CanParse(TestData.RevolutSample));
    }

    [Fact]
    public void Parses_every_dated_row_and_skips_the_footer()
    {
        var txs = _parser.Parse(TestData.SebSample).ToList();

        // 8 dated rows; the "Closing balance" footer has no date or amount.
        Assert.Equal(8, txs.Count);
        Assert.All(txs, t => Assert.Equal("SEB", t.Bank));
    }

    [Fact]
    public void Debit_column_carries_the_sign()
    {
        var txs = _parser.Parse(TestData.SebSample).ToList();

        Assert.Equal(-45.20m, txs.Single(t => t.Reference == "2026010200000001").Amount);
        Assert.Equal(2500.00m, txs.Single(t => t.Reference == "2026010500000002").Amount);
    }

    [Fact]
    public void Space_thousands_and_comma_decimals_parse_without_a_culture()
    {
        var tx = _parser.Parse(TestData.SebSample).Single(t => t.Reference == "2026010700000004");

        Assert.Equal(-1234.56m, tx.Amount);
        // The quoted description kept its semicolon and its doubled quotes.
        Assert.Equal("Invoice 123; January \"heating\"", tx.Description);
        Assert.Equal("Example Utility AS", tx.Counterparty);
    }

    [Fact]
    public void Date_is_day_first()
    {
        var tx = _parser.Parse(TestData.SebSample).Single(t => t.Reference == "2026011200000007");

        Assert.Equal(new DateOnly(2026, 1, 12), tx.Date);
        Assert.Contains("/põhiosa/", tx.Description);
    }

    [Fact]
    public void Accounts_in_one_file_stay_distinct_by_iban_tail()
    {
        var accounts = _parser.Parse(TestData.SebSample).Select(t => t.Account).Distinct().Order().ToList();

        Assert.Equal(["SEB …0001", "SEB …0002"], accounts);
    }

    [Fact]
    public void Row_count_and_net_match_the_fixture()
    {
        // SEB exports carry no balances, so the row count and the net are the only
        // reconciliation available. Net = 2500 - 45.20 - 500 - 1234.56 - 100 + 100 - 300 - 20.
        var txs = _parser.Parse(TestData.SebSample).ToList();

        Assert.Equal(400.24m, txs.Sum(t => t.Amount));
    }
}
