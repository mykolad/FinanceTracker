using FinanceTracker.Categorization;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Both fixtures through parse, categorise and match, the way Program.cs wires them.</summary>
public class PipelineTests
{
    private static (List<Transaction> Txs, MatchResult Result) Run()
    {
        var txs = new SebCsvParser().Parse(SebSample)
            .Concat(new RevolutCsvParser().Parse(RevolutSample))
            .ToList();
        new Categorizer(ExampleRules()).Apply(txs);
        return (txs, new TransferMatcher().Match(txs));
    }

    [Fact]
    public void Every_transfer_in_the_fixtures_finds_its_other_leg()
    {
        var (txs, result) = Run();

        // SEB→SEB 100, SEB→Revolut 500 (booked a day apart), Revolut→pocket 200.
        Assert.Equal(3, result.Pairs);
        Assert.Empty(result.Unmatched);
        Assert.Equal(0m, txs.Where(t => t.Category == Categorizer.TransferCategory).Sum(t => t.Amount));
    }

    [Fact]
    public void Pocket_transfers_net_to_zero()
    {
        var (txs, _) = Run();

        var pocket = txs.Where(t => t.Description.Contains("pocket", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(2, pocket.Count);
        Assert.All(pocket, t => Assert.Equal((Categorizer.TransferCategory, "Between own accounts"), (t.Category, t.Subcategory)));
        Assert.Equal(0m, pocket.Sum(t => t.Amount));
    }

    [Fact]
    public void Payment_to_a_friend_is_not_filed_as_a_transfer()
    {
        var (txs, _) = Run();

        var friend = txs.Single(t => t.Counterparty == "FRIEND EXAMPLE");
        Assert.NotEqual(Categorizer.TransferCategory, friend.Category);
        Assert.Equal("", friend.Transfer);
    }
}
