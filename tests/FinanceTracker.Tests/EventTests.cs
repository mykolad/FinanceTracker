using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using static FinanceTracker.Tests.TestData;

namespace FinanceTracker.Tests;

/// <summary>Events group payments. They never change what a payment is filed as, or any total of a month.</summary>
public class EventTests
{
    private static readonly string Supermarket = TestWorkspace.Supermarket, Restaurant = TestWorkspace.Restaurant, Takeaway = TestWorkspace.Takeaway;
    private static readonly string Fuel = CategoryTree.SeedId("Spending", "Transport", "Fuel");

    private static Transaction On(int year, int month, int day, decimal amount, string merchant) => Tx(amount, merchant, date: new DateOnly(year, month, day));

    // A trip that was paid for over eleven months. The category is what comes after the tag.
    private static readonly (string Date, string Merchant, decimal Amount, string Tag, string Category)[] Trip =
    [
        ("2025-11-14", "AIRLINE", -612.40m, "Shared", "Travel"), ("2025-11-20", "AIRLINE", -48.00m, "Shared", "Travel"), ("2026-01-09", "ROOMS", -350.00m, "Shared", "Travel"),
        ("2026-05-02", "ROOMS", -820.00m, "Shared", "Travel"), ("2026-06-28", "SEAGEAR", -64.90m, "Private", "Shopping"), ("2026-07-06", "CAR HIRE", -286.00m, "Shared", "Travel"),
        ("2026-07-07", "SEASIDE MARKET", -74.30m, "Shared", "Groceries"), ("2026-07-08", "TAVERN", -96.50m, "Shared", "Eating out"), ("2026-07-10", "PETROL", -58.20m, "Shared", "Transport"),
        ("2026-07-11", "BOAT TOURS", -180.00m, "Shared", "Travel"), ("2026-07-12", "GELATO", -12.60m, "Private", "Eating out"), ("2026-07-13", "SEASIDE MARKET", -41.15m, "Shared", "Groceries"),
        ("2026-07-14", "TAVERN", -64.00m, "Shared", "Eating out"), ("2026-07-15", "BEACHWEAR", -45.00m, "Private", "Shopping"), ("2026-07-16", "FERRY", -72.00m, "Shared", "Travel"),
        ("2026-07-18", "SEASIDE MARKET", -52.40m, "Shared", "Groceries"), ("2026-09-12", "AIRLINE", 48.00m, "Shared", "Travel"),
    ];

    private static (Workspace Workspace, string EventId) OnTrip()
    {
        var w = TestWorkspace.With(Trip.Select(t => Tx(t.Amount, t.Merchant, date: DateOnly.Parse(t.Date, System.Globalization.CultureInfo.InvariantCulture))).ToArray());
        foreach (var (t, i) in Trip.Select((t, i) => (t, i)))
        {
            var category = w.Tree.Children(CategoryTree.Spending).FirstOrDefault(c => c.Name == t.Category)?.Id ?? w.AddNode(CategoryTree.Spending, t.Category).Id;
            w.SetCategoryAndTag([$"r{i}"], w.Tree.LeavesUnder(category).First().Id, t.Tag);
        }
        var (_, id) = w.AddEvent("Croatia 2026");
        return (w, id);
    }

    private static IEnumerable<string> Ids(int count) => Enumerable.Range(0, count).Select(i => $"r{i}");

    [Fact]
    public void An_event_is_worked_out_from_its_payments()
    {
        var (w, id) = OnTrip();
        using var _ = w;
        w.SetEvent(Ids(17), id);
        var trip = EventSummary.For(w, id)!;
        Assert.Equal((17, 2829.45m, 2706.95m, 122.50m), (trip.Payments.Count, trip.Total, trip.Split.Shared, trip.Split.Private));
        Assert.Equal((new DateOnly(2025, 11, 14), new DateOnly(2026, 9, 12)), (trip.First!.Value, trip.Last!.Value));
        Assert.Equal(new EventMonth(new(2026, 7), 982.15m, 11), trip.Busiest);
        Assert.Equal([("Travel", 2320.40m), ("Eating out", 173.10m), ("Groceries", 167.85m), ("Shopping", 109.90m), ("Transport", 58.20m)], trip.ByCategory.Children.Select(c => (c.Name, c.Total)));
        // Every month between the first and the last, also the empty ones, and one that only got money back.
        Assert.Equal(11, trip.Months.Count);
        Assert.Equal((0m, 0), (trip.Months[1].Total, trip.Months[1].Payments));
        Assert.Equal(-48m, trip.Months[^1].Total);

        var undo = w.TakeOut(["r0", "r1"], id);
        trip = EventSummary.For(w, id)!;
        Assert.Equal((15, new DateOnly(2026, 1, 9), new DateOnly(2026, 9, 12)), (trip.Payments.Count, trip.First!.Value, trip.Last!.Value));
        w.Undo(undo);
        Assert.Equal(2829.45m, EventSummary.For(w, id)!.Total);
    }

