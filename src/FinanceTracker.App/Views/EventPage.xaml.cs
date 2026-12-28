using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

namespace FinanceTracker.App.Views;

/// <param name="Done">What was just done to it, to say there.</param>
internal sealed record EventRequest(string EventId, EventDone? Done = null);

/// <summary>One event: what it cost, when, and the payments in it.</summary>
public sealed partial class EventPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private const double Tallest = 118;

    private string? _eventId;
    private EventSummary? _event;
    private bool _isNarrow;

    public EventPage()
    {
        InitializeComponent();
        Data.Changed += OnDataChanged;
        Unloaded += (_, _) => Data.Changed -= OnDataChanged;
    }

    private static Workspace Data => AppServices.Workspace;

    public YearMonth ShownMonth => AppServices.Month;

    private sealed record ViewState(string? EventId);

    public string SaveViewState() => ViewStates.Write(new ViewState(_eventId));

    public void RestoreViewState(string state)
    {
        _eventId = ViewStates.Read<ViewState>(state)?.EventId ?? _eventId;
        Refresh();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var request = e.Parameter as EventRequest;
        _eventId = request?.EventId;
        Refresh();
        if (request?.Done is { IsTold: false } done)
        {
            done.IsTold = true;
            // Undoing what made the event leaves nothing to show here.
            Done.Say(done.Text, done.Undo, afterUndo: LeaveWhenGone);
        }
    }

    private static void GoToList(EventDone? done = null) => App.MainWindow.Go("events", done);

    private void LeaveWhenGone()
    {
        if (_event is null)
            GoToList();
    }

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isNarrow == (_isNarrow = e.NewSize.Width < 1040))
            return;
        Refresh();
    }

    private void OnEvents(object sender, RoutedEventArgs e) => GoToList();

    private void OnAdd(object sender, RoutedEventArgs e) => App.MainWindow.Go("event.edit", new EventEditRequest(_event!.Event.Id));

    private async void OnRename(object sender, RoutedEventArgs e)
    {
        if (await EventDialogs.RenameAsync(_event!) is { } done)
            Done.Say(done.Text, done.Undo);
    }

    private async void OnMerge(object sender, RoutedEventArgs e)
    {
        if (await EventDialogs.MergeAsync(_event!) is { } merged)
            App.MainWindow.Go("event", new EventRequest(merged.TargetId, merged.Done));
    }

    private void ShowKind()
    {
        var sharing = Data.Sharing;
        KindButton.Visibility = Ui.Show(sharing.HasKinds);
        if (!sharing.HasKinds)
            return;
        var now = _event!.Event.Kind is { } chosen ? sharing.Find(sharing.Resolve(chosen)) : null;
        KindButton.Content = now is null ? "Shared as usual" : $"Shared as {now.Name}";
        var menu = new MenuFlyout();
        foreach (var kind in sharing.Kinds.Prepend(null))
        {
            var item = new RadioMenuFlyoutItem { Text = kind is null ? "As usual for each category" : kind.Name, GroupName = "kind", IsChecked = kind == now };
            item.Click += (_, _) => Done.Say(kind is null ? $"Shared payments of {_event!.Event.Name} are what is usual for their category." : $"Shared payments of {_event!.Event.Name} are {kind.Name} now, except where you picked another kind.",
                Data.SetEventKind(_event.Event.Id, kind?.Id));
            menu.Items.Add(item);
        }
        KindButton.Flyout = menu;
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (await EventDialogs.DeleteAsync(_event!) is { } done)
            GoToList(done);
    }

    private void Refresh()
    {
        _event = EventSummary.For(Data, _eventId);
        Body.Visibility = Ui.Show(_event is not null);
        Gone.Visibility = Ui.Show(_event is null);
        if (_event is not { } summary)
            return;
        var (name, count) = (summary.Event.Name, summary.Payments.Count);
        var isEmpty = count == 0;
        Title.Text = name;
        ShowKind();
        Subtitle.Text = isEmpty ? "No payments yet" : $"{EventText.Span(summary)} · {EventText.Payments(count)}";
        Figures.Visibility = Ui.Show(!isEmpty);
        NoPayments.Visibility = Ui.Show(isEmpty);
        MergeButton.IsEnabled = Data.Events.All.Count > 1;
        ToolTipService.SetToolTip(AddButton, $"Find payments by date or merchant and add them to {name}.");
        ToolTipService.SetToolTip(RenameButton, $"Rename {name}. Its payments stay in it.");
        ToolTipService.SetToolTip(MergeButton, $"Move {(isEmpty ? "what is in it" : count == 1 ? "the payment" : $"all {count:N0} payments")} of {name} into another event, then remove {name}.");
        ToolTipService.SetToolTip(DeleteButton, "Remove the event." + (isEmpty ? "" : count == 1 ? " Its payment keeps its category and month." : $" Its {count:N0} payments keep their categories and months."));
        if (isEmpty)
            return;
        ShowTotal(summary);
        ShowDates(summary);
        ShowMonths(summary);
        ShowCategories(summary);
        ShowPayments(summary);
        // Side by side only where there is room for both.
        CategoryColumn.Width = new GridLength(_isNarrow ? 0 : 2, GridUnitType.Star);
        CategoryColumn.MinWidth = _isNarrow ? 0 : 460;
        Grid.SetRow(CategoryCard, _isNarrow ? 1 : 0);
        Grid.SetColumn(CategoryCard, _isNarrow ? 0 : 1);
        Charts.ColumnSpacing = _isNarrow ? 0 : 12;
    }

    private void ShowTotal(EventSummary summary)
    {
        TotalCard.Children.Clear();
        TotalCard.Children.Add(Ui.Text("Total", "MutedCaptionStyle"));
        var total = Ui.Text(Money.Spent(summary.Total), summary.Total < 0 ? "IncomingKpiStyle" : "KpiStyle");
        total.FontSize = 26;
        total.LineHeight = 34;
        TotalCard.Children.Add(total);
        if (Data.SharesCosts)
        {
            var split = summary.Split;
            TotalCard.Children.Add(EventBars.Of(1, [(split.Shared, "SharedBarStyle"), (split.Private, "PrivateBarStyle"), (split.Untagged, "UntaggedBarStyle")], 8));
            var legend = new WrapPanel();
            legend.Children.Add(new TagLabel { Text = Tags.Shared, FontSize = 12 }.With(Money.Spent(split.Shared)));
            legend.Children.Add(new TagLabel { Text = Tags.Private, FontSize = 12 }.With(Money.Spent(split.Private)));
            if (split.Untagged != 0)
                legend.Children.Add(Ui.Text($"Not tagged {Money.Spent(split.Untagged)}", "CaptionTextBlockStyle"));
            TotalCard.Children.Add(legend);
        }
        if (summary.OtherCurrency is { Count: > 0 } other)
        {
            TotalCard.Children.Add(Ui.Text($"Not in it: {EventText.Payments(other.Count)} in another currency without an exchange rate, "
                + string.Join(" and ", other.GroupBy(p => p.Currency).Select(g => EventText.Amount(g.Sum(p => p.Amount), g.Key))) + ".", "CaptionTextBlockStyle"));
        }
        TotalCard.Children.Add(Ui.Text(summary.Uncategorized == 0 ? "Already counted in each month's spending."
            : $"{Money.Spent(summary.Uncategorized)} of it is Uncategorized, so it isn't in its month's spending yet.", "MutedCaptionStyle"));
    }

    private void ShowDates(EventSummary summary)
    {
        Dates.Children.Clear();
        Dates.ColumnDefinitions.Clear();
        var (first, last) = (summary.Payments[0], summary.Payments[^1]);
        Item(EventText.LongDate(first.Date), "First payment", Says(first));
        if (summary.Busiest is { } busiest)
            Item(busiest.Month.Label, "Busiest month", $"{EventText.Payments(busiest.Payments)} · {Money.Spent(busiest.Total)}");
        Item(EventText.LongDate(last.Date), "Last payment", Says(last));

        static string Says(EventPayment payment) => $"{payment.Row.Tx.Description} · {(payment.Amount > 0 && payment.Parts[0].SectionId == CategoryTree.Spending ? "refund " : "")}{EventText.Amount(payment.Amount, payment.Currency)}";

        void Item(string value, string label, string note)
        {
            var head = Ui.Text(value, "BodyStrongTextBlockStyle");
            (head.FontSize, head.LineHeight) = (18, 24);
            var detail = Ui.Text(note, "MutedCaptionStyle");
            (detail.TextWrapping, detail.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            ToolTipService.SetToolTip(detail, note);
            var item = new StackPanel { Spacing = 2, Children = { head, Ui.Text(label, "CaptionTextBlockStyle"), detail } };
            Grid.SetColumn(item, Dates.ColumnDefinitions.Count);
            Dates.ColumnDefinitions.Add(new ColumnDefinition());
            Dates.Children.Add(item);
        }
    }

    // One column a month, the empty ones too: the gaps are what make payments spread over two years readable.
    private void ShowMonths(EventSummary summary)
    {
        Months.Children.Clear();
        Months.ColumnDefinitions.Clear();
        Months.RowDefinitions.Clear();
        foreach (var height in new[] { new GridLength(Tallest + 20), new GridLength(1), GridLength.Auto, GridLength.Auto })
            Months.RowDefinitions.Add(new RowDefinition { Height = height });
        var months = summary.Months;
        Months.ColumnSpacing = months.Count > 24 ? 2 : 6;
        BackLegend.Visibility = Ui.Show(months.Any(m => m.Total < 0));
        var most = (double)months.Max(m => Math.Abs(m.Total));
        for (var i = 0; i < months.Count; i++)
        {
            var month = months[i];
            var bar = most == 0 ? 0 : (double)Math.Abs(month.Total) / most * Tallest;
            Months.ColumnDefinitions.Add(new ColumnDefinition());
            var hasFigures = months.Count <= 14;
            var up = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4 };
            if (hasFigures)
                up.Children.Add(Label(month.Payments == 0 ? "–" : month.Total > 0 ? $"{month.Total:N0}" : ""));
            if (month.Total > 0)
                up.Children.Add(new Rectangle { Height = Math.Max(3, bar), MaxWidth = 34, HorizontalAlignment = HorizontalAlignment.Stretch, Style = Ui.Style(month == summary.Busiest ? "EventBarStyle" : "SpendBarStyle") });
            Put(up, 0, i);
            var down = new StackPanel { Spacing = 2 };
            if (month.Total < 0)
            {
                down.Children.Add(new Rectangle { Height = Math.Max(4, bar), MaxWidth = 34, HorizontalAlignment = HorizontalAlignment.Stretch, Style = Ui.Style("IncomeBarStyle") });
                if (hasFigures)
                    down.Children.Add(Label($"+{-month.Total:N0}", "RefundFigureStyle"));
            }
            if (hasFigures || month.Month.Month % 3 == 1)
                down.Children.Add(Label(hasFigures ? month.Month.Name[..3] : month.Month.Name[..1]));
            Put(down, 2, i);
            // The whole column says what it is, also where the bar is small or missing.
            var hover = new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            Grid.SetRowSpan(hover, 3);
            ToolTipService.SetToolTip(hover, month.Payments == 0 ? $"{month.Month.Label}: no payments" : $"{month.Month.Label}: {Money.Spent(month.Total)}, {EventText.Payments(month.Payments)}");
            Put(hover, 0, i);
            if (i == 0 || month.Month.Month == 1)
            {
                var year = Ui.Text($"{month.Month.Year}", "MutedCaptionStyle");
                year.TextWrapping = TextWrapping.NoWrap;
                var mark = new Border { Style = Ui.Style("RowStyle"), BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Padding = new Thickness(i == 0 ? 0 : 6, 0, 0, 0), Margin = new Thickness(0, 4, 0, 0), Child = year };
                // Up to the next year's first month.
                Grid.SetColumnSpan(mark, Math.Min(months.Count - i, 13 - month.Month.Month));
                Put(mark, 3, i);
            }
        }
        var axis = new Rectangle { Style = Ui.Style("ChartLineStyle") };
        Grid.SetColumnSpan(axis, months.Count);
        Put(axis, 1, 0);
        AutomationProperties.SetName(Months, "Per month: " + string.Join(", ", months.Select(m => $"{m.Month.Label} {Money.Spent(m.Total)}")));

        void Put(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Months.Children.Add(element);
        }

        static TextBlock Label(string text, string style = "MutedCaptionStyle") => new()
        {
            Text = text, Style = Ui.Style(style), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
        };
    }

    private void ShowCategories(EventSummary summary)
    {
        Categories.Children.Clear();
        var most = summary.Categories.Select(c => c.Split.Total).Append(0).Max();
        var isSplit = Data.SharesCosts;
        if (isSplit)
        {
            var head = Columns();
            foreach (var (text, i) in new[] { "", "", "Shared", "Private", "Total" }.Select((t, i) => (t, i)))
                Cell(head, i, new TextBlock { Text = text, Style = Ui.Style("ColumnHeadStyle"), HorizontalAlignment = HorizontalAlignment.Right });
            Categories.Children.Add(new Border { Padding = new Thickness(16, 0, 16, 4), Child = head });
        }
        foreach (var category in summary.Categories)
        {
            var row = Columns();
            var name = Ui.Text(category.Name, "BodyStrongTextBlockStyle");
            var under = Ui.Text(string.Join(" · ", category.Subcategories), "MutedCaptionStyle");
            (name.TextWrapping, name.TextTrimming, under.TextWrapping, under.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            under.Visibility = Ui.Show(under.Text != "");
            ToolTipService.SetToolTip(under, under.Text);
            Cell(row, 0, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, under } });
            var split = category.Split;
            Cell(row, 1, EventBars.Of(most == 0 ? 0 : split.Total / most, isSplit ? [(split.Shared, "SharedBarStyle"), (split.Private, "PrivateBarStyle"), (split.Untagged, "UntaggedBarStyle")] : [(1, "SpendBarStyle")], 10));
            if (isSplit)
            {
                Cell(row, 2, Figure(split.Shared, "MutedFigureStyle"));
                Cell(row, 3, Figure(split.Private, "MutedFigureStyle"));
            }
            Cell(row, 4, Figure(split.Total, split.Total < 0 ? "IncomingAmountStyle" : "AmountStyle"));
            Categories.Children.Add(new Border { Style = Ui.Style("RowStyle"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 6, 16, 6), MinHeight = 42, Child = row });
        }

        static TextBlock Figure(decimal amount, string style) => new() { Text = amount == 0 ? "–" : Money.Spent(amount), Style = Ui.Style(style), FontSize = style == "MutedFigureStyle" ? 12 : 14, VerticalAlignment = VerticalAlignment.Center };

        Grid Columns() => new()
        {
            ColumnSpacing = 10,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(120) }, new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(isSplit ? 76 : 0) },
                new ColumnDefinition { Width = new GridLength(isSplit ? 66 : 0) }, new ColumnDefinition { Width = new GridLength(84) },
            },
        };
    }

    private static void Cell(Grid row, int column, FrameworkElement cell)
    {
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private void ShowPayments(EventSummary summary)
    {
        Payments.Children.Clear();
        foreach (var month in summary.Payments.GroupBy(p => p.Row.Month))
        {
            var total = summary.Months.First(m => m.Month == month.Key);
            var head = PaymentColumns();
            var title = Ui.Text(month.Key.Label, "BodyStrongTextBlockStyle");
            Grid.SetColumnSpan(title, 2);
            Cell(head, 0, title);
            var count = Ui.Text(EventText.Payments(month.Count()), "MutedCaptionStyle");
            (count.HorizontalAlignment, count.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Center);
            Grid.SetColumnSpan(count, 2);
            Cell(head, 2, count);
            Cell(head, 4, new TextBlock { Text = Money.Spent(total.Total), Style = Ui.Style("AmountStyle") });
            Payments.Children.Add(new Border { Style = Ui.Style("GroupRowStyle"), Padding = new Thickness(16, 10, 16, 10), Child = head });
            foreach (var payment in month)
                Payments.Children.Add(PaymentRow(payment));
        }
    }

    private Grid PaymentColumns() => new()
    {
        ColumnSpacing = 12,
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(58) }, new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) },
            new ColumnDefinition { Width = new GridLength(!Data.SharesCosts ? 0 : _isNarrow ? 28 : 84) }, new ColumnDefinition { Width = new GridLength(110) }, new ColumnDefinition { Width = new GridLength(32) },
        },
    };

    private Border PaymentRow(EventPayment payment)
    {
        var tx = payment.Row.Tx;
        var row = PaymentColumns();
        Cell(row, 0, new TextBlock { Text = Ui.ShortDate(tx.Date), Style = Ui.Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        var name = Ui.Text(tx.Description, "BodyStrongTextBlockStyle");
        var detail = Ui.Text(EventText.Detail(payment.Row) + (payment.Parts.Count < payment.Row.Parts.Count ? $" · part of {EventText.Amount(tx.Amount, tx.Currency)}" : "") + (payment.IsConverted ? $" · {EventText.Amount(payment.Original, tx.Currency)}, converted" : ""), "MutedCaptionStyle");
        var category = EventText.Category(payment.Parts);
        var path = Ui.Text(category, "CaptionTextBlockStyle");
        foreach (var text in new[] { name, detail, path })
            (text.TextWrapping, text.TextTrimming, text.VerticalAlignment) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, VerticalAlignment.Center);
        ToolTipService.SetToolTip(path, category);
        Cell(row, 1, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } });
        Cell(row, 2, path);
        if (Data.SharesCosts && payment.Parts.Where(p => CategoryTree.HasTags(p.SectionId)).Select(p => p.Tag).Distinct().ToList() is [{ } tag])
        {
            var label = new TagLabel { Text = tag, FontSize = 12, IsIconOnly = _isNarrow, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(label, tag);
            Cell(row, 3, label);
        }
        Cell(row, 4, new TextBlock { Text = EventText.Amount(payment.Amount, payment.Currency), Style = Ui.Style(payment.Amount > 0 ? "IncomingAmountStyle" : "AmountStyle"), VerticalAlignment = VerticalAlignment.Center });
        var remove = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = "\uE711", FontSize = 12 } };
        AutomationProperties.SetName(remove, $"Take {tx.Description}, {Ui.ShortDate(tx.Date)} out of {_event!.Event.Name}");
        ToolTipService.SetToolTip(remove, $"Take this {EventText.Amount(payment.Original, tx.Currency)} payment out of {_event.Event.Name}. It stays in {category}, {payment.Row.Month.Label}.");
        remove.Click += (_, _) => TakeOut(payment);
        Cell(row, 5, remove);
        var line = new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 6, 16, 6), MinHeight = 50, Child = row };
        // As in Transactions.
        line.DoubleTapped += (_, e) =>
        {
            if (Ui.IsOnButton(line, e))
                return;
            e.Handled = true;
            _ = DetailsDialog.OpenAsync(payment.Row.Id);
        };
        line.ContextRequested += (_, e) =>
            RowChanges.ShowMenu(line, e, payment.Row.Id, ($"Take out of {_event!.Event.Name}", EventText.Glyph, () => TakeOut(payment)));
        return line;
    }

    private void TakeOut(EventPayment payment)
    {
        var (id, name, isLast) = (_event!.Event.Id, _event.Event.Name, _event.Payments.Count == 1);
        var undo = Data.TakeOut([payment.Row.Id], _event.Event.Id);
        Done.Say($"Took {payment.Row.Tx.Description}, {EventText.LongDate(payment.Date)} out of {name}. It still counts in {EventText.Category(payment.Parts)}." + (isLast ? $" {name} has no payments now." : ""),
            undo, isLast ? ("Delete event", () => _ = DeleteEmptyAsync(id, name)) : null);
    }

    private static async Task DeleteEmptyAsync(string id, string name)
    {
        if (await EventDialogs.DeleteEmptyAsync(id, name) is { } done)
            GoToList(done);
    }

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        if (step.StartsWith("out ", StringComparison.Ordinal))
            TakeOut(_event!.Payments[int.Parse(step[4..])]);
        else if (step == "undo" && Done.Step is { } undo)
            Data.Undo(undo);
        else if (step.StartsWith("details ", StringComparison.Ordinal))
            _ = DetailsDialog.OpenAsync(_event!.Payments[int.Parse(step[8..])].Row.Id);
        else if (step == "add")
            OnAdd(this, new RoutedEventArgs());
        else if (step == "bottom")
            Body.ChangeView(null, 10000, null, true);
        return Task.CompletedTask;
    }
#endif
}

internal static class TagLabelExtensions
{
    /// <summary>The tag with a figure after it.</summary>
    public static StackPanel With(this TagLabel label, string figure) =>
        new() { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 0, 10, 0), Children = { label, Ui.Text(figure, "CaptionTextBlockStyle") } };
}
