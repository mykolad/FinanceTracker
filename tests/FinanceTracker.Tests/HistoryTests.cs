using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Totals over many months, and what the trial shows of them.</summary>
public class HistoryTests
{
    private static Transaction On(int year, int month, decimal amount, string text = "QUIBBLE", string currency = "EUR") =>
        Tx(amount, text, date: new DateOnly(year, month, 10), currency: currency);

    private static YearMonth M(int year, int month) => new(year, month);

    [Fact]
    public void The_investing_goal_of_a_year_counts_only_the_months_its_summary_has()
    {
        using var w = TestWorkspace.With(On(2026, 1, -10m, "FUND"), On(2026, 2, -500m, "FUND"), On(2026, 3, -20m, "FUND"));
        w.SetCategoryAndTag(["r0", "r1", "r2"], CategoryTree.SeedId("Investments", "Investments", "Pension"), null);
        w.InvestingGoal = InvestingGoal.Of(50, "EUR");
        var some = MonthSummary.ForYear(w, 2026, only: [1, 3])!;
        var progress = InvestingProgress.For(w, some);
        Assert.Equal((some.Invested, 30m, 100m, 70m), (progress.Invested, progress.Invested, progress.Goal, progress.Missing));
        Assert.Equal([10m, null, 20m], progress.Months.Select(m => m.Invested));
    }

