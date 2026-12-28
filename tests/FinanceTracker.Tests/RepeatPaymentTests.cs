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
        Assert.Equal(new DateOnly(2026, 1, 6), music.Next);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Taxi_rides_are_no_bill_also_in_a_category_of_the_users_own(bool isOwn)
    {
        decimal[] amounts = [12, 11, 9.5m, 7, 5.5m, 14, 13.8m, 14.2m, 6, 8, 10, 11.8m];
        const string transport = "spending/transport";
        var store = new StateStore(":memory:");
        store.Seed([(new Entry("node", transport, "name"), "\"Transport\""), (new Entry("node", transport, "parent"), "\"spending\"")]);
        if (isOwn)
            store.Write([(new Entry("node", "mine", "name"), "\"Taxi\""), (new Entry("node", "mine", "parent"), $"\"{transport}\"")]);
        using var w = new Workspace(store);
        TestWorkspace.Add(w, [.. Life(12).Concat(amounts.Select((a, i) => On(Start.AddMonths(i).AddDays(i % 2 * 6), a, "QUIBBLE RIDES")))]);
        w.SaveRules([TestWorkspace.Rule("QUIBBLE RIDES", isOwn ? "mine" : "spending/transport/taxi")]);
        Assert.Empty(new RepeatPayments(w).All);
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
        Assert.Equal([("EXAMPLE GYM", RepeatState.Ended), ("EXAMPLE MUSIC", RepeatState.New)], found.Select(f => (f.Merchant, f.State)));
        Assert.Equal(new DateOnly(2025, 8, 6), found[0].Next);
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
        // However far the other account goes. It says until when it is known.
        var still = Assert.Single(Find(Life(9), music));
        Assert.Equal((RepeatState.Active, new DateOnly(2025, 5, 31), new DateOnly(2025, 6, 5)), (still.State, still.KnownUntil, still.Next));
        Assert.Equal(RepeatState.NotSeen, Assert.Single(Find(Life(9), music, [On(new(2025, 6, 28), 3, "KIOSK", "Card")])).State);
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
    public void Another_accounts_statements_do_not_fill_the_gap_of_this_one()
    {
        // The card has no statements from April to July, and the other account has every month.
        var card = Monthly("EXAMPLE MUSIC", 0, 10, 10.99m).Where(t => t.Date.Month is < 4 or > 7).Select(t => On(t.Date, 10.99m, "EXAMPLE MUSIC", "Card")).ToArray();
        Assert.Equal(6, Assert.Single(Find(Life(10), card)).Paid.Count);
        // The user's word covers the whole run, also across the gap.
        using var w = TestWorkspace.With([.. card, .. Life(10)]);
        w.MarkRepeating(w.Row(5), RepeatInterval.Monthly);
        Assert.Equal((true, 6), (new RepeatPayments(w).All.Single().IsMarked, new RepeatPayments(w).All.Single().Paid.Count));
        // At another interval it is a run of its own, and nothing is listed twice.
        w.MarkRepeating(w.Row(5), RepeatInterval.Yearly);
        Assert.Equal((RepeatInterval.Yearly, 1), (new RepeatPayments(w).All.Single().Every, new RepeatPayments(w).All.Single().Paid.Count));
    }

    [Fact]
    public void Two_that_overlap_are_not_a_price_rise()
    {
        var found = Find(Life(18), Monthly("EXAMPLE STORE", 0, 12, 10), Monthly("EXAMPLE STORE", 6, 12, 12));
        Assert.Equal([(12m, 12, RepeatState.Active), (10m, 12, RepeatState.Ended)], found.Select(f => (f.Amount, f.Paid.Count, f.State)));
        Assert.All(found, f => Assert.Empty(f.PriceChanges));
    }

    [Fact]
    public void The_end_of_a_month_is_a_month_after_the_end_of_another()
    {
        DateOnly[] dates = [new(2025, 1, 31), new(2025, 3, 31), new(2025, 4, 30)];
        var rows = dates.Select(d => On(d, 12, "EXAMPLE MUSIC"));
        Assert.Equal(3, Assert.Single(Find(Life(5).Where(t => t.Date.Month != 2), rows)).Paid.Count);
    }

    [Fact]
    public void One_bill_at_another_price_is_not_a_new_price_yet()
    {
        var music = Assert.Single(Find(Life(5), Monthly("EXAMPLE MUSIC", 0, 4, 10), Monthly("EXAMPLE MUSIC", 4, 1, 12)));
        Assert.Equal((10m, 120m, 0, 12m), (music.Amount, music.PerYear, music.PriceChanges.Count, music.MaybeChange!.To));
        var confirmed = Assert.Single(Find(Life(6), Monthly("EXAMPLE MUSIC", 0, 4, 10), Monthly("EXAMPLE MUSIC", 4, 2, 12)));
        Assert.Equal((12m, 1, null), (confirmed.Amount, confirmed.PriceChanges.Count, confirmed.MaybeChange));
    }

    [Theory]
    [InlineData("Financial", "Other insurance")]
    [InlineData("Travel", "Travel insurance")]
    public void Two_months_a_year_apart_do_not_make_a_monthly_payment(string category, string subcategory)
    {
        DateOnly[] dates = [new(2025, 1, 5), new(2026, 1, 5)];
        var rows = Life(1).Concat(Life(1).Select(t => On(t.Date.AddYears(1), -t.Amount, "LIDL"))).Concat(dates.Select(d => On(d, 79, "EXAMPLE INSURANCE"))).ToArray();
        using var w = TestWorkspace.With(rows);
        w.SetCategory([$"r{rows.Length - 1}", $"r{rows.Length - 2}"], CategoryTree.SeedId("Spending", category, subcategory));
        var insurance = new RepeatPayments(w).All.Single();
        Assert.Equal((RepeatInterval.Yearly, 79m, new DateOnly(2027, 1, 5)), (insurance.Every, insurance.PerYear, insurance.Next));
    }

    [Fact]
    public void A_payment_that_names_nobody_can_be_marked()
    {
        using var w = TestWorkspace.With([On(Start, 40, "MOBILE PAYMENT"), On(Start.AddMonths(1), 40, "MOBILE PAYMENT"), .. Life(2)]);
        w.MarkRepeating(w.Row(0), RepeatInterval.Monthly);
        Assert.Equal(["r0"], new RepeatPayments(w).All.Single().Rows.Select(r => r.Id));
    }

    [Fact]
    public void A_big_jump_counts_once_there_are_two_bills()
    {
        var found = Assert.Single(Find(Life(8), Monthly("EXAMPLE MUSIC", 0, 6, 10), Monthly("EXAMPLE MUSIC", 6, 2, 18)));
        Assert.Equal((8, 18m, RepeatState.Active, 1), (found.Paid.Count, found.Amount, found.State, found.PriceChanges.Count));
    }

    [Fact]
    public void Two_at_one_price_on_other_days_are_two()
    {
        var found = Find(Life(12), Monthly("EXAMPLE PHONE", 0, 12, 10), Monthly("EXAMPLE PHONE", 0, 12, 10, day: 15));
        Assert.Equal([(12, 10m), (12, 10m)], found.Select(f => (f.Paid.Count, f.Amount)));
    }

    [Fact]
    public void Going_somewhere_twice_a_month_is_not_two_subscriptions()
    {
        var random = new Random(5);
        Assert.Empty(Find(Enumerable.Range(0, 40).SelectMany(p => Enumerable.Range(0, 72).Select(_ => On(Start.AddDays(random.Next(3 * 365)), 5, $"EXAMPLE {(char)('A' + p % 26)}{(char)('A' + p / 26)} CAFE")))));
    }

    [Fact]
    public void A_payment_is_not_missing_before_the_statement_gets_to_its_date()
    {
        var a = new[] { On(new(2025, 1, 5), 10, "EXAMPLE MUSIC", "A"), On(new(2025, 2, 5), 10, "EXAMPLE MUSIC", "A"), On(new(2025, 3, 1), 3, "KIOSK", "A") };
        var b = new[] { On(new(2025, 3, 20), 4, "KIOSK", "B"), On(new(2025, 4, 5), 10, "EXAMPLE MUSIC", "B"), On(new(2025, 3, 2), 4, "KIOSK", "B") };
        Assert.Equal(3, Assert.Single(Find(a, b)).Paid.Count);
    }

    [Fact]
    public void One_that_begins_where_the_statements_begin_again_is_not_called_new()
    {
        bool HasData(Transaction t) => t.Date.Month is 1 or > 7;
        Assert.Equal(RepeatState.Active, Assert.Single(Find(Life(10).Where(HasData), Monthly("EXAMPLE MUSIC", 7, 3, 11))).State);
    }

    [Fact]
    public void The_latest_word_about_a_run_replaces_the_one_before()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE MUSIC", 0, 2, 11), .. Life(3)]);
        w.MarkRepeating(w.Row(1), RepeatInterval.Monthly);
        w.MarkRepeating(w.Row(0), RepeatInterval.Yearly);
        Assert.Equal((null, "Yearly"), (w.Row(1).Repeats, w.Row(0).Repeats));
        Assert.Equal(RepeatInterval.Yearly, new RepeatPayments(w).All.Single().Every);
    }

    [Fact]
    public void Prices_that_go_down_by_a_cent_are_still_two_subscriptions()
    {
        IEnumerable<Transaction> Falling(decimal from) => Enumerable.Range(0, 12).Select(m => On(Start.AddMonths(m), from - m * 0.01m, "EXAMPLE STORE"));
        Assert.Equal([12, 12], Find(Life(12), Falling(30.11m), Falling(90.11m)).Select(f => f.Paid.Count));
    }

    [Fact]
    public void Gas_that_costs_thirty_times_more_in_winter_is_one_bill()
    {
        decimal[] amounts = [212, 332, 312, 172, 152, 220, 52, 36, 36, 12, 200, 400];
        var gas = amounts.Select((a, i) => On(Start.AddMonths(i).AddDays(i % 3), a, "EXAMPLE GAS"));
        var found = Assert.Single(Find(Life(12), gas));
        Assert.Equal((12, true, RepeatInterval.Monthly), (found.Paid.Count, found.Varies, found.Every));
        // Half a year of it is needed where the category doesn't say what it is, and the dates have to keep to it.
        Assert.Empty(Find(Life(12), gas.Skip(7)));
        Assert.Empty(Find(Life(12), amounts.Select((a, i) => On(Start.AddMonths(i).AddDays(i % 2 * 11), a, "EXAMPLE GAS"))));
    }

    [Fact]
    public void A_bill_that_is_the_same_every_third_month_is_still_monthly()
    {
        var found = Assert.Single(Find(Life(12), Enumerable.Range(0, 12).Select(i => On(Start.AddMonths(i), i % 3 == 2 ? 30 : 26 + i * 0.9m, "EXAMPLE INSURANCE"))));
        Assert.Equal((RepeatInterval.Monthly, 12), (found.Every, found.Paid.Count));
    }

    [Fact]
    public void A_summer_break_does_not_make_two_of_it()
    {
        var gym = Assert.Single(Find(Life(12), Monthly("EXAMPLE GYM", 0, 6, 30), Monthly("EXAMPLE GYM", 8, 4, 35)));
        Assert.Equal((10, RepeatState.Active, 35m), (gym.Paid.Count, gym.State, gym.Amount));
    }

    [Fact]
    public void A_haircut_every_three_months_is_a_habit()
    {
        var rows = Life(10).Concat(Enumerable.Range(0, 3).Select(i => On(Start.AddMonths(3 * i), 45, "EXAMPLE HAIR"))).ToArray();
        using var w = TestWorkspace.With(rows);
        Assert.Single(new RepeatPayments(w).All);
        w.SetCategory([.. Enumerable.Range(rows.Length - 3, 3).Select(i => $"r{i}")], CategoryTree.SeedId("Spending", "Health & Beauty", "Beauty"));
        Assert.Empty(new RepeatPayments(w).All);
    }

    [Fact]
    public void A_steady_bill_that_starts_to_vary_goes_by_its_average()
    {
        var found = Assert.Single(Find(Life(12), Monthly("EXAMPLE WASTE", 0, 8, 10), new[] { 12m, 8m, 14m, 9m }.Select((a, i) => On(Start.AddMonths(8 + i), a, "EXAMPLE WASTE"))));
        Assert.Equal((12, true), (found.Paid.Count, found.Varies));
    }

    [Fact]
    public void A_split_payment_costs_what_isnt_a_transfer()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE PHONE", 0, 4, 30), .. Life(4)]);
        foreach (var i in Enumerable.Range(0, 4))
            w.Split(w.Row(i), [new SplitLine(CategoryTree.SeedId("Spending", "Subscriptions", "Mobile & Internet"), null, -20), new SplitLine(CategoryTree.OwnAccounts, null, -10)]);
        Assert.Equal(20m, new RepeatPayments(w).All.Single().Amount);
    }

    [Fact]
    public void A_bill_that_varies_is_not_called_stopped_while_it_can_still_come()
    {
        DateOnly[] dates = [new(2023, 3, 1), new(2024, 3, 20), new(2025, 3, 1)];
        var rows = dates.Select((d, i) => On(d, 300 + i * 25, "EXAMPLE TAX")).ToArray();
        RepeatState After(int days) => Assert.Single(Find(rows, Enumerable.Range(0, 365 * 3 / 7 + 10).Select(i => On(new DateOnly(2023, 1, 1).AddDays(i * 7), 11 + i * 7 % 43 + i % 10 / 10m, "LIDL")).Where(t => t.Date < new DateOnly(2026, 3, 1).AddDays(days)), [On(new DateOnly(2026, 3, 1).AddDays(days), 1, "KIOSK")])).State;
        Assert.Equal((RepeatState.Active, RepeatState.NotSeen), (After(19), After(21)));
    }

    [Fact]
    public void A_fixed_fee_and_a_varying_one_on_the_same_day_are_two()
    {
        decimal[] amounts = [120, 110, 95, 70, 55, 41, 38, 43, 60, 80, 100, 118];
        var found = Find(Life(12), Monthly("EXAMPLE POWER", 0, 12, 9), amounts.Select((a, m) => On(Start.AddMonths(m).AddDays(m % 3), a, "EXAMPLE POWER")));
        Assert.Equal([(12, true), (12, false)], found.Select(f => (f.Paid.Count, f.Varies)));
    }

    [Fact]
    public void Another_policy_after_a_pause_is_another_one()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE INSURANCE", 0, 4, 10), .. Monthly("EXAMPLE INSURANCE", 7, 5, 80), .. Life(12)]);
        w.SetCategory([.. Enumerable.Range(0, 9).Select(i => $"r{i}")], CategoryTree.SeedId("Spending", "Financial", "Other insurance"));
        Assert.Equal([(5, RepeatState.Active), (4, RepeatState.Ended)], new RepeatPayments(w).All.Select(p => (p.Paid.Count, p.State)));
    }

    [Fact]
    public void One_is_not_seen_a_week_after_its_usual_day_and_ended_after_the_second()
    {
        // Always on the 5th, and the statements go on to the day given.
        RepeatPayment Until(DateOnly end) => Assert.Single(Find(Life(8).Where(t => t.Date < end), Enumerable.Range(0, 5).Select(m => On(Start.AddMonths(m), 39, "EXAMPLE GYM")), [On(end, 1, "KIOSK")]));
        Assert.Equal((RepeatState.Active, new DateOnly(2025, 6, 5)), (Until(new(2025, 6, 11)).State, Until(new(2025, 6, 11)).Next));
        Assert.Equal((RepeatState.NotSeen, new DateOnly(2025, 6, 5)), (Until(new(2025, 6, 12)).State, Until(new(2025, 6, 12)).Next));
        Assert.Equal((RepeatState.Ended, new DateOnly(2025, 6, 5)), (Until(new(2025, 7, 12)).State, Until(new(2025, 7, 12)).Next));
        Assert.Equal([new DateOnly(2025, 7, 5), new DateOnly(2025, 8, 5)], Until(new(2025, 6, 12)).Expected(new(2025, 6, 13), new(2025, 8, 20)));
        Assert.Empty(Until(new(2025, 7, 12)).Expected(new(2025, 7, 13), new(2025, 12, 1)));
    }

    [Fact]
    public void The_user_can_end_one_or_say_it_goes_on_and_a_new_payment_brings_it_back()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(0, 5).Select(m => On(Start.AddMonths(m), 39, "EXAMPLE GYM")), .. Life(6).Where(t => t.Date < new DateOnly(2025, 6, 20))]);
        Assert.Equal((RepeatState.NotSeen, RepeatChangeKind.NotSeen), (w.Repeats.All[0].State, w.Repeats.Changes[0].Kind));
        w.KeepRepeats(w.Repeats.All[0]);
        Assert.Equal((RepeatState.Active, new DateOnly(2025, 7, 5)), (w.Repeats.All[0].State, w.Repeats.All[0].Next));
        var undo = w.EndRepeats(w.Repeats.All[0]);
        Assert.Equal((RepeatState.Ended, true, 0), (w.Repeats.All[0].State, w.Repeats.All[0].IsEndedByUser, w.Repeats.Active.Count()));
        w.Undo(undo);
        Assert.Equal(RepeatState.Active, w.Repeats.All[0].State);
        w.EndRepeats(w.Repeats.All[0]);
        w.AddImport(new Importing.ImportRecord("j", "next.csv", "SEB", "", "2025-07-01", "2025-07-31", 1, 1, 0, []), [On(new(2025, 7, 5), 39, "EXAMPLE GYM").WithId("next")]);
        Assert.Equal((RepeatState.Active, 6), (w.Repeats.All[0].State, w.Repeats.All[0].Paid.Count));
    }

    [Fact]
    public void Loans_and_bills_are_told_from_subscriptions_unless_the_user_says()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE LEASE", 0, 4, 300), .. Monthly("EXAMPLE MUSIC", 0, 4, 11), .. Life(4)]);
        w.SetCategory(["r0", "r1", "r2", "r3"], CategoryTree.SeedId("Spending", "Transport", "Car lease"));
        Assert.Equal([true, false], w.Repeats.All.Select(p => p.IsCommitment));
        var undo = w.SetCommitment(w.Repeats.All[0], false);
        Assert.Equal([false, false], w.Repeats.All.Select(p => p.IsCommitment));
        w.Undo(undo);
        Assert.True(w.Repeats.All[0].IsCommitment);
    }

    [Fact]
    public void Two_names_that_are_one_service_can_be_joined_and_kept_apart()
    {
        using var w = TestWorkspace.With([.. Monthly("STREAMPLUS AB", 0, 5, 14), .. Monthly("STREAMPLUS*AB", 5, 5, 14), .. Life(10)]);
        var hint = Assert.Single(w.Repeats.Hints(w));
        Assert.Equal(("STREAMPLUS AB", "STREAMPLUS*AB"), (hint.Old.Merchant, hint.New.Merchant));
        var apart = w.KeepApart(hint);
        Assert.Empty(w.Repeats.Hints(w));
        w.Undo(apart);
        var undo = w.SetSameService(hint.New.Key, [hint.Old.Key]);
        var joined = Assert.Single(w.Repeats.All);
        Assert.Equal((10, "STREAMPLUS*AB", RepeatState.Active), (joined.Paid.Count, joined.Merchant, joined.State));
        // The payments keep their own names.
        Assert.Equal("STREAMPLUS AB", w.Row(0).Tx.Description);
        w.SetSameService(hint.New.Key, []);
        Assert.Equal(2, w.Repeats.All.Count);
        w.SetSameService(hint.New.Key, [hint.Old.Key]);
        // Joined the other way round on another PC: still one.
        w.SetSameService(hint.Old.Key, [hint.New.Key]);
        Assert.Single(w.Repeats.All);
    }

    [Fact]
    public void One_the_user_marked_can_be_turned_down_and_brought_back()
    {
        using var w = TestWorkspace.With([On(Start, 70, "EXAMPLE CLUB"), .. Life(3)]);
        w.MarkRepeating(w.Row(0), RepeatInterval.Yearly, varies: true);
        Assert.True(w.Repeats.All.Single().Varies);
        w.TurnDown(w.Repeats.All.Single());
        Assert.Equal((0, 1), (w.Repeats.All.Count, w.Repeats.TurnedDown.Count));
        Assert.True(w.Repeats.TurnedDown[0].Varies);
        w.MarkRepeating(w.Row(0), w.Repeats.TurnedDown[0].Every);
        Assert.Single(w.Repeats.All);
    }

    [Theory]
    [InlineData("Financial", "Other insurance")]
    [InlineData("Travel", "Travel insurance")]
    public void Insurance_paid_once_waits_for_a_second_year(string category, string subcategory)
    {
        using var w = TestWorkspace.With([On(Start, 184, "EXAMPLE SHIELD"), On(Start, 99, "EXAMPLE SHOP"), .. Life(6)]);
        Assert.Empty(w.Repeats.Waiting);
        w.SetCategory(["r0"], CategoryTree.SeedId("Spending", category, subcategory));
        Assert.Equal(["r0"], w.Repeats.Waiting.Select(r => r.Id));
        w.MarkRepeating(w.Row(0), RepeatInterval.Yearly);
        Assert.Equal((0, 1), (w.Repeats.Waiting.Count, w.Repeats.All.Count));
    }

    [Theory]
    [InlineData("Financial", "Other insurance")]
    [InlineData("Travel", "Travel insurance")]
    public void Insurance_that_costs_a_little_more_every_year_has_a_new_price_each_time(string category, string subcategory)
    {
        using var w = TestWorkspace.With([On(Start, 298, "EXAMPLE SHIELD"), On(Start.AddYears(1).AddDays(3), 312, "EXAMPLE SHIELD"), .. Life(14)]);
        w.SetCategory(["r0", "r1"], CategoryTree.SeedId("Spending", category, subcategory));
        var shield = w.Repeats.All.Single();
        Assert.Equal((RepeatInterval.Yearly, false, 312m, 298m), (shield.Every, shield.Varies, shield.Amount, shield.PriceChanges.Single().From));
    }

    [Fact]
    public void The_next_days_hold_only_what_is_still_to_come()
    {
        // The card's statements end in March, the other account's in July.
        using var w = TestWorkspace.With([.. Enumerable.Range(0, 3).Select(m => On(Start.AddMonths(m), 11, "EXAMPLE MUSIC", "Card")), .. Life(7).Where(t => t.Date <= new DateOnly(2025, 7, 20))]);
        Assert.Equal([new DateOnly(2025, 8, 5)], w.Repeats.Upcoming(w.Repeats.All.Single(), 30));
        // One the user knows didn't come isn't waited for.
        using var kept = TestWorkspace.With([.. Enumerable.Range(0, 5).Select(m => On(Start.AddMonths(m), 39, "EXAMPLE GYM")), .. Life(6).Where(t => t.Date < new DateOnly(2025, 6, 13)), On(new(2025, 6, 12), 1, "KIOSK")]);
        kept.KeepRepeats(kept.Repeats.All.Single());
        Assert.Equal([new DateOnly(2025, 7, 5)], kept.Repeats.Upcoming(kept.Repeats.All.Single(), 30));
    }

    [Fact]
    public void A_yearly_one_that_ended_is_among_the_changes_when_that_became_clear()
    {
        var paid = Enumerable.Range(0, 3).Select(y => On(new DateOnly(2021 + y, 3, 1), 80, "EXAMPLE DOMAIN"));
        using var w = TestWorkspace.With([.. paid, .. Enumerable.Range(0, 250).Select(i => On(new DateOnly(2021, 1, 1).AddDays(i * 7), 11 + i * 7 % 43 + i % 10 / 10m, "LIDL"))]);
        var change = Assert.Single(w.Repeats.Changes);
        Assert.Equal((RepeatChangeKind.Ended, new DateOnly(2025, 3, 8)), (change.Kind, change.Date));
    }

    [Fact]
    public void One_at_the_end_of_the_month_stays_there()
    {
        DateOnly[] dates = [new(2025, 2, 28), new(2025, 3, 31), new(2025, 4, 30), new(2025, 5, 31), new(2025, 6, 30), new(2025, 7, 31)];
        var rent = Assert.Single(Find(dates.Select(d => On(d, 900, "EXAMPLE RENT"))));
        Assert.Equal([new(2025, 8, 31), new(2025, 9, 30), new(2025, 10, 31), new(2025, 11, 30), new(2025, 12, 31), new(2026, 1, 31), new DateOnly(2026, 2, 28)], Enumerable.Range(1, 7).Select(rent.Due));
    }

    [Fact]
    public void Undoing_a_join_leaves_a_newer_one_from_another_PC()
    {
        using var w = TestWorkspace.With([.. Monthly("STREAMPLUS AB", 0, 5, 14), .. Monthly("STREAMPLUS*AB", 5, 5, 14), .. Life(10)]);
        var undo = w.SetSameService("STREAMPLUS*AB", ["STREAMPLUS AB"]);
        w.SetSameService("EXAMPLE OTHER", ["STREAMPLUS AB"]);
        w.Undo(undo);
        Assert.Equal("EXAMPLE OTHER", w.SameService["STREAMPLUS AB"]);
    }

    [Fact]
    public void After_one_that_was_not_seen_the_next_is_still_waited_for()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(0, 4).Select(m => On(Start.AddMonths(m), 39, "EXAMPLE GYM")), .. Life(6).Where(t => t.Date < new DateOnly(2025, 6, 9)), On(new(2025, 6, 9), 1, "KIOSK")]);
        Assert.Equal((RepeatState.NotSeen, new DateOnly(2025, 5, 5)), (w.Repeats.All.Single().State, w.Repeats.All.Single().Next));
        Assert.Equal([new(2025, 6, 5), new DateOnly(2025, 7, 5)], w.Repeats.Upcoming(w.Repeats.All.Single(), 30));
    }

    [Fact]
    public void One_that_goes_on_again_is_expected_after_what_the_user_knew_of()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(0, 5).Select(m => On(Start.AddMonths(m), 39, "EXAMPLE GYM")), .. Life(6).Where(t => t.Date < new DateOnly(2025, 6, 10)), On(new(2025, 6, 10), 1, "KIOSK")]);
        w.EndRepeats(w.Repeats.All.Single());
        w.KeepRepeats(w.Repeats.All.Single());
        Assert.Equal([new DateOnly(2025, 7, 5)], w.Repeats.Upcoming(w.Repeats.All.Single(), 30));
    }

    [Fact]
    public void A_hidden_one_keeps_the_interval_and_the_kind_of_amount_the_user_gave_it()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE CLUB", 0, 6, 70), .. Life(6)]);
        w.MarkRepeating(w.Row(5), RepeatInterval.Yearly, varies: true);
        w.TurnDown(w.Repeats.All.Single());
        Assert.Equal((0, RepeatInterval.Yearly, true), (w.Repeats.All.Count, w.Repeats.TurnedDown.Single().Every, w.Repeats.TurnedDown.Single().Varies));
    }

    [Fact]
    public void A_bill_marked_as_varying_can_also_come_on_other_days()
    {
        using var w = TestWorkspace.With([On(new(2025, 1, 5), 60, "EXAMPLE POWER"), On(new(2025, 2, 16), 80, "EXAMPLE POWER"), .. Life(2)]);
        w.MarkRepeating(w.Row(0), RepeatInterval.Monthly, varies: true);
        Assert.Equal((2, RepeatInterval.Monthly), (w.Repeats.All.Single().Paid.Count, w.Repeats.All.Single().Every));
    }

    [Fact]
    public void A_loan_split_into_principal_and_interest_is_a_commitment()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE LOAN", 0, 4, 300), .. Life(4)]);
        foreach (var i in Enumerable.Range(0, 4))
            w.Split(w.Row(i), [new SplitLine(CategoryTree.SeedId("Spending", "Financial", "Loan principal"), Tags.Shared, -200), new SplitLine(CategoryTree.SeedId("Spending", "Financial", "Loan interest"), Tags.Shared, -100)]);
        Assert.Equal((true, 300m, Tags.Shared), (w.Repeats.All.Single().IsCommitment, w.Repeats.All.Single().Amount, w.Repeats.All.Single().Tag));
    }

    [Fact]
    public void Only_the_ticked_names_are_joined()
    {
        using var w = TestWorkspace.With(On(Start, 1, "ALPHA"), On(Start, 1, "BRAVO"), On(Start, 1, "CHARLIE"));
        w.SetSameService("ALPHA", ["BRAVO"]);
        w.SetSameService("CHARLIE", ["ALPHA"]);
        Assert.Equal([("ALPHA", "CHARLIE")], w.SameService.Select(s => (s.Key, s.Value)));
        // Two PCs can leave a chain: BRAVO by ALPHA, and CHARLIE by BRAVO.
        using var chain = TestWorkspace.With(On(Start, 1, "ALPHA"));
        chain.SetSetting("sameService:BRAVO", "ALPHA");
        chain.SetSetting("sameService:CHARLIE", "BRAVO");
        chain.SetSameService("DELTA", ["BRAVO"]);
        Assert.Equal([("BRAVO", "DELTA"), ("CHARLIE", "ALPHA")], chain.SameService.Select(s => (s.Key, s.Value)).Order());
        // A chain that has nothing to do with it isn't written again.
        chain.SetSetting("sameService:GOLF", "FOXTROT");
        chain.SetSetting("sameService:HOTEL", "GOLF");
        chain.SetSameService("DELTA", ["BRAVO", "ECHO"]);
        Assert.Equal("GOLF", chain.GetSetting("sameService:HOTEL"));
        // Two PCs joined the same two the other way round, and then one of them goes elsewhere.
        using var circle = TestWorkspace.With(On(Start, 1, "ALPHA"));
        circle.SetSetting("sameService:ALPHA", "BRAVO");
        circle.SetSetting("sameService:BRAVO", "ALPHA");
        circle.SetSameService("DELTA", ["BRAVO"]);
        Assert.Equal([("BRAVO", "DELTA")], circle.SameService.Select(s => (s.Key, s.Value)));
    }

    [Fact]
    public void Two_paid_on_one_day_both_say_what_it_is()
    {
        using var w = TestWorkspace.With([.. Monthly("EXAMPLE PHONE", 0, 4, 10), .. Monthly("EXAMPLE PHONE", 0, 4, 10), .. Life(4)]);
        w.SetTag(["r0", "r1", "r2", "r3"], Tags.Shared);
        w.SetTag(["r4", "r5", "r6", "r7"], Tags.Private);
        var both = w.Repeats.All.Single();
        Assert.Equal((20m, null, 10m), (both.Amount, both.Tag, both.For(Tags.Private)!.Amount));
    }

    [Fact]
    public void An_empty_workspace_has_none()
    {
        using var w = TestWorkspace.With();
        Assert.Empty(new RepeatPayments(w).All);
    }
}
