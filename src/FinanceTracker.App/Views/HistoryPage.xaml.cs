using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>One of the four figures at the top, for the whole range or the picked month.</summary>
public sealed class HistoryKpi
{
    /// <param name="average">What to say under the figure.</param>
    /// <param name="change">Against the year before or the average, or null when there is nothing to compare with.</param>
    /// <param name="isOutflow">Money going out, where a larger negative figure is more, not less.</param>
    internal HistoryKpi(string label, decimal value, string average, decimal? change, string comparedWith, bool isOutflow = false)
    {
        Label = label;
        Value = Money.Base(value);
        ValueStyle = Ui.Style(value > 0 ? "IncomingKpiStyle" : "KpiStyle");
        Average = average;
        if (change is not { } c)
            return;
        var more = isOutflow ? -c : c;
        Change = more == 0 ? $"Same as {comparedWith}" : $"{Money.Base(Math.Abs(more))} {(more > 0 ? "more" : "less")} than {comparedWith}";
        HasChange = Visibility.Visible;
    }

    /// <summary>A figure that isn't shown, and why.</summary>
    public HistoryKpi(string label, string why) => (Label, Value, ValueStyle, Average) = (label, "–", Ui.Style("KpiStyle"), why);

    public string Label { get; }
    public string Value { get; }
    public Style ValueStyle { get; }
    public string Average { get; }
    public string Change { get; } = "";
    public Visibility HasChange { get; } = Visibility.Collapsed;

    /// <summary>What events have to do with it.</summary>
    public string Events { get; init; } = "";
    public Visibility HasEvents => Ui.Show(Events != "");
}

/// <summary>A category or subcategory in the table.</summary>
public sealed class HistoryRow
{
    private readonly Action _click;

    /// <param name="picked">The number of the picked period, which is then compared with the average.</param>
    internal HistoryRow(HistoryLine line, HistorySummary history, int? picked, int level, bool isOpen, Action click)
    {
        _click = click;
        Name = line.Name;
        Indent = new Thickness(level * 20, 0, 0, 0);
        Arrow = isOpen ? "\uE70D" : "\uE76C";
        Icon = CategoryIcons.Of(AppServices.Workspace.Tree, line.Id);
        ArrowOpacity = level == 0 ? 1 : 0;
        NameStyle = Ui.Style(level == 0 ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
        TotalStyle = Ui.Style(level == 0 ? "AmountStyle" : "FigureStyle");
        Trend = line.Periods.Select(p => p.Total).ToList();
        EventsWidth = new GridLength(HasEventColumn(history) ? 100 : 0);
        var shares = picked is { } one ? [line.InEvents[one]] : line.InEvents;
        InEvents = shares.All(s => s.Events.Count == 0) ? "–" : Money.Spent(shares.Sum(s => s.Total));
        EventsTip = InEvents == "–" ? null : EventWords(shares);
        var total = picked is { } at ? line.Periods[at].Total : line.Total;
        var average = picked is { } n ? history.Average(line.Total, history.Periods[n]) : history.PerMonth(line.Total);
        Average = Money.Base(average);
        Total = Money.Base(total);
        // As shown, so a difference of less than a cent is none.
        var change = picked is null ? line.Change : Math.Round(total, 2) - Math.Round(average, 2);
        Change = change switch
        {
            null => "",
            0 => "the same",
            > 0 => $"{Money.Base(change.Value)} more",
            _ => $"{Money.Base(-change.Value)} less",
        };
        Spoken = $"{line.Name}, {Total}, {Average} {(picked is null ? "a month" : "on average")}{(Change == "" ? "" : $", {Change} than {(picked is null ? "a year before" : "average")}")}{(level > 0 ? "" : isOpen ? ", expanded" : ", collapsed")}";
    }

    /// <summary>Only while there is something to show in it.</summary>
    internal static bool HasEventColumn(HistorySummary history) => !history.IsWithoutEvents && history.Events.Events.Count > 0;

    /// <summary>"Croatia 2026 €982.15", one under another.</summary>
    internal static string EventWords(IEnumerable<EventShare> shares) => string.Join("\n", shares.SelectMany(s => s.Events).GroupBy(e => e.EventId)
        .Select(g => (g.Key, Amount: g.Sum(e => e.Amount))).OrderByDescending(e => e.Amount).Select(e => $"{AppServices.Workspace.Events.Find(e.Key)!.Name} {Money.Spent(e.Amount)}"));

    public GridLength EventsWidth { get; }
    public string InEvents { get; }
    public string? EventsTip { get; }
    public string Name { get; }
    public Thickness Indent { get; }
    public string Arrow { get; }
    public string Icon { get; }
    public Visibility HasIcon => Ui.Show(Icon != "");
    public double ArrowOpacity { get; }
    public Style NameStyle { get; }
    public Style TotalStyle { get; }
    public IReadOnlyList<decimal> Trend { get; }
    public string Average { get; }
    public string Total { get; }
    public string Change { get; }
    public string Spoken { get; }
    public void Click() => _click();
}

/// <summary>What moved on an account.</summary>
public sealed class HistoryAccount
{
    private readonly Action _click;