    [Fact]
    public void A_year_is_its_months_with_data_together()
    {
        using var w = TestWorkspace.With(On(2025, 1, -8m), On(2025, 3, -9m), On(2025, 5, -99m), On(2026, 1, -10m), On(2026, 1, -5m), On(2026, 3, -20m), On(2026, 3, 100m), On(2026, 3, -40m, "FUND"), On(2026, 3, -7m, "OPEN"));
        w.SetCategoryAndTag(["r0", "r1", "r2", "r3", "r5"], TestWorkspace.Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r4"], TestWorkspace.Takeaway, Tags.Private);
        w.SetCategoryAndTag(["r6"], w.Tree.LeavesUnder(CategoryTree.Income).First().Id, null);
        w.SetCategoryAndTag(["r7"], CategoryTree.SeedId("Investments", "Investments", "Pension"), null);
        w.SharesCosts = true;
        w.StartSharing("Anna", Ratio.Half);
        // What the partner paid in a month without a statement waits until there is one, as in that month's own summary.
        w.SavePartnerPayment(new PartnerPayment("p1", new(2026, 6, 1), "Shoes", 3m, null, TestWorkspace.Supermarket));
        w.SavePartnerPayment(new PartnerPayment("p2", new(2026, 3, 1), "Shoes", 6m, null, TestWorkspace.Supermarket));

        foreach (var mine in new[] { false, true })
        {
            var year = MonthSummary.ForYear(w, 2026, mine: mine)!;
            var months = new[] { M(2026, 1), M(2026, 3) }.Select(m => MonthSummary.For(w, m, mine: mine)).ToList();
            Assert.Equal([M(2026, 1), M(2026, 3)], year.Covers);
            Assert.Equal((months.Sum(m => m.Income), months.Sum(m => m.Spending), months.Sum(m => m.Investments), months.Sum(m => m.Transactions)), (year.Income, year.Spending, year.Investments, year.Transactions));
            Assert.Equal(months.Sum(m => m.SpendingByCategory.Total), year.SpendingByCategory.Total);
            Assert.Single(year.Uncategorized);
            Assert.Equal([new(M(2026, 1), months[0].Income, months[0].SpendingByCategory.Total, months[0].Invested, true), new(M(2026, 2), 0, 0, 0, false),
                new(M(2026, 3), months[1].Income, months[1].SpendingByCategory.Total, months[1].Invested, true)], MonthsInOut.ForYear(year).Months);
        }
        // The year before over the same months only, so without the 99 in May.
        Assert.Equal(-17m, MonthSummary.ForYear(w, 2025, only: [1, 3])!.Spending);
        Assert.Null(MonthSummary.ForYear(w, 2024));

        // The goal is of the income there is, or an amount for each month with data, and so is what is invested outside.
        w.SetInvestedOutside(30m, M(2026, 2));
        w.InvestingGoal = InvestingGoal.OfIncome(80);
        var progress = InvestingProgress.For(w, MonthSummary.ForYear(w, 2026)!);
        Assert.Equal((70m, 30m, 80m, 10m), (progress.Invested, progress.Outside, progress.Goal, progress.Missing));
        w.InvestingGoal = InvestingGoal.Of(50, "EUR");
        Assert.Equal(100m, InvestingProgress.For(w, MonthSummary.ForYear(w, 2026)!).Goal);

        // Without events what was invested is that of the card above it, for a month too.
        w.SetEvent(["r7"], w.AddEvent("Trip").Id);
        foreach (var summary in new[] { MonthSummary.ForYear(w, 2026, leaveOutEvents: true)!, MonthSummary.For(w, M(2026, 3), leaveOutEvents: true) })
            Assert.Equal((0m, 30m), (summary.Invested, InvestingProgress.For(w, summary).Invested));
    }

    [Fact]
    public void The_months_of_a_year_are_named_in_runs()
    {
        static string Listed(params int[] months) => YearMonth.Listed(months.Select(m => M(2026, m)));
        Assert.Equal(("2026", "October 2026", "January–March, May 2026"), (Listed([.. Enumerable.Range(1, 12)]), Listed(10), Listed(5, 1, 2, 3)));
    }

    [Fact]
    public void Each_month_adds_up_to_what_its_own_summary_says()
    {
        using var w = TestWorkspace.With(On(2026, 1, -10m), On(2026, 1, -5m), On(2026, 3, -20m), On(2026, 3, 100m), On(2026, 3, -7m, "OPEN"), On(2026, 3, -9m, currency: "USD"));
        w.SetCategoryAndTag(["r0", "r2"], TestWorkspace.Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r1", "r5"], TestWorkspace.Takeaway, Tags.Private);
        w.SetCategoryAndTag(["r3"], w.Tree.LeavesUnder(CategoryTree.Income).First().Id, Tags.Private);
        var history = HistorySummary.For(w, M(2026, 1), M(2026, 3));

        Assert.Equal([M(2026, 1), M(2026, 2), M(2026, 3)], history.Periods.Select(p => p.From));
        foreach (var period in history.Periods)
        {
            var month = MonthSummary.For(w, period.From);
            Assert.Equal((month.Income, month.Spending, month.Investments, month.Net), (period.Income, period.Spending, period.Investments, period.Net));
            Assert.Equal(month.SpendingByCategory.Total, period.Split.Total);
        }
        Assert.Equal(new SpendingSplit(10, 5, 0), history.Periods[0].Split);
        Assert.Equal((-35m, 100m, 65m), (history.Spending, history.Income, history.Net));
        Assert.Equal(-history.Spending, history.SpendingByCategory.Sum(c => c.Total));
        Assert.All(history.SpendingByCategory, c => Assert.Equal(c.Total, c.Children.Sum(s => s.Total)));
        Assert.Equal((1, 1), (history.Uncategorized.Count, history.OtherCurrency.Count));

        // February wasn't imported, so it isn't a month of spending nothing.
        Assert.Equal((0, 2, -17.5m), (history.Periods[1].MonthsWithData, history.MonthsWithData, history.PerMonth(history.Spending)));
    }

    [Fact]
    public void An_account_has_all_that_moved_on_it_in_its_own_currency()
    {
        static Transaction At(int month, decimal amount, string account, string currency = "EUR") =>
            new() { Date = new DateOnly(2026, month, 10), Account = account, Amount = amount, Currency = currency, Description = "QUIBBLE", Bank = "B" };
        using var w = TestWorkspace.With(At(1, -10m, "Card"), At(1, 100m, "Card"), At(1, -50m, "Card"), At(1, 50m, "Savings"), At(2, -7m, "Card"), At(2, -900m, "Card", "USD"));
        // Neither uncategorized nor transfers are left out: the change has to match the bank's.
        w.SetCategory(["r2", "r3"], w.Tree.LeavesUnder(CategoryTree.Transfers).First().Id);
        var history = HistorySummary.For(w, M(2026, 1), M(2026, 2));

        Assert.Equal([new AccountLine("Card", "EUR", 4, 100m, -67m), new AccountLine("Savings", "EUR", 1, 50m, 0m), new AccountLine("Card", "USD", 1, 0m, -900m)], history.Accounts(null, "EUR"));
        Assert.Equal([new AccountLine("Card", "EUR", 3, 100m, -60m), new AccountLine("Savings", "EUR", 1, 50m, 0m)], history.Accounts(history.Periods[0], "EUR"));
        Assert.Equal(40m, history.Accounts(history.Periods[0], "EUR")[0].Change);
        Assert.Equal(["r5", "r4"], history.RowsIn(history.Periods[1]).Select(r => r.Id).OrderDescending());
        Assert.Equal((6, 4), (history.RowsIn(null).Count, history.RowsIn(history.Periods[0]).Count));
    }

    [Fact]
    public void A_period_is_compared_with_the_average_of_as_many_months()
    {
        using var w = TestWorkspace.With(On(2024, 1, -10m), On(2024, 2, -30m), On(2026, 2, -80m));
        w.SetCategoryAndTag(["r0", "r1", "r2"], TestWorkspace.Supermarket, Tags.Shared);
        var history = HistorySummary.For(w, M(2024, 1), M(2026, 2));
        Assert.True(history.IsByYear);
        Assert.Equal((-80m, -40m), (history.Average(history.Spending, history.Periods[0]), history.Average(history.Spending, history.Periods[2])));
    }

    [Fact]
    public void Only_shared_or_private_can_be_looked_at()
    {
        using var w = TestWorkspace.With(On(2026, 1, -10m), On(2026, 1, -5m));
        w.SetCategoryAndTag(["r0"], TestWorkspace.Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r1"], TestWorkspace.Takeaway, Tags.Private);
        var shared = HistorySummary.For(w, M(2026, 1), M(2026, 1), Tags.Shared);
        Assert.Equal(-10m, shared.Spending);
        Assert.Equal(["Groceries"], shared.SpendingByCategory.Select(c => c.Name));
    }

    [Fact]
    public void Only_months_both_years_have_are_compared()
    {
        // Last year starts in June, so this January to May have nothing to be compared with.
        using var w = TestWorkspace.With(On(2025, 6, -10m), On(2026, 1, -500m), On(2026, 6, -30m));
        w.SetCategoryAndTag(["r0", "r1", "r2"], TestWorkspace.Supermarket, Tags.Shared);
        var history = HistorySummary.For(w, M(2026, 1), M(2026, 6));
        Assert.Equal((1, -20m, -20m), (history.Before!.Months, history.Before.Spending, history.Before.Net));
        Assert.Equal(20m, history.SpendingByCategory.Single().Change);

        Assert.Null(HistorySummary.For(w, M(2026, 1), M(2026, 6), compare: false).Before);
        Assert.Null(HistorySummary.For(w, M(2026, 1), M(2026, 5)).Before);
    }

    [Fact]
    public void Something_only_bought_last_year_is_still_in_the_comparison()
    {
        using var w = TestWorkspace.With(On(2025, 1, -10m), On(2026, 1, -30m));
        w.SetCategoryAndTag(["r0"], TestWorkspace.Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r1"], TestWorkspace.Takeaway, Tags.Shared);
        var lines = HistorySummary.For(w, M(2026, 1), M(2026, 1)).SpendingByCategory;
        Assert.Equal([(30m, (decimal?)30m), (0m, -10m)], lines.Select(l => (l.Total, l.Change)));
    }

    [Fact]
    public void Many_months_are_shown_as_years()
    {
        using var w = TestWorkspace.With(On(2024, 3, -10m), On(2025, 7, -20m), On(2026, 4, -30m));
        w.SetCategoryAndTag(["r0", "r1", "r2"], TestWorkspace.Supermarket, Tags.Shared);
        var history = HistorySummary.For(w, M(2024, 3), M(2026, 4));
        Assert.Equal([(M(2024, 3), M(2024, 12), -10m), (M(2025, 1), M(2025, 12), -20m), (M(2026, 1), M(2026, 4), -30m)],
            history.Periods.Select(p => (p.From, p.To, p.Spending)));
        Assert.Equal((3, -20m), (history.MonthsWithData, history.PerMonth(history.Spending)));
        Assert.Null(history.Before);
    }

    [Fact]
    public void The_trial_goes_back_twelve_months_from_the_newest()
    {
        YearMonth[] months = [M(2024, 11), M(2025, 5), M(2026, 4)];
        var ranges = HistoryRange.For(months);
        Assert.Equal([("Last 12 months", M(2025, 5), M(2026, 4)), ("2026", M(2026, 1), M(2026, 4)), ("2025", M(2025, 1), M(2025, 12)),
            ("2024", M(2024, 1), M(2024, 12)), ("All time", M(2024, 11), M(2026, 4))], ranges.Select(r => (r.Name, r.From, r.To)));
        Assert.Equal([true, true, false, false, false], ranges.Select(r => TrialAllowance.MayShowHistory(r.From, M(2026, 4), isFullVersion: false)));
        Assert.All(ranges, r => Assert.True(TrialAllowance.MayShowHistory(r.From, M(2026, 4), isFullVersion: true)));
        Assert.Empty(HistoryRange.For([]));

        // Each bar of "All time" opens its year, also one without data.
        Assert.Equal(["Last 12 months", "2026", "2025", "2024", "All time"], HistoryRange.For([M(2024, 1), M(2026, 1)]).Select(r => r.Name));
    }
}
