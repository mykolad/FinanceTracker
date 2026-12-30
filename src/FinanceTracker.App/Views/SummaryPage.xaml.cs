using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>One of the four figures at the top, against the month before.</summary>
public sealed class Kpi
{
    /// <param name="isOutflow">Money going out, where a larger negative figure is more, not less.</param>
    public Kpi(string label, decimal value, decimal? previous, string previousMonth, bool isOutflow = false)
    {
        Label = label;
        Value = Money.Signed(value, AppServices.Workspace.BaseCurrency);
        ValueStyle = Ui.Style(value > 0 ? "IncomingKpiStyle" : "KpiStyle");
        if (previous is not { } before)
            return;
        var change = isOutflow ? before - value : value - before;
        Change = change == 0 ? $"Same as {previousMonth}" : $"{Money.Base(Math.Abs(change))} {(change > 0 ? "more" : "less")} than {previousMonth}";
        ChangeGlyph = change > 0 ? "" : "";
        HasArrow = Ui.Show(change != 0);
    }

    /// <param name="caption">What the figure means, instead of the comparison with the month before.</param>
    public Kpi(string label, string value, bool isGrowing, string caption, bool isCaution = false, bool isMarked = false)
    {
        (Label, Value, Change) = (label, value, caption);
        ValueStyle = Ui.Style(isGrowing ? "IncomingKpiStyle" : "KpiStyle");
        IsCaution = Ui.Show(isCaution);
        IsMarked = Ui.Show(isMarked);
    }

    /// <summary>How much of the figure was for events.</summary>
    public IReadOnlyList<KpiEvent> Events { get; init; } = [];

    /// <summary>How shared costs are counted in it, and what else there is to know.</summary>
    public string Badge { get; init; } = "";
    public bool IsYours { get; init; }
    // The sign stays with its amount at the end of a line.
    public string Detail { get; init => field = value.Replace(" €", "\u00A0€"); } = "";
    public Visibility HasBadge => Ui.Show(Badge != "");
    public Visibility HasDetail => Ui.Show(Detail != "");
    public Visibility IsMine => Ui.Show(IsYours);
    public Style BadgeStyle => Ui.Style(IsYours ? "AccentPillStyle" : "PillStyle");

    public Visibility IsCaution { get; } = Visibility.Collapsed;
    public Visibility IsMarked { get; } = Visibility.Collapsed;
    public string Label { get; }
    public string Value { get; }
    public Style ValueStyle { get; }
    public string Change { get; } = "";
    public string ChangeGlyph { get; } = "";
    public Visibility HasArrow { get; } = Visibility.Collapsed;

    /// <summary>The transactions the figure is made of, or null where a click on the card opens nothing.</summary>
    internal Action? Open { get; init; }
    public Visibility Opens => Ui.Show(Open is not null);
}

/// <summary>"€356.30 for Riga weekend", which opens the event. Or, without one, how many more there are.</summary>
public sealed class KpiEvent
{
    private const int MostShown = 2;

    private KpiEvent(string text, string tip, string? eventId) => (Text, Tip, _eventId) = (text, tip, eventId);

    private readonly string? _eventId;
    public string Text { get; }
    public string Tip { get; }
    public Visibility HasIcon => Ui.Show(_eventId is not null);

    public void Open()
    {
        if (_eventId is null)
            App.MainWindow.Go("events");
        else
            App.MainWindow.Go("event", new EventRequest(_eventId));
    }

    internal static IReadOnlyList<KpiEvent> For(MonthSummary month)
    {
        var events = month.Events.Events;
        // One more would take as much room as saying that there is one more.
        var shown = events.Count <= MostShown ? events : events.Take(MostShown);
        return [.. shown.Select(e => Of(e.EventId, e.Amount, month)), .. events.Count <= MostShown ? [] : new[] { new KpiEvent($"+{events.Count - MostShown} more", string.Join("\n", events.Skip(MostShown).Select(e => Words(e.EventId, e.Amount))), null) }];
    }

    private static string Words(string eventId, decimal amount)
    {
        var name = AppServices.Workspace.Events.Find(eventId)!.Name;
        return amount < 0 ? $"{Money.Spent(amount)} back for {name}" : $"{Money.Base(amount)} for {name}";
    }

    private static KpiEvent Of(string eventId, decimal amount, MonthSummary month)
    {
        var summary = EventSummary.For(AppServices.Workspace, eventId)!;
        var tip = amount < 0 ? $"{Money.Base(-amount)} came back for {summary.Event.Name}, which lowers {month.Name}'s spending." : $"{Money.Base(amount)} of {month.Name}'s spending was for {summary.Event.Name}.";
        var others = summary.Months.Where(m => !month.Covers.Contains(m.Month) && m.Total != 0).ToList();
        tip += $" The event is {EventText.Total(summary)} in all" + (others.Count switch
        {
            0 => "",
            1 => others[0].Total < 0 ? $", with {Money.Base(-others[0].Total)} back in {others[0].Month.Label}" : $", with {Money.Base(others[0].Total)} paid in {others[0].Month.Label}",
            _ => $", over {others.Count + 1} months",
        }) + (CountChoice.IsMine ? ", whole cost" : "") + ".";
        return new KpiEvent(Words(eventId, amount), tip, eventId);
    }
}

/// <summary>A line under "Sanity checks": a tick, or a warning with the rows behind it.</summary>
public sealed class SanityCheck(string text, bool isGood, IReadOnlyList<string>? rowIds = null, (string Text, Action Do)? action = null, string? year = null)
{
    public string Text => text;
    public Visibility IsGood => Ui.Show(isGood);
    public Visibility IsBad => Ui.Show(!isGood);
    public Visibility HasLink => Ui.Show(rowIds is { Count: > 0 });
    public string LinkText => rowIds?.Count == 1 ? "Show row" : "Show rows";
    public void Open() => App.MainWindow.Go("review", new ReviewRequest(rowIds!, text, IsAnyMonth: year is not null, Period: year));

