using FinanceTracker.Ledger;

namespace FinanceTracker.Tests;

public class ListColumnsTests
{
    [Theory]
    [InlineData(null, "date,description,amount,category,tag,account,source")]
    [InlineData("", "date,description,amount,category,tag,account,source")]
    [InlineData("amount,date,description,category,-tag,-account,source", "amount,date,description,category,-tag,-account,source")]
    // Not a column, one twice, and one that can't be hidden.
    [InlineData("source,quibble,-amount,source,date,description,category,tag,account", "source,amount,date,description,category,tag,account")]
    // One that a later version added goes after the one it usually follows.
    [InlineData("category,amount,date,description,source", "category,tag,account,amount,date,description,source")]
    public void What_is_stored_always_comes_to_every_column_once(string? stored, string expected)
    {
        var columns = ListColumns.Read(stored);
        Assert.Equal(expected, columns.Write());
        Assert.Equal(expected, ListColumns.Read(columns.Write()).Write());
    }

    [Fact]
    public void A_list_takes_the_columns_it_has()
    {
        var columns = ListColumns.Read("account,-source,amount,description,date,category,tag");
        Assert.Equal(["account", "amount", "description", "date", "category"], columns.Of(["date", "description", "amount", "category", "account", "source"]));
    }
}
