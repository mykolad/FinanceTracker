using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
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
        return [.. shown.Select(e => Of(e.EventId, e.Amount, month.Month)), .. events.Count <= MostShown ? [] : new[] { new KpiEvent($"+{events.Count - MostShown} more", string.Join("\n", events.Skip(MostShown).Select(e => Words(e.EventId, e.Amount))), null) }];
    }

    private static string Words(string eventId, decimal amount)
    {
        var name = AppServices.Workspace.Events.Find(eventId)!.Name;
        return amount < 0 ? $"{Money.Spent(amount)} back for {name}" : $"{Money.Base(amount)} for {name}";
    }

    private static KpiEvent Of(string eventId, decimal amount, YearMonth month)
    {
        var summary = EventSummary.For(AppServices.Workspace, eventId)!;
        var tip = amount < 0 ? $"{Money.Base(-amount)} came back for {summary.Event.Name}, which lowers {month.Name}'s spending." : $"{Money.Base(amount)} of {month.Name}'s spending was for {summary.Event.Name}.";
        var others = summary.Months.Where(m => m.Month != month && m.Total != 0).ToList();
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
public sealed class SanityCheck(string text, bool isGood, IReadOnlyList<string>? rowIds = null, (string Text, Action Do)? action = null)
{
    public string Text => text;
    public Visibility IsGood => Ui.Show(isGood);
    public Visibility IsBad => Ui.Show(!isGood);
    public Visibility HasLink => Ui.Show(rowIds is { Count: > 0 });
    public string LinkText => rowIds?.Count == 1 ? "Show row" : "Show rows";
    public void Open() => App.MainWindow.Go("review", new ReviewRequest(rowIds!, text));

    /// <summary>Something that settles it, under the text.</summary>
    public Visibility HasAction => Ui.Show(action is not null);
    public string ActionText => action?.Text ?? "";
    public void Act() => action!.Value.Do();
}

/// <summary>A category, a subcategory or a transaction in the spending table.</summary>
public sealed class SummaryLine
{
    private readonly Action _click;

    internal SummaryLine(SpendingLine line, int level, bool isOpen, decimal widest, decimal all, Action click)
    {
        _click = click;
        Name = line.Name;
        Indent = new Thickness(level * 20, 0, 0, 0);
        Icon = CategoryIcons.Of(AppServices.Workspace.Tree, line.Id);
        Arrow = isOpen ? "" : "";
        NameStyle = Ui.Style(level == 0 ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
        TotalStyle = Ui.Style(line.Total < 0 ? level == 0 ? "IncomingAmountStyle" : "RefundFigureStyle" : level == 0 ? "AmountStyle" : "FigureStyle");
        BarHeight = level == 0 ? 14 : 8;
        Shared = ShowsAdded ? Or(-line.Parts.Where(p => p.Row.Added is not null).Sum(p => p.Whole)) : line is { Shared: 0, WholeShared: 0 } ? "–" : SharedAs(line.WholeShared, line.Shared);
        Private = line.Private == 0 ? "–" : Money.Spent(line.Private);
        SharedStyle = Ui.Style(line.Shared < 0 ? "RefundFigureStyle" : "MutedFigureStyle");
        PrivateStyle = Ui.Style(line.Private < 0 ? "RefundFigureStyle" : "MutedFigureStyle");
        Total = Money.Spent(line.Total);
        if (level == 0 && line.Total > 0)
            Percent = line.Total / all < 0.005m ? "<1%" : $"{Math.Round(line.Total / all * 100, MidpointRounding.AwayFromZero)}%";
        if (line.Total < 0)
            (Note, NoteStyle) = ("More refunded than spent", Ui.Style("RefundFigureStyle"));
        else if (level > 0 && line.Refunded > 0)
            NameNote = $"includes {Money.Base(line.Refunded)} refunded";
        // A category that came out ahead on refunds has no bar to draw.
        static double Positive(decimal amount) => (double)Math.Max(0, amount);
        // One bar of its own when spending isn't split into Shared and Private.
        var (shared, own, untagged) = SharesCosts ? (Positive(line.Shared), Positive(line.Private), Positive(line.Untagged)) : (Positive(line.Total), 0, 0);
        if (line.Total < 0)
            (shared, own, untagged) = (0, 0, 0);
        FirstBarStyle = Ui.Style(SharesCosts ? "SharedBarStyle" : "SpendBarStyle");
        SharedWidth = Star(shared);
        PrivateWidth = Star(own);
        UntaggedWidth = Star(untagged);
        RestWidth = Star(Math.Max(0, (double)widest - shared - own - untagged));
        Spoken = $"{line.Name}, {Total}{(Percent == "" ? "" : $", {Percent} of the spending shown")}{(NameNote == "" ? "" : ", " + NameNote)}, {(isOpen ? "expanded" : "collapsed")}";
        HasBar = HasArrow = Visibility.Visible;
    }

    internal SummaryLine(LedgerPart part, Action click)
    {
        _click = click;
        Name = part.Row.Tx.Description;
        Date = Ui.ShortDate(part.Row.Tx.Date);
        if (part.Row.Added is not null)
            NameNote = $"{SharingText.Partner} paid · added by you";
        else if (part.Converted is not null)
            NameNote = $"{EventText.Amount(part.Original, part.Row.Tx.Currency)}, converted";
        HasDate = Visibility.Visible;
        var amount = Money.Spent(-part.Amount);
        if (part.Amount > 0)
            SharedStyle = PrivateStyle = Ui.Style("RefundFigureStyle");
        Shared = ShowsAdded ? part.Row.Added is null ? "" : amount : part.Tag == Tags.Shared ? SharedAs(-part.Whole, -part.Amount) : "";
        Private = part.Tag == Tags.Private ? amount : "";
        Total = amount;
        NameSpan = 2;
        TotalStyle = Ui.Style(part.Amount > 0 ? "RefundFigureStyle" : "MutedFigureStyle");
        Spoken = $"{Name}, {Date}, {(part.Amount > 0 ? "refund of " : "")}{Total}{(NameNote == "" ? "" : ", " + NameNote)}";
    }

    internal SummaryLine(string text, Action click)
    {
        _click = click;
        Name = text;
        NameSpan = 2;
        Spoken = text;
        NameStyle = Ui.Style("MutedTextStyle");
    }

    /// <summary>Whether Shared and Private have columns. Not when only one of them is shown.</summary>
    internal static bool SharesCosts { get; set; }

    /// <summary>Shared costs count for the user's share. The whole cost is in a column of its own.</summary>
    internal static bool ShowsMine { get; set; }

    /// <summary>With the whole of shared costs alone: how much of them the partner paid.</summary>
    internal static bool ShowsAdded { get; set; }

    private static string Or(decimal amount) => amount == 0 ? "–" : Money.Spent(amount);

    private static string SharedAs(decimal whole, decimal mine) => !ShowsMine ? Money.Spent(mine) : SharesCosts ? $"{Money.Spent(whole)} → {Money.Spent(mine)}" : Money.Spent(whole);

    internal static double SharedWide => ShowsMine && SharesCosts ? 170 : ShowsMine || SharesCosts || ShowsAdded ? 100 : 0;
    internal static double PrivateWide => SharesCosts ? 100 : 0;
    public GridLength SharedColumn { get; } = new(SharedWide);
    public GridLength PrivateColumn { get; } = new(PrivateWide);
    public Visibility HasShared { get; } = Ui.Show(SharedWide > 0);
    public Visibility HasPrivate { get; } = Ui.Show(PrivateWide > 0);
    public Visibility HasGround { get; } = Ui.Show(ShowsMine);
    public Style FirstBarStyle { get; } = Ui.Style("SharedBarStyle");
    public Style SharedStyle { get; } = Ui.Style("MutedFigureStyle");
    public Style PrivateStyle { get; } = Ui.Style("MutedFigureStyle");

    /// <summary>Of all categories together, for a top one.</summary>
    public string Percent { get; } = "";

    /// <summary>About refunds: after the name, as there is a bar, or where the bar would be.</summary>
    public string NameNote { get; } = "";
    public string Note { get; } = "";
    public Style NoteStyle { get; } = Ui.Style("MutedFigureStyle");
    public Visibility HasNote => Ui.Show(Note != "");
    public string Name { get; }
    public string Date { get; } = "";
    public string Spoken { get; }
    public string Arrow { get; } = "";
    public string Icon { get; } = "";
    public Visibility HasIcon => Ui.Show(Icon != "");
    public string Shared { get; } = "";
    public string Private { get; } = "";
    public string Total { get; } = "";
    public Thickness Indent { get; } = new(40, 0, 0, 0);
    public int NameSpan { get; } = 1;
    public double BarHeight { get; } = 8;
    public Style NameStyle { get; } = Ui.Style("BodyTextBlockStyle");
    public Style TotalStyle { get; } = Ui.Style("FigureStyle");
    public GridLength SharedWidth { get; }
    public GridLength PrivateWidth { get; }
    public GridLength UntaggedWidth { get; }
    public GridLength RestWidth { get; } = new(1, GridUnitType.Star);
    public Visibility HasBar { get; } = Visibility.Collapsed;
    public Visibility HasArrow { get; } = Visibility.Collapsed;
    public Visibility HasDate { get; } = Visibility.Collapsed;
    public void Click() => _click();

    internal static GridLength Star(double value) => new(value, GridUnitType.Star);
}

public sealed partial class SummaryPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    // A subcategory's transactions are listed up to this many; the rest are one click away in Review.
    private const int TransactionsListed = 10;

    private readonly HashSet<string> _open = [];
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
        Sentences.CategoryAsked += id =>
        {
            _open.Add(id);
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
            _open.Clear();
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

    public string SaveViewState() => ViewStates.Write(new ViewState([.. _open], _tag, _leaveOut, _view, Calendar.Chosen, Flow.Chosen, CountChoice.IsWhole));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is { Open: { } open, View: { } view } saved)
        {
            _open.UnionWith(open);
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
        OwesNote.Text = $"today, from {EventText.LongDate(owed.Start.From)} · not part of this month's figures";
        OwesOpen.Text = $"Open {OwesText.Page} ›";
        AutomationProperties.SetName(OwesCard, $"{OwesSays.Text}, {OwesNote.Text}. Open {OwesText.Page}");
    }

    private void OnRatios(object sender, RoutedEventArgs e) => App.MainWindow.Go("settings", new SharingRequest());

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
        foreach (var choice in Views.Children.OfType<RadioButton>())
            choice.IsChecked = (string)choice.Tag == _view;
        // A month without data has nothing to show in any view.
        if (_summary is null)
            return;
        var title = Choices.FirstOrDefault(c => c.Id == _view, Choices[0]).Title;
        ViewTitle.Text = !Data.Sharing.HasRatio || _tag == Tags.Private ? title : $"{title}, {(_summary.IsMine ? "your share" : "whole cost")}";
        Calendar.Visibility = Ui.Show(_view == "calendar");
        Flow.Visibility = Ui.Show(_view == "flow");
        TableView.Visibility = Ui.Show(_view is not ("calendar" or "flow"));
        if (_view == "calendar")
            Calendar.Show(MonthCalendar.For(Data, _summary!), _day is { } day ? Math.Min(day, DateTime.DaysInMonth(_summary!.Month.Year, _summary.Month.Month)) : null, _isKeyed);
        else if (_view == "flow")
            Flow.Show(_summary!, _part ?? Flow.Chosen);
        else
            ShowLines();
        (_day, _part) = (null, null);
    }

    private void ShowChoices(MonthSummary s)
    {
        _isRefreshing = true;
        TagChoice.Visibility = SharedExportButton.Visibility = Ui.Show(Data.SharesCosts);
        (AllTags.IsChecked, SharedTag.IsChecked, PrivateTag.IsChecked) = (_tag is null, _tag == Tags.Shared, _tag == Tags.Private);
        var hasEvents = s.EventIds.Count > 0;
        (LeaveOut.IsOn, LeaveOut.IsEnabled) = (_leaveOut && hasEvents, hasEvents);
        Count.Show(_tag);
        Showing.Visibility = Ui.Show(Data.Sharing.HasRatio);
        ShowingText.Text = SharingText.Showing(_tag, s.IsMine, s.SpendingByCategory.Parts.Select(p => p.KindId).OfType<string>().ToHashSet(),
            new DateOnly(s.Month.Year, s.Month.Month, 1), new DateOnly(s.Month.Year, s.Month.Month, DateTime.DaysInMonth(s.Month.Year, s.Month.Month)), s.Added.Count);
        PlaceControls();
        ToolTipService.SetToolTip(LeaveOutHolder, !hasEvents ? "No event payments this month."
            : _leaveOut ? $"Show the payments of {EventNames(s)} again." : $"Leave out {EventNames(s)}{(s.AllEvents.Total == 0 ? "" : $" ({Money.Spent(s.AllEvents.Total)} this month)")} to see an ordinary month.");
        _isRefreshing = false;
    }

    private static string EventNames(MonthSummary s) => s.EventIds is [var only] ? Data.Events.Find(only)!.Name : $"{s.EventIds.Count} events";

    private void OnMonthChanged(object? sender, EventArgs e)
    {
        _open.Clear();
        Refresh();
    }

    public YearMonth ShownMonth { get; private set; }

    private void Refresh()
    {
        var month = ShownMonth = AppServices.Month;
        var months = Data.Months;
        // The month can have changed from the calendar, with the keyboard.
        Months.IsAnyMonth = false;
        var hasData = months.Contains(month);
        Empty.Visibility = Ui.Show(!hasData);
        Body.Visibility = Foot.Visibility = Subtitle.Visibility = Ui.Show(hasData);
        if (!hasData)
        {
            EmptyTitle.Text = $"No numbers for {month.Label} yet";
            // The month before if there is one, else the nearest there is.
            var other = months.Where(m => m.CompareTo(month) < 0).Cast<YearMonth?>().FirstOrDefault() ?? months.Cast<YearMonth?>().LastOrDefault();
            OtherMonthButton.Visibility = Ui.Show(other is not null);
            OtherMonthButton.Tag = other;
            OtherMonthButton.Content = $"Go to {other?.Label}";
            return;
        }

        // Someone who budgets alone has no tags to choose from, whatever was chosen before.
        if (!Data.SharesCosts)
            _tag = null;
        SummaryLine.SharesCosts = Data.SharesCosts && _tag is null;
        var mine = CountChoice.IsMine;
        // With Private only there is nothing to divide, and no column that says so.
        SummaryLine.ShowsMine = mine && _tag != Tags.Private;
        var s = _summary = MonthSummary.For(Data, month, _tag, _leaveOut, mine);
        var previousMonth = month.Add(-1);
        var p = months.Contains(previousMonth) ? MonthSummary.For(Data, previousMonth, _tag, _leaveOut, mine) : null;
        SummaryLine.ShowsAdded = Data.Sharing.HasRatio && !mine && _tag == Tags.Shared && s.Added.Count > 0;
        ShowChoices(s);
        // With a tag the spending is only that part. The rest of the cards have no tag, and stay.
        var spending = _tag is null ? s.Spending : -s.SpendingByCategory.Total;
        var isWithout = _leaveOut && s.EventIds.Count > 0;
        Subtitle.Text = $"{month.Label} · {(s.Transactions == 1 ? "1 transaction" : $"{s.Transactions:N0} transactions")}" + (s.Added.Count == 0 ? "" : $" and {(s.Added.Count == 1 ? "1 payment" : $"{s.Added.Count:N0} payments")} {SharingText.Partner} made");
        var (badge, detail) = Counted(s, spending);
        // What is left over is only the user's where every amount is.
        var isOwn = !Data.Sharing.HasRatio || (mine && _tag is null);
        var opensSpending = Behind(s, CategoryTree.Spending, _tag is null ? "Spending" : $"{_tag} spending");
        Kpi[] kpis =
        [
            new Kpi("Income", s.Income, p?.Income, previousMonth.Name) { Open = Behind(s, CategoryTree.Income, "Income") },
            isWithout ? new Kpi(_tag is null ? "Spending" : $"{_tag} spending", Money.Signed(spending, s.Currency), spending > 0, $"Without {EventNames(s)}") { Badge = badge, IsYours = mine, Detail = detail, Open = opensSpending }
                : new Kpi(_tag is null ? "Spending" : $"{_tag} spending", spending, _tag is null ? p?.Spending : -p?.SpendingByCategory.Total, previousMonth.Name, isOutflow: true) { Events = KpiEvent.For(s), Badge = badge, IsYours = mine, Detail = detail, Open = opensSpending },
            new Kpi("Invested", Money.Base(s.Invested), s.Invested > 0, s.Invested < 0 ? "More taken out than put in" : s.Income > 0 ? $"{s.Invested / s.Income:P1} of income" : "", isMarked: true) { Open = Behind(s, CategoryTree.Investments, "Invested") },
            !isOwn ? new Kpi("Net (excl. transfers)", "–", false, "Shown with All and Your share, where every amount is yours")
                : s.Net >= 0 ? new Kpi("Net (excl. transfers)", Money.Base(s.Net), s.Net > 0, "Left over after spending and investing")
                : new Kpi("Net (excl. transfers)", Money.Base(s.Net), false,
                    $"{Money.Base(-s.Net)} more out than in." + (s.Invested > 0 ? $" That includes {Money.Base(s.Invested)} you invested." : ""), isCaution: true),
        ];
        Kpis.Children.Clear();
        foreach (var kpi in kpis)
        {
            var card = Card(kpi);
            Grid.SetColumn(card, Kpis.Children.Count);
            Kpis.Children.Add(card);
        }
        // Investing is about what is the user's, also while the page shows whole costs.
        var own = s.IsMine || !Data.Sharing.HasRatio ? s : MonthSummary.For(Data, month, _tag, _leaveOut, mine: true);
        ShowOwes();
        ShowInvesting(own);
        ShowSplit(s.SpendingByCategory);
        // What is fine needs no line; what isn't is worth reading.
        var checks = SanityChecks(s).Where(c => c.IsBad == Visibility.Visible).ToList();
        Checks.ItemsSource = checks;
        ChecksPart.Visibility = Ui.Show(checks.Count > 0);
        var said = MonthSentences.For(Data, month, _tag, _leaveOut, mine);
        Sentences.Show(said, month);
        ShowInOut(MonthsInOut.For(Data, month, _tag, _leaveOut, mine, said), s, isOwn);
        ShowView();

        ConvertedNote.Visibility = Ui.Show(s.Converted.Count > 0);
        ConvertedNote.Text = $"Of these totals, {Ui.Transactions(s.Converted.Count)} {(s.Converted.Count == 1 ? "is" : "are")} converted to {s.Currency}{ConvertedAt(s.Converted)}.";

        NotIncluded.Visibility = Ui.Show(s.Uncategorized.Count > 0);
        NotIncludedText.Text = $"Not included: {s.Uncategorized.Count:N0} Uncategorized {(s.Uncategorized.Count == 1 ? "row" : "rows")}, {Money.Base(s.UncategorizedAmount)} ·";
        ReviewLink.Content = s.Uncategorized.Count == 1 ? "Review it" : "Review them";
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
            var mine = MonthSummary.For(Data, s.Month, _tag, _leaveOut, mine: true);
            return ("Whole cost", $"Your share alone is {Money.Spent(mine.SpendingByCategory.Total)}");
        }
        return ("Your share", _tag is not null ? $"Of {Money.Spent(line.WholeShared)} whole cost"
            : $"Private {Money.Spent(line.Private)} + your share {Money.Spent(line.Shared)}" + (line.Untagged == 0 ? "" : $" + not tagged {Money.Spent(line.Untagged)}"));
    }

    /// <param name="isOwn">Whether every amount is the user's own, so that what went out can be set against the income.</param>
    private void ShowInOut(MonthsInOut months, MonthSummary s, bool isOwn)
    {
        const double tall = 118;
        var now = months.Months[^1];
        // A bar has no part below zero, such as when more was taken out of investments than put in.
        static decimal Part(decimal amount) => Math.Max(0, amount);
        var most = months.Months.Max(m => Math.Max(Part(m.Income), Part(m.Spent) + Part(m.Invested)));
        double Height(decimal amount) => most == 0 ? 0 : (double)(Part(amount) / most) * tall;
        InOutMonths.Children.Clear();
        InOutMonths.ColumnDefinitions.Clear();
        foreach (var m in months.Months)
        {
            var isShown = m.Month == s.Month;
            var amount = Ui.Text(m.HasData ? Money.Whole(Part(m.Spent) + Part(m.Invested)) : "–", "MutedCaptionStyle");
            var name = Ui.Text(m.Month.Name[..3], isShown ? "BodyStrongTextBlockStyle" : "MutedCaptionStyle");
            (amount.FontSize, name.FontSize) = (11, 11);
            (amount.HorizontalAlignment, name.HorizontalAlignment) = (HorizontalAlignment.Center, HorizontalAlignment.Center);
            var bars = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom, Width = 44,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Rectangle { Style = Ui.Style("IncomeBarStyle"), Height = Height(m.Invested) },
                    new Microsoft.UI.Xaml.Shapes.Rectangle { Style = Ui.Style("SpendBarStyle"), Height = Height(m.Spent) },
                },
            };
            var plot = new Grid { Height = tall + 2, Width = 60, Children = { bars } };
            if (m.HasData)
                plot.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"], Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, Height(m.Income)) });
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2, Children = { amount, plot, name } };
            if (m.HasData)
                ToolTipService.SetToolTip(column, $"{m.Month.Label}: {Money.Base(m.Spent)} spent, {Money.Base(m.Invested)} invested, {Money.Base(m.Income)} income");
            Grid.SetColumn(column, InOutMonths.ColumnDefinitions.Count);
            InOutMonths.ColumnDefinitions.Add(new ColumnDefinition());
            InOutMonths.Children.Add(column);
        }
        (SpentText.Text, InvestedText.Text, IncomeText.Text) = ($"{(_tag is null ? "Spent" : $"{_tag} spending")} {Money.Base(now.Spent)}", $"Invested {Money.Base(now.Invested)}", $"Income {Money.Base(now.Income)}");
        var balance = !isOwn || _tag is not null || !now.HasData ? "" : s.Net < 0 ? $"{Money.Base(-s.Net)} more out than in." : s.Net > 0 ? $"{Money.Base(s.Net)} left over." : "As much out as in.";
        var change = months.Change is not { } c ? "" : $"Biggest change since {months.Months[^2].Month.Name}: {c.Name}, {Money.Base(Math.Abs(c.By))} {(c.By > 0 ? "more" : "less")}{(months.ComparesWhole ? " at whole cost, as your share changed" : "")}.";
        InOutText.Text = balance + change == "" ? "" : $"{s.Month.Name}: {string.Join(" ", new[] { balance, change }.Where(t => t != ""))}";
        InOutText.Visibility = Ui.Show(InOutText.Text != "");
        AutomationProperties.SetName(InOutMonths, "Money in and out per month: " + string.Join("; ", months.Months.Select(m => $"{m.Month.Name} {(m.HasData ? $"{Money.Base(m.Spent)} spent, {Money.Base(m.Invested)} invested, {Money.Base(m.Income)} income" : "no data")}")));
    }

    private void ShowInvesting(MonthSummary s)
    {
        var progress = InvestingProgress.For(Data, s);
        InvestingSince.Text = $"{Money.Base(progress.Total)} since {progress.Months[0].Month.Name}";
        GoalPanel.Visibility = Ui.Show(progress.Set is not null);
        GoalBar.Visibility = GoalPercent.Visibility = GoalHint.Visibility = Ui.Show(progress.Goal is not null);
        GoalText.Text = progress.Set is not { } set ? "" : $"Goal: {InvestingGoals.Text(set)}" + (set.Percent is null ? progress.Goal is null ? $". {InvestingGoals.NotCounted}" : "" : progress.Goal is { } goal ? $", {Money.Base(goal)}" : ". No income this month.");
        // Rounded down, so it says 100% only once it is reached.
        GoalPercent.Text = $"{Math.Floor(progress.Reached * 100)}% there";
        GoalBar.Value = (double)progress.Reached * 100;
        GoalHint.Text = progress.Missing == 0 ? "Goal reached this month."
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
            : Data.InvestedOutsideAsTyped(s.Month) is { Amount: > 0 } typed && typed.Currency != Data.BaseCurrency ? $"Only what went through your bank accounts. You entered {Money.Format(typed.Amount, typed.Currency)} a month outside them. {InvestingGoals.NotCounted}"
            : "Only what went through your bank accounts. Pension taken from your salary isn't here.";
        OutsideLink.Content = Data.InvestedOutside.Any(o => o.Amount > 0) ? "Change what you invest outside them…" : "Add what you invest outside them…";

        InvestingMonths.Children.Clear();
        InvestingMonths.ColumnDefinitions.Clear();
        var most = progress.Months.Max(m => m.Invested ?? 0);
        foreach (var (month, invested) in progress.Months)
        {
            var isShown = month == s.Month;
            var amount = Ui.Text(invested is { } i ? Money.Whole(i) : "–", "MutedCaptionStyle");
            var name = Ui.Text(month.Name[..3], isShown ? "CaptionTextBlockStyle" : "MutedCaptionStyle");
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
        SplitLegend.Visibility = PrivateHeadText.Visibility = Ui.Show(SummaryLine.SharesCosts);
        SharedHeadText.Visibility = Ui.Show(SummaryLine.SharedWide > 0);
        (SharedHead.Width, PrivateHead.Width) = (new GridLength(SummaryLine.SharedWide), new GridLength(SummaryLine.PrivateWide));
        var hasRatio = Data.Sharing.HasRatio && _tag != Tags.Private;
        SharedHeadText.Text = SummaryLine.ShowsAdded ? $"{SharingText.Partner} paid" : !hasRatio || !SummaryLine.ShowsMine ? "Shared" : SummaryLine.SharesCosts ? "Shared, whole cost" : "Whole cost";
        TotalHeadText.Text = !hasRatio ? "Spent" : !SummaryLine.ShowsMine ? "Whole cost" : SummaryLine.SharesCosts ? "Yours" : "Your share";
        var (shared, own, untagged) = (Math.Max(0, spending.Shared), Math.Max(0, spending.Private), Math.Max(0, spending.Untagged));
        var total = shared + own + untagged;
        string Percent(decimal part) => total == 0 || part == 0 ? "" : $"{Math.Round(part / total * 100)}%";
        (SharedText.Text, SharedPercent.Text) = ($"{(SummaryLine.ShowsMine ? "Your share of shared" : "Shared")} {Money.Spent(spending.Shared)}", Percent(shared));
        (PrivateText.Text, PrivatePercent.Text) = ($"Private {Money.Spent(spending.Private)}", Percent(own));
        (UntaggedText.Text, UntaggedPercent.Text) = ($"Not tagged {Money.Spent(spending.Untagged)}", Percent(untagged));
        UntaggedLegend.Visibility = Ui.Show(spending.Untagged != 0);
    }

    private static IEnumerable<SanityCheck> SanityChecks(MonthSummary s)
    {
        static List<string> Ids(IEnumerable<LedgerRow> rows) => rows.Select(r => r.Id).ToList();

        yield return s.LostCategory.Count == 0 ? new SanityCheck("All rows in a section", true)
            : new SanityCheck($"{Ui.Rows(s.LostCategory.Count)} in a deleted category", false, Ids(s.LostCategory));
        yield return s.OtherCurrency.Count == 0 ? new SanityCheck($"All amounts in {s.Currency}", true)
            : new SanityCheck($"{Ui.Rows(s.OtherCurrency.Count)} not in {s.Currency}, left out of the totals", false, Ids(s.OtherCurrency), ("Get exchange rates…", () => _ = RatesDialog.ShowAsync()));
        yield return s.OneSidedTransfers.Count == 0 ? new SanityCheck("No transfer is missing its other side", true)
            : new SanityCheck(s.OneSidedTransfers.Count == 1 ? "1 transfer without its other side" : $"{s.OneSidedTransfers.Count:N0} transfers without their other side", false, Ids(s.OneSidedTransfers));
        if (s.CardCountedTwice.Count > 0)
            yield return new SanityCheck(s.CardCountedTwice.Count == 1 ? "1 credit card repayment is in your spending, and so are payments made with a card it can be for"
                : $"{s.CardCountedTwice.Count:N0} credit card repayments are in your spending, and so are payments made with cards they can be for", false, Ids(s.CardCountedTwice));
        if (s.UntaggedSpending.Count > 0 && Data.SharesCosts)
            yield return new SanityCheck($"{Ui.Rows(s.UntaggedSpending.Count)} of spending neither Shared nor Private", false, Ids(s.UntaggedSpending));
        foreach (var d in s.AcceptedDifferences)
            yield return new SanityCheck(d is { Amount: 0, HasUnreadRows: true } ? $"{d.FileName} was imported without rows of {d.Account} that could not be read"
                : d.IsUnclear ? $"{d.FileName} was imported without some balances of {d.Account}"
                : d.Amount == 0 ? $"{d.FileName} was imported with gaps in the running balance of {d.Account}"
                : $"{d.FileName} was imported with a {Money.Format(d.Amount, d.Currency)} difference in {d.Account}", false);
    }

    private void ShowLines()
    {
        var lines = new List<SummaryLine>();
        var categories = _summary!.SpendingByCategory.Children;
        var widest = categories.Select(c => c.Total).DefaultIfEmpty(0).Max();
        // One that got more back than it cost is no part of it, or the others would come to more than 100%.
        var all = categories.Sum(c => Math.Max(0, c.Total));
        foreach (var category in categories)
        {
            lines.Add(Expandable(category, 0));
            if (!_open.Contains(category.Id))
                continue;
            foreach (var subcategory in category.Children)
            {
                lines.Add(Expandable(subcategory, 1));
                if (!_open.Contains(subcategory.Id))
                    continue;
                lines.AddRange(subcategory.Parts.Take(TransactionsListed).Select(p => new SummaryLine(p, () => Open([p.Row], p.Row.Tx.Description))));
                if (subcategory.Parts.Count > TransactionsListed)
                    lines.Add(new SummaryLine($"Show all {subcategory.Parts.Count:N0} rows in Transactions", () => Open(subcategory.Parts.Select(p => p.Row), subcategory.Name)));
            }
        }
        Lines.ItemsSource = lines;

        SummaryLine Expandable(SpendingLine line, int level) => new(line, level, _open.Contains(line.Id), widest, all, () =>
        {
            if (!_open.Remove(line.Id))
                _open.Add(line.Id);
            ShowLines();
        });
        // What the partner paid isn't in Review, as it is in no statement.
        static void Open(IEnumerable<LedgerRow> rows, string label)
        {
            if (rows.Where(r => r.Added is null).Select(r => r.Id).Distinct().ToList() is { Count: > 0 } ids)
                App.MainWindow.Go("review", new ReviewRequest(ids, label));
            else
                App.MainWindow.Go("owes");
        }
    }

    private void OnReviewUncategorized(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("review", new ReviewRequest(_summary!.Uncategorized.Select(r => r.Id).ToList(), "Uncategorized"));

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
    private Action? Behind(MonthSummary s, string section, string label)
    {
        var parts = s.Behind(section);
        // What the partner paid isn't in the list, as it is in no statement.
        var ids = parts.Where(p => p.Row.Added is null).Select(p => p.Row.Id).Distinct().ToList();
        if (ids.Count == 0)
            return null;
        List<string> notes = [];
        if (parts.Any(p => p.Whole != p.Amount))
            notes.Add("These are the whole payments, not only your share of them.");
        if (parts.GroupBy(p => p.Row.Id).Any(g => g.First().Row is { IsSplit: true } row && row.Split.Count > g.Count()))
            notes.Add("A split payment is listed in full, also when only a part of it counts.");
        if (parts.Any(p => p.Converted is not null))
            notes.Add($"Payments in other currencies are listed as the bank has them, and count in {s.Currency}.");
        if (parts.Any(p => p.Row.Added is not null))
            notes.Add($"What {SharingText.Partner} paid isn't listed, as it is in no statement.");
        var request = new ReviewRequest(ids, label + (s.IsWithoutEvents && s.EventIds.Count > 0 ? ", without events" : ""), Note: string.Join(" ", notes));
        return () => App.MainWindow.Go("review", request);
    }

    private async void OnExport(object sender, RoutedEventArgs e) => await ExportDialog.RunAsync(AppServices.Month);

    private async void OnExportShared(object sender, RoutedEventArgs e) => await ExportDialog.RunSharedAsync(AppServices.Month);

    private void OnImport(object sender, RoutedEventArgs e) => App.MainWindow.Go("import");

    private void OnOtherMonth(object sender, RoutedEventArgs e)
    {
        AppServices.Month = (YearMonth)OtherMonthButton.Tag;
        App.MainWindow.Go("summary");
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step == "open" && _summary is { SpendingByCategory.Children: [var first, ..] })
        {
            _open.Add(first.Id);
            _open.Add(first.Children[0].Id);
            ShowLines();
        }
        else if (Choices.Any(c => c.Id == step))
            ShowAs(step);
        else if (step.StartsWith("tag ", StringComparison.Ordinal))
        {
            _tag = step[4..];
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
            _ = ExportDialog.RunSharedAsync(AppServices.Month);
        else if (step.StartsWith("writeshared ", StringComparison.Ordinal))
            _ = ExportDialog.WriteSharedAsync(FinanceTracker.Excel.SharedExport.For(Data, new(2026, 1, 1), new(2026, 12, 31)), step[12..]);
        else if (step.StartsWith("write ", StringComparison.Ordinal))
            FinanceTracker.Excel.MonthExport.Write(step[6..], Data.RowsAs(CountChoice.IsMine), Data.Tree, AppServices.Month, Data.Events, Data.Sharing, CountChoice.IsMine, Data.BaseCurrency);
        else if (step == "export")
        {
            _ = ExportDialog.RunAsync(AppServices.Month);
        }
        else if (step.StartsWith("free ", StringComparison.Ordinal))
        {
            Data.RecordFirstExport(YearMonth.Parse(step[5..]));
        }
    }
#endif
}
