using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <param name="EventId">The event to add payments to, or null for a new one.</param>
/// <param name="RowIds">Payments to start with.</param>
internal sealed record EventEditRequest(string? EventId = null, IReadOnlyList<string>? RowIds = null);

/// <summary>A payment that can be put in the event.</summary>
public sealed partial class EventCandidate : ObservableObject
{
    private readonly Action<EventCandidate> _changed;
    private readonly decimal _amount;

    /// <param name="changed">Ticked or unticked, or the button was pressed.</param>
    internal EventCandidate(LedgerRow row, string? eventId, string? monthly, bool isTicked, bool isAdded, Action<EventCandidate> changed)
    {
        Row = row;
        // Of a split row, only what would be added.
        _amount = row.Parts.Where(p => p.SectionId != CategoryTree.Transfers && (eventId is null || p.EventId != eventId)).Sum(p => p.Amount);
        var other = row.EventIds.Any(e => e != eventId) ? EventDialogs.Names(row) : null;
        (Badge, BadgeTip) = monthly is not null ? ("Monthly", $"{monthly} Tick it if it belongs to the event.")
            : other is not null ? ($"In {other}", $"A payment belongs to one event at a time. Adding it here takes it out of {other}.") : ("", "");
        DetailAndEvent = string.Join(" · ", new[] { Detail, other is null ? "" : $"in {other}" }.Where(t => t != ""));
        (ActionLabel, ActionTip) = isAdded ? ("Remove", "Leave this payment out of the event.")
            : ("Add", _amount > 0 ? $"Add this {(row.SectionId == CategoryTree.Spending ? "refund" : "amount")}. It lowers the event's total by {Money.Format(_amount, row.Tx.Currency)}."
                : $"Add this {Money.Format(-_amount, row.Tx.Currency)} payment from {LongDate}.");
        IsTicked = isTicked;
        _changed = changed;
    }

    internal LedgerRow Row { get; }

    [ObservableProperty]
    public partial bool IsTicked { get; set; }

    // Not while it is being made.
    partial void OnIsTickedChanged(bool value) => _changed?.Invoke(this);

    public string Date => Ui.ShortDate(Row.Tx.Date);
    public string LongDate => EventText.LongDate(Row.Tx.Date);
    public string Description => Row.Tx.Description;
    public string Detail => EventText.Detail(Row);
    public string DetailAndEvent { get; }
    public string Category => EventText.Category(Row.Parts);
    public string Amount => EventText.Amount(_amount, Row.Tx.Currency);
    public Style AmountStyle => Ui.Style(_amount > 0 ? "IncomingAmountStyle" : "AmountStyle");
    public string Badge { get; }
    public string BadgeTip { get; }
    public Visibility HasBadge => Ui.Show(Badge != "");
    public string ActionLabel { get; }
    public string ActionTip { get; }
    public string ActionName => $"{ActionLabel} {Description}, {LongDate}, {Amount}";
    public string Spoken => $"{Description}, {LongDate}, {Amount}{(Badge == "" ? "" : $", {Badge}")}";
    public void Act() => _changed(this);
    public void Toggle() => IsTicked = !IsTicked;
}

