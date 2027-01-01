using ClosedXML.Excel;
using FinanceTracker.Apple;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Tests;

/// <summary>
/// The iPad's events, regular payments and history, with the invented payments of the design. Three payments that the partner made are in the
/// design's events and can't be in one here, so what the events come to is lower by €61.35, €48.20 and €138.00.
/// </summary>
[Collection("Bridge")]
public sealed class AppleOverTimeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("apple").FullName;
    private readonly Workspace _data = new(new StateStore(":memory:"));

    public AppleOverTimeTests() => SampleData.Fill(_data, _folder);

    public void Dispose()
    {
        _data.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private void Undo() => _data.TakeBack(_data.LastChange!);
    private EventLine Event(string name) => EventsPage.Answer(_data).Events.Single(e => e.Name == name);
    private EventDetail Details(string name) => EventsPage.Details(_data, Event(name).Id);
    private LedgerRow Row(string title) => _data.Rows.Where(r => r.Tx.Description == title).MaxBy(r => r.Tx.Date)!;
    private RegularAnswer Regular => RegularPage.Answer(_data);
    private RegularLine Line(string name) => Regular.Groups.SelectMany(g => g.Payments).Single(p => p.Name == name);
    private void Choose(string? tag = null, bool mine = false, bool without = false) => SummaryPage.Keep(_data, new(tag, mine, without));

    private string Spent(string period) => SummaryPage.Answer(_data, period).Spending.TrimStart('-');

    // ---------------------------------------------------------------- events

    [Fact]
    public void TheEventsAreListedWithWhatTheyCameTo()
    {
        var all = EventsPage.Answer(_data);
        Assert.Equal(["Christmas 2026", "Weekend in Riga", "Birthday party", "Summer at the lake"], all.Events.Select(e => e.Name));
        Assert.Equal(["0.00", "120.40", "94.50", "795.00"], all.Events.Select(e => e.Total));
        Assert.Equal((0, null), (all.Events[0].Count, all.Events[0].First));
        Assert.Equal((2, "2026-11-20", "2026-11-21"), (all.Events[1].Count, all.Events[1].First, all.Events[1].Last));
        Assert.Equal(1, all.Events[3].Part);
        Assert.Equal(780.10 / 795, all.Events[3].SharedPart, 3);
    }

    [Fact]
    public void AnEventSaysWhenAndOnWhat()
    {
        var lake = Details("Summer at the lake");
        Assert.Equal(("795.00", "482.96", 8), (lake.Total, lake.Mine, lake.Count));
        Assert.Equal(("780.10", "14.90"), (lake.Shared, lake.Private));
        Assert.Equal(("2026-06-14", "NORTH FERRY", "-64.00"), (lake.First!.Date, lake.First.Title, lake.First.Amount));
        Assert.Equal(("2026-08-26", "NORTH FERRY", "16.00"), (lake.Last!.Date, lake.Last.Title, lake.Last.Amount));
        Assert.Equal(("2026-07", "747.00", 6), (lake.Busiest!.Month, lake.Busiest.Total, lake.Busiest.Count));
        Assert.Equal(["64.00", "747.00", "-16.00"], lake.Months.Select(m => m.Total));
        Assert.Equal(["Travel", "Eating out", "Transport", "Leisure"], lake.Categories.Select(c => c.Name));
        Assert.Equal(["Birthday party", "Christmas 2026", "Weekend in Riga"], lake.MergeInto.Select(e => e.Name));
        Assert.Null(Details("Christmas 2026").First);
    }

    [Fact]
    public void ATakenOutPaymentKeepsItsMonthAndCategory()
    {
        var riga = Details("Weekend in Riga");
        var ferry = riga.Months.SelectMany(m => m.Payments).Single(p => p.Title == "NORTH FERRY");
        var before = SummaryPage.Answer(_data, "2026-11").Spending;
        EventsPage.TakeOut(_data, riga.Id, [ferry.Id]);
        Assert.Equal("46.40", Event("Weekend in Riga").Total);
        Assert.Equal(before, SummaryPage.Answer(_data, "2026-11").Spending);
        Undo();
        Assert.Equal("120.40", Event("Weekend in Riga").Total);
    }

    [Fact]
    public void MergingAddsThemUpAndUndoTakesThemApart()
    {
        EventsPage.Merge(_data, Event("Weekend in Riga").Id, Event("Birthday party").Id);
        Assert.Equal(("214.90", 4), (Event("Birthday party").Total, Event("Birthday party").Count));
        Assert.DoesNotContain(EventsPage.Answer(_data).Events, e => e.Name == "Weekend in Riga");
        Undo();
        Assert.Equal("94.50", Event("Birthday party").Total);
        EventsPage.Delete(_data, Event("Birthday party").Id);
        Assert.Equal(3, EventsPage.Answer(_data).Events.Count);
        Undo();
        Assert.Equal("94.50", Event("Birthday party").Total);
    }

    [Fact]
    public void TheSheetListsTheDaysAndCountsWhatIsTicked()
    {
        var found = EventsPage.Find(_data, new("", "2026-12-10", "2026-12-18", null, [], []));
        Assert.Equal(found.Payments.Select(p => p.Payment.Date).Order(), found.Payments.Select(p => p.Payment.Date));
        Assert.Equal(19, found.Count);
        Assert.Equal((0, "0.00", null), (found.Chosen, found.Total, found.FirstDay));
        Assert.Contains(found.Payments, p => p is { IsRegular: true, Payment.Title: "POWERGRID ENERGY" });
        var ids = found.Payments.Where(p => p.Payment.Title == "CITY PARKING").Select(p => p.Payment.Id).ToList();
        // Ticks stay, whatever the list shows.
        var searched = EventsPage.Find(_data, new("north ferry", "2026-12-10", "2026-12-18", null, [], ids), "Weekend in riga");
        Assert.Equal((1, "3.60", "2026-12-11"), (searched.Chosen, searched.Total, searched.FirstDay));
        Assert.All(searched.Payments, p => Assert.Equal("NORTH FERRY", p.Payment.Title));
        Assert.Contains(searched.Payments, p => p.Now == "Weekend in Riga");
        Assert.Equal("There’s already an event called Weekend in Riga.", searched.NameProblem);
        // In an event already, so there is nothing to add.
        Assert.DoesNotContain(EventsPage.Find(_data, new("north ferry", null, null, Event("Weekend in Riga").Id, [], [])).Payments, p => p.Now == "Weekend in Riga");
    }

    [Fact]
    public void ANewEventAndItsPaymentsAreOneChange()
    {
        var ferry = Details("Weekend in Riga").Months.SelectMany(m => m.Payments).Single(p => p.Title == "NORTH FERRY").Id;
        var first = EventsPage.Find(_data, new("", null, null, null, [ferry], [ferry]));
        Assert.Equal(ferry, first.Payments[0].Payment.Id);
        Assert.Single(first.Payments, p => p.Payment.Id == ferry);
        var id = EventsPage.Save(_data, null, "Boat trips", [ferry]);
        Assert.Equal(("74.00", "46.40"), (EventsPage.Details(_data, id).Total, Event("Weekend in Riga").Total));
        Undo();
        Assert.Equal("120.40", Event("Weekend in Riga").Total);
        Assert.DoesNotContain(EventsPage.Answer(_data).Events, e => e.Name == "Boat trips");
        Assert.Throws<RefusedException>(() => EventsPage.Save(_data, null, "birthday party", []));
        Assert.Throws<RefusedException>(() => EventsPage.Rename(_data, Event("Birthday party").Id, " "));
    }

    [Fact]
    public void AnEventCanBeExportedAlone()
    {
        var path = EventsPage.Export(_data, Event("Summer at the lake").Id, mine: false, _folder);
        using var book = new XLWorkbook(path);
        Assert.Equal(-795.00, book.Worksheet("Transactions").Table("TxTable").DataRange.Rows().Sum(r => r.Field("Amount").GetDouble()), 2);
        Assert.Throws<RefusedException>(() => EventsPage.Export(_data, Event("Christmas 2026").Id, mine: false, _folder));
    }

    // ---------------------------------------------------------------- regular payments

    [Fact]
    public void WhatRepeatsAddsUp()
    {
        var all = Regular;
        Assert.Equal((12, "1122.67", "13472.04"), (all.Count, all.PerMonth, all.PerYear));
        Assert.Equal(("2027-01-17", 11, "1108.67"), (all.Until, all.Expected, all.ExpectedTotal));
        Assert.Equal(["Monthly", "Quarterly"], all.Groups.Select(g => g.Every));
        Assert.Equal(["1108.67", "42.00"], all.Groups.Select(g => g.Total));
        Assert.Equal(["HARBOUR HOMES", "LITTLE OAKS", "POWERGRID ENERGY"], all.Groups[0].Payments.Take(3).Select(p => p.Name));
        Assert.Equal(("57.01", true, "684.12", "next", "2027-01-10"), (Line("POWERGRID ENERGY").Amount, Line("POWERGRID ENERGY").Varies, Line("POWERGRID ENERGY").PerYear, Line("POWERGRID ENERGY").When, Line("POWERGRID ENERGY").Date));
        Assert.Equal(("expected", "2026-12-12"), (Line("WIRELINE").When, Line("WIRELINE").Date));
        Assert.Equal("late", Line("HOME COVER").When);
        Assert.True(Line("LAKESIDE GYM").IsNew);
        Assert.Equal(["notSeen HOME COVER", "new TUNEBOX", "new LAKESIDE GYM", "new SPLASH SWIM CLUB", "ended MORNING PAPER", "maybe STREAMPLUS", "price CLOUD DRAWER"], all.News.Select(n => $"{n.Kind} {n.Name}"));
        Assert.Equal(["12.00"], all.News.Where(n => n.Kind == "price").Select(n => n.PerYear));
        Assert.Equal(("TRAVEL COVER", "48.00", "2026-07-12"), (Assert.Single(all.MaybeYearly).Name, all.MaybeYearly[0].Amount, all.MaybeYearly[0].Date));
    }

    [Fact]
    public void OneThatEndedCountsNoMoreUntilUndo()
    {
        var id = Line("HOME COVER").Id;
        RegularPage.Say(_data, id, "ended");
        Assert.Equal(11, Regular.Count);
        Assert.Equal(["HOME COVER", "MORNING PAPER"], Regular.Ended.Select(p => p.Name).Order());
        Undo();
        Assert.Equal(12, Regular.Count);
        RegularPage.Say(_data, id, "active");
        Assert.DoesNotContain(Regular.News, n => n.Kind == "notSeen");
        Undo();
        RegularPage.Say(_data, id, "no");
        Assert.Equal((11, "HOME COVER"), (Regular.Count, Assert.Single(Regular.TurnedDown).Name));
        RegularPage.Mark(_data, id, "Quarterly", null);
        Assert.Equal(12, Regular.Count);
        Assert.Empty(Regular.TurnedDown);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PaidOnceCanBeYearlyOrNot(bool isYearly)
    {
        var id = Regular.MaybeYearly[0].Id;
        if (isYearly)
            RegularPage.Mark(_data, id, "Yearly", null);
        else
            RegularPage.Say(_data, id, "no");
        Assert.Empty(Regular.MaybeYearly);
        Assert.Equal(isYearly ? 13 : 12, Regular.Count);
        Assert.Equal(isYearly ? 0 : 1, Regular.TurnedDown.Count);
        Undo();
        Assert.Single(Regular.MaybeYearly);
    }

    [Fact]
    public void ItsPricesAndPaymentsAreShown()
    {
        var drawer = RegularPage.Details(_data, Line("CLOUD DRAWER").Id);
        Assert.Equal((14, "2026-06-14", "17.93"), (drawer.Day, drawer.Since, drawer.Total));
        Assert.Equal([true, true, true, false, false, false, false], drawer.Paid.Select(p => p.IsOld));
        Assert.Equal([new("2.99", "2026-09-14", 4), new("1.99", "2026-06-14", 3)], drawer.Prices);
        Assert.Empty(RegularPage.Details(_data, Line("POWERGRID ENERGY").Id).Prices);
        Assert.Equal(["Monthly", "Yearly"], new[] { "Monthly", "Yearly" }.Select(every => { RegularPage.Mark(_data, Line("CLOUD DRAWER").Id, every, null); return Line("CLOUD DRAWER").Every; }));
    }

    [Fact]
    public void APaymentCanBeMarkedAndJoined()
    {
        var parking = RegularPage.Guess(_data, Row("CITY PARKING").Id);
        Assert.Equal(("CITY PARKING", 7, "Monthly", null), (parking.Name, parking.Payments, parking.Every, parking.Regular));
        Assert.Equal(Line("WIRELINE").Id, RegularPage.Guess(_data, Row("WIRELINE").Id).Regular);
        Assert.Contains(RegularPage.Choices(_data, "parking").Choices, c => c.Name == "CITY PARKING");
        Assert.DoesNotContain(RegularPage.Choices(_data, "").Choices, c => c.Name == "WIRELINE");
        RegularPage.Mark(_data, parking.Id, "Monthly", null);
        Assert.Equal(13, Regular.Count);
        var id = Line("STREAMPLUS").Id;
        var other = Assert.Single(RegularPage.Names(_data, id, "tunebox").Names);
        RegularPage.Join(_data, id, [other.Key]);
        Assert.Equal(1, RegularPage.Details(_data, _data.Rows.First(r => r.Id == id).Id).OtherNames);
        Undo();
        Assert.Equal(13, Regular.Count);
    }

    // ---------------------------------------------------------------- history

    [Fact]
    public void SixMonthsAreTheLastThatAreOver()
    {
        var six = HistoryPage.Answer(_data);
        Assert.Equal(("6", "2026-06", "2026-11", null), (six.Range, six.From, six.To, six.Open));
        Assert.Equal(["1971.18", "2803.05", "1929.64", "2038.71", "1959.73", "2285.75"], six.Periods.Select(p => p.Total));
        Assert.Equal(("12988.06", "2164.68"), (six.Total, six.Average));
        Assert.Equal((new HistoryMonth("2026-07", "2803.05"), new HistoryMonth("2026-08", "1929.64")), (six.Highest, six.Lowest));
        Assert.Equal(("Home loan & rent", "4680.00", "780.00"), (six.Lines[0].Name, six.Lines[0].Total, six.Lines[0].PerMonth));
        Assert.Equal(["6", "2026", "all"], six.Ranges);
        Assert.Equal(six.Total, TransactionsPage.Amount(six.Lines.Sum(l => decimal.Parse(l.Total, System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Equal(six.Total, TransactionsPage.Amount(six.Accounts.Sum(l => decimal.Parse(l.Total, System.Globalization.CultureInfo.InvariantCulture))));
        Assert.Contains(six.Accounts, a => a is { What: "partner" });
    }

    [Fact]
    public void AYearHasTheMonthThatIsNotOverButNotInTheAverage()
    {
        Choose(without: true);
        var year = HistoryPage.Answer(_data, "2026");
        Assert.Equal(("13384.51", "1996.36", "2026-12"), (year.Total, year.Average, year.Open));
        Assert.Equal((new HistoryMonth("2026-11", "2165.35"), new HistoryMonth("2026-06", "1907.18")), (year.Highest, year.Lowest));
        Assert.True(year.Periods[^1].IsOpen);
        Assert.Contains(year.Events, e => e is { Name: "Summer at the lake", Amount: "795.00" });
        // It is kept for the next time.
        Assert.Equal("2026", HistoryPage.Answer(_data).Range);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData("Shared", true, false)]
    [InlineData("Private", false, true)]
    [InlineData(null, true, true)]
    public void EveryMonthIsWhatSummarySays(string? tag, bool mine, bool without)
    {
        Choose(tag, mine, without);
        foreach (var period in HistoryPage.Answer(_data, "all").Periods)
            Assert.Equal(Spent(period.Id), period.Total);
        Assert.Equal(Spent("2026"), HistoryPage.Answer(_data, "2026").Total);
    }

    [Fact]
    public void ACategoryHasAPageOfItsOwn()
    {
        var groceries = HistoryPage.Part(_data, "6", HistoryPage.Answer(_data).Lines.Single(l => l.Name == "Groceries").What);
        Assert.Equal(("Groceries", "3247.90", 52, "541.32"), (groceries.Name, groceries.Total, groceries.Payments, groceries.Average));
        Assert.Equal((new HistoryMonth("2026-07", "790.27"), new HistoryMonth("2026-10", "382.23")), (groceries.Highest, groceries.Lowest));
        Assert.Equal(("Supermarket", "2431.47", 27), (groceries.Lines[0].Name, groceries.Lines[0].Total, groceries.Lines[0].Payments));
        Assert.Equal(("Market", "529.45", 12), (groceries.Lines[1].Name, groceries.Lines[1].Total, groceries.Lines[1].Payments));
        Assert.Empty(HistoryPage.Part(_data, "6", groceries.Lines[0].What).Lines);
        foreach (var part in HistoryPage.Answer(_data).Accounts)
        {
            var shown = HistoryPage.Part(_data, "6", part.What);
            Assert.Equal((part.Total, part.Name), (shown.Total, shown.Name));
            Assert.Equal(shown.Periods[^1].Total, SummaryPage.Payments(_data, "2026-11", part.What).Sum!.TrimStart('-'));
        }
    }
}