    [Fact]
    public void Only_the_lines_of_a_split_that_are_in_the_event_are_added_up_for_it()
    {
        using var w = TestWorkspace.With(Tx(-100m, "QUIBBLE A"));
        var hotels = CategoryTree.SeedId("Spending", "Travel", "Hotels");
        var (_, trip) = w.AddEvent("Quibble trip");
        var (_, other) = w.AddEvent("Zorble trip");
        w.Split(w.Row(0), [new SplitLine(hotels, Tags.Shared, -70), new SplitLine(hotels, Tags.Shared, -30)], [trip, other]);
        Assert.Equal(-100, new RowFilter(hotels, Tags.Shared).AmountOf(w.Row(0), w.Tree));
        Assert.Equal(-70, new RowFilter(hotels, Tags.Shared, trip).AmountOf(w.Row(0), w.Tree));
        Assert.Equal(-30, new RowFilter(EventId: other).AmountOf(w.Row(0), w.Tree));
        Assert.Equal(EventSummary.For(w, trip)!.Total, -new RowFilter(hotels, EventId: trip).AmountOf(w.Row(0), w.Tree));
    }

    [Fact]
    public void An_events_categories_add_up_to_its_total_with_money_in_and_what_has_no_category()
    {
        using var w = TestWorkspace.With(Tx(-90m, "QUIBBLE A"), Tx(-60m, "QUIBBLE B"), Tx(-12m, "QUIBBLE C"), Tx(40m, "QUIBBLE D"));
        var (hotels, rental, income) = (CategoryTree.SeedId("Spending", "Travel", "Hotels"), CategoryTree.SeedId("Spending", "Travel", "Car rental"), CategoryTree.SeedId("Income", "Income", "Other income"));
        w.SetCategoryAndTag(["r0"], hotels, Tags.Shared);
        w.SetCategoryAndTag(["r1"], rental, Tags.Private);
        w.SetCategory(["r3"], income);
        var (_, id) = w.AddEvent("Quibble trip");
        w.SetEvent(Ids(4), id);
        var trip = EventSummary.For(w, id)!;
        var all = trip.ByCategory;
        Assert.Equal(["Travel", "Income", "No category yet"], all.Children.Select(c => c.Name));
        Assert.Equal([150m, -40m, 12m], all.Children.Select(c => c.Total));
        Assert.Equal([(hotels, 90m, 0m), (rental, 0m, 60m)], all.Children[0].Children.Select(c => (c.Id, c.Shared, c.Private)));
        Assert.Equal((trip.Split.Shared, trip.Split.Private, trip.Split.Untagged, trip.Total), (all.Shared, all.Private, all.Untagged, all.Total));
        Assert.Equal(4, all.Parts.Count);
    }

    [Fact]
    public void Adding_and_undoing_changes_only_the_event()
    {
        var (w, id) = OnTrip();
        using var _ = w;
        string[] market = ["r6", "r11", "r15"];
        w.SetEvent(Enumerable.Range(0, 16).Where(i => i is not (6 or 11 or 15)).Select(i => $"r{i}").Take(12).Append("r16"), id);
        var before = EventSummary.For(w, id)!;
        var undo = w.SetEvent(market, id);
        Assert.Equal((before.Payments.Count + 3, before.Total + 167.85m), (EventSummary.For(w, id)!.Payments.Count, EventSummary.For(w, id)!.Total));
        w.Undo(undo);
        Assert.Equal((before.Payments.Count, before.Total), (EventSummary.For(w, id)!.Payments.Count, EventSummary.For(w, id)!.Total));
    }

