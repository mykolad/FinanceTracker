using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

public class RepeatPaymentTests
{
    private static readonly DateOnly Start = new(2025, 1, 5);

    private static Transaction On(DateOnly date, decimal amount, string text, string account = "Account A") => Tx(-amount, text, date: date, account: account);

    private static IEnumerable<Transaction> Monthly(string text, int from, int count, decimal amount, int day = 0) =>
        Enumerable.Range(from, count).Select(m => On(Start.AddMonths(m).AddDays(day + (m % 3)), amount, text));

    /// <summary>A shop visited all the time, so every month has data up to its end.</summary>
    private static IEnumerable<Transaction> Life(int months) =>
        Enumerable.Range(0, months * 10).Select(i => On(new DateOnly(2025, 1, 1).AddDays(i * 3), 11 + i * 7 % 43 + i % 10 / 10m, "LIDL"));

    private static IReadOnlyList<RepeatPayment> Find(params IEnumerable<Transaction>[] rows)
    {
        using var w = TestWorkspace.With([.. rows.SelectMany(r => r)]);
        return new RepeatPayments(w).All;
    }

    [Fact]
    public void A_fixed_price_every_month_is_found_and_a_shop_is_not()
    {
        var music = Assert.Single(Find(Life(12), Monthly("EXAMPLE MUSIC", 0, 12, 10.99m)));
        Assert.Equal(("EXAMPLE MUSIC", RepeatInterval.Monthly, RepeatState.Active, false, 12), (music.Merchant, music.Every, music.State, music.Varies, music.Paid.Count));
        Assert.Equal((10.99m, 131.88m, 10.99m, 0), (music.Amount, music.PerYear, music.PerMonth, music.PriceChanges.Count));
        Assert.Equal(new DateOnly(2026, 1, 7), music.Next);
    }

    [Fact]
    public void Weekly_quarterly_and_yearly_ones_are_told_apart()
    {
        var found = Find(Life(25), Enumerable.Range(0, 100).Select(i => On(Start.AddDays(7 * i), 15, "EXAMPLE CLASS")),
            Enumerable.Range(0, 8).Select(i => On(Start.AddMonths(3 * i), 45, "EXAMPLE WASTE")), Enumerable.Range(0, 2).Select(i => On(Start.AddYears(i).AddDays(i), 79, "EXAMPLE DOMAIN")));
        Assert.Equal([("EXAMPLE CLASS", RepeatInterval.Weekly, 780m), ("EXAMPLE WASTE", RepeatInterval.Quarterly, 180m), ("EXAMPLE DOMAIN", RepeatInterval.Yearly, 79m)], found.Select(f => (f.Merchant, f.Every, f.PerYear)));
    }

    [Fact]
    public void A_price_rise_is_seen_and_one_odd_bill_is_not_one()
    {
        var phone = Assert.Single(Find(Life(13), Monthly("EXAMPLE PHONE", 0, 4, 20), Monthly("EXAMPLE PHONE", 4, 1, 26.40m), Monthly("EXAMPLE PHONE", 5, 3, 20), Monthly("EXAMPLE PHONE", 8, 5, 23)));
        Assert.Equal((13, 23m, 276m), (phone.Paid.Count, phone.Amount, phone.PerYear));
        Assert.Equal([(20m, 23m, 9)], phone.PriceChanges.Select(c => (c.From, c.To, c.Since.Month)));
        // Also one that is far higher, which could be another thing.
        var jump = Assert.Single(Find(Life(13), Monthly("EXAMPLE PHONE", 0, 6, 10), Monthly("EXAMPLE PHONE", 6, 7, 18)));
        Assert.Equal([(10m, 18m)], jump.PriceChanges.Select(c => (c.From, c.To)));
    }

    [Fact]
    public void Two_subscriptions_at_one_merchant_stay_two_also_with_purchases_between()
    {
        var found = Find(Life(12), Monthly("EXAMPLE STORE", 0, 12, 2.99m), Monthly("EXAMPLE STORE", 0, 12, 9.99m),
            new[] { 14m, 33.5m, 7.2m, 61m, 18.4m }.Select((a, i) => On(Start.AddDays(13 + i * 47), a, "EXAMPLE STORE")));
        Assert.Equal([(9.99m, 12), (2.99m, 12)], found.Select(f => (f.Amount, f.Paid.Count)));
    }

    [Fact]
    public void A_bill_that_varies_gives_an_average_but_a_monthly_haircut_or_tank_does_not_count()
    {
        decimal[] amounts = [120, 110, 95, 70, 55, 40, 38, 42, 60, 80, 100, 118];
        var rows = Life(12).Concat(amounts.Select((a, i) => On(Start.AddMonths(i).AddDays(i % 2 * 6), a, "EXAMPLE POWER"))).ToArray();
        var power = Assert.Single(Find(rows));
        Assert.Equal((true, 77.33m, 0), (power.Varies, power.Amount, power.PriceChanges.Count));
        using var w = TestWorkspace.With(rows);
        w.SaveRules([TestWorkspace.Rule("EXAMPLE POWER", CategoryTree.SeedId("Spending", "Transport", "Fuel"))]);
        Assert.Empty(new RepeatPayments(w).All);
    }

