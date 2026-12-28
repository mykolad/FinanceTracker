using FinanceTracker.Models;
using FinanceTracker.Parsing;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>The bank's own line of a payment, taken apart to be read.</summary>
public sealed class BankLineTests
{
    private static IReadOnlyList<(string Name, string Value)> Columns(Transaction tx, params CsvFormat[] formats) => BankLine.Columns(tx, formats)!;

    [Fact]
    public void Columns_have_the_names_from_the_header_of_the_file()
    {
        Check(new SebCsvParser(), "seb-card-sample.csv", ';');
        Check(new LhvCsvParser(), "lhv-sample.csv", ',');
        Check(new WiseCsvParser(), "wise-eur-sample.csv", ',');
        Check(new RevolutAccountCsvParser(), "revolut-account-sample.csv", ',');
        Check(new SpiirCsvParser(), "spiir-advanced-sample.csv", ';');

        static void Check(IStatementParser parser, string file, char delimiter)
        {
            var header = DelimitedReader.Parse(File.ReadLines(Fixture(file)).First().TrimStart('\uFEFF'), delimiter)[0].Where(c => c != "");
            var rows = parser.Read(Fixture(file)).Transactions;
            Assert.NotEmpty(rows);
            Assert.All(rows, row => Assert.Equal(header, Columns(row).Select(c => c.Name)));
        }
    }

