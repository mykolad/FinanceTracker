using System.Globalization;
using System.Text.RegularExpressions;
using FinanceTracker.Parsing;

namespace FinanceTracker.Tests;

public class RevolutCsvParserTests
{
    private readonly RevolutCsvParser _parser = new();

    [Fact]
    public void Sniffs_revolut_but_not_seb()
    {
        Assert.True(_parser.CanParse(TestData.RevolutSample));
        Assert.False(_parser.CanParse(TestData.SebSample));
    }

    [Fact]
    public void Imports_only_current_account_tables()
    {
        var txs = _parser.Parse(TestData.RevolutSample).ToList();

        // 5 main + 2 pocket + 2 USD. The savings section's interest row is out of scope,
        // and the summary block and Total rows are not transactions.
        Assert.Equal(9, txs.Count);
        Assert.DoesNotContain(txs, t => t.Description == "Interest earned");
        Assert.All(txs, t => Assert.Equal("Revolut", t.Bank));
    }

    [Fact]
    public void Account_names_keep_their_currency()
    {
        var accounts = _parser.Parse(TestData.RevolutSample).Select(t => t.Account).Distinct().Order().ToList();

        // Dropping the suffix would merge EUR and USD into one total.
        Assert.Equal(
            ["Revolut Holiday (EUR)", "Revolut Personal Account (EUR)", "Revolut Personal Account (USD)"],
            accounts);
    }

    [Fact]
    public void Money_keeps_sign_and_ignores_bracketed_eur_equivalent()
    {
        var usd = _parser.Parse(TestData.RevolutSample)
            .Where(t => t.Account == "Revolut Personal Account (USD)").ToList();

        Assert.All(usd, t => Assert.Equal("USD", t.Currency));
        Assert.Equal([-20.00m, 5.00m], usd.Select(t => t.Amount));
    }

    [Fact]
    public void Thousands_separator_and_date_format_parse()
    {
        var tx = _parser.Parse(TestData.RevolutSample).Single(t => t.Description == "Payment from Example Employer");

        Assert.Equal(1250.00m, tx.Amount);
        Assert.Equal(new DateOnly(2026, 1, 20), tx.Date);
        Assert.Equal("General", tx.BankCategory);
    }

    /// <summary>
    /// The reconciliation invariant from CLAUDE.md: each account's parsed
    /// transactions sum exactly to its stated closing minus opening balance, read
    /// from the summary block at the top of the same export.
    /// </summary>
    [Fact]
    public void Each_account_reconciles_to_its_balance_change()
    {
        var balances = ReadBalanceSummary(TestData.RevolutSample);
        var sums = _parser.Parse(TestData.RevolutSample)
            .GroupBy(t => t.Account)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

        Assert.Equal(balances.Keys.Order(), sums.Keys.Order());
        foreach (var (account, change) in balances)
            Assert.True(change == sums[account],
                $"{account}: parsed {sums[account]}, statement says {change}");
    }

    /// <summary>
    /// Reads the "Product, Opening balance, ..., Closing balance" block and returns
    /// closing - opening per account, named the way the parser names accounts.
    /// Deliberately independent of the parser so a parser bug cannot hide itself.
    /// </summary>
    private static Dictionary<string, decimal> ReadBalanceSummary(string path)
    {
        var rows = DelimitedReader.ReadFile(path, ',');
        var header = rows.FindIndex(r => r.At(0) == "Product" && r.At(1) == "Opening balance");
        Assert.True(header >= 0, "no balance summary block in fixture");

        var iOpen = Array.IndexOf(rows[header], "Opening balance");
        var iClose = Array.IndexOf(rows[header], "Closing balance");

        var result = new Dictionary<string, decimal>();
        foreach (var row in rows.Skip(header + 1).TakeWhile(r => r.At(0) != ""))
            result[$"Revolut {row.At(0)}"] = Money(row.At(iClose)) - Money(row.At(iOpen));
        return result;
    }

    private static decimal Money(string value)
    {
        var m = Regex.Match(value, @"^(-?)[€$£]([\d,]+\.\d{2})");
        Assert.True(m.Success, $"unreadable amount '{value}'");
        var amount = decimal.Parse(m.Groups[2].Value.Replace(",", ""), CultureInfo.InvariantCulture);
        return m.Groups[1].Value == "-" ? -amount : amount;
    }
}