/// <summary>Makes an event, or adds payments to one: by date for the days themselves, by merchant for what was paid long before.</summary>
public sealed partial class EventEditPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private string? _eventId;
    private List<EventCandidate> _inDates = [];

    // What the user ticked or unticked, so another range leaves it as it was. And what was added by hand.
    private readonly Dictionary<string, bool> _ticks = [];
    private readonly List<string> _added = [];
    private bool _isFilling;

    public EventEditPage()
    {
        InitializeComponent();
        // The box tells of its text a moment later. On a page that was left by then, that fails.
        Unloaded += (_, _) => SearchBox.TextChanged -= OnSearch;
        Data.Changed += OnDataChanged;
        Unloaded += (_, _) => Data.Changed -= OnDataChanged;
    }

    private static Workspace Data => AppServices.Workspace;

    public YearMonth ShownMonth => AppServices.Month;

    private sealed record ViewState(string? EventId, string Name, DateOnly? From, DateOnly? To, Dictionary<string, bool> Ticks, List<string> Added, string Search);

    public string SaveViewState() => ViewStates.Write(new ViewState(_eventId, NameBox.Text, Day(FromDate), Day(ToDate), _ticks, _added, SearchBox.Text));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        _isFilling = true;
        _eventId = view.EventId;
        (NameBox.Text, SearchBox.Text) = (view.Name, view.Search);
        (FromDate.Date, ToDate.Date) = (Moment(view.From), Moment(view.To));
        foreach (var (id, isTicked) in view.Ticks)
            _ticks[id] = isTicked;
        _added.Clear();
        _added.AddRange(view.Added);
        _isFilling = false;
        Refresh();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var request = e.Parameter as EventEditRequest ?? new EventEditRequest();
        _eventId = request.EventId;
        _added.AddRange(request.RowIds ?? []);
        // The calendars open where the data is.
        if (Data.Months is [var newest, ..])
        {
            var latest = new DateOnly(newest.Year, newest.Month, 1);
            FromDate.MinDate = ToDate.MinDate = Moment(new DateOnly(Data.Months[^1].Year, 1, 1))!.Value;
            FromDate.MaxDate = ToDate.MaxDate = Moment(latest.AddMonths(1).AddDays(-1))!.Value;
        }
        Refresh();
        if (_eventId is null)
            Loaded += (_, _) => NameBox.Focus(FocusState.Programmatic);
    }

    private static DateOnly? Day(CalendarDatePicker picker) => picker.Date is { } date ? DateOnly.FromDateTime(date.Date) : null;

    // At noon, so no time zone turns it into the day before.
    private static DateTimeOffset? Moment(DateOnly? day) => day is { } d ? new DateTimeOffset(d.ToDateTime(new TimeOnly(12, 0))) : null;

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnDatesChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (_isFilling)
            return;
        // A trip has an end after its start, so the other date follows.
        if (Day(FromDate) is { } from && Day(ToDate) is var to && (to is null || to < from) && sender == FromDate)
        {
            _isFilling = true;
            ToDate.Date = Moment(from);
            _isFilling = false;
        }
        Refresh();
    }

    private void OnSearch(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box says so a moment after the typing, when the page can have been left already.
        if (!_isFilling && this.IsStillShown())
            Refresh();
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => ShowFigures();

    // Rows that can still be added: no transfers, and nothing that is in the event already.
    private bool CanAdd(LedgerRow row) => row.CanBeInEvent && (_eventId is null || row.Parts.Any(p => p.SectionId != CategoryTree.Transfers && p.EventId != _eventId));

    private void Refresh()
    {
        if (_isFilling)
            return;
        _eventId = Data.Events.Resolve(_eventId) ?? _eventId;
        var known = Data.Events.Find(_eventId);
        // The event went on another PC. What was chosen can still become a new one.
        if (known is null)
            _eventId = null;
        Title.Text = known?.Name ?? "New event";
        BackLink.Content = known?.Name is { } name ? $"Back to {name}" : "Events";
        NameCard.Visibility = Ui.Show(known is null);

        var rows = Data.Rows.Where(CanAdd).ToList();
        var ids = rows.Select(r => r.Id).ToHashSet();
        _added.RemoveAll(id => !ids.Contains(id));
        var (from, to) = (Day(FromDate), Day(ToDate));
        var inRange = from is null || to is null ? [] : rows.Where(r => r.Tx.Date >= from && r.Tx.Date <= to && !_added.Contains(r.Id)).OrderBy(r => r.Tx.Date).ThenBy(r => r.Tx.SourceLine).ToList();
        var monthly = new MonthlyPayments(Data);
        _inDates = inRange.Select(r =>
        {
            var reason = monthly.Reason(r);
            var isLikely = reason is null && r.LikelyTransfer is null && (r.Tx.Amount < 0 ? r.SectionId != CategoryTree.Investments : r.SectionId == CategoryTree.Spending);
            return new EventCandidate(r, _eventId, reason, _ticks.GetValueOrDefault(r.Id, isLikely), false, c =>
            {
                _ticks[c.Row.Id] = c.IsTicked;
                ShowFigures();
            });
        }).ToList();
        InDates.SetItems(_inDates);
        NoneInDates.Text = from is null || to is null ? "Pick the first and the last day to see the payments in between." : to < from ? "The last day is before the first." : "No payments on these days.";
        NoneInDates.Visibility = Ui.Show(_inDates.Count == 0);
        TickedText.Visibility = Ui.Show(_inDates.Count > 0);

        var added = rows.Where(r => _added.Contains(r.Id)).OrderBy(r => r.Tx.Date).Select(r => new EventCandidate(r, _eventId, null, true, true, c =>
        {
            _added.Remove(c.Row.Id);
            // Back in the list by date, where it isn't wanted either.
            _ticks[c.Row.Id] = false;
            Refresh();
        })).ToList();
        AddedRows.SetItems(added);
        AddedHead.Visibility = Ui.Show(added.Count > 0);

        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isSearching = SearchBox.Text.Trim().Length > 1;
        var listed = inRange.Select(r => r.Id).Concat(_added).ToHashSet();
        var matches = !isSearching ? [] : rows.Where(r => words.All(w => $"{r.Tx.Description} {r.Tx.Counterparty}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        var found = matches.Where(r => !listed.Contains(r.Id)).Select(r => new EventCandidate(r, _eventId, null, false, false, c =>
        {
            _added.Add(c.Row.Id);
            Refresh();
        })).ToList();
        FoundRows.SetItems(found);
        FoundHead.Visibility = Ui.Show(isSearching);
        FoundHead.Text = found.Count > 0 ? $"{found.Count:N0} found{(_inDates.Count > 0 ? " on other days" : "")}"
            : matches.Count > 0 ? "All payments that match are listed above." : $"No payments match “{SearchBox.Text.Trim()}”.";
        ShowFigures();
    }

    private List<LedgerRow> Chosen() => [.. _inDates.Where(c => c.IsTicked).Select(c => c.Row), .. Data.Rows.Where(r => _added.Contains(r.Id))];

    private void ShowFigures()
    {
        var chosen = Chosen();
        var figures = EventSummary.Of(chosen.Select(Data.Counted), Data.Tree, Data.BaseCurrency, _eventId);
        var known = Data.Events.Find(_eventId);
        var name = known?.Name ?? NameBox.Text.Trim();
        var problem = known is null ? Data.Events.NameProblem(name) : null;
        TickedText.Text = $"{_inDates.Count(c => c.IsTicked):N0} of {_inDates.Count:N0} ticked";
        SpanText.Text = $"The event's dates come from its payments: {(figures.First is null ? "none yet" : EventText.Span(figures))}.";
        NameProblem.Text = name == "" ? "" : problem ?? "";
        NameProblem.Visibility = Ui.Show(NameProblem.Text != "");
        FootText.Text = chosen.Count == 0 ? "No payments chosen yet" : $"{EventText.Payments(chosen.Count)} · {EventText.Total(figures)} · {EventText.Span(figures)}";
        SaveButton.Content = known is not null ? chosen.Count == 0 ? "Add payments" : $"Add {EventText.Payments(chosen.Count)}" : name == "" ? "Create event" : $"Create {name}";
        SaveButton.IsEnabled = known is not null ? chosen.Count > 0 : problem is null;
        ToolTipService.SetToolTip(SaveHolder, known is null && problem is not null ? name == "" ? "Give the event a name first." : problem
            : chosen.Count == 0 ? known is null ? "Makes the event. You can add payments later." : "Tick or add the payments first."
            : $"Adds {EventText.Payments(chosen.Count)} to {name}. {(chosen.Count == 1 ? "Its category and month stay" : "Their categories and months stay")} the same.");
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_eventId is { } id)
            App.MainWindow.Go("event", new EventRequest(id));
        else
            App.MainWindow.Go("events");
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var ids = Chosen().Select(r => r.Id).ToHashSet();
        var name = Data.Events.Find(_eventId)?.Name ?? NameBox.Text.Trim();
        if (!await EventDialogs.MayMoveAsync(Data.Rows.Where(r => ids.Contains(r.Id)).ToList(), _eventId, name))
            return;
        // As they are now: something can have changed while the question was open.
        var isNew = Data.Events.Find(_eventId) is null;
        if (isNew && Data.Events.NameProblem(name) is not null)
        {
            ShowFigures();
            return;
        }
        var count = Data.Rows.Count(r => ids.Contains(r.Id) && CanAdd(r));
        var (made, id) = isNew ? Data.AddEvent(name) : (null, _eventId!);
        var undo = Data.After(made, () => Data.SetEvent(ids, id));
        App.MainWindow.ForgetCurrent();
        App.MainWindow.Go("event", new EventRequest(id, new EventDone(isNew ? $"Created {name}{(count == 0 ? "" : $" with {EventText.Payments(count)}")}." : $"Added {EventText.Payments(count)} to {name}.", undo)));
    }

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        var words = step.Split(' ', 2);
        switch (words[0])
        {
            case "name":
                NameBox.Text = words[1];
                break;
            case "dates":
                var days = words[1].Split("..").Select(d => DateOnly.ParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                (FromDate.Date, ToDate.Date) = (Moment(days[0]), Moment(days[1]));
                break;
            case "search":
                SearchBox.Text = words[1];
                Refresh();
                break;
            case "addfound":
                ((List<EventCandidate>)FoundRows.ItemsSource)[0].Act();
                break;
            case "row":
                // "row 2": a click on that line beside its box.
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer((Button)((Border)InDates.GetOrCreateElement(int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture))).Child)).Invoke();
                break;
            case "save":
                OnSave(this, new RoutedEventArgs());
                break;
            case "bottom":
                Body.ChangeView(null, 10000, null, true);
                break;
        }
        return Task.CompletedTask;
    }
#endif
}