    internal HistoryAccount(AccountLine line, string baseCurrency, Action click)
    {
        _click = click;
        string M(decimal amount) => Money.Format(amount, line.Currency);
        (Name, IsForInvesting) = (Label(line.Account, line.Currency, baseCurrency), line.IsForInvesting);
        Count = $"{line.Transactions:N0}";
        (In, Out, Change) = (M(line.In), M(line.Out), M(line.Change));
        ChangeStyle = Ui.Style(line.Change > 0 ? "IncomingAmountStyle" : "AmountStyle");
        Spoken = $"{AccountName.Spoken(Name, IsForInvesting)}, {Count} transactions, {In} in, {Out} out, {Change} change";
    }

    /// <summary>With the currency when it isn't the usual one: an account can have several, and three of them are written "kr".</summary>
    internal static string Label(string account, string currency, string baseCurrency) =>
        currency == baseCurrency || account.EndsWith($"({currency})", StringComparison.Ordinal) ? account : $"{account} ({currency})";

    public string Name { get; }
    public bool IsForInvesting { get; }
    public string Count { get; }
    public string In { get; }
    public string Out { get; }
    public string Change { get; }
    public Style ChangeStyle { get; }
    public string Spoken { get; }
    public void Click() => _click();
}

/// <summary>A transaction in the list. There can be thousands, so its texts are made when it comes into view.</summary>
public sealed class HistoryTransaction
{
    private readonly LedgerRow _row;
    private readonly string _baseCurrency;

    internal HistoryTransaction(LedgerRow row, string baseCurrency) => (_row, _baseCurrency) = (row, baseCurrency);

    public string Date => $"{Ui.ShortDate(_row.Tx.Date)} {_row.Tx.Date.Year % 100:D2}";
    public string Description => _row.Tx.Description;
    public string Category => _row.IsPayingBack ? $"Paying back · {SharingText.Partner}" : _row.IsSplit ? $"Split: {string.Join(", ", _row.Split.Select(l => Name(l.CategoryId)).Distinct())}" : Name(_row.CategoryId);
    public string Account => _row.Added is not null ? $"{SharingText.Partner} paid" : HistoryAccount.Label(_row.Tx.Account, _row.Tx.Currency, _baseCurrency);
    public bool IsForInvesting => _row.IsAccountForInvesting;
    public string Amount => Money.Format(_row.Tx.Amount, _row.Tx.Currency);
    public Style AmountStyle => Ui.Style(_row.Tx.Amount > 0 ? "IncomingAmountStyle" : "AmountStyle");
    public string Spoken => Columns.Spoken((ListColumns.Date, Date), (ListColumns.Description, Description), (ListColumns.Amount, Amount), (ListColumns.Category, Category), (ListColumns.Account, AccountName.Spoken(Account, IsForInvesting)));

    /// <summary>"" for what the partner paid, which isn't in Transactions.</summary>
    public string RowId => _row.Added is null ? _row.Id : "";

    /// <summary>Opens it in Review, where it can be changed.</summary>
    public void Click()
    {
        if (_row.Added is null)
            App.MainWindow.Go("review", new ReviewRequest([_row.Id], Description, IsAnyMonth: true));
        else
            App.MainWindow.Go("owes");
    }

    // A split line can still name a category that was deleted on another PC.
    private static string Name(string? id) => AppServices.Workspace.Tree.Leaf(id) is { } leaf ? AppServices.Workspace.Tree.ShortPath(leaf.Id) : Categorizer.UncategorizedCategory;
}

/// <summary>Many months together: how they compare, and where the money goes over time.</summary>
public sealed partial class HistoryPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    // Kept while the app runs, so coming back from a month's summary shows the same.
    private static string? _rangeName;
    private static string? _tag;
    private static YearMonth? _pickedFrom;
    private static string _view = "categories";

