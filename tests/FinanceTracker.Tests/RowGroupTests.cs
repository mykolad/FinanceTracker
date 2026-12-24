using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using static FinanceTracker.Tests.TestData;
using static FinanceTracker.Tests.TestWorkspace;

namespace FinanceTracker.Tests;

public class RowGroupTests
{
    private static List<(string Key, List<LedgerRow> Rows)> Groups(Storage.Workspace w, GroupBy by) => RowGroups.Of(w.Rows.OrderBy(r => r.Id), by, w.Tree, w.Sharing);

    private static string Said(List<(string Key, List<LedgerRow> Rows)> groups) => string.Join(" | ", groups.Select(g => $"{g.Key}: {string.Join(" ", g.Rows.Select(r => r.Id))}"));

    [Fact]
    public void Categories_are_in_the_order_of_the_tree_with_the_open_rows_first_and_splits_last()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "ZORBLE"), Tx(-30, "WIMBLE"), Tx(-40, "SNARK"), Tx(-50, "GRONK"));
        w.SetCategory(["r0"], Supermarket);
        w.SetCategory(["r1"], Takeaway);
        w.SetCategory(["r3"], Supermarket);
        w.Split(w.Row(4), [new SplitLine(Supermarket, null, -25), new SplitLine(Takeaway, null, -25)]);

        Assert.Equal($"{RowGroups.Open}: r2 | {Takeaway}: r1 | {Supermarket}: r0 r3 | {RowGroups.Split}: r4", Said(Groups(w, GroupBy.Category)));
    }

    [Fact]
    public void Transfers_are_not_among_the_rows_that_wait_for_a_tag()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-20, "ZORBLE"));
        w.SetCategory(["r1"], CategoryTree.OwnAccounts);

        Assert.Equal($"{RowGroups.Open}: r0 | {RowGroups.Transfers}: r1", Said(Groups(w, GroupBy.Tag)));
    }

    [Fact]
    public void Every_row_is_in_exactly_one_group()
    {
        using var w = With(Tx(-10, "QUIBBLE"), Tx(-11, "QUIBBLE"), Tx(-20, "ZORBLE"), Tx(-30, "WIMBLE"));
        w.SetCategory(["r0"], Supermarket);
        w.SetTag(["r0"], Tags.Shared);
        w.SetTag(["r2"], Tags.Private);

        foreach (var by in new[] { GroupBy.Merchant, GroupBy.Category, GroupBy.Tag })
            Assert.Equal(["r0", "r1", "r2", "r3"], Groups(w, by).SelectMany(g => g.Rows).Select(r => r.Id).Order());
        Assert.Equal(["r0", "r1"], Groups(w, GroupBy.Merchant)[0].Rows.Select(r => r.Id));
        Assert.Contains("r2", Groups(w, GroupBy.Tag).Single(g => g.Key == Tags.Private).Rows.Select(r => r.Id));
    }
}
