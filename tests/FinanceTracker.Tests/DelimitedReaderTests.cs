using FinanceTracker.Parsing;

namespace FinanceTracker.Tests;

public class DelimitedReaderTests
{
    [Fact]
    public void Quoted_field_keeps_its_delimiter_and_unescapes_doubled_quotes()
    {
        var rows = DelimitedReader.Parse("a;\"b;c\";\"say \"\"hi\"\"\"\n", ';');

        var row = Assert.Single(rows);
        Assert.Equal(["a", "b;c", "say \"hi\""], row);
    }

    [Fact]
    public void Crlf_and_missing_final_newline_are_both_handled()
    {
        var rows = DelimitedReader.Parse("a,b\r\nc,d", ',');

        Assert.Equal(2, rows.Count);
        Assert.Equal(["a", "b"], rows[0]);
        Assert.Equal(["c", "d"], rows[1]);
    }

    [Fact]
    public void Quoted_field_may_span_lines()
    {
        var rows = DelimitedReader.Parse("\"line1\nline2\",x\n", ',');

        Assert.Equal(["line1\nline2", "x"], Assert.Single(rows));
    }

    [Fact]
    public void At_returns_empty_for_out_of_range_index()
    {
        string[] row = ["only"];

        Assert.Equal("", row.At(5));
        Assert.Equal("", row.At(-1));
    }
}