    /// <summary>Something that settles it, under the text.</summary>
    public Visibility HasAction => Ui.Show(action is not null);
    public string ActionText => action?.Text ?? "";
    public void Act() => action!.Value.Do();
}

public sealed partial class SummaryPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private SpendingColumns _columns = new(false);
    private MonthSummary? _summary;

    private static readonly (string Id, string Name, string Glyph, string Title)[] Choices =
        [("table", "Table", "\uE8FD", "Spending by category"), ("calendar", "Calendar", "\uE787", "Spending by day"), ("flow", "Flow", "\uE8AB", "Where the money went")];

    private string? _tag, _part;
    private bool _leaveOut, _isRefreshing;
    private string _view = Data.GetLocal("summaryView") ?? "table";
    private int? _day;

    public SummaryPage()
    {
        InitializeComponent();
        foreach (var (id, name, glyph, _) in Choices)
        {
            var choice = new RadioButton
            {
                Tag = id, GroupName = "SummaryView", Style = Ui.Style("SegmentStyle"), IsChecked = id == _view,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = glyph, FontSize = 12 }, new TextBlock { Text = name, FontSize = 12 } } },
            };
            AutomationProperties.SetName(choice, name);
            choice.Click += (_, _) => ShowAs(id);
            Views.Children.Add(choice);
        }
        Table.Asked += (_, line) => Open(line);
        Sentences.CategoryAsked += id =>
        {
            Table.Opened.Add(id);
            ShowAs("table");
            ViewCard.StartBringIntoView();
        };
        Sentences.DayAsked += day =>
        {
            _day = day.Day;
            ShowAs("calendar");
            ViewCard.StartBringIntoView();
        };
        Sentences.TurnedOff += (text, undo) => Done.Say(text, undo);
        Calendar.MonthAsked += months =>
        {
            AppServices.Month = AppServices.Month.Add(months);
            Table.Opened.Clear();
            (_day, _isKeyed) = (1, true);
            Refresh();
            _isKeyed = false;
        };
        SizeChanged += (_, _) => PlaceControls();
        Refresh();
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    private static Workspace Data => AppServices.Workspace;

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private bool _isKeyed;

    private sealed record ViewState(List<string> Open, string? Tag, bool LeaveOut, string View, int? Day, string? Part, bool Whole = false);

    public string SaveViewState() => ViewStates.Write(new ViewState([.. Table.Opened], _tag, _leaveOut, _view, Calendar.Chosen, Flow.Chosen, CountChoice.IsWhole));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is { Open: { } open, View: { } view } saved)
        {
            Table.Opened.UnionWith(open);
            (_tag, _leaveOut, _view, _day, _part) = (saved.Tag, saved.LeaveOut, view, saved.Day, saved.Part);
            CountChoice.IsWhole = saved.Whole;
        }
        Refresh();
    }

    private void OnTag(object sender, RoutedEventArgs e)
    {
        (_tag, _part) = (SharedTag.IsChecked == true ? Tags.Shared : PrivateTag.IsChecked == true ? Tags.Private : null, null);
        Refresh();
    }

    private void OnCount(object? sender, EventArgs e)
    {
        _part = Flow.Chosen;
        Refresh();
    }

    private void OnOwes(object sender, RoutedEventArgs e) => App.MainWindow.Go("owes");

    private void ShowOwes()
    {
        var owed = Owed.For(Data);
        OwesCard.Visibility = Ui.Show(owed is not null);
        if (owed is null)
            return;
        OwesSays.Text = OwesText.Says(owed);
        OwesNote.Text = $"today, from {EventText.LongDate(owed.Start.From)} · not part of this {Unit}'s figures";
        OwesOpen.Text = $"Open {OwesText.Page} ›";
        AutomationProperties.SetName(OwesCard, $"{OwesSays.Text}, {OwesNote.Text}. Open {OwesText.Page}");
    }

    private static string Unit => AppServices.IsYear ? "year" : "month";

    private void OnRatios(object sender, RoutedEventArgs e) => App.MainWindow.Go(SettingsPage.Sharing);

    private void PlaceControls()
    {
        Controls.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        // Next to the title only if that still has room for itself.
        var isUnder = ActualWidth > 0 && ActualWidth - 48 < Controls.DesiredSize.Width + 260;
        Grid.SetRow(Controls, isUnder ? 1 : 0);
        Grid.SetColumn(Controls, isUnder ? 0 : 1);
        Grid.SetColumnSpan(Controls, isUnder ? 2 : 1);
        Controls.HorizontalAlignment = isUnder ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        Controls.Margin = new Thickness(0, isUnder ? 10 : 0, 0, 0);
    }

    private void OnLeaveOut(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing)
            return;
        _leaveOut = LeaveOut.IsOn;
        _part = Flow.Chosen;
        Refresh();
    }

    // Remembered for the next time, also in another month.
    private void ShowAs(string view)
    {
        _view = view;
        Data.SetLocal("summaryView", view);
        ShowView();
    }

    private void ShowView()
    {
        // A calendar is of one month. It is back with the next one.
        var view = AppServices.IsYear && _view == "calendar" ? "table" : _view;
        foreach (var choice in Views.Children.OfType<RadioButton>())
        {
            choice.IsChecked = (string)choice.Tag == view;
            choice.Visibility = Ui.Show(!AppServices.IsYear || (string)choice.Tag != "calendar");
        }
        // A month without data has nothing to show in any view.
        if (_summary is null)
            return;
        var title = Choices.FirstOrDefault(c => c.Id == view, Choices[0]).Title;
        ViewTitle.Text = !Data.Sharing.HasRatio || _tag == Tags.Private ? title : $"{title}, {(_summary.IsMine ? "your share" : "whole cost")}";
        Calendar.Visibility = Ui.Show(view == "calendar");
        Flow.Visibility = Ui.Show(view == "flow");
        TableView.Visibility = Ui.Show(view is not ("calendar" or "flow"));
        if (view == "calendar")
            Calendar.Show(MonthCalendar.For(Data, _summary!), _day is { } day ? Math.Min(day, DateTime.DaysInMonth(_summary!.Month.Year, _summary.Month.Month)) : null, _isKeyed);
        else if (view == "flow")
            Flow.Show(_summary!, _part ?? Flow.Chosen);
        else
            ShowLines();
        (_day, _part) = (null, null);
    }

    private void ShowChoices(MonthSummary s)
    {
        _isRefreshing = true;
        TagChoice.Visibility = Ui.Show(Data.SharesCosts);
        (AllTags.IsChecked, SharedTag.IsChecked, PrivateTag.IsChecked) = (_tag is null, _tag == Tags.Shared, _tag == Tags.Private);
        var hasEvents = s.EventIds.Count > 0;
        (LeaveOut.IsOn, LeaveOut.IsEnabled) = (_leaveOut && hasEvents, hasEvents);
        Count.Show(_tag);
        Showing.Visibility = Ui.Show(Data.Sharing.HasRatio);
        ShowingText.Text = SharingText.Showing(_tag, s.IsMine, s.SpendingByCategory.Parts.Select(p => p.KindId).OfType<string>().ToHashSet(),
            new DateOnly(s.Month.Year, s.Month.Month, 1), StatementCoverage.LastDay(s.Covers[^1]), s.Added.Count(r => _tag is null || r.Tag == _tag));
        PlaceControls();
        ToolTipService.SetToolTip(LeaveOutHolder, !hasEvents ? $"No event payments this {Unit}."
            : _leaveOut ? $"Show the payments of {EventNames(s)} again." : $"Leave out {EventNames(s)}{(s.AllEvents.Total == 0 ? "" : $" ({Money.Spent(s.AllEvents.Total)} this {Unit})")} to see an ordinary {Unit}.");
        _isRefreshing = false;
    }

    private static string EventNames(MonthSummary s) => s.EventIds is [var only] ? Data.Events.Find(only)!.Name : $"{s.EventIds.Count} events";

    private void OnMonthChanged(object? sender, EventArgs e)
    {
        Table.Opened.Clear();
        Refresh();
    }

    public YearMonth ShownMonth { get; private set; }

    private void Refresh()
    {
        var month = ShownMonth = AppServices.Month;
        var months = Data.Months;
        // The month can have changed from the calendar, with the keyboard.
        Months.IsAnyMonth = false;
        var isYear = AppServices.IsYear;
        var ofYear = months.Where(m => m.Year == month.Year).Order().ToList();
        // As far back as History goes in the trial. A single month is always free.
        var isLocked = isYear && ofYear.Count > 0 && !TrialAllowance.MayShowHistory(ofYear[0], months[0], StoreLicense.IsPurchased);
        var hasData = !isLocked && (isYear ? ofYear.Count > 0 : months.Contains(month));
        Empty.Visibility = Ui.Show(!hasData);
        Body.Visibility = Subtitle.Visibility = ExportButton.Visibility = Ui.Show(hasData);
        // It is shown again below, for a month that has something to say there.
        Foot.Visibility = Visibility.Collapsed;
        ImportButton.Visibility = Ui.Show(!isLocked);
        if (isLocked)
        {
            _summary = null;
            EmptyTitle.Text = $"All of {month.Year} is part of the full version";
            EmptyText.Text = "The trial shows any single month, and years that go back 12 months at most.";
            (OtherMonthButton.Visibility, OtherMonthButton.Tag, OtherMonthButton.Content) = (Visibility.Visible, null, $"Buy – {StoreLicense.Price}");
            return;
        }
        if (!hasData)
        {
            EmptyTitle.Text = $"No numbers for {Months.ShownLabel} yet";
            EmptyText.Text = $"Import this {Unit}'s bank statements to see it.";
            // The month before if there is one, else the nearest there is.
            var other = months.Where(m => m.CompareTo(month) < 0).Cast<YearMonth?>().FirstOrDefault() ?? months.Cast<YearMonth?>().LastOrDefault();
            OtherMonthButton.Visibility = Ui.Show(other is not null);
            OtherMonthButton.Tag = other;
            OtherMonthButton.Content = $"Go to {(isYear ? $"{other?.Year}" : other?.Label)}";
            return;
        }

        // Someone who budgets alone has no tags to choose from, whatever was chosen before.
        if (!Data.SharesCosts)
            _tag = null;
        var mine = CountChoice.IsMine;
        var s = _summary = Of(mine);
        var p = Before(s, mine);
        var previous = !isYear ? month.Add(-1).Name : s.Covers.Count == 12 ? $"{month.Year - 1}" : $"the same months of {month.Year - 1}";
        // With Private only there is nothing to divide, and no column that says so.
        var (hasRatio, sharesCosts, showsMine, showsAdded) = (Data.Sharing.HasRatio && _tag != Tags.Private, Data.SharesCosts && _tag is null, mine && _tag != Tags.Private, Data.Sharing.HasRatio && !mine && _tag == Tags.Shared && s.Added.Any(r => r.Tag == Tags.Shared));
        _columns = new(sharesCosts, showsMine, showsAdded,
            showsAdded ? $"{SharingText.Partner} paid" : !hasRatio || !showsMine ? "Shared" : sharesCosts ? "Shared, whole cost" : "Whole cost",
            !hasRatio ? "Spent" : !showsMine ? "Whole cost" : sharesCosts ? "Yours" : "Your share");
        ShowChoices(s);
        // With a tag the spending is only that part. The rest of the cards have no tag, and stay.
        var spending = _tag is null ? s.Spending : -s.SpendingByCategory.Total;
        var isWithout = _leaveOut && s.EventIds.Count > 0;
        // As Transactions counts them, where a transfer is one line.
        var moved = Data.Rows.Where(r => r.IsTransfer && s.Covers.Contains(r.Month)).ToList();
        var (transactions, transfers) = (s.Transactions - moved.Count, TransferSides.Once(moved).Count);
        Subtitle.Text = $"{(isYear ? YearMonth.Listed(s.Covers) : month.Label)} · " + (s.Added.Count == 0 ? Ui.Transactions(transactions, transfers)
            : (transfers == 0 ? Ui.Transactions(transactions) : $"{Ui.Transactions(transactions)}, {Ui.Transfers(transfers)}") + $" and {(s.Added.Count == 1 ? "1 payment" : $"{s.Added.Count:N0} payments")} {SharingText.Partner} made");
        var (badge, detail) = Counted(s, spending);
        // Investing and what is left over are about what is the user's, also while the page shows whole costs.
        var own = s.IsMine || !Data.Sharing.HasRatio ? s : Of(mine: true);
        // What the user typed in counts here as in the card about investing, but it never came into the accounts, so not in Net.
        var outside = InvestingProgress.OutsideIn(Data, s);
        var invested = s.Invested + outside;
        string[] ofInvested = [invested < 0 ? "More taken out than put in" : s.Income > 0 ? $"{invested / s.Income:P1} of income" : "", outside > 0 ? $"{Money.Base(outside)} outside your bank accounts" : ""];
        // With whole costs what went out isn't set against the income in words.
        var isOwn = !Data.Sharing.HasRatio || (mine && _tag is null);
        var opensSpending = Behind(s, CategoryTree.Spending, _tag is null ? "Spending" : $"{_tag} spending");
        // Of whole costs a part is the partner's, so nothing would be left over of them.
        var netBadge = isOwn ? "" : "Your share";
        // How it comes about, where the other cards show something else than what it is made of.
        var netSum = isOwn && _tag is null && outside == 0 ? "" : SumOf(own);
        Kpi[] kpis =
        [
            new Kpi("Income", s.Income, p?.Income, previous) { Open = Behind(s, CategoryTree.Income, "Income") },
            isWithout ? new Kpi(_tag is null ? "Spending" : $"{_tag} spending", Money.Signed(spending, s.Currency), spending > 0, $"Without {EventNames(s)}") { Badge = badge, IsYours = mine, Detail = detail, Open = opensSpending }
                : new Kpi(_tag is null ? "Spending" : $"{_tag} spending", spending, _tag is null ? p?.Spending : -p?.SpendingByCategory.Total, previous, isOutflow: true) { Events = KpiEvent.For(s), Badge = badge, IsYours = mine, Detail = detail, Open = opensSpending },
            new Kpi("Invested", Money.Base(invested), invested > 0, string.Join(" · ", ofInvested.Where(t => t != "")), isMarked: true)
                { Open = Behind(s, CategoryTree.Investments, "Invested", outside > 0 ? $"The {Money.Base(outside)} outside your bank accounts isn't listed, as it is in no statement." : "") },
            Data.Sharing.HasRatio && _tag is not null ? new Kpi("Net (excl. transfers)", "–", false, "Shown with All, as it is about all of your money")
                : own.Net >= 0 ? new Kpi("Net (excl. transfers)", Money.Base(own.Net), own.Net > 0, "Left over after spending and investing") { Detail = netSum, Badge = netBadge, IsYours = netBadge != "" }
                : new Kpi("Net (excl. transfers)", Money.Base(own.Net), false,
                    $"{Money.Base(-own.Net)} more out than in." + (own.Invested > 0 ? $" That includes {Money.Base(own.Invested)} you invested{(outside > 0 ? " from your bank accounts" : "")}." : ""), isCaution: true) { Detail = netSum, Badge = netBadge, IsYours = netBadge != "" },
        ];
        Kpis.Children.Clear();
        foreach (var kpi in kpis)
        {
            var card = Card(kpi);
            Grid.SetColumn(card, Kpis.Children.Count);
            Kpis.Children.Add(card);
        }
        ShowOwes();
        ShowInvesting(own);
        ShowSplit(s.SpendingByCategory);
        // What is fine needs no line; what isn't is worth reading.
        var checks = SanityChecks(s).Where(c => c.IsBad == Visibility.Visible).ToList();
        Checks.ItemsSource = checks;
        ChecksPart.Visibility = Ui.Show(checks.Count > 0);
        if (isYear)
        {
            // What is said is about one month.
            Sentences.Visibility = Visibility.Collapsed;
            ShowInOut(MonthsInOut.ForYear(s), s, isOwn);
        }
        else
        {
            var said = MonthSentences.For(Data, month, _tag, _leaveOut, mine);
            Sentences.Show(said, month);
            ShowInOut(MonthsInOut.For(Data, month, _tag, _leaveOut, mine, said), s, isOwn);
        }
        ShowView();

        ConvertedNote.Visibility = Ui.Show(s.Converted.Count > 0);
        ConvertedNote.Text = $"Of these totals, {Ui.Transactions(s.Converted.Count)} {(s.Converted.Count == 1 ? "is" : "are")} converted to {s.Currency}{ConvertedAt(s.Converted)}.";

        Foot.Visibility = Ui.Show(s.Uncategorized.Count > 0);
        NotIncludedText.Text = $"Not included: {s.Uncategorized.Count:N0} Uncategorized {(s.Uncategorized.Count == 1 ? "row" : "rows")}, {Money.Base(s.UncategorizedAmount)} ·";
        ReviewLink.Content = s.Uncategorized.Count == 1 ? "Review it" : "Review them";
    }

    /// <summary>"€3,180.00 − €1,436.10 − €380.00", with each sign on the line of its amount.</summary>
    private static string SumOf(MonthSummary s) => Money.Base(s.Income)
        + string.Concat(new[] { s.Spending, s.Investments }.Where(a => a != 0).Select(a => $" {(a < 0 ? "−" : "+")}\u00A0{Money.Base(Math.Abs(a))}"));

    private MonthSummary Of(bool mine) => AppServices.IsYear ? MonthSummary.ForYear(Data, AppServices.Month.Year, _tag, _leaveOut, mine)! : MonthSummary.For(Data, AppServices.Month, _tag, _leaveOut, mine);

    /// <summary>What a month or a year is compared with: the one before, and of a year only the months that this one has. Null unless all of that is known.</summary>
    private MonthSummary? Before(MonthSummary s, bool mine)
    {
        if (!s.IsYear)
            return Data.Months.Contains(s.Month.Add(-1)) ? MonthSummary.For(Data, s.Month.Add(-1), _tag, _leaveOut, mine) : null;
        var months = s.Covers.Select(m => m.Add(-12)).ToList();
        return months.All(Data.Months.Contains) && TrialAllowance.MayShowHistory(months[0], Data.Months[0], StoreLicense.IsPurchased)
            ? MonthSummary.ForYear(Data, s.Month.Year - 1, _tag, _leaveOut, mine, months.Select(m => m.Month).ToList()) : null;
    }

    private static string ConvertedAt(IReadOnlyList<LedgerRow> rows) => (rows.Any(r => r.Converted!.Published is null), rows.Any(r => r.Converted!.Published is not null)) switch
    {
        (true, false) => " at the bank's own rate",
        (false, _) => " at the European Central Bank's rate of the day",
        _ => ", at the bank's own rate or the European Central Bank's of the day",
    };

    /// <summary>The badge of the spending card, and what the figure is made of.</summary>
    private (string Badge, string Detail) Counted(MonthSummary s, decimal spending)
    {
        if (!Data.Sharing.HasRatio)
            return ("", "");
        if (_tag == Tags.Private)
            return (Tags.Private, "");
        var line = s.SpendingByCategory;
        if (!s.IsMine)
        {
            var mine = Of(mine: true);
            return ("Whole cost", $"Your share alone is {Money.Spent(mine.SpendingByCategory.Total)}");
        }
        return ("Your share", _tag is not null ? $"Of {Money.Spent(line.WholeShared)} whole cost"
            : $"Private {Money.Spent(line.Private)} + your share {Money.Spent(line.Shared)}" + (line.Untagged == 0 ? "" : $" + not tagged {Money.Spent(line.Untagged)}"));
    }

    /// <param name="isOwn">Whether every amount is the user's own, so that what went out can be set against the income.</param>
    private void ShowInOut(MonthsInOut months, MonthSummary s, bool isOwn)
    {
        const double tall = 118;
        // A bar has no part below zero, such as when more was taken out of investments than put in.
        static decimal Part(decimal amount) => Math.Max(0, amount);
        var most = months.Months.Max(m => Math.Max(Part(m.Income), Part(m.Spent) + Part(m.Invested)));
        double Height(decimal amount) => most == 0 ? 0 : (double)(Part(amount) / most) * tall;
        // A year has no amounts above its months.
        InOutNote.Text = s.IsYear || months.Months.All(m => Part(m.Invested) == 0) ? "" : $"Above each month: {(_tag is null ? "spent" : $"{_tag} spending")} and invested together";
        InOutMonths.Children.Clear();
        InOutMonths.ColumnDefinitions.Clear();
        foreach (var m in months.Months)
        {
            var isShown = !s.IsYear && m.Month == s.Month;
            // A year has no room for twelve amounts. They are in the tooltips.
            var amount = Ui.Text(s.IsYear ? "" : m.HasData ? Money.Whole(Part(m.Spent) + Part(m.Invested)) : "–", "MutedCaptionStyle");
            var name = Ui.Text(m.Month.Name[..3], isShown ? "BodyStrongTextBlockStyle" : "MutedCaptionStyle");
            (amount.FontSize, name.FontSize) = (11, 11);
            (amount.HorizontalAlignment, name.HorizontalAlignment) = (HorizontalAlignment.Center, HorizontalAlignment.Center);
            var bars = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom, Width = s.IsYear ? 20 : 44,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Rectangle { Style = Ui.Style("IncomeBarStyle"), Height = Height(m.Invested) },
                    new Microsoft.UI.Xaml.Shapes.Rectangle { Style = Ui.Style("SpendBarStyle"), Height = Height(m.Spent) },
                },
            };
            var plot = new Grid { Height = tall + 2, Width = s.IsYear ? 28 : 60, Children = { bars } };
            if (m.HasData)
                plot.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"], Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, Height(m.Income)) });
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2, Children = { amount, plot, name } };
            if (m.HasData)
                ToolTipService.SetToolTip(column, $"{m.Month.Label}: {Money.Base(m.Spent)} spent, {Money.Base(m.Invested)} invested, {Money.Base(m.Income)} income");
            Grid.SetColumn(column, InOutMonths.ColumnDefinitions.Count);
            InOutMonths.ColumnDefinitions.Add(new ColumnDefinition());
            InOutMonths.Children.Add(column);
        }
        (SpentText.Text, InvestedText.Text, IncomeText.Text) = ($"{(_tag is null ? "Spent" : $"{_tag} spending")} {Money.Base(s.SpendingByCategory.Total)}", $"Invested {Money.Base(s.Invested)}", $"Income {Money.Base(s.Income)}");
        var balance = !isOwn || _tag is not null ? "" : s.Net < 0 ? $"{Money.Base(-s.Net)} more out than in." : s.Net > 0 ? $"{Money.Base(s.Net)} left over." : "As much out as in.";
        var change = months.Change is not { } c ? "" : $"Biggest change since {months.Months[^2].Month.Name}: {c.Name}, {Money.Base(Math.Abs(c.By))} {(c.By > 0 ? "more" : "less")}{(months.ComparesWhole ? " at whole cost, as your share changed" : "")}.";
        InOutText.Text = balance + change == "" ? "" : $"{s.Name}: {string.Join(" ", new[] { balance, change }.Where(t => t != ""))}";
        InOutText.Visibility = Ui.Show(InOutText.Text != "");
        AutomationProperties.SetName(InOutMonths, "Money in and out per month: " + string.Join("; ", months.Months.Select(m => $"{m.Month.Name} {(m.HasData ? $"{Money.Base(m.Spent)} spent, {Money.Base(m.Invested)} invested, {Money.Base(m.Income)} income" : "no data")}")));
    }

    private void ShowInvesting(MonthSummary s)
    {
        var progress = InvestingProgress.For(Data, s);
        InvestingSince.Text = $"{Money.Base(progress.Total)} {(s.IsYear ? $"in {s.Label}" : $"since {progress.Months[0].Month.Name}")}";
        GoalPanel.Visibility = Ui.Show(progress.Set is not null);
        GoalBar.Visibility = GoalPercent.Visibility = GoalHint.Visibility = Ui.Show(progress.Goal is not null);
        GoalText.Text = progress.Set is not { } set ? "" : $"Goal: {InvestingGoals.Text(set)}" + (set.Percent is null ? progress.Goal is null ? $". {InvestingGoals.NotCounted}" : s.IsYear ? $", {Money.Base(progress.Goal.Value)}" : "" : progress.Goal is { } goal ? $", {Money.Base(goal)}" : $". No income this {Unit}.");
        // Rounded down, so it says 100% only once it is reached.
        GoalPercent.Text = $"{Math.Floor(progress.Reached * 100)}% there";
        GoalBar.Value = (double)progress.Reached * 100;
        GoalHint.Text = progress.Missing == 0 ? $"Goal reached this {Unit}."
            : s.Net >= progress.Missing ? $"Investing {Money.Base(progress.Missing)} of what's left over would reach it."
            : $"{Money.Base(progress.Missing)} more would reach it.";

        // Made once: choosing one refreshes the page, and the keyboard's place has to stay on it.
        var goals = InvestingGoals.Choices;
        foreach (var offered in Goals.Children.Count == 0 ? goals : [])
        {
            var choice = new RadioButton { Content = offered is null ? "None" : $"{offered.Percent}%", Style = Ui.Style("SegmentStyle"), GroupName = "goal" };
            AutomationProperties.SetName(choice, offered is null ? "No investing goal" : $"Invest {InvestingGoals.Text(offered)}");
            choice.Click += (_, _) => Data.InvestingGoal = offered;
            Goals.Children.Add(choice);
        }
        if (Goals.Children.Count == goals.Count)
        {
            var own = new RadioButton { Style = Ui.Style("SegmentStyle"), GroupName = "goal" };
            own.Click += async (_, _) =>
            {
                await InvestingGoals.AskAsync();
                // Cancelled: the goal there was is the one that is chosen.
                ShowGoal(Data.InvestingGoal);
            };
            Goals.Children.Add(own);
        }
        ShowGoal(progress.Set);

        OutsideText.Text = progress.Outside > 0 ? $"{Money.Base(progress.Invested - progress.Outside)} through your bank accounts and {Money.Base(progress.Outside)} outside them, as you entered."
            : Data.InvestedOutsideAsTyped(s.Covers[^1]) is { Amount: > 0 } typed && typed.Currency != Data.BaseCurrency ? $"Only what went through your bank accounts. You entered {Money.Format(typed.Amount, typed.Currency)} a month outside them. {InvestingGoals.NotCounted}"
            : "Only what went through your bank accounts. Pension taken from your salary isn't here.";
        OutsideLink.Content = Data.InvestedOutside.Any(o => o.Amount > 0) ? "Change what you invest outside them…" : "Add what you invest outside them…";

        InvestingMonths.Children.Clear();
        InvestingMonths.ColumnDefinitions.Clear();
        var most = progress.Months.Max(m => m.Invested ?? 0);
        foreach (var (month, invested) in progress.Months)
        {
            var isShown = s.IsYear || month == s.Month;
            var amount = Ui.Text(s.IsYear ? "" : invested is { } i ? Money.Whole(i) : "–", "MutedCaptionStyle");
            var name = Ui.Text(s.IsYear ? month.Name[..1] : month.Name[..3], isShown && !s.IsYear ? "CaptionTextBlockStyle" : "MutedCaptionStyle");
            (amount.FontSize, name.FontSize) = (11, 11);
            (amount.HorizontalAlignment, name.HorizontalAlignment) = (HorizontalAlignment.Center, HorizontalAlignment.Center);
            var column = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Spacing = 2,
                Children =
                {
                    amount,
                    new Microsoft.UI.Xaml.Shapes.Rectangle { Style = Ui.Style(isShown ? "IncomeBarStyle" : "GrowSoftBarStyle"), Height = most > 0 && invested > 0 ? Math.Max(2, (double)(invested.Value / most) * 52) : 2 },
                    name,
                },
            };
            ToolTipService.SetToolTip(column, $"{month.Label}: {(invested is { } was ? $"{Money.Base(was)} invested" : "no data")}");
            Grid.SetColumn(column, InvestingMonths.ColumnDefinitions.Count);
            InvestingMonths.ColumnDefinitions.Add(new ColumnDefinition());
            InvestingMonths.Children.Add(column);
        }
        AutomationProperties.SetName(InvestingMonths, "Invested per month: " + string.Join(", ", progress.Months.Select(m => $"{m.Month.Name} {(m.Invested is { } v ? Money.Base(v) : "no data")}")));
    }

    private void ShowGoal(InvestingGoal? goal)
    {
        var goals = InvestingGoals.Choices;
        for (var i = 0; i < goals.Count; i++)
            ((RadioButton)Goals.Children[i]).IsChecked = goals[i] == goal;
        var own = (RadioButton)Goals.Children[goals.Count];
        own.IsChecked = !goals.Contains(goal);
        own.Content = own.IsChecked == false ? "Other…" : goal!.Percent is { } percent ? $"{percent}%…" : goal.Currency == Data.BaseCurrency ? $"{Money.Whole(goal.Amount!.Value)}…" : $"{Money.Format(goal.Amount!.Value, goal.Currency!)}…";
        AutomationProperties.SetName(own, own.IsChecked == false ? "Another investing goal" : $"Invest {InvestingGoals.Text(goal!)}. Change it");
    }

    private async void OnInvestedOutside(object sender, RoutedEventArgs e) => await InvestingGoals.AskOutsideAsync();

    private void ShowSplit(SpendingLine spending)
    {
        SplitTotal.Text = $"{Money.Base(spending.Total)} in total";
        SplitLegend.Visibility = Ui.Show(_columns.SharesCosts);
        var (shared, own, untagged) = (Math.Max(0, spending.Shared), Math.Max(0, spending.Private), Math.Max(0, spending.Untagged));
        var total = shared + own + untagged;
        string Percent(decimal part) => total == 0 || part == 0 ? "" : $"{Math.Round(part / total * 100)}%";
        (SharedText.Text, SharedPercent.Text) = ($"{(_columns.ShowsMine ? "Your share of shared" : "Shared")} {Money.Spent(spending.Shared)}", Percent(shared));
        (PrivateText.Text, PrivatePercent.Text) = ($"Private {Money.Spent(spending.Private)}", Percent(own));
        (UntaggedText.Text, UntaggedPercent.Text) = ($"Not tagged {Money.Spent(spending.Untagged)}", Percent(untagged));
        UntaggedLegend.Visibility = Ui.Show(spending.Untagged != 0);
    }

    private static IEnumerable<SanityCheck> SanityChecks(MonthSummary s)
    {
        static List<string> Ids(IEnumerable<LedgerRow> rows) => rows.Select(r => r.Id).ToList();
        var year = s.IsYear ? s.Label : null;

        yield return s.LostCategory.Count == 0 ? new SanityCheck("All rows in a section", true)
            : new SanityCheck($"{Ui.Rows(s.LostCategory.Count)} in a deleted category", false, Ids(s.LostCategory), year: year);
        yield return s.OtherCurrency.Count == 0 ? new SanityCheck($"All amounts in {s.Currency}", true)
            : new SanityCheck($"{Ui.Rows(s.OtherCurrency.Count)} not in {s.Currency}, left out of the totals", false, Ids(s.OtherCurrency), ("Get exchange rates…", () => _ = RatesDialog.ShowAsync()), year);
        yield return s.OneSidedTransfers.Count == 0 ? new SanityCheck("No transfer is missing its other side", true)
            : new SanityCheck(s.OneSidedTransfers.Count == 1 ? "1 transfer without its other side" : $"{s.OneSidedTransfers.Count:N0} transfers without their other side", false, Ids(s.OneSidedTransfers), year: year);
        if (s.CardCountedTwice.Count > 0)
            yield return new SanityCheck(s.CardCountedTwice.Count == 1 ? "1 credit card repayment is in your spending, and so are payments made with a card it can be for"
                : $"{s.CardCountedTwice.Count:N0} credit card repayments are in your spending, and so are payments made with cards they can be for", false, Ids(s.CardCountedTwice), year: year);
        if (s.UntaggedSpending.Count > 0 && Data.SharesCosts)
            yield return new SanityCheck($"{Ui.Rows(s.UntaggedSpending.Count)} of spending neither Shared nor Private", false, Ids(s.UntaggedSpending), year: year);
        foreach (var d in s.AcceptedDifferences)
            yield return new SanityCheck(d is { Amount: 0, HasUnreadRows: true } ? $"{d.FileName} was imported without rows of {d.Account} that could not be read"
                : d.IsUnclear ? $"{d.FileName} was imported without some balances of {d.Account}"
                : d.Amount == 0 ? $"{d.FileName} was imported with gaps in the running balance of {d.Account}"
                : $"{d.FileName} was imported with a {Money.Format(d.Amount, d.Currency)} difference in {d.Account}", false);
    }

    private void ShowLines() => Table.Show(_summary!.SpendingByCategory, _columns);

    // What the partner paid isn't in Transactions, as it is in no statement.
    private void Open(SpendingLine line)
    {
        if (line.Parts.Select(p => p.Row).Where(r => r.Added is null).Select(r => r.Id).Distinct().ToList() is { Count: > 0 } ids)
            App.MainWindow.Go("review", new ReviewRequest(ids, line.Id == "" ? line.Name : "Summary", IsAnyMonth: _summary!.IsYear, Period: _summary.IsYear ? _summary.Label : null, Filter: new RowFilter(line.Id == "" ? line.Parts[0].CategoryId : line.Id, line.Id == "" ? line.Parts[0].Tag : _tag),
                Note: string.Join(" ", NotesOn(line.Parts, _summary!.Currency))));
        else
            App.MainWindow.Go("owes");
    }

    private void OnReviewUncategorized(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("review", new ReviewRequest(_summary!.Uncategorized.Select(r => r.Id).ToList(), "Uncategorized", IsAnyMonth: _summary.IsYear, Period: _summary.IsYear ? _summary.Label : null));

    private FrameworkElement Card(Kpi kpi)
    {
        var template = (DataTemplate)Resources["KpiTemplate"];
        if (kpi.Open is null)
        {
            var content = new ContentControl
            {
                Content = kpi, ContentTemplate = template, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            return new Border { Style = Ui.Style("CardStyle"), Child = content };
        }
        var card = new Button { Style = Ui.Style("CardButtonStyle"), Content = kpi, ContentTemplate = template };
        card.Click += (_, _) => kpi.Open();
        ToolTipService.SetToolTip(card, "Show these transactions");
        AutomationProperties.SetName(card, $"{kpi.Label}, {kpi.Value}. Show these transactions");
        return card;
    }

    /// <summary>Opens the rows a card's figure is made of, or null where there are none.</summary>
    private Action? Behind(MonthSummary s, string section, string label, string note = "")
    {
        var parts = s.Behind(section);
        // What the partner paid isn't in the list, as it is in no statement.
        var ids = parts.Where(p => p.Row.Added is null).Select(p => p.Row.Id).Distinct().ToList();
        if (ids.Count == 0)
            return null;
        var notes = NotesOn(parts, s.Currency);
        if (parts.GroupBy(p => p.Row.Id).Any(g => g.First().Row is { IsSplit: true } row && row.Split.Count > g.Count()))
            notes.Add("A split payment is listed in full, also when only a part of it counts.");
        if (note != "")
            notes.Add(note);
        var request = new ReviewRequest(ids, label + (s.IsWithoutEvents && s.EventIds.Count > 0 ? ", without events" : ""), IsAnyMonth: s.IsYear, Period: s.IsYear ? s.Label : null, Note: string.Join(" ", notes));
        return () => App.MainWindow.Go("review", request);
    }

    // Why the rows can add up to something else than the figure they are behind.
    private static List<string> NotesOn(IReadOnlyList<LedgerPart> parts, string currency)
    {
        List<string> notes = [];
        if (parts.Any(p => p.Whole != p.Amount))
            notes.Add("These are the whole payments, not only your share of them.");
        if (parts.Any(p => p.Converted is not null))
            notes.Add($"Payments in other currencies are listed as the bank has them, and count in {currency}.");
        if (parts.Any(p => p.Row.Added is not null))
            notes.Add($"What {SharingText.Partner} paid isn't listed, as it is in no statement.");
        return notes;
    }

    private async void OnExport(object sender, RoutedEventArgs e) => await ExportDialog.RunAsync(AppServices.Month, AppServices.IsYear);

    private void OnImport(object sender, RoutedEventArgs e) => App.MainWindow.Go("import");

    private async void OnOtherMonth(object sender, RoutedEventArgs e)
    {
        if (OtherMonthButton.Tag is not YearMonth other)
        {
            if (await ExportDialog.BuyAsync())
                Refresh();
            return;
        }
        AppServices.Month = other;
        App.MainWindow.Go("summary");
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step == "open" && _summary is { SpendingByCategory.Children: [var first, ..] })
        {
            Table.Opened.Add(first.Id);
            Table.Opened.Add(first.Children[0].Id);
            ShowLines();
        }
        else if (Choices.Any(c => c.Id == step))
            ShowAs(step);
        else if (step.StartsWith("tag ", StringComparison.Ordinal))
        {
            _tag = step[4..];
            Refresh();
        }
        else if (step == "year")
        {
            AppServices.IsYear = true;
            Refresh();
        }
        else if (step is "whole" or "mine")
            Count.Choose(step == "whole");
        else if (step == "leaveout")
            LeaveOut.IsOn = true;
        else if (step.StartsWith("day ", StringComparison.Ordinal))
            Calendar.DebugChoose(int.Parse(step[4..]));
        else if (step.StartsWith("part ", StringComparison.Ordinal))
            Flow.DebugChoose(step[5..]);
        else if (step == "list")
            Flow.DebugList();
        else if (step.StartsWith("hide ", StringComparison.Ordinal))
            Sentences.DebugHide(int.Parse(step[5..]));
        else if (step.StartsWith("to ", StringComparison.Ordinal))
            Body.ChangeView(null, double.Parse(step[3..]), null, true);
        else if (step.StartsWith("goal ", StringComparison.Ordinal))
        {
            Data.InvestingGoal = InvestingGoal.Parse(step[5..]);
        }
        else if (step.StartsWith("outside ", StringComparison.Ordinal))
            Data.SetInvestedOutside(decimal.Parse(step[8..], System.Globalization.CultureInfo.InvariantCulture), null);
        else if (step == "rates")
            _ = RatesDialog.ShowAsync();
        else if (step == "getrates")
            Data.UseRates(await RatesDialog.DownloadAsync(default));
        else if (step.StartsWith("rates ", StringComparison.Ordinal))
            Data.UseRates(EcbRates.Read(step[6..]));
        else if (step == "askgoal")
            _ = InvestingGoals.AskAsync();
        else if (step == "askoutside")
            _ = InvestingGoals.AskOutsideAsync();
        else if (step == "bottom")
        {
            Body.ChangeView(null, 10000, null, true);
        }
        else if (step == "exportshared")
            _ = ExportDialog.RunAsync(AppServices.Month, AppServices.IsYear, isShared: true);
        else if (step.StartsWith("writeshared ", StringComparison.Ordinal))
            _ = ExportDialog.WriteSharedAsync(FinanceTracker.Excel.SharedExport.For(Data, new(2026, 1, 1), new(2026, 12, 31)), step[12..]);
        else if (step.StartsWith("write ", StringComparison.Ordinal))
            FinanceTracker.Excel.MonthExport.Write(step[6..], Data.RowsAs(CountChoice.IsMine), Data.Tree, AppServices.IsYear ? Period.OfYear(AppServices.Month.Year) : Period.Of(AppServices.Month), Data.Events, Data.Sharing, CountChoice.IsMine, Data.BaseCurrency);
        else if (step == "export")
        {
            _ = ExportDialog.RunAsync(AppServices.Month, AppServices.IsYear);
        }
        else if (step.StartsWith("free ", StringComparison.Ordinal))
        {
            Data.RecordFirstExport(YearMonth.Parse(step[5..]));
        }
    }
#endif
}
