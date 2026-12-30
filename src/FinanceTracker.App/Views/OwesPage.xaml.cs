using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>Who owes whom for shared costs, and how that comes about.</summary>
public sealed partial class OwesPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private const string ByCategory = "categories", ByMonth = "months", ByKind = "kinds", Between = "between";

    private bool _isNarrow;
    private string _view = ByCategory;
    // What is shown of the month, and whether anything came after it.
    private DateOnly _from, _to;
    private bool _isLatest;
    // Of the categories: null for every kind of shared.
    private string? _kind;
    private readonly SpendingTable _table = new();

    public OwesPage()
    {
        InitializeComponent();
        foreach (var id in new[] { ByCategory, ByMonth, ByKind, Between })
        {
            var tab = new RadioButton { Tag = id, GroupName = "owes", Style = Ui.Style("SegmentStyle"), FontSize = 13, Padding = new Thickness(14, 4, 14, 4) };
            tab.Click += (_, _) =>
            {
                _view = id;
                Refresh();
            };
            Tabs.Children.Add(tab);
        }
        _table.Asked += (_, line) => Open(line);
        Data.Changed += OnDataChanged;
        Unloaded += (_, _) => Data.Changed -= OnDataChanged;
    }

    private static Workspace Data => AppServices.Workspace;

    private static string Partner => SharingText.Partner;

    public YearMonth ShownMonth => AppServices.Month;

    private sealed record ViewState(string View, string? Kind = null, List<string>? Open = null);

    public string SaveViewState() => ViewStates.Write(new ViewState(_view, _kind, [.. _table.Opened]));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is { View: ByCategory or ByMonth or ByKind or Between } view)
        {
            (_view, _kind) = (view.View, view.Kind);
            _table.Opened.UnionWith(view.Open ?? []);
        }
        Refresh();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Refresh();

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isNarrow != (_isNarrow = e.NewSize.Width < 900))
            Refresh();
        PlaceActions();
    }

    // Under the headline where there isn't room for both.
    private void PlaceActions()
    {
        Actions.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var isUnder = ActualWidth > 0 && ActualWidth - 110 < Actions.DesiredSize.Width + 380;
        Grid.SetRow(Actions, isUnder ? 1 : 0);
        Grid.SetColumn(Actions, isUnder ? 0 : 1);
        Hero.RowSpacing = isUnder ? 14 : 0;
    }

    private void OnSettings(object sender, RoutedEventArgs e) => App.MainWindow.Go(SettingsPage.Sharing);

    private async void OnAdd(object sender, RoutedEventArgs e) => Tell(await OwesDialogs.PaidAsync(month: Months.Shown));

    private void OnMonthChanged(object? sender, EventArgs e) => Refresh();

    private async void OnSettle(object sender, RoutedEventArgs e) => Tell(await OwesDialogs.SettleAsync());

    private async void OnExport(object sender, RoutedEventArgs e) => await ExportDialog.RunAsync(Months.Shown, Months.IsYear, isShared: true);

    private async void OnStart(object sender, RoutedEventArgs e) => Tell(await OwesDialogs.StartAsync());

    private void Tell(EventDone? done)
    {
        if (done is null)
            return;
        Done.Say(done.Text, done.Undo);
        Body.ChangeView(null, 0, null);
    }

    private static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";

    private void Refresh()
    {
        var all = Owed.For(Data);
        Months.Visibility = Ui.Show(all is not null);
        Months.Among = all?.Months.Select(m => m.Month).ToList();
        var month = Months.Shown;
        var owed = all is null ? null : Months.IsYear ? Owed.ForYear(Data, month.Year) : Owed.ForMonth(Data, month);
        Counted.Visibility = Ui.Show(owed is not null);
        Empty.Visibility = Ui.Show(owed is null);
        Title.Text = OwesText.Page;
        Subtitle.Text = owed is null ? "Shared costs and paying back"
            : $"Shared costs and paying back, counted from {EventText.LongDate(all!.Start.From)}" + (Data.Coverage.IsEmpty ? "" : $" · statements up to {EventText.LongDate(Data.Coverage.End)}");
        ShowKept(all);
        if (owed is null || all is null)
            return;
        _isLatest = Months.IsYear ? month.Year == all.Months[^1].Month.Year : month == all.Months[^1].Month;
        var end = Months.IsYear ? new DateOnly(month.Year, 12, 31) : new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        var newest = Data.Rows.Take(1).Select(r => r.Tx.Date).Append(all.Moves[0].Date).Max();
        (_from, _to) = (owed.Start.From, _isLatest && newest < end ? newest : end);
        if (_to < _from)
            _to = _from;
        // The balance is of all that came before as well, not only of this month.
        var until = all.Moves.Where(m => m.Date <= end).ToList();
        var settled = owed.Total == 0 ? until[0].Mark : null;
        // What is owed today first, whatever month is shown, as that is what "Settled up" is about.
        Headline.Text = OwesText.Says(all) + (_isLatest ? "" : " now");
        AtTheEnd.Text = $"{(settled is null ? OwesText.Were(owed.Total) : $"You and {Partner} were settled")} at the end of {Months.ShownLabel}.";
        AtTheEnd.Visibility = Ui.Show(!_isLatest);
        var added = all.Moves.Count(m => m.Added is not null);
        Basis.Text = all.Total == 0 && all.Moves[0].Mark is { } mark
            ? $"Settled up on {EventText.LongDate(mark.Date)}: {OwesText.HowSettled(mark)}. New shared costs count from here."
            : added == 0 ? $"From your statements only. Nothing added for {Partner} yet." : $"From your statements and {Count(added, "payment", "payments")} you added";
        AddText.Text = $"Add a payment {Partner} made";
        SettleButton.Visibility = Ui.Show(all.Total != 0);
        PlaceActions();
        ShowNotices(all);
        ShowSum(owed);
        var hasKinds = Data.Sharing.HasKinds;
        if (!hasKinds && _view == ByKind)
            _view = ByCategory;
        foreach (var tab in Tabs.Children.OfType<RadioButton>())
        {
            var id = (string)tab.Tag;
            tab.Content = id switch { ByCategory => "By category", ByMonth => "By month", ByKind => "By kind", _ => $"Payments between you ({owed.Moves.Count(m => m.Kind != OwedMoveKind.Start):N0})" };
            tab.Visibility = Ui.Show(id != ByKind || hasKinds);
            tab.IsChecked = id == _view;
        }
        Details.Children.Clear();
        if (_view == ByKind)
            ShowKinds(owed);
        else if (_view == Between)
            ShowMoves(owed);
        else if (_view == ByMonth)
            ShowMonths(all);
        else
            ShowCategories(owed);
    }

    // ------------------------------------------------------------------- what is left out

    private void ShowNotices(Owed owed)
    {
        Notices.Children.Clear();
        if (owed.Unsorted.Count > 0)
        {
            var rows = owed.Unsorted.Select(p => p.Row).Distinct().ToList();
            var (first, last) = (rows.Min(r => r.Tx.Date), rows.Max(r => r.Tx.Date));
            var (has, are) = rows.Count == 1 ? ("has", "It's") : ("have", "They're");
            Notice($"{Count(rows.Count, "payment", "payments")} from {EventText.Span(first, last)} {has} no Shared or Private yet, {OwesText.Sum(Math.Abs(owed.Unsorted.Sum(p => p.Whole)))} in all. {are} left out until you sort {(rows.Count == 1 ? "it" : "them")}.",
                "Sort in Transactions", rows);
        }
        if (owed.OtherCurrency.Count > 0)
        {
            var listed = string.Join("; ", owed.OtherCurrency.Take(2).Select(r => $"{r.Tx.Description}, {Money.Format(Math.Abs(r.Tx.Amount), r.Tx.Currency)} on {Ui.ShortDate(r.Tx.Date)}")) + (owed.OtherCurrency.Count > 2 ? $" and {owed.OtherCurrency.Count - 2:N0} more" : "");
            Notice($"{Count(owed.OtherCurrency.Count, "shared payment", "shared payments")} in another currency {(owed.OtherCurrency.Count == 1 ? "is" : "are")} left out: {listed}. Only payments in {owed.Currency} count here.", "Show in Transactions", owed.OtherCurrency);
        }
        Notices.Visibility = Ui.Show(Notices.Children.Count > 0);

        void Notice(string text, string link, IReadOnlyList<LedgerRow> rows)
        {
            var open = new Button { Content = link };
            open.Click += (_, _) => App.MainWindow.Go("review", new ReviewRequest(rows.Select(r => r.Id).ToList(), $"Left out of {OwesText.Page}", IsAnyMonth: true));
            Notices.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational, Message = text, ActionButton = open });
        }
    }

    // ------------------------------------------------------------------- the sum

    private void ShowSum(Owed owed)
    {
        Span.Text = $"{Ui.ShortDate(_from)} – {Ui.ShortDate(_to)}";
        Sum.Children.Clear();
        var isFirst = owed.Start == Data.Sharing.Start;
        Line("", "", owed.Start.Owed == 0 ? "Nothing was owed at the start" : owed.Start.Owed > 0 ? $"{Partner} owed you at the start" : $"You owed {Partner} at the start", $"On {EventText.LongDate(owed.Start.From)}{(isFirst ? "" : $", from {(Months.IsYear ? "the years" : "the months")} before")}", "", OwesText.Sum(owed.Start.Owed));
        var change = new HyperlinkButton { Content = $"Change what was owed on {Ui.ShortDate(owed.Start.From)}…", Style = Ui.Style("LinkStyle"), Margin = new Thickness(30, 0, 0, 0) };
        change.Click += OnStart;
        if (isFirst)
            Sum.Children.Add(change);
        var shared = Shared(owed.Shared, OwesText.Page, Span.Text);
        Line("", "", "Shared costs you paid from your own accounts", owed.Payments == 0 ? "None" : $"{Count(owed.Payments, "payment", "payments")} from {Listed(owed.Accounts)}", OwesText.Sum(owed.Paid), "", open: shared);
        Line("+", "plus", $"{Partner}'s share of them", Ratios(owed), "", OwesText.Sum(owed.Theirs), open: shared);
        var added = owed.CountOf(OwedMoveKind.Added);
        Line("−", "minus", $"Your share of what {Partner} paid", added == 0 ? "Nothing added" : $"{Count(added, "payment", "payments")} you added{ForUser(owed)}", added == 0 ? "" : $"of {OwesText.Sum(owed.Added)}", added == 0 ? "–" : OwesText.Sum(owed.AddedMine));
        Line("−", "minus", $"{Partner} paid you back", Transfers(owed, OwedMoveKind.PaidBack), "", owed.PaidBack == 0 ? "–" : OwesText.Sum(owed.PaidBack), open: Transferred(owed, OwedMoveKind.PaidBack, $"{Partner} paid you back"));
        Line("+", "plus", $"You paid {Partner}", Transfers(owed, OwedMoveKind.PaidPartner), "", owed.PaidPartner == 0 ? "–" : OwesText.Sum(owed.PaidPartner), open: Transferred(owed, OwedMoveKind.PaidPartner, $"You paid {Partner}"));
        if (owed.CountOf(OwedMoveKind.Settled) > 0)
            Line(owed.Settled > 0 ? "+" : "−", owed.Settled > 0 ? "plus" : "minus", "Settled up", Count(owed.CountOf(OwedMoveKind.Settled), "time", "times"), "", OwesText.Sum(Math.Abs(owed.Settled)));
        Line("=", "comes to", Outcome(owed.Total), "", "", OwesText.Sum(Math.Abs(owed.Total)), isTotal: true);
        if (owed.Joint != 0)
            Line("", "", "Paid from the joint account", "Shared, so it counts in Summary, but nobody owes anything for it.", OwesText.Sum(owed.Joint), "", isAside: true);

        void Line(string sign, string spoken, string label, string detail, string whole, string value, bool isTotal = false, bool isAside = false, Action? open = null)
        {
            var words = new StackPanel { Children = { Ui.Text(label, isTotal ? "BodyStrongTextBlockStyle" : isAside ? "MutedTextStyle" : "BodyTextBlockStyle") } };
            if (detail != "")
                words.Children.Add(Ui.Text(detail, "MutedCaptionStyle"));
            // Next to the share itself where there is no room for a column of its own.
            var second = new TextBlock { Text = whole, Style = Ui.Style("MutedFigureStyle") };
            var figure = new TextBlock { Text = value, Style = Ui.Style(isTotal ? "AmountStyle" : "FigureStyle") };
            var grid = Row([new(24), new(1, GridUnitType.Star), new(_isNarrow && value != "" ? 0 : 130), new(_isNarrow && value == "" ? 0 : 120), new(12)], Ui.Text(sign, "MutedTextStyle"), words, second, figure, Chevron(open));
            var name = string.Join(", ", new[] { spoken, label, detail, whole, value }.Where(t => t is not ("" or "–")));
            Sum.Children.Add(new Border { Style = Ui.Style("RowStyle"), BorderThickness = new Thickness(0, isTotal ? 1 : 0, 0, 0), Child = Opening(grid, name, new Thickness(0, 8, 0, 8), open) });
        }
    }

    // ------------------------------------------------------------- what a figure is made of

    private static FontIcon Chevron(Action? open) => new() { Glyph = "\uE76C", FontSize = 10, Opacity = open is null ? 0 : 1 };

    // A line that opens its payments is a button as a whole.
    private static FrameworkElement Opening(Grid grid, string? name, Thickness padding, Action? open)
    {
        if (open is null)
        {
            grid.Padding = padding;
            if (name is not null)
                AutomationProperties.SetName(grid, name);
            return grid;
        }
        var button = new Button { Style = Ui.Style("LineButtonStyle"), Content = grid, Padding = padding, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(button, $"{name}. Show these transactions");
        ToolTipService.SetToolTip(button, "Show these transactions");
        button.Click += (_, _) => open();
        return button;
    }

    // Grouped, as the question is mostly which categories are among them.
    private static Action? Shared(IReadOnlyList<LedgerPart> parts, string label, string period, string? kind = null) => parts.Count == 0 ? null
        : () => App.MainWindow.Go("review", new ReviewRequest(parts.Select(p => p.Row.Id).Distinct().ToList(), label, IsAnyMonth: true, WithTransfers: true,
            Filter: new RowFilter(Tag: kind is null ? RowFilter.Divided : RowFilter.OfKind(kind)), GroupBy: GroupBy.Category, Period: period));

    private Action? Transferred(Owed owed, OwedMoveKind move, string label) => owed.Moves.Where(m => m.Kind == move).Select(m => m.Row!.Id).ToList() is { Count: > 0 } ids
        ? () => App.MainWindow.Go("review", new ReviewRequest(ids, label, IsAnyMonth: true, WithTransfers: true, Period: Span.Text)) : null;

    private static string Listed(IReadOnlyList<string> names) => names.Count <= 1 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    private static string Transfers(Owed owed, OwedMoveKind kind)
    {
        var rows = owed.Moves.Where(m => m.Kind == kind).Select(m => m.Row!).ToList();
        return rows.Count == 0 ? "No transfers" : $"{Count(rows.Count, "transfer", "transfers")} {(kind == OwedMoveKind.PaidBack ? "to" : "from")} {Listed(rows.Select(r => r.Tx.Account).Distinct().ToList())}";
    }

    private string Outcome(decimal total) => total == 0 ? "Even" : _isLatest ? total > 0 ? $"{Partner} owes you" : $"You owe {Partner}" : total > 0 ? $"{Partner} owed you at {(Months.IsYear ? "year" : "month")} end" : $"You owed {Partner} at {(Months.IsYear ? "year" : "month")} end";

    private static string ForUser(Owed owed) => owed.Kinds.FirstOrDefault(k => k.Kind.Id == Sharing.ForUser) is { } all ? $" · {all.Kind.Name}: {OwesText.Sum(all.Mine)} in full" : "";

    private string Ratios(Owed owed)
    {
        var used = owed.Kinds.Where(k => k.Theirs != 0 && k.Kind.Id != Sharing.ForPartner).Select(k => k.Kind).ToList();
        var forPartner = owed.Kinds.FirstOrDefault(k => k.Kind.Id == Sharing.ForPartner) is { } all ? [$"{all.Kind.Name}: {OwesText.Sum(all.Theirs)} in full"] : Array.Empty<string>();
        return string.Join(" · ", (used.Any(k => k.Between(_from, _to).Count > 2) ? ["Each payment at the ratio of its own date"]
            : used.Select(k => $"{(Data.Sharing.HasKinds ? k.Name + ": your share " : "Your share ")}{SharingText.In(k, _from, _to)}")).Concat(forPartner));
    }

    // ------------------------------------------------------------------- the tables

    private static Grid Row(GridLength[] widths, params FrameworkElement[] cells)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < widths.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = widths[i] });
            Grid.SetColumn(cells[i], i);
            cells[i].VerticalAlignment = VerticalAlignment.Center;
            cells[i].Visibility = Ui.Show(widths[i].Value > 0);
            grid.Children.Add(cells[i]);
        }
        return grid;
    }

    private void Table(GridLength[] widths, string[] heads, IEnumerable<(string Spoken, FrameworkElement[] Cells, Action? Open)> rows)
    {
        Add(heads.Select((h, i) => (FrameworkElement)new TextBlock { Text = h, Style = Ui.Style("ColumnHeadStyle"), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right }).ToArray(), 6, null, null);
        foreach (var (spoken, cells, open) in rows)
            Add(cells, 9, spoken, open);

        void Add(FrameworkElement[] cells, double space, string? spoken, Action? open) =>
            Details.Children.Add(new Border { Style = Ui.Style("RowStyle"), Child = Opening(Row([.. widths, new(12)], [.. cells, Chevron(open)]), spoken, new Thickness(16, space, 16, space), open) });
    }

    private static TextBlock Figure(string text, string style = "FigureStyle") => new() { Text = text, Style = Ui.Style(style) };

    private static string Or(decimal amount) => amount == 0 ? "–" : OwesText.Sum(amount);

    private void ShowMonths(Owed owed)
    {
        GridLength wide = new(120);
        Table([new(1, GridUnitType.Star), wide, wide, _isNarrow ? new(0) : new(140), wide, wide],
            ["Month", "Shared, you paid", $"{Partner}'s share", $"{Partner} paid · your share", "Paid back", "At month end"],
            owed.Months.Reverse().Select(m =>
            {
                var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Ui.Text(m.Month.Label, "BodyStrongTextBlockStyle") } };
                var ratios = string.Join(" ", m.ChangedKinds.Select(k => $"{(Data.Sharing.HasKinds ? k.Name : "Your share")} was {SharingText.In(k, new(m.Month.Year, m.Month.Month, 1), new(m.Month.Year, m.Month.Month, DateTime.DaysInMonth(m.Month.Year, m.Month.Month)))}."));
                if (ratios != "")
                {
                    var badge = new Border { Style = Ui.Style("PillStyle"), Child = Ui.Text("2 ratios", "CaptionTextBlockStyle") };
                    ToolTipService.SetToolTip(badge, ratios + " Each payment uses the ratio of its own date.");
                    title.Children.Add(badge);
                }
                var sub = Count(m.Payments, "payment", "payments") + (m.AddedCount == 0 ? "" : $" · {m.AddedCount:N0} added") + (m.Settled == 0 ? "" : " · settled up");
                FrameworkElement[] cells =
                [
                    new StackPanel { Children = { title, Ui.Text(sub, "MutedCaptionStyle") } },
                    Figure(Or(m.Paid)), Figure(Or(m.Theirs)), Figure(m.AddedCount == 0 ? "–" : $"{OwesText.Sum(m.Added)} · {OwesText.Sum(m.AddedMine)}"), Figure(Or(m.PaidBack)), Figure(OwesText.Sum(m.End), "AmountStyle"),
                ];
                return ($"{m.Month.Label}, {sub}, you paid {OwesText.Sum(m.Paid)}, {Partner}'s share {OwesText.Sum(m.Theirs)}, paid back {OwesText.Sum(m.PaidBack)}, at month end {OwesText.Says(m.End)}. {ratios}", cells, Shared(owed.Shared.Where(p => YearMonth.Of(p.Row.Tx.Date) == m.Month).ToList(), OwesText.Page, m.Month.Label));
            }));
        Foot($"\"At month end\" is what {Partner} owes you after that month. A minus sign means you owe {Partner}.");
    }

    private void Foot(string text)
    {
        var foot = Ui.Text(text, "MutedCaptionStyle");
        foot.Margin = new Thickness(16, 10, 16, 14);
        Details.Children.Add(foot);
    }

    // As Summary has it for a month, with the partner's share instead of the user's.
    private void ShowCategories(Owed owed)
    {
        // The table is about what the user paid, and none of that is for the user alone.
        var ofShared = owed.Kinds.Where(k => k.Kind.Id != Sharing.ForUser).Select(k => k.Kind).ToList();
        if (ofShared.All(k => k.Id != _kind))
            _kind = null;
        var spending = owed.ByCategory(Data.Tree, Data.Sharing, _kind);
        var sum = new TextBlock { Text = $"{Partner}'s share {OwesText.Sum(spending.Total)} of {OwesText.Sum(spending.WholeShared)}", Style = Ui.Style("MutedCaptionStyle"), VerticalAlignment = VerticalAlignment.Center };
        var top = new Grid { ColumnSpacing = 16, Padding = new Thickness(16, 0, 16, 10), ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Children = { sum } };
        Grid.SetColumn(sum, 1);
        if (ofShared.Count > 1)
        {
            // Names can be long, and there can be many kinds.
            var kinds = new ComboBox { ItemsSource = ofShared.Select(k => k.Name).Prepend("All shared costs").ToList(), SelectedIndex = ofShared.FindIndex(k => k.Id == _kind) + 1, MinWidth = 200 };
            AutomationProperties.SetName(kinds, "Kind of shared");
            kinds.SelectionChanged += (_, _) =>
            {
                _kind = kinds.SelectedIndex > 0 ? ofShared[kinds.SelectedIndex - 1].Id : null;
                DispatcherQueue.Later(Refresh);
            };
            top.Children.Add(kinds);
        }
        Details.Children.Add(top);
        _table.Show(spending, new SpendingColumns(false, ShowsMine: true, Shared: "Whole cost", Total: $"{Partner}'s share"));
        Details.Children.Add(_table);
        Foot(spending.Parts.Count == 0 ? $"No shared costs in {Months.ShownLabel}." : "Shared costs you paid from your own accounts." + (owed.CountOf(OwedMoveKind.Added) == 0 ? "" : $" What {Partner} paid is under Payments between you."));
    }

    private void Open(SpendingLine line)
    {
        var ids = line.Parts.Select(p => p.Row.Id).Distinct().ToList();
        App.MainWindow.Go("review", line.Id == "" ? new ReviewRequest(ids, line.Name, IsAnyMonth: true, WithTransfers: true, Filter: new RowFilter(line.Parts[0].CategoryId ?? RowFilter.None, RowFilter.OfKind(line.Parts[0].KindId!)), Period: Span.Text)
            : new ReviewRequest(ids, OwesText.Page, IsAnyMonth: true, WithTransfers: true, Filter: new RowFilter(line.Id, _kind is null ? RowFilter.Divided : RowFilter.OfKind(_kind)), Period: Span.Text));
    }

    private void ShowKinds(Owed owed)
    {
        GridLength wide = new(140);
        var rows = owed.Kinds.Select(k => ($"{k.Kind.Name}, {SharingText.Pair(k.Kind.On(_to).Mine)}, comes to {OwesText.Sum(k.Theirs - k.Mine)}", new FrameworkElement[]
        {
            Ui.Text(k.Kind.Name, "BodyStrongTextBlockStyle"), Figure(SharingText.Pair(k.Kind.On(_to).Mine), "MutedFigureStyle"), Figure(Or(k.Theirs)), Figure(Or(k.Mine)), Figure(OwesText.Sum(k.Theirs - k.Mine), "AmountStyle"),
        }, Shared(owed.Shared.Where(p => p.KindId == k.Kind.Id).ToList(), OwesText.Page, Span.Text, k.Kind.Id))).ToList();
        void Extra(string label, string note, decimal amount, bool isTotal = false) => rows.Add(($"{label}, {OwesText.Sum(amount)}",
            [Ui.Text(label, isTotal ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle"), Figure(note, "MutedFigureStyle"), Figure(""), Figure(""), Figure(OwesText.Sum(amount), isTotal ? "AmountStyle" : "FigureStyle")], null));
        if (owed.Start.Owed != 0)
            Extra("Owed at the start", "", owed.Start.Owed);
        Extra("Paid back", "Not by kind", owed.PaidPartner - owed.PaidBack);
        if (owed.CountOf(OwedMoveKind.Settled) > 0)
            Extra("Settled up", "Not by kind", owed.Settled);
        Extra(Outcome(owed.Total), "", Math.Abs(owed.Total), isTotal: true);
        Table([new(1, GridUnitType.Star), _isNarrow ? new(0) : new(190), wide, wide, wide], ["Kind", _isLatest ? "Ratio" : $"Ratio at {(Months.IsYear ? "year" : "month")} end", $"{Partner}'s share of yours", $"Your share of {Partner}'s", "Comes to"], rows);
        Foot("A minus sign takes away from what is owed to you.");
    }

    private void ShowMoves(Owed owed)
    {
        // What a later month starts with isn't a move, but what is left of the months before.
        var moves = owed.Moves.Where(m => m.Kind != OwedMoveKind.Start || owed.Start == Data.Sharing.Start).ToList();
        foreach (var move in moves)
            AddMove(Details, move);
        if (moves.Count == 0)
            Foot($"No payments between you in {Months.ShownLabel}.");
    }

    /// <param name="why">Why it isn't in the balance.</param>
    private void AddMove(StackPanel list, OwedMove move, string? why = null)
    {
        var (glyph, title, sub) = move switch
        {
            { Added: { } p } => ("\uE70F", p.What, $"{Partner} paid · added by you" + (Data.Sharing.Find(Data.Sharing.Resolve(p.KindId)) is { } kind && (Data.Sharing.HasKinds || kind.Id == Sharing.ForUser) ? $" · {(kind.Id == Sharing.ForUser ? "for you alone" : kind.Name)}" : "") + (Data.Tree.Leaf(p.CategoryId) is { } leaf ? $" · {Data.Tree.ShortPath(leaf.Id)}" : " · no category, so not in Summary") + (why is null ? "" : $" · {why}")),
            { Row: { } r } => ("\uE8AB", OwesText.Direction(r.Tx.Amount), string.Join(" · ", new[] { r.Tx.Description, r.Tx.BankCategory, r.Tx.Account }.Where(t => t != "").Distinct())),
            { Mark: { } m } => ("\uE73E", "Settled up", $"{OwesText.HowSettled(m)} · marked by you"),
            _ => ("\uE7C1", "The count starts here", move.Effect == 0 ? $"At {OwesText.Sum(0)}. Earlier payments don't count." : $"{OwesText.Says(move.Effect)}. Earlier payments don't count."),
        };
        var amount = move.Added?.Amount ?? Math.Abs(move.Effect);
        var shownAmount = move.Added is { } typed ? Money.Format(amount, typed.Currency) : OwesText.Sum(amount);
        var figures = new StackPanel { Children = { Figure(shownAmount, "AmountStyle") } };
        if (move.Added is not null && why is null)
            figures.Children.Add(new TextBlock { Text = Data.Sharing.Resolve(move.Added.KindId) == Sharing.ForUser ? "all of it yours" : $"your share {OwesText.Sum(-move.Effect)}", Style = Ui.Style("MutedCaptionStyle"), HorizontalAlignment = HorizontalAlignment.Right });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        void Button(string text, Func<Task<EventDone?>> run)
        {
            var link = new HyperlinkButton { Content = text, Style = Ui.Style("LinkStyle") };
            AutomationProperties.SetName(link, $"{text.TrimEnd('…')}: {title}, {Ui.ShortDate(move.Date)}");
            link.Click += async (_, _) => Tell(await run());
            buttons.Children.Add(link);
        }
        if (move.Added is { } payment)
        {
            Button("Edit…", () => OwesDialogs.PaidAsync(payment));
            Button("Delete", () => Task.FromResult<EventDone?>(OwesDialogs.Delete(payment)));
        }
        else if (move.Row is { } row)
            Button("Not paying back", () => Task.FromResult<EventDone?>(OwesText.NotPayBack([row])));
        else if (move.Mark is { } mark)
            Button("Undo", () => Task.FromResult<EventDone?>(Unsettle(mark)));
        else
            Button("Change…", () => OwesDialogs.StartAsync());
        var words = new StackPanel { Children = { Ui.Text(title), Ui.Text(sub, "MutedCaptionStyle") } };
        var grid = Row([new(84), new(24), new(1, GridUnitType.Star), new(150), new(130)], Ui.Text(move.Date.Year == DateTime.Today.Year ? Ui.ShortDate(move.Date) : EventText.LongDate(move.Date), "CaptionTextBlockStyle"),
            new FontIcon { Glyph = glyph, FontSize = 14 }, words, figures, buttons);
        AutomationProperties.SetName(grid, $"{EventText.LongDate(move.Date)}, {title}, {sub}, {shownAmount}");
        grid.Padding = new Thickness(16, 8, 16, 8);
        // Stripes for what isn't in any statement. The words say it too.
        list.Children.Add(new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(0), Child = move.Added is null ? grid : new Grid { Children = { new HatchedBar { IsEvent = false, Opacity = 0.18 }, grid } } });
    }

    // What the user added and isn't in the balance. It can still count in Summary, and is changed or deleted only here.
    private void ShowKept(Owed? owed)
    {
        var counted = owed?.Moves.Select(m => m.Added?.Id).OfType<string>().ToHashSet() ?? [];
        var kept = Data.PartnerPayments.Where(p => !counted.Contains(p.Id)).ToList();
        KeptCard.Visibility = Ui.Show(kept.Count > 0);
        Kept.Children.Clear();
        if (kept.Count == 0)
            return;
        var title = Ui.Text($"Payments {Partner} made that aren't in the balance", "BodyStrongTextBlockStyle");
        title.Margin = new Thickness(16, 0, 16, 8);
        Kept.Children.Add(title);
        foreach (var payment in kept)
        {
            var why = owed is null ? "nothing is counted now" : payment.Currency != owed.Currency ? $"only {owed.Currency} counts in the balance"
                : payment.Date < owed.Start.From ? $"before the count starts on {EventText.LongDate(owed.Start.From)}" : "its kind became Private";
            AddMove(Kept, new OwedMove(OwedMoveKind.Added, payment.Date, 0, Added: payment), why);
        }
    }

    private static EventDone Unsettle(SettleMark mark)
    {
        var undo = Data.RemoveSettleMark(mark.Id);
        return new EventDone($"The mark of {EventText.LongDate(mark.Date)} is gone.{OwesText.Now()}", undo);
    }

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        switch (step)
        {
            case "open" when Owed.ForMonth(Data, Months.Shown)!.ByCategory(Data.Tree, Data.Sharing, _kind).Children is [var first, ..]: _table.Opened.UnionWith([first.Id, first.Children[0].Id]); Refresh(); break;
            case "year": AppServices.IsYear = true; Refresh(); break;
            case "kind": _kind = Data.Sharing.Usual!.Id; Refresh(); break;
            case ByCategory or ByMonth or ByKind or Between: _view = step; Refresh(); break;
            case "add": _ = OwesDialogs.PaidAsync(month: Months.Shown); break;
            case "edit": _ = OwesDialogs.PaidAsync(Data.PartnerPayments[0]); break;
            case "start": _ = OwesDialogs.StartAsync(); break;
            case "owed": _ = OwesDialogs.StartAsync(370); break;
            case "settle": _ = OwesDialogs.SettleAsync(); break;
            case "settled": Tell(OwesDialogs.Settle(Data.Rows[0].Tx.Date, Owed.For(Data, until: Data.Rows[0].Tx.Date)!.Total, false)); break;
            case "delete": Tell(OwesDialogs.Delete(Data.PartnerPayments[0])); break;
            case "bottom": Body.ChangeView(null, 10000, null, true); break;
        }
        return Task.CompletedTask;
    }
#endif
}