    // Not kept like the others: it is for a look at something, and would surprise next time.
    private bool _isWithoutEvents;

    // In the list of transactions: only those in events, only the others, or null for what the switch says.
    private bool? _inEvents;

    private IReadOnlyList<HistoryRange> _ranges = [];
    private HistorySummary? _history;

    // The same with the user's share of what is shared, for what is left over.
    private HistorySummary? _own;

    /// <summary>The category the chart shows, or null for everything.</summary>
    private string? _selected;

    /// <summary>The account the list of transactions is limited to.</summary>
    private (string Name, string Currency)? _account;
    private bool _isFilling;

    public HistoryPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => PlaceControls();
        ShowChoices();
        Refresh();
        Data.Changed += OnDataChanged;
        StoreLicense.Changed += OnDataChanged;
        Unloaded += (_, _) =>
        {
            Data.Changed -= OnDataChanged;
            StoreLicense.Changed -= OnDataChanged;
        };
    }

    private void ShowChoices()
    {
        (_tag switch { Tags.Shared => SharedTag, Tags.Private => PrivateTag, _ => AllTags }).IsChecked = true;
        (_view switch { "accounts" => AccountsView, "transactions" => TransactionsView, _ => CategoriesView }).IsChecked = true;
    }

    private static Workspace Data => AppServices.Workspace;

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnRowContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args) => RowChanges.ShowMenu(sender, args);

    private static bool MayShow(YearMonth from) => TrialAllowance.MayShowHistory(from, Data.Months[0], StoreLicense.IsPurchased);

    private sealed record ViewState(string? Range, string? Tag, YearMonth? PickedFrom, string View, string? Selected, string? Account, string? Currency, bool IsWithoutEvents = false, bool? InEvents = null, bool Whole = false);

    public string SaveViewState() => ViewStates.Write(new ViewState(_rangeName, _tag, _pickedFrom, _view, _selected, _account?.Name, _account?.Currency, _isWithoutEvents, _inEvents, CountChoice.IsWhole));

    public YearMonth ShownMonth => AppServices.Month;

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        (_rangeName, _tag, _pickedFrom, _view, _selected) = (view.Range, view.Tag, view.PickedFrom, view.View, view.Selected);
        (_isWithoutEvents, _inEvents, CountChoice.IsWhole) = (view.IsWithoutEvents, view.InEvents, view.Whole);
        _account = view is { Account: { } account, Currency: { } currency } ? (account, currency) : null;
        ShowChoices();
        Refresh();
    }

    private void Refresh()
    {
        _ranges = HistoryRange.For(Data.Months);
        var hasData = _ranges.Count > 0;
        if (!Data.SharesCosts)
        {
            _tag = null;
            AllTags.IsChecked = true;
        }
        Empty.Visibility = Ui.Show(!hasData);
        Body.Visibility = Subtitle.Visibility = Ranges.Visibility = Ui.Show(hasData);
        TagChoice.Visibility = Ui.Show(hasData && Data.SharesCosts);
        CountAs.Show(_tag);
        Showing.Visibility = Ui.Show(hasData && Data.Sharing.HasRatio);
        if (!hasData)
            CountAs.Visibility = Visibility.Collapsed;
        Foot.Visibility = LeaveOut.Visibility = Visibility.Collapsed;
        if (!hasData)
            return;

        var range = _ranges.FirstOrDefault(r => r.Name == _rangeName && MayShow(r.From)) ?? _ranges[0];
        _isFilling = true;
        Ranges.ItemsSource = _ranges.Select(r => MayShow(r.From) ? r.Name : $"{r.Name} · full version").ToList();
        Ranges.SelectedIndex = _ranges.ToList().IndexOf(range);
        _isFilling = false;

        TrialBar.IsOpen = _ranges.Any(r => !MayShow(r.From));
        BuyButton.Content = $"Buy – {StoreLicense.Price}";

        var history = _history = HistorySummary.For(Data, range.From, range.To, _tag, compare: MayShow(range.From.Add(-12)), leaveOutEvents: _isWithoutEvents, mine: CountChoice.IsMine);
        _own = !HasNet || !Data.Sharing.HasRatio || CountChoice.IsMine ? history
            : HistorySummary.For(Data, range.From, range.To, _tag, compare: MayShow(range.From.Add(-12)), leaveOutEvents: _isWithoutEvents, mine: true);
        ShowingText.Text = SharingText.Showing(_tag, CountChoice.IsMine, history.Rows.SelectMany(r => r.Parts).Select(p => p.KindId).OfType<string>().ToHashSet(),
            new DateOnly(range.From.Year, range.From.Month, 1), new DateOnly(range.To.Year, range.To.Month, DateTime.DaysInMonth(range.To.Year, range.To.Month)), history.Rows.Count(r => r.Added is not null && (_tag is null || r.Tag == _tag)));
        ShowEvents(history);
        PlaceControls();
        if (_selected is { } id && history.Find(id) is null)
            _selected = null;
        var months = MonthCount(range.From, range.To);
        Subtitle.Text = $"{Span(range.From, range.To)} · {Count(history.Rows.Count(r => r.Added is null))}"
            + (history.MonthsWithData < months ? $" · {history.MonthsWithData} of {months} months have data" : "");

        if (_account is { } account && !history.Rows.Any(r => (r.Tx.Account, r.Tx.Currency) == account))
            _account = null;
        ShowChart();
        ShowPicked();

        var (open, other) = (history.Uncategorized.Count, history.OtherCurrency.Count);
        var converted = history.Converted.Count;
        Foot.Visibility = Ui.Show(open + other + converted > 0);
        ConvertedText.Text = converted == 0 ? "" : $"{Ui.Transactions(converted)} converted to {Data.BaseCurrency}{(open + other == 0 ? "" : " ·")}";
        NotIncludedText.Visibility = NotIncludedLink.Visibility = Ui.Show(open + other > 0);
        RatesLink.Visibility = Ui.Show(other > 0);
        NotIncludedText.Text = "Not included: " + string.Join(" and ", new[]
        {
            open == 0 ? "" : $"{open:N0} Uncategorized {(open == 1 ? "row" : "rows")}",
            other == 0 ? "" : $"{Ui.Rows(other)} not in {Data.BaseCurrency}",
        }.Where(t => t != "")) + " ·";
    }

    private async void OnRates(object sender, RoutedEventArgs e) => await RatesDialog.ShowAsync();

    private void ShowEvents(HistorySummary history)
    {
        var spent = history.Events.Events.ToDictionary(e => e.EventId, e => e.Amount);
        var events = history.EventIds;
        EventsCard.Visibility = Ui.Show(events.Count > 0);
        // On without any event to leave out, it could not be turned off again.
        LeaveOut.Visibility = Ui.Show(events.Count > 0 || _isWithoutEvents);
        _isFilling = true;
        LeaveOut.IsOn = _isWithoutEvents;
        _isFilling = false;
        var total = Money.Spent(history.Events.Total);
        ToolTipService.SetToolTip(LeaveOut, _isWithoutEvents ? "Count the payments of events again."
            : $"Hide the payments of {(events.Count == 1 ? "1 event" : $"{events.Count:N0} events")} ({total}) to see what an ordinary month costs. Nothing else changes.");
        EventsText.Text = $"Events in this period: {total}" + (_isWithoutEvents ? ", left out" : "");
        EventLinks.Children.Clear();
        foreach (var id in events.Take(4))
        {
            var link = new HyperlinkButton { Content = Data.Events.Find(id)!.Name, Style = Ui.Style("LinkStyle"), FontSize = 13 };
            ToolTipService.SetToolTip(link, (spent.TryGetValue(id, out var amount) ? $"{Money.Spent(amount)} in this period." : "No spending in this period.") + " Open the event.");
            link.Click += (_, _) => App.MainWindow.Go("event", new EventRequest(id));
            EventLinks.Children.Add(link);
        }
        if (events.Count > 4)
        {
            var more = new HyperlinkButton { Content = $"+{events.Count - 4:N0} more", Style = Ui.Style("LinkStyle"), FontSize = 13 };
            more.Click += (_, _) => App.MainWindow.Go("events");
            EventLinks.Children.Add(more);
        }
        EventsLegend.Visibility = EventsHeadText.Visibility = Ui.Show(HistoryRow.HasEventColumn(history));
        EventsHead.Width = new GridLength(HistoryRow.HasEventColumn(history) ? 100 : 0);
    }

    private void OnLeaveOut(object sender, RoutedEventArgs e)
    {
        if (_isFilling)
            return;
        (_isWithoutEvents, _inEvents) = (LeaveOut.IsOn, null);
        Refresh();
    }

    private int? PickedIndex => _pickedFrom is { } from && _history!.Periods.ToList().FindIndex(p => p.From == from && p.MonthsWithData > 0) is >= 0 and var at ? at : null;

    private HistoryPeriod? Picked => PickedIndex is { } at ? _history!.Periods[at] : null;

    private string NameOf(HistoryPeriod period) => _history!.IsByYear ? $"{period.From.Year}" : period.From.Label;

    // Everything that is about the picked month, or the whole range when none is.
    private void ShowPicked()
    {
        var picked = Picked;
        Chart.Pick(PickedIndex);
        PickedText.Visibility = OpenPicked.Visibility = ClearPicked.Visibility = Ui.Show(picked is not null);
        if (picked is not null)
        {
            PickedText.Text = NameOf(picked);
            OpenPicked.Content = _history!.IsByYear ? "Show its months" : "Open its summary";
            ClearPicked.Content = _history.IsByYear ? "Show all years" : "Show all months";
        }
        ShowFigures();
        ShowView();
    }

    private void ShowKpis(IReadOnlyList<HistoryKpi> kpis)
    {
        Kpis.Children.Clear();
        foreach (var kpi in kpis)
        {
            var card = new ContentControl
            {
                Content = kpi, ContentTemplate = (DataTemplate)Resources["KpiTemplate"], IsTabStop = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            Grid.SetColumn(card, Kpis.Children.Count);
            Kpis.Children.Add(card);
        }
    }

    // With only a part of the costs, what is left over isn't the user's. With whole costs it is worked out from the user's share.
    private static bool HasNet => !Data.Sharing.HasRatio || _tag is null;
    private const string WhyNoNet = "Shown with Everything, as it is about all of your money";
    private static string Net => !Data.Sharing.HasRatio || CountChoice.IsMine ? "Net" : "Net, your share";
    private static string Spending => !Data.Sharing.HasRatio ? "Spending" : CountChoice.IsMine ? "Spending, your share" : "Spending, whole cost";

    private void ShowFigures()
    {
        var history = _history!;
        if (Picked is { } picked)
        {
            HistoryKpi One(string label, decimal value, decimal total, bool isOutflow = false, string events = "")
            {
                var average = history.Average(total, picked);
                return new($"{label} in {NameOf(picked)}", value, $"Average {Money.Base(average)}", Math.Round(value, 2) - Math.Round(average, 2), "average", isOutflow) { Events = events };
            }
            ShowKpis(new[]
            {
                One("Income", picked.Income, history.Income),
                One(_isWithoutEvents ? $"{Spending} without events" : Spending, picked.Spending, history.Spending, isOutflow: true, picked.InEvents.Events.Count == 0 ? "" : $"Includes {Money.Spent(picked.InEvents.Total)} for events"),
                One("Invested", -picked.Investments, -history.Investments),
                HasNet ? One(Net, _own!.Periods[PickedIndex!.Value].Net, _own.Net) : new HistoryKpi($"Net in {NameOf(picked)}", WhyNoNet),
            });
            return;
        }

        var before = history.Before;
        var comparedWith = before is null || before.Months == MonthCount(history.From, history.To) ? "a year before"
            : $"a year before ({(before.Months == 1 ? "1 month" : $"{before.Months} months")} compared)";
        HistoryKpi Kpi(string label, decimal value, decimal? change, bool isOutflow = false, string events = "") =>
            new(label, value, $"{Money.Base(history.PerMonth(value))} a month", change, comparedWith, isOutflow) { Events = events };
        // The same average the other way, with events or without.
        var (onEvents, hasEvents) = (history.Events.Total, history.Events.Events.Count > 0);
        var others = !hasEvents ? "" : _isWithoutEvents ? $"With events: {Money.Base(history.PerMonth(history.Spending - onEvents))} a month"
            : $"Includes {Money.Spent(onEvents)} for events. Without them: {Money.Base(history.PerMonth(history.Spending + onEvents))} a month";
        ShowKpis(new[]
        {
            Kpi("Income", history.Income, before?.Income),
            Kpi(_isWithoutEvents ? $"{Spending} without events" : Spending, history.Spending, before?.Spending, isOutflow: true, others),
            Kpi("Invested", -history.Investments, -before?.Investments),
            HasNet ? Kpi($"{Net} (excl. transfers)", _own!.Net, _own.Before?.Net) : new HistoryKpi("Net (excl. transfers)", WhyNoNet),
        });
    }

    private void ShowView()
    {
        CategoryTable.Visibility = Ui.Show(_view == "categories");
        AccountTable.Visibility = Ui.Show(_view == "accounts");
        TransactionTable.Visibility = Ui.Show(_view == "transactions");
        switch (_view)
        {
            case "accounts": ShowAccounts(); break;
            case "transactions": ShowTransactions(); break;
            default: ShowLines(); break;
        }
    }

    private void ShowAccounts()
    {
        var currency = Data.BaseCurrency;
        AccountLines.ItemsSource = _history!.Accounts(Picked, currency).Select(a => new HistoryAccount(a, currency, () =>
        {
            // All that moved on it, as in the figures that were clicked.
            (_account, _view, _tag, _selected, _inEvents) = ((a.Account, a.Currency), "transactions", null, null, null);
            TransactionsView.IsChecked = AllTags.IsChecked = true;
            Refresh();
        })).ToList();
        AccountNote.Text = "Everything that moved, transfers between your own accounts included" + (_isWithoutEvents ? ", except the payments of events." : ".") + (_tag is null ? "" : $" Not only what is tagged {_tag}.");
        var (from, to) = (Picked?.From ?? _history.From, Picked?.To ?? _history.To);
        var leftOut = Data.LeftOut.Count(t => YearMonth.Of(t.Date) is var month && month.CompareTo(from) >= 0 && month.CompareTo(to) <= 0);
        LeftOutNote.Visibility = Ui.Show(leftOut > 0);
        LeftOutText.Text = $"Without {Ui.Transactions(leftOut)} you left out, so a change here can differ from the bank's.";
    }

    private void OnLeftOut(object sender, RoutedEventArgs e) => _ = LeftOutDialog.ShowAsync();

    private void ShowTransactions()
    {
        var leaves = _selected is { } id ? Data.Tree.LeavesUnder(id).Select(l => l.Id).ToHashSet() : null;
        var isInEvents = _isWithoutEvents ? false : _inEvents;
        // All of it has to be true of the same line of a split row, as in the totals.
        var rows = _history!.RowsIn(Picked).Where(r => (_account is not { } a || (r.Tx.Account, r.Tx.Currency) == a)
            && ((r.IsPayingBack && leaves is null && _tag is null && isInEvents is not true) || r.Parts.Any(p => (leaves is null || (p.CategoryId is { } c && leaves.Contains(c))) && (_tag is null || p.Tag == _tag) && (isInEvents is null || p.EventId is not null == isInEvents)))).ToList();
        ShowEventFilter();
        // Finding it goes through every transaction, so once rather than for each row.
        var currency = Data.BaseCurrency;
        FilterText.Text = string.Join(" · ", new[] { _selected is { } s ? _history.Find(s)?.Name : null, _account is { } of ? HistoryAccount.Label(of.Name, of.Currency, currency) : null, _tag, Count(rows.Count) }.Where(t => t is not null));
        ClearFilter.Visibility = Ui.Show(_selected is not null || _account is not null);
        TransactionLines.ItemsSource = rows.Select(r => new HistoryTransaction(r, currency)).ToList();
    }

    private void ShowEventFilter()
    {
        EventFilter.Visibility = Ui.Show(_inEvents is not null || _history!.Rows.Any(r => r.EventIds.Count > 0));
        // With events left out everywhere else, they can't be in this list either.
        EventFilter.IsEnabled = !_isWithoutEvents;
        var now = _isWithoutEvents ? false : _inEvents;
        (bool? Value, string Text)[] choices = [(null, "With and without events"), (true, "Only in events"), (false, "Not in events")];
        EventFilter.Content = choices.First(c => c.Value == now).Text;
        var menu = new MenuFlyout();
        foreach (var (value, text) in choices)
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = "events", IsChecked = value == now };
            item.Click += (_, _) =>
            {
                _inEvents = value;
                ShowTransactions();
            };
            menu.Items.Add(item);
        }
        EventFilter.Flyout = menu;
    }

    private static string Count(int transactions) => transactions == 1 ? "1 transaction" : $"{transactions:N0} transactions";

    private static int MonthCount(YearMonth from, YearMonth to) => (to.Year - from.Year) * 12 + to.Month - from.Month + 1;

    private static string Span(YearMonth from, YearMonth to) =>
        from == to ? from.Label : from.Year == to.Year ? $"{from.Name}–{to.Label}" : $"{from.Label}–{to.Label}";

    private void ShowChart()
    {
        var history = _history!;
        var line = _selected is { } id ? history.Find(id) : null;
        var split = line?.Periods ?? history.Periods.Select(p => p.Split).ToList();
        var events = line?.InEvents ?? history.Periods.Select(p => p.InEvents).ToList();
        // The part of the events is drawn on top of the rest.
        var drawn = split.Select((s, i) => events[i].Drawn(s)).ToList();
        // Spending as one amount, when it isn't split into Shared and Private.
        if (!Data.SharesCosts)
            (split, drawn) = (split.Select(s => new SpendingSplit(s.Total, 0, 0)).ToList(),
                split.Select((s, i) => new EventShare(new SpendingSplit(events[i].Total, 0, 0), []).Drawn(new SpendingSplit(s.Total, 0, 0))).ToList());
        SharedLegendText.Text = !Data.SharesCosts ? "Spending" : CountChoice.IsMine ? "Your share of shared" : "Shared spending";
        SharedLegendMark.Style = Ui.Style(Data.SharesCosts ? "SharedBarStyle" : "SpendBarStyle");
        ChartTitle.Text = $"{line?.Name ?? "Income and spending"} per {(history.IsByYear ? "year" : "month")}" + (!Data.Sharing.HasRatio || _tag == Tags.Private ? "" : CountChoice.IsMine ? " · your share" : " · whole cost");
        AllSpending.Visibility = Ui.Show(line is not null);
        IncomeLegend.Visibility = Ui.Show(line is null);
        SharedLegend.Visibility = Ui.Show(_tag != Tags.Private);
        PrivateLegend.Visibility = Ui.Show(Data.SharesCosts && _tag != Tags.Shared);
        UntaggedLegend.Visibility = Ui.Show(split.Any(s => s.Untagged != 0));

        Chart.Show(history.Periods.Select((p, i) =>
        {
            var year = $"{p.From.Year}";
            var figures = p.MonthsWithData == 0 ? "no data"
                : line is not null ? Spent(split[i])
                : $"{Money.Base(p.Income)} in, {Spent(split[i])}, {(HasNet ? $"{Money.Base(_own!.Periods[i].Net)} {(Net == "Net" ? "net" : "net with your share")}" : "")}".TrimEnd(',', ' ');
            return new ChartColumn(history.IsByYear ? year : p.From.Name[..3], !history.IsByYear && (i == 0 || p.From.Month == 1) ? year : "",
                $"{(history.IsByYear ? year : p.From.Label)}: {figures}{(events[i].Events.Count == 0 ? "" : $"\nIn events: {HistoryRow.EventWords([events[i]]).Replace("\n", ", ")}")}", line is null ? p.Income : null, drawn[i].Ordinary, drawn[i].Events, p.MonthsWithData > 0, () => Pick(p.From));
        }).ToList());
    }

    private static string Spent(SpendingSplit split)
    {
        var parts = new[] { ("Shared", split.Shared), ("Private", split.Private), ("not tagged", split.Untagged) }.Where(p => p.Item2 != 0).ToList();
        return $"{Money.Base(split.Total)} spent" + (parts.Count == 0 || !Data.SharesCosts ? "" : $" ({string.Join(", ", parts.Select(p => $"{Money.Base(p.Item2)} {p.Item1}"))})");
    }

    // Picking the picked one again goes back to the whole range.
    private void Pick(YearMonth from)
    {
        _pickedFrom = _pickedFrom == from ? null : from;
        ShowPicked();
    }

    private void OnClearPicked(object sender, RoutedEventArgs e)
    {
        _pickedFrom = null;
        ShowPicked();
    }

    private void OnOpenPicked(object sender, RoutedEventArgs e)
    {
        if (Picked is not { } picked)
            return;
        if (_history!.IsByYear)
        {
            (_rangeName, _pickedFrom) = ($"{picked.From.Year}", null);
            Refresh();
            return;
        }
        // That month, also when Summary showed a year before.
        (AppServices.Month, AppServices.IsYear) = (picked.From, false);
        App.MainWindow.Go("summary");
    }

    private void OnView(object sender, RoutedEventArgs e)
    {
        _view = AccountsView.IsChecked == true ? "accounts" : TransactionsView.IsChecked == true ? "transactions" : "categories";
        ShowView();
    }

    private void OnClearFilter(object sender, RoutedEventArgs e)
    {
        _account = null;
        Select(null);
    }

    private void ShowLines()
    {
        var (history, picked) = (_history!, PickedIndex);
        TrendHead.Text = history.IsByYear ? "By year" : "By month";
        AverageHead.Text = picked is null ? "Per month" : "Average";
        ChangeHead.Text = picked is null ? "Than a year before" : "Than average";
        ChangeHead.Visibility = Ui.Show(picked is not null || history.Before is not null);
        decimal Spent(HistoryLine line) => picked is { } at ? line.Periods[at].Total : line.Total;
        var rows = new List<HistoryRow>();
        foreach (var category in history.SpendingByCategory.OrderByDescending(Spent))
        {
            var isOpen = _selected is not null && (category.Id == _selected || category.Children.Any(c => c.Id == _selected));
            rows.Add(Row(category, 0, isOpen, isOpen && category.Id == _selected ? null : category.Id));
            if (isOpen)
                rows.AddRange(category.Children.OrderByDescending(Spent).Select(c => Row(c, 1, false, c.Id == _selected ? category.Id : c.Id)));
        }
        Lines.ItemsSource = rows;

        HistoryRow Row(HistoryLine line, int level, bool isOpen, string? next) => new(line, history, picked, level, isOpen, () => Select(next));
    }

    // The chart follows what is chosen in the table.
    private void Select(string? id)
    {
        _selected = id;
        ShowChart();
        Chart.Pick(PickedIndex);
        ShowView();
    }

    private async void OnRange(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || Ranges.SelectedIndex < 0)
            return;
        var range = _ranges[Ranges.SelectedIndex];
        if (MayShow(range.From) || await AskToBuyAsync(range))
            (_rangeName, _pickedFrom) = (range.Name, null);
        Refresh();
    }

    private static async Task<bool> AskToBuyAsync(HistoryRange range)
    {
        var dialog = Ui.Dialog("Further back than 12 months", new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Text($"The trial shows the last 12 months together. To see {(range.Name == "All time" ? "all years" : range.Name)} and compare with the year before, "
                    + $"buy the full version – one-time {StoreLicense.Price}. The summary of any single month stays free."),
                Ui.Text("Buying opens the Microsoft Store.", "MutedCaptionStyle"),
            },
        }, $"Buy – {StoreLicense.Price}");
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary && await ExportDialog.BuyAsync();
    }

    private async void OnBuy(object sender, RoutedEventArgs e) => await ExportDialog.BuyAsync();

    private void OnTag(object sender, RoutedEventArgs e)
    {
        _tag = SharedTag.IsChecked == true ? Tags.Shared : PrivateTag.IsChecked == true ? Tags.Private : null;
        Refresh();
    }

    private void OnCount(object? sender, EventArgs e) => Refresh();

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
    }

    private void OnAllSpending(object sender, RoutedEventArgs e) => Select(null);

    private void OnNotIncluded(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("review", new ReviewRequest(_history!.Uncategorized.Concat(_history.OtherCurrency).Select(r => r.Id).Distinct().ToList(), "Not included in History", IsAnyMonth: true));

    private void OnImport(object sender, RoutedEventArgs e) => App.MainWindow.Go("import");

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        if (step.StartsWith("range ", StringComparison.Ordinal))
            Ranges.SelectedIndex = _ranges.ToList().FindIndex(r => r.Name == step[6..]);
        else if (step == "open" && _history is { SpendingByCategory: [var first, ..] })
            Select(first.Id);
        else if (step.StartsWith("pick ", StringComparison.Ordinal))
            Pick(YearMonth.Parse(step[5..]));
        else if (step.StartsWith("view ", StringComparison.Ordinal))
        {
            (step[5..] switch { "accounts" => AccountsView, "transactions" => TransactionsView, _ => CategoriesView }).IsChecked = true;
            OnView(this, new RoutedEventArgs());
        }
        else if (step == "account")
            ((IReadOnlyList<HistoryAccount>)AccountLines.ItemsSource)[0].Click();
        else if (step == "excluded")
            OnNotIncluded(this, new RoutedEventArgs());
        else if (step is "whole" or "mine")
            CountAs.Choose(step == "whole");
        else if (step == "leave")
            LeaveOut.IsOn = !LeaveOut.IsOn;
        else if (step == "bottom")
            Body.ChangeView(null, 10000, null, true);
        else if (step == "shared")
        {
            SharedTag.IsChecked = true;
            OnTag(this, new RoutedEventArgs());
        }
        return Task.CompletedTask;
    }
#endif
}
