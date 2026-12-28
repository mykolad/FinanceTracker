using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

namespace FinanceTracker.App.Views;

/// <summary>Every event with what it cost, to compare one with another.</summary>
public sealed partial class EventsPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private bool _isNarrow;

    public EventsPage()
    {
        InitializeComponent();
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    public YearMonth ShownMonth => AppServices.Month;

    public string SaveViewState() => "{}";

    public void RestoreViewState(string state)
    {
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Refresh();
        if (e.Parameter is EventDone { IsTold: false } done)
        {
            done.IsTold = true;
            Done.Say(done.Text, done.Undo);
        }
    }

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isNarrow == (_isNarrow = e.NewSize.Width < 1040))
            return;
        Refresh();
    }

    private void OnNew(object sender, RoutedEventArgs e) => App.MainWindow.Go("event.edit");

    private void Refresh()
    {
        var events = EventSummary.All(AppServices.Workspace);
        Listed.Visibility = NewButton.Visibility = Ui.Show(events.Count > 0);
        Empty.Visibility = Ui.Show(events.Count == 0);
        Table.Children.Clear();
        var hasSplit = AppServices.Workspace.SharesCosts && !_isNarrow;
        var head = Columns(hasSplit);
        string[] titles = ["Event", "Payments", "Total, compared", hasSplit ? "Shared · Private" : "", "Total"];
        for (var i = 0; i < titles.Length; i++)
            Add(head, i, new TextBlock { Text = titles[i], Style = Ui.Style("ColumnHeadStyle"), HorizontalAlignment = i is 1 or 4 ? HorizontalAlignment.Right : HorizontalAlignment.Left });
        Table.Children.Add(new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 0, 16, 0), Height = 36, Child = head });
        var most = events.Select(e => e.Total).Append(0).Max();
        foreach (var summary in events)
            Table.Children.Add(Row(summary, most, hasSplit));
    }

    private static Grid Columns(bool hasSplit) => new()
    {
        ColumnSpacing = 16,
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(72) }, new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) },
            new ColumnDefinition { Width = new GridLength(hasSplit ? 170 : 0) }, new ColumnDefinition { Width = new GridLength(150) }, new ColumnDefinition { Width = new GridLength(32) },
        },
    };

    private static void Add(Grid row, int column, FrameworkElement cell)
    {
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private Border Row(EventSummary summary, decimal most, bool hasSplit)
    {
        var (name, count) = (summary.Event.Name, summary.Payments.Count);
        var row = Columns(hasSplit);
        var title = Ui.Text(name, "BodyStrongTextBlockStyle");
        var dates = Ui.Text(EventText.Span(summary), "MutedCaptionStyle");
        (title.TextWrapping, title.TextTrimming, dates.TextWrapping) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, TextWrapping.NoWrap);
        var open = new Button
        {
            Style = Ui.Style("ChartColumnStyle"),
            Padding = new Thickness(8, 8, 8, 8), Margin = new Thickness(-8, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel { Spacing = 2, Children = { title, dates } },
        };
        AutomationProperties.SetName(open, $"{name}, {EventText.Span(summary)}, {EventText.Payments(count)}, {EventText.Total(summary)}. Open");
        open.Click += (_, _) => Open(summary);
        Add(row, 0, open);

        var payments = new TextBlock { Text = $"{count:N0}", Style = Ui.Style("FigureStyle"), VerticalAlignment = VerticalAlignment.Center };
        if (summary is { First: { } first, Last: { } last })
            ToolTipService.SetToolTip(payments, $"{EventText.Payments(count)} from {EventText.LongDate(first)} to {EventText.LongDate(last)}");
        Add(row, 1, payments);

        Add(row, 2, EventBars.Of(most == 0 ? 0 : summary.Total / most, [(1, "SpendBarStyle")], 10));
        if (hasSplit && summary.Total > 0)
        {
            // Of what the bar shows. Against the total, a part could be more than all of it when another only got money back.
            var (shared, own, untagged) = (Math.Max(0, summary.Split.Shared), Math.Max(0, summary.Split.Private), Math.Max(0, summary.Split.Untagged));
            var bars = EventBars.Of(1, [(shared, "SharedBarStyle"), (own, "PrivateBarStyle"), (untagged, "UntaggedBarStyle")], 10);
            var text = Ui.Text($"{Percent(shared)} · {Percent(own)}", "MutedCaptionStyle");
            ToolTipService.SetToolTip(text, $"Shared {Money.Spent(summary.Split.Shared)}, Private {Money.Spent(summary.Split.Private)}");
            // Beside the bar and not under it, so that both bars of a line are at the same height.
            (text.TextWrapping, text.VerticalAlignment, text.TextAlignment) = (TextWrapping.NoWrap, VerticalAlignment.Center, TextAlignment.Right);
            Grid.SetColumn(text, 1);
            Add(row, 3, new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(76) } }, Children = { bars, text } });
            string Percent(decimal part) => $"{Math.Round(part / (shared + own + untagged) * 100):0}%";
        }
        var total = new TextBlock { Text = count == 0 ? "–" : EventText.Total(summary), Style = Ui.Style(summary.Total < 0 ? "IncomingAmountStyle" : "AmountStyle"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Add(row, 4, total);

        var more = new Button { Style = Ui.Style("IconButtonStyle"), VerticalAlignment = VerticalAlignment.Center, Content = new FontIcon { Glyph = "\uE712", FontSize = 14 } };
        AutomationProperties.SetName(more, $"More for {name}");
        ToolTipService.SetToolTip(more, "Rename, merge or delete");
        more.Click += (_, _) => Menu(summary).ShowAt(more);
        Add(row, 5, more);
        return new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 2, 16, 2), Child = row };
    }

    private MenuFlyout Menu(EventSummary summary)
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Item(string text, string glyph, Action run, bool isEnabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = isEnabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Item("Open", "\uE8A7", () => Open(summary));
        Item("Rename…", "\uE8AC", async () => Tell(await EventDialogs.RenameAsync(summary)));
        Item("Merge into…", "\uE7EA", async () => Tell((await EventDialogs.MergeAsync(summary))?.Done), AppServices.Workspace.Events.All.Count > 1);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Delete event", "\uE74D", async () => Tell(await EventDialogs.DeleteAsync(summary)));
        return menu;
    }

    private void Tell(EventDone? done)
    {
        if (done is not null)
            Done.Say(done.Text, done.Undo);
    }

    private static void Open(EventSummary summary) => App.MainWindow.Go("event", new EventRequest(summary.Event.Id));

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        var events = EventSummary.All(AppServices.Workspace);
        EventSummary Named(string name) => events.First(e => e.Event.Name == name);
        if (step.StartsWith("open ", StringComparison.Ordinal))
            Open(Named(step[5..]));
        else if (step.StartsWith("rename ", StringComparison.Ordinal))
            _ = EventDialogs.RenameAsync(Named(step[7..]));
        else if (step.StartsWith("merge ", StringComparison.Ordinal))
            _ = EventDialogs.MergeAsync(Named(step[6..]));
        else if (step.StartsWith("askdelete ", StringComparison.Ordinal))
            _ = EventDialogs.DeleteAsync(Named(step[10..]));
        else if (step.StartsWith("delete ", StringComparison.Ordinal))
            Tell(EventDialogs.Deleted(Named(step[7..])));
        return Task.CompletedTask;
    }
#endif
}

/// <summary>A bar made of parts, as long as its share of the room there is.</summary>
internal static class EventBars
{
    public static Grid Of(decimal share, IReadOnlyList<(decimal Part, string Style)> parts, double height)
    {
        var filled = Math.Clamp((double)share, 0, 1);
        var bar = new Grid { Height = height, ColumnSpacing = 2, VerticalAlignment = VerticalAlignment.Center };
        // Only what is drawn: a part that came out ahead on refunds has no bar.
        var whole = (double)parts.Sum(p => Math.Max(0, p.Part));
        foreach (var (part, style) in parts.Where(p => p.Part > 0 && filled > 0))
        {
            var piece = new Rectangle { Style = Ui.Style(style) };
            Grid.SetColumn(piece, bar.ColumnDefinitions.Count);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((double)part / whole * filled, GridUnitType.Star) });
            bar.Children.Add(piece);
        }
        if (filled < 1)
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - filled, GridUnitType.Star) });
        AutomationProperties.SetAccessibilityView(bar, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return bar;
    }
}