    [Fact]
    public void No_total_of_a_month_changes_and_nothing_is_learned()
    {
        var (w, id) = OnTrip();
        using var _ = w;
        static string Figures(Workspace w) => string.Join("\n", w.Months.Select(m => MonthSummary.For(w, m)).Select(s => $"{s.Month} {s.Income} {s.Spending} {s.SpendingByCategory.Shared} {s.Uncategorized.Count}"))
            + string.Join("\n", HistorySummary.For(w, new(2025, 11), new(2026, 9)).Periods.Select(p => p with { InEvents = EventShare.Of([]) })) + string.Join("\n", w.Rows.Select(r => $"{r.Id} {r.CategoryId} {r.Tag} {r.Source} {r.NeedsReview} {r.DecidedAt}"));
        var before = Figures(w);
        w.SetEvent(Ids(17), id);
        Assert.Equal(before, Figures(w));
    }

    [Fact]
    public void Transfers_cannot_be_in_an_event()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -50m, "SAVINGS"), On(2026, 1, 2, -5m, "SHOP"));
        w.SetCategory(["r0"], CategoryTree.OwnAccounts);
        var (_, id) = w.AddEvent("Trip");
        Assert.False(w.Row(0).CanBeInEvent);
        w.SetEvent(["r0", "r1"], id);
        Assert.Equal((0, 1), (w.Row(0).EventIds.Count, w.Row(1).EventIds.Count));
        // One that is found to be a transfer later leaves the event, and comes back when that was wrong.
        w.SetCategory(["r1"], CategoryTree.OwnAccounts);
        Assert.Empty(EventSummary.For(w, id)!.Payments);
        w.SetCategory(["r1"], Takeaway);
        Assert.Single(EventSummary.For(w, id)!.Payments);
    }

    [Fact]
    public void Each_line_of_a_split_can_have_its_own_event()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"), On(2026, 2, 1, -100m, "ROOMS"));
        var (one, two) = (w.AddEvent("One").Id, w.AddEvent("Two").Id);
        w.SetEvent(["r0"], one);
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [one, two]);
        Assert.Equal((70m, 30m), (EventSummary.For(w, one)!.Total, EventSummary.For(w, two)!.Total));
        // The same split offered for the next payment says nothing about an event.
        Assert.All(w.Row(1).Parts, p => Assert.Null(p.EventId));

        w.TakeOut(["r0"], two);
        Assert.Equal((70m, 0m), (EventSummary.For(w, one)!.Total, EventSummary.For(w, two)!.Total));
        w.SetEvent(["r0"], two);
        Assert.Equal((0m, 100m), (EventSummary.For(w, one)!.Total, EventSummary.For(w, two)!.Total));
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [one, null]);
        Assert.Equal((70m, 0m), (EventSummary.For(w, one)!.Total, EventSummary.For(w, two)!.Total));
        // Whole again, it stays where most of it was.
        w.Join(w.Row(0));
        Assert.Equal([one], w.Row(0).EventIds);
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [two, two]);
        w.FileAlike([w.Row(0)], Supermarket, null, forLater: false);
        Assert.Equal([two], w.Row(0).EventIds);
    }

    [Fact]
    public void Deleting_and_merging_can_be_undone()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -10m, "SHOP"), On(2026, 1, 2, -5m, "CAFE"), On(2026, 1, 3, -2m, "KIOSK"));
        var (one, two) = (w.AddEvent("One").Id, w.AddEvent("Two").Id);
        w.SetEvent(["r0"], one);
        w.SetEvent(["r1"], two);
        var deleted = w.DeleteEvent(one);
        Assert.Empty(w.Row(0).EventIds);
        Assert.Null(w.Events.Find(one));
        w.Undo(deleted);
        Assert.Equal([one], w.Row(0).EventIds);

        var merged = w.MergeEvent(one, two);
        Assert.Equal(15m, EventSummary.For(w, two)!.Total);
        Assert.Equal(["Two"], w.Events.All.Select(e => e.Name));
        // Another PC that hadn't heard of it adds one to the event that is gone.
        w.SetEvent(["r2"], one);
        Assert.Equal(17m, EventSummary.For(w, two)!.Total);
        w.TakeOut(["r0"], two);
        Assert.Equal(7m, EventSummary.For(w, two)!.Total);
        w.Undo(merged);
        Assert.Equal((2m, 5m), (EventSummary.For(w, one)!.Total, EventSummary.For(w, two)!.Total));
    }

    [Fact]
    public void Filing_a_split_again_keeps_the_event_it_names_for_an_undo()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"));
        var (one, two) = (w.AddEvent("One").Id, w.AddEvent("Two").Id);
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [one, null]);
        var merged = w.MergeEvent(one, two);
        Assert.Equal((two, one), (w.Row(0).Parts[0].EventId, w.Row(0).Parts[0].StoredEventId));
        w.Join(w.Row(0));
        Assert.Equal([two], w.Row(0).EventIds);
        w.Undo(merged);
        Assert.Equal([one], w.Row(0).EventIds);

        var deleted = w.DeleteEvent(one);
        // Split while the event is gone, as the dialog does: each line takes over what the row named.
        var named = w.Row(0).Parts[0].StoredEventId;
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [named, named]);
        Assert.Empty(w.Row(0).EventIds);
        w.Undo(deleted);
        Assert.Equal([one], w.Row(0).EventIds);
    }

    [Fact]
    public void Undoing_an_earlier_event_of_a_split_leaves_a_later_one()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"));
        var (a, b, c, d) = (w.AddEvent("A").Id, w.AddEvent("B").Id, w.AddEvent("C").Id, w.AddEvent("D").Id);
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [a, b]);
        var first = w.SetEvent(["r0"], c);
        var second = w.SetEvent(["r0"], d);
        w.Undo(first);
        Assert.Equal([d], w.Row(0).EventIds);
        w.Undo(second);
        Assert.Equal([c], w.Row(0).EventIds);
    }

    [Fact]
    public void A_line_that_is_in_the_event_already_adds_nothing_to_it()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"));
        var (_, id) = w.AddEvent("Trip");
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [id, null]);
        Assert.Equal((100m, 30m), (EventSummary.Of(w.Rows, w.Tree, "EUR").Total, EventSummary.Of(w.Rows, w.Tree, "EUR", id).Total));
    }

    [Fact]
    public void The_split_and_its_events_are_undone_apart()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"));
        var (_, id) = w.AddEvent("Trip");
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)]);
        var added = w.SetEvent(["r0"], id);
        var filed = w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -60m), new(Takeaway, Tags.Private, -40m)]);
        w.Undo(added);
        Assert.Empty(w.Row(0).EventIds);
        Assert.Equal(-60m, w.Row(0).Parts[0].Amount);
        w.SetEvent(["r0"], id);
        w.Undo(filed);
        Assert.Equal((-70m, id), (w.Row(0).Parts[0].Amount, w.Row(0).Parts[0].EventId));
    }

    [Fact]
    public void Splitting_without_a_word_about_events_leaves_one_that_arrived_meanwhile()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"));
        var (_, id) = w.AddEvent("Trip");
        // The row as a dialog has it from before.
        var before = w.Row(0);
        w.SetEvent(["r0"], id);
        w.Split(before, [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)]);
        Assert.All(w.Row(0).Parts, p => Assert.Equal(id, p.EventId));
    }

    [Fact]
    public void Lines_changed_on_another_PC_keep_only_an_event_that_all_of_them_had()
    {
        Assert.Equal(["a", null], Enumerable.Range(0, 2).Select(i => new EventNames(["a", null]).Of(i, 2)));
        Assert.Null(new EventNames(["a", null]).Of(0, 3));
        Assert.Equal("a", new EventNames(["a"]).Of(2, 3));
        Assert.Null(EventNames.None.Of(0, 1));
    }

    [Fact]
    public void A_split_from_before_decision_times_stays_as_old_when_it_gets_an_event()
    {
        using var store = new StateStore(":memory:");
        var stamp = $"{1000:D15}-00000-older";
        TestWorkspace.Add(new Workspace(store), On(2026, 1, 1, -100m, "ROOMS"));
        store.Apply([new Change("assign", "r0", "split", $$"""[{"categoryId":"{{Restaurant}}","tag":"Shared","amount":-70},{"categoryId":"{{Takeaway}}","tag":"Private","amount":-30}]""", stamp)]);
        using var opened = new Workspace(store);
        Assert.Equal(stamp, opened.Row(0).DecidedAt);
        opened.SetEvent(["r0"], opened.AddEvent("Trip").Id);
        using var again = new Workspace(store);
        Assert.Equal((stamp, 1), (again.Row(0).DecidedAt, again.Row(0).EventIds.Count));
    }

    [Fact]
    public void Undoing_a_rename_leaves_a_later_one_from_another_PC()
    {
        using var store = new StateStore(":memory:");
        using var w = new Workspace(store);
        var (_, id) = w.AddEvent("Trip");
        var renamed = w.RenameEvent(id, "Croatia");
        store.Apply([new Change("event", id, "name", "\"Croatia 2026\"", $"{DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds():D15}-00000-other")]);
        w.Undo(renamed);
        using var again = new Workspace(store);
        Assert.Equal("Croatia 2026", again.Events.Find(id)!.Name);
    }

    [Fact]
    public void Another_event_for_a_line_is_not_a_new_decision_about_the_merchant()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"));
        var (_, id) = w.AddEvent("Trip");
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)]);
        var decided = w.Row(0).DecidedAt;
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -70m), new(Takeaway, Tags.Private, -30m)], [id, null]);
        Assert.Equal((decided, 70m), (w.Row(0).DecidedAt, EventSummary.For(w, id)!.Total));
        w.Split(w.Row(0), [new(Restaurant, Tags.Shared, -60m), new(Takeaway, Tags.Private, -40m)], [id, null]);
        Assert.NotEqual(decided, w.Row(0).DecidedAt);
    }

    [Theory]
    [InlineData(100, 20, 30, 0)]
    [InlineData(90, 0, -10, 0)] // The event only got money back.
    [InlineData(50, 0, 80, 0)] // More was refunded outside the event than spent.
    [InlineData(100, 50, 100, -20)]
    public void Events_drawn_apart_leave_the_bar_as_long_as_it_is(int shared, int own, int eventShared, int eventOwn)
    {
        var all = new SpendingSplit(shared, own, 0);
        var (ordinary, events) = new EventShare(new SpendingSplit(eventShared, eventOwn, 0), []).Drawn(all);
        Assert.Equal(all.Total, Math.Round(ordinary.Total + events, 6));
        Assert.True(events >= 0 && ordinary is { Shared: >= 0, Private: >= 0 });
    }

    [Fact]
    public void Two_events_merged_into_each_other_on_two_PCs_become_one()
    {
        var book = new EventBook([new("a", "A", "", "b"), new("b", "B", "", "a"), new("c", "C", "", "b"), new("d", "D", "", "gone")]);
        Assert.Equal(["a", "a", "a", null], new[] { "a", "b", "c", "d" }.Select(book.Resolve));
        Assert.Equal(["A"], book.All.Select(e => e.Name));
    }

    [Fact]
    public void Undoing_a_new_event_leaves_it_when_something_else_is_in_it_by_now()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -10m, "SHOP"), On(2026, 1, 2, -5m, "CAFE"));
        var (added, id) = w.AddEvent("Trip");
        w.Undo(w.After(added, () => w.SetEvent(["r0"], id)));
        Assert.Empty(w.Events.All);

        (added, id) = w.AddEvent("Trip");
        var undo = w.After(added, () => w.SetEvent(["r0"], id));
        w.SetEvent(["r1"], id);
        w.Undo(undo);
        Assert.Equal((0, 1), (w.Row(0).EventIds.Count, w.Row(1).EventIds.Count));
    }

    [Fact]
    public void Undoing_an_empty_new_event_leaves_it_once_it_has_payments()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -10m, "SHOP"));
        var (added, id) = w.AddEvent("Trip");
        w.SetEvent(["r0"], id);
        w.Undo(added);
        Assert.Equal([id], w.Row(0).EventIds);
        w.TakeOut(["r0"], id);
        w.Undo(added);
        Assert.Empty(w.Events.All);
    }

    [Fact]
    public void A_name_is_used_once()
    {
        using var w = TestWorkspace.With();
        var (_, id) = w.AddEvent(" Trip ");
        Assert.Equal("There's already an event called Trip.", w.Events.NameProblem("trip "));
        Assert.Null(w.Events.NameProblem("TRIP", exceptId: id));
        Assert.NotNull(w.Events.NameProblem(" "));
    }

    [Fact]
    public void What_a_newer_version_says_about_a_split_line_is_kept()
    {
        const string line = """{"categoryId":"x","tag":"Shared","amount":-5,"mood":"good"}""";
        var read = System.Text.Json.JsonSerializer.Deserialize<SplitLine>(line, System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.Contains("\"mood\":\"good\"", System.Text.Json.JsonSerializer.Serialize(read with { Tag = "Private" }, System.Text.Json.JsonSerializerOptions.Web));
    }

    [Fact]
    public void Another_currency_and_open_rows_are_told_apart_in_the_total()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -10m, "SHOP"), On(2026, 1, 2, -5m, "QUIBBLE"), Tx(-20m, "BAZAAR", currency: "USD", date: new DateOnly(2026, 1, 5)));
        w.SetCategory(["r0", "r2"], Takeaway);
        var (_, id) = w.AddEvent("Trip");
        w.SetEvent(["r0", "r1", "r2"], id);
        var trip = EventSummary.For(w, id)!;
        Assert.Equal((3, 15m, 5m, 1), (trip.Payments.Count, trip.Total, trip.Uncategorized, trip.OtherCurrency.Count));
        Assert.Equal(new DateOnly(2026, 1, 5), trip.Last);
        // A friend's share of it, as income.
        TestWorkspace.Add(w, On(2026, 1, 1, -10m, "SHOP"), On(2026, 1, 2, -5m, "QUIBBLE"), Tx(-20m, "BAZAAR", currency: "USD", date: new DateOnly(2026, 1, 5)), On(2026, 1, 9, 4m, "FRIEND EXAMPLE"));
        w.SetCategory(["r3"], CategoryTree.SeedId("Income", "Income", "Other income"));
        w.SetEvent(["r3"], id);
        Assert.Equal(11m, EventSummary.For(w, id)!.Total);
    }

    [Fact]
    public void History_can_leave_events_out_to_show_an_ordinary_month()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "SHOP"), On(2026, 2, 1, -100m, "SHOP"), On(2026, 2, 2, -300m, "ROOMS"), On(2026, 2, 3, -50m, "TAVERN"), On(2026, 1, 9, 10m, "ROOMS"), On(2026, 1, 25, 900m, "EMPLOYER"));
        w.SetCategoryAndTag(["r0", "r1"], Supermarket, Tags.Shared);
        w.SetCategoryAndTag(["r2", "r4"], Takeaway, Tags.Shared);
        w.SetCategoryAndTag(["r3"], Restaurant, Tags.Private);
        w.SetCategory(["r5"], CategoryTree.SeedId("Income", "Income", "Salary"));
        var (_, id) = w.AddEvent("Trip");
        w.SetEvent(["r2", "r3", "r4"], id);

        var all = HistorySummary.For(w, new(2026, 1), new(2026, 2));
        Assert.Equal((-540m, 340m), (all.Spending, all.Events.Total));
        // A month in which the event only got money back.
        Assert.Equal([-10m, 350m], all.Periods.Select(p => p.InEvents.Total));
        Assert.Equal(340m, all.Find(TestWorkspace.EatingOut)!.InEvents.Sum(e => e.Total));

        var ordinary = HistorySummary.For(w, new(2026, 1), new(2026, 2), leaveOutEvents: true);
        Assert.Equal((-200m, -100m, 900m, 340m), (ordinary.Spending, ordinary.PerMonth(ordinary.Spending), ordinary.Income, ordinary.Events.Total));
        Assert.Null(ordinary.Find(TestWorkspace.EatingOut));
        Assert.All(ordinary.Periods, p => Assert.Empty(p.InEvents.Events));
        Assert.Equal((3, -200m), (ordinary.Accounts(null, "EUR")[0].Transactions, ordinary.Accounts(null, "EUR")[0].Out));
        Assert.Equal(6, all.Accounts(null, "EUR")[0].Transactions);

        var february = MonthSummary.For(w, new(2026, 2));
        Assert.Equal((id, 350m), february.Events.Events.Single());
    }

    [Fact]
    public void The_closest_event_in_time_comes_first()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -1m, "A SHOP"), On(2026, 1, 20, -1m, "B SHOP"), On(2026, 3, 1, -1m, "C SHOP"), On(2026, 2, 25, -1m, "D SHOP"), On(2026, 1, 10, -1m, "E SHOP"));
        var (january, march) = (w.AddEvent("January").Id, w.AddEvent("March").Id);
        w.AddEvent("Empty");
        w.SetEvent(["r0", "r1"], january);
        w.SetEvent(["r2"], march);
        var all = EventSummary.All(w);
        Assert.Equal(["Empty", "March", "January"], all.Select(e => e.Event.Name));
        Assert.Equal(march, EventSummary.Closest(all, [w.Row(3)])!.Event.Id);
        Assert.Equal((january, 0), (EventSummary.Closest(all, [w.Row(4)])!.Event.Id, all[2].DaysFrom(w.Row(4).Tx.Date)));
    }

    [Fact]
    public void A_payment_of_every_month_is_told_from_one_of_the_trip()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 7).Where(m => m != 4).Select(m => On(2026, m, 10, -95m - m, "KINDERGARTEN")), On(2026, 7, 11, -60m, "TAVERN"), On(2026, 6, 11, -5m, "TAVERN"), On(2026, 7, 12, -46m, "CITYWATER")]);
        var monthly = new MonthlyPayments(w);
        Assert.Equal("Paid every month since January 2026.", monthly.Reason(w.Row(5)));
        Assert.Equal("Paid every month since January 2026.", monthly.Reason(w.Row(0)));
        Assert.Null(monthly.Reason(w.Row(6)));
        Assert.Null(monthly.Reason(w.Row(8)));
        // One the user has written a rule for is, from the first time.
        w.SaveRules([TestWorkspace.Rule("CITYWATER", CategoryTree.SeedId("Spending", "Utilities", "Water"))]);
        Assert.Equal("Your rule 'CITYWATER' files it as Utilities › Water.", new MonthlyPayments(w).Reason(w.Row(8)));
    }

    [Fact]
    public void Every_month_of_a_short_run_of_bills_counts_as_monthly()
    {
        using var w = TestWorkspace.With([.. Enumerable.Range(1, 4).Select(m => On(2026, m, 10, -95m, "KINDERGARTEN")), .. Enumerable.Range(1, 3).Select(m => On(2026, m, 11, -20m, "TAVERN"))]);
        var monthly = new MonthlyPayments(w);
        Assert.All(Enumerable.Range(0, 4), i => Assert.NotNull(monthly.Reason(w.Row(i))));
        Assert.All(Enumerable.Range(4, 3), i => Assert.Null(monthly.Reason(w.Row(i))));
    }

    [Fact]
    public void An_event_with_only_income_in_a_period_is_known_there()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -100m, "ROOMS"), On(2026, 2, 1, 40m, "FRIEND EXAMPLE"));
        w.SetCategory(["r1"], CategoryTree.SeedId("Income", "Income", "Other income"));
        var (_, id) = w.AddEvent("Trip");
        w.SetEvent(["r0", "r1"], id);
        var february = HistorySummary.For(w, new(2026, 2), new(2026, 2));
        Assert.Empty(february.Events.Events);
        Assert.Equal([id], february.EventIds);
        Assert.Equal(0, HistorySummary.For(w, new(2026, 2), new(2026, 2), leaveOutEvents: true).Income);
    }

    [Fact]
    public void The_report_has_the_event_in_the_last_column()
    {
        using var w = TestWorkspace.With(On(2026, 1, 1, -10m, "SHOP"), On(2026, 1, 2, -5m, "CAFE"));
        w.SetCategory(["r0", "r1"], Takeaway);
        var (_, id) = w.AddEvent("Trip");
        w.SetEvent(["r0"], id);
        Assert.Equal(["Trip", ""], Excel.MonthExport.ToTransactions(w.Rows, w.Tree, w.Events).OrderBy(t => t.Date).Select(t => t.Event));
        var path = Path.Combine(Path.GetTempPath(), $"ft-event-{Guid.NewGuid():N}.xlsx");
        try
        {
            Excel.MonthExport.Write(path, w.Rows, w.Tree, Period.Of(new(2026, 1)), w.Events);
            using var book = new ClosedXML.Excel.XLWorkbook(path);
            foreach (var table in new[] { book.Worksheet("Transactions").Table("TxTable"), book.Worksheet("Transfers").Table("TfTable") })
                Assert.Equal(("Notes", "Event"), (table.Fields.ElementAt(table.Fields.Count() - 2).Name, table.Fields.Last().Name));
            Assert.Equal("Trip", book.Worksheet("Transactions").Cell(2, 18).GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