    [Theory]
    [InlineData("seb-sample.csv", "Description")]
    [InlineData("lhv-sample.csv", "Description")]
    [InlineData("wise-usd-sample.csv", "Description")]
    [InlineData("revolut-account-sample.csv", "Description")]
    [InlineData("revolut-sample.csv", "Description")]
    [InlineData("spiir-simple-sample.csv", "Description")]
    [InlineData("spiir-advanced-sample.csv", "Amount")]
    public void Every_line_of_a_bank_that_is_known_comes_apart(string file, string column)
    {
        var parsers = new IStatementParser[] { new SebCsvParser(), new LhvCsvParser(), new WiseCsvParser(), new RevolutAccountCsvParser(), new RevolutCsvParser(), new SpiirCsvParser() };
        var rows = parsers.First(p => p.CanParse(Fixture(file))).Read(Fixture(file)).Transactions;
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.NotEqual("", Columns(row).Single(c => c.Name == column).Value));
        Assert.All(rows, row => Assert.DoesNotContain(Columns(row), c => c.Name.StartsWith("Column ", StringComparison.Ordinal) && c.Value == ""));
    }

    [Fact]
    public void Revolut_has_two_columns_for_what_is_in_two_currencies()
    {
        Transaction Row(string line) => new() { Date = new DateOnly(2026, 11, 3), Bank = "Revolut", Account = "Personal Account (USD)", Description = "QUIBBLE", Amount = -20, Currency = "USD", RawLine = line };

        var one = Columns(Row("\"Nov 3, 2026\",QUIBBLE,Shopping,-€20.00,€80.00,€0.00,€0.00,€0.00,,,,"));
        Assert.Equal(["Date", "Description", "Category", "Money in/out", "Balance", "Tax withheld", "Other taxes", "Fees"], one.Select(c => c.Name));
        var two = Columns(Row("\"Nov 3, 2026\",QUIBBLE,Shopping,-€18.40,-$20.00,$80.00,€0.00,$0.00,€0.00,$0.00,€0.00,$0.00"));
        Assert.Equal(("Balance", "$80.00"), two[5]);
        Assert.Equal(2, two.Count(c => c.Name == "Money in/out"));
    }

    [Fact]
    public void A_format_of_the_users_own_has_its_own_names()
    {
        var format = new CsvFormat { Bank = "Example Bank", Account = "Everyday", Header = "Day;Text;Sum", DateFormat = "dd-MM-yyyy", DateColumn = 0, DescriptionColumn = 1, AmountColumn = 2, Currency = "EUR" };
        Transaction Row(string line) => new() { Date = new DateOnly(2026, 11, 3), Bank = "Example Bank", Account = "Everyday", Description = "ZORBLE; the shop", Amount = -5, Currency = "EUR", RawLine = line };
        var row = Row("03-11-2026;\"ZORBLE; the shop\";-5,00");

        Assert.Equal([("Day", "03-11-2026"), ("Text", "ZORBLE; the shop"), ("Sum", "-5,00")], Columns(row, format));
        // The format is gone.
        Assert.Equal([("Column 1", "03-11-2026"), ("Column 2", "ZORBLE; the shop"), ("Column 3", "-5,00")], Columns(row));
        // Not a table at all.
        Assert.Null(BankLine.Columns(Row("ZORBLE"), []));
    }

    [Theory]
    [InlineData("\"Jan 8, 2026\",QUIBBLE,Shopping,-€18.40,-$20.00,$30.00,,,,,,", 5)]
    [InlineData("\"Jan 8, 2026\",QUIBBLE,Shopping,-$20.00 (-€18.40),$30.00 (€27.60),,,", 4)]
    [InlineData("\"Jan 8, 2026\",QUIBBLE,Shopping,-€3.00,€7.00,,,", 4)]
    public void The_balance_is_found_where_no_tax_or_fee_is_filled_in(string line, int balance)
    {
        var columns = Columns(new Transaction { Date = new DateOnly(2026, 1, 8), Bank = "Revolut", Account = "Personal Account (USD)", Description = "QUIBBLE", Amount = -20, Currency = "USD", RawLine = line });
        Assert.Equal("Balance", columns[balance].Name);
    }

    [Fact]
    public void Text_beside_elements_is_not_dropped_unseen() => Assert.Null(BankLine.Xml("<Ntry><Extra>ref <Code>123</Code> end</Extra></Ntry>"));

    [Fact]
    public void Columns_in_another_order_get_numbers_and_not_each_others_names()
    {
        Transaction Row(string bank, string line) => new() { Date = new DateOnly(2026, 11, 3), Bank = bank, Account = "Everyday", Description = "QUIBBLE", Amount = -5, Currency = "EUR", RawLine = line };
        var swapped = Row("SEB", "1;2;3;4;5;6;7;8;9;10;11;QUIBBLE;EUR;0,00;15");
        Assert.All(Columns(swapped), c => Assert.StartsWith("Column ", c.Name));

        // Two formats of one bank with as many columns: the one that the payment was read with.
        CsvFormat Format(string header, int description) => new() { Bank = "Example Bank", Account = "Everyday", Header = header, DateFormat = "dd-MM-yyyy", DateColumn = 0, DescriptionColumn = description, AmountColumn = 3 - description, Currency = "EUR" };
        var row = Row("Example Bank", "03-11-2026;-5,00;QUIBBLE");
        Assert.Equal(["Day", "Sum", "Text"], Columns(row, Format("Day;Text;Sum", 1), Format("Day;Sum;Text", 2)).Select(c => c.Name));
    }

    [Theory]
    [InlineData("lhv-camt053-02.xml")]
    [InlineData("wise-usd-camt053-10.xml")]
    public void An_XML_entry_gets_a_line_for_each_element_and_keeps_what_it_says(string file)
    {
        var rows = new Camt053Parser().Read(Fixture(file)).Transactions;
        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
        {
            Assert.Null(BankLine.Columns(row, []));
            var text = string.Concat(BankLine.Xml(row.RawLine)!.Select(p => p.Text));
            Assert.Contains("\n  <", text);
            Assert.Equal(System.Xml.Linq.XElement.Parse(row.RawLine).ToString(System.Xml.Linq.SaveOptions.DisableFormatting),
                System.Xml.Linq.XElement.Parse(text).ToString(System.Xml.Linq.SaveOptions.DisableFormatting));
        });
    }

    [Fact]
    public void XML_is_told_apart_by_its_parts()
    {
        var parts = BankLine.Xml("<Ntry><Amt Ccy=\"EUR\">5.00</Amt><Nm>A &amp; B</Nm><Rvsl/></Ntry>")!;
        Assert.Equal("<Ntry>\n  <Amt Ccy=\"EUR\">5.00</Amt>\n  <Nm>A &amp; B</Nm>\n  <Rvsl/>\n</Ntry>", string.Concat(parts.Select(p => p.Text)));
        Assert.Equal(["\"EUR\"", "5.00", "A &amp; B"], parts.Where(p => p.Kind == XmlPartKind.Value).Select(p => p.Text));
        Assert.Null(BankLine.Xml("<Ntry>"));
        Assert.Null(BankLine.Xml("a;b"));
    }
}