    [Fact]
    public void Stopped_and_new_ones_are_told()
    {
        var found = Find(Life(12), Monthly("EXAMPLE GYM", 0, 7, 30), Monthly("EXAMPLE MUSIC", 9, 3, 11));
        Assert.Equal([("EXAMPLE GYM", RepeatState.Stopped), ("EXAMPLE MUSIC", RepeatState.New)], found.Select(f => (f.Merchant, f.State)));
        Assert.Equal(new DateOnly(2025, 8, 5), found[0].Next);
        // The first months there is data for don't make everything new.
        Assert.All(Find(Life(3), Monthly("EXAMPLE MUSIC", 0, 3, 11)), f => Assert.Equal(RepeatState.Active, f.State));
    }

    [Fact]
    public void A_month_without_statements_says_nothing()
    {
        // April to July weren't imported: the subscription neither stopped nor is it irregular.
        bool HasData(Transaction t) => t.Date.Month is < 4 or > 7;
        var music = Assert.Single(Find(Life(12).Where(HasData), Monthly("EXAMPLE MUSIC", 0, 12, 10.99m).Where(HasData)));
        Assert.Equal((8, RepeatState.Active), (music.Paid.Count, music.State));
        Assert.Equal(RepeatState.Active, Assert.Single(Find(Life(6).Where(HasData), Monthly("EXAMPLE MUSIC", 0, 3, 10.99m))).State);
    }

    [Fact]
    public void An_account_whose_statement_is_behind_does_not_make_its_subscriptions_stopped()
    {
        // The card's statement ends in May, the other account's in mid June.
        var music = Enumerable.Range(0, 5).Select(m => On(Start.AddMonths(m), 10.99m, "EXAMPLE MUSIC", "Card")).Append(On(new(2025, 5, 31), 3, "KIOSK", "Card"));
        Assert.Equal(RepeatState.Active, Assert.Single(Find(Life(6).Where(t => t.Date < new DateOnly(2025, 6, 21)), music)).State);
        Assert.Equal(RepeatState.Stopped, Assert.Single(Find(Life(9), music)).State);
    }

    [Fact]
    public void Two_payments_do_when_the_category_says_what_it_is()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE CLOUD", 0, 2, 3), .. Life(2)]);
        Assert.Empty(new RepeatPayments(w).All);
        w.SetCategory(["r0", "r1"], CategoryTree.SeedId("Spending", "Subscriptions", "Cloud"));
        Assert.Equal((2, "EXAMPLE CLOUD"), (new RepeatPayments(w).All.Single().Paid.Count, new RepeatPayments(w).All.Single().Merchant));
        w.SetCategory(["r0", "r1"], CategoryTree.OwnAccounts);
        Assert.Empty(new RepeatPayments(w).All);
    }

    [Fact]
    public void The_users_word_counts_and_can_be_taken_back()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE MUSIC", 0, 5, 10.99m), On(Start, 70, "EXAMPLE CLUB"), .. Life(5)]);
        var undo = w.TurnDown(new RepeatPayments(w).All.Single());
        var after = new RepeatPayments(w);
        Assert.Equal((0, 1), (after.All.Count, after.TurnedDown.Count));
        Assert.Same(after.TurnedDown[0], after.Of(w.Row(0)));
        // It holds for the payments that come later.
        w.AddImport(new Importing.ImportRecord("j", "next.csv", "SEB", "", "2025-06-01", "2025-06-30", 1, 1, 0, []), [On(Start.AddMonths(5), 10.99m, "EXAMPLE MUSIC").WithId("next")]);
        Assert.Equal(6, new RepeatPayments(w).TurnedDown.Single().Paid.Count);
        w.Undo(undo);
        Assert.Single(new RepeatPayments(w).All);

        w.MarkRepeating(w.Row(5), RepeatInterval.Yearly);
        var club = new RepeatPayments(w).All.Single(p => p.Merchant == "EXAMPLE CLUB");
        Assert.Equal((true, RepeatInterval.Yearly, 70m, new DateOnly(2026, 1, 5)), (club.IsMarked, club.Every, club.PerYear, club.Next));
        w.ForgetRepeats(club);
        Assert.Null(new RepeatPayments(w).Of(w.Row(5)));
    }

    [Fact]
    public void An_empty_workspace_has_none()
    {
        using var w = TestWorkspace.With();
        Assert.Empty(new RepeatPayments(w).All);
    }
}
