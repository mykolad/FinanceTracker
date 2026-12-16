using FinanceTracker.Categorization;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class TransferMatcherTests
{
    private const string T = Categorizer.TransferCategory;

    private static Transaction Leg(decimal amount, string account, int day, string currency = "EUR", string category = T) =>
        Tx(amount, "leg", account: account, currency: currency, date: new DateOnly(2026, 1, day), category: category);

    [Fact]
    public void Opposite_legs_in_different_accounts_pair_and_both_survive()
    {
        var outLeg = Leg(-500m, "SEB …0001", 6);
        var inLeg = Leg(500m, "Revolut Personal Account (EUR)", 5);
        List<Transaction> txs = [outLeg, inLeg];

        var result = new TransferMatcher().Match(txs);

        Assert.Equal(1, result.Pairs);
        Assert.Equal(500m, result.MatchedTotal);
        Assert.Empty(result.Unmatched);
        Assert.Equal("T001", outLeg.Transfer);
        Assert.Equal(outLeg.Transfer, inLeg.Transfer);
        Assert.Equal(2, txs.Count);
    }

    [Fact]
    public void Only_transfer_rows_are_eligible()
    {
        // Two unrelated payments of the same round amount must not pair.
        var withdrawal = Leg(2220m, "SEB …0001", 3, category: "Investments");
        var rental = Leg(-2220m, "SEB …0001", 4, category: "Travel");
        var transferOut = Leg(-2220m, "SEB …0002", 4);

        var result = new TransferMatcher().Match([withdrawal, rental, transferOut]);

        Assert.Equal(0, result.Pairs);
        Assert.Equal("", withdrawal.Transfer);
        Assert.Equal("", rental.Transfer);
        Assert.Equal(TransferMatcher.Unmatched, transferOut.Transfer);
    }

    [Fact]
    public void Same_account_never_pairs_with_itself()
    {
        var result = new TransferMatcher().Match([Leg(-50m, "A", 5), Leg(50m, "A", 5)]);

        Assert.Equal(0, result.Pairs);
        Assert.Equal(2, result.Unmatched.Count);
        Assert.Equal(0m, result.UnmatchedNet);
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(6, 0)]
    public void Legs_must_fall_within_the_window(int daysApart, int expectedPairs)
    {
        var result = new TransferMatcher().Match([Leg(-50m, "A", 1), Leg(50m, "B", 1 + daysApart)]);

        Assert.Equal(expectedPairs, result.Pairs);
    }

    [Fact]
    public void Amount_and_currency_must_both_match()
    {
        var result = new TransferMatcher().Match(
        [
            Leg(-50m, "A", 5), Leg(49.99m, "B", 5),
            Leg(-20m, "A", 5, "EUR"), Leg(20m, "B", 5, "USD"),
        ]);

        Assert.Equal(0, result.Pairs);
        Assert.Equal(4, result.Unmatched.Count);
    }

    [Fact]
    public void Two_outgoing_legs_cannot_pair()
    {
        var result = new TransferMatcher().Match([Leg(-50m, "A", 5), Leg(-50m, "B", 5)]);

        Assert.Equal(0, result.Pairs);
        Assert.Equal(-100m, result.UnmatchedNet);
    }

    [Fact]
    public void Nearest_date_wins_and_each_incoming_leg_is_used_once()
    {
        var outLeg = Leg(-100m, "A", 10);
        var far = Leg(100m, "B", 13);
        var near = Leg(100m, "C", 11);

        var result = new TransferMatcher().Match([outLeg, far, near]);

        Assert.Equal(1, result.Pairs);
        Assert.Equal(outLeg.Transfer, near.Transfer);
        Assert.Equal(TransferMatcher.Unmatched, far.Transfer);
        Assert.Equal(100m, result.UnmatchedNet);
    }

    [Fact]
    public void Unmatched_net_equals_transfer_total()
    {
        // The Summary's "One-sided transfers" must equal the Transfers section total:
        // matched pairs cancel by construction.
        List<Transaction> txs =
        [
            Leg(-500m, "A", 6), Leg(500m, "B", 5),
            Leg(-75m, "A", 7),
            Leg(30m, "B", 20),
        ];

        var result = new TransferMatcher().Match(txs);

        Assert.Equal(txs.Sum(t => t.Amount), result.UnmatchedNet);
        Assert.Equal(-45m, result.UnmatchedNet);
    }
}
