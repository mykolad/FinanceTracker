using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace FinanceTracker.App.Controls;

/// <summary>Where the month's money came from and went, as streams as wide as their amounts. The same is there as a list.</summary>
public sealed partial class FlowChart : UserControl
{
    private const double BlockWidth = 12;
    private readonly Canvas _canvas = new();
    private readonly TextBlock _note = Ui.Text("", "MutedCaptionStyle");
    private readonly StackPanel _parts = new() { Spacing = 4 }, _list = new() { Spacing = 3 };
    private readonly HyperlinkButton _toggle = new() { Style = Ui.Style("LinkStyle"), Margin = new Thickness(-4, 0, 0, 0) };
    private MonthSummary? _month;
    private bool _isListed;

    public FlowChart()
    {
        IsTabStop = false;
        Content = new StackPanel { Spacing = 10, Children = { _note, _canvas, _parts, _toggle, _list } };
        _toggle.Click += (_, _) =>
        {
            _isListed = !_isListed;
            Draw();
        };
        _canvas.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1)
                Draw();
        };
    }

    /// <summary>The category whose parts are shown.</summary>
    internal string? Chosen { get; private set; }

    internal void Show(MonthSummary month, string? chosen)
    {
        (_month, Chosen) = (month, chosen);
        Draw();
    }

    private static string Percent(decimal? share) => share is not { } s ? "" : $"{Math.Round(s * 100)}%";

    private static string StyleOf(FlowNode node) => node.Kind switch
    {
        FlowKind.Income or FlowKind.Invested => "FlowIncomeStyle", FlowKind.Savings => "FlowSavingsStyle", FlowKind.Left => "FlowLeftStyle", FlowKind.Part => "FlowChosenStyle", _ => "FlowSpendingStyle",
    };

    private void Draw()
    {
        if (_month is not { } month)
            return;
        var width = _canvas.ActualWidth;
        var isLarge = Ui.IsLargeText;
        var hasColumn = width >= 820 && !isLarge;
        var income = AppServices.Workspace.CountedRows.Where(r => month.Covers.Contains(r.Month) && r.Currency == month.Currency).SelectMany(r => r.Parts)
            .Where(p => p.SectionId == CategoryTree.Income && (!month.IsWithoutEvents || p.EventId is null));
        var flow = MoneyFlow.For(month, AppServices.Workspace.Tree, income, Chosen, hasColumn);
        _note.Text = flow.IsEmpty ? "Nothing was spent or came in." : month.Tag is { } tag ? $"Income and investing aren't Shared or Private, so this flow starts at {tag.ToLowerInvariant()} spending."
            : flow.FromSavings > 0 ? $"Spending and investing were {Money.Base(flow.FromSavings)} more than income. That part is shown as From savings."
            : "Income on the left, where it went on the right. Shares of income in the middle, shares of spending on the right.";
        if (!flow.IsEmpty && AppServices.Workspace.Sharing.HasRatio && month.Tag != Tags.Private)
            _note.Text += month.IsMine ? " Of shared costs only your share is counted." : " Shared costs are counted in full.";
        if (flow.Refunded.Count > 0)
            _note.Text += $" {string.Join(", ", flow.Refunded.Select(r => $"{r.Name} got {Money.Base(-r.Total)} more back than was spent"))}, which is taken off the spending.";
        _canvas.Children.Clear();
        _canvas.Visibility = _toggle.Visibility = Ui.Show(!flow.IsEmpty);
        ShowParts(flow, !hasColumn);
        ShowList(flow);
        if (flow.IsEmpty || width < 1)
            return;

        var line = isLarge ? 24 : 16;
        var most = flow.Nodes.GroupBy(n => n.Column).Max(c => c.Count());
        _canvas.Height = Math.Max(isLarge ? 470 : 400, most * (line + 6) * 1.6);
        flow.Place(_canvas.Height, line);
        var hasParts = flow.Nodes.Any(n => n.Column == 3);
        double[] left = month.Tag is null ? hasParts ? [0, 0.255, 0.52, 0.79] : [0, 0.33, 0.68, 1] : hasParts ? [0, 0, 0.33, 0.68] : [0, 0, 0.4, 1];
        double X(int column) => left[column] * width;

        foreach (var link in flow.Links)
        {
            var (x1, x2) = (X(link.From.Column) + BlockWidth, X(link.To.Column));
            var middle = (x1 + x2) / 2;
            static BezierSegment Curve(double x, double from, double to, double end) => new() { Point1 = new Point(x, from), Point2 = new Point(x, to), Point3 = new Point(end, to) };
            var figure = new PathFigure { StartPoint = new Point(x1, link.FromTop), IsClosed = true };
            figure.Segments.Add(Curve(middle, link.FromTop, link.ToTop, x2));
            figure.Segments.Add(new LineSegment { Point = new Point(x2, link.ToTop + link.ToHeight) });
            figure.Segments.Add(Curve(middle, link.ToTop + link.ToHeight, link.FromTop + link.FromHeight, x1));
            var isChosen = link.To.Kind == FlowKind.Part || link.To.Id == Chosen;
            _canvas.Children.Add(new Path
            {
                Data = new PathGeometry { Figures = { figure } },
                Style = Ui.Style(isChosen ? "FlowChosenStyle" : link.From.Column == 0 ? StyleOf(link.From) : "FlowSpendingStyle"),
                Opacity = isChosen ? 0.4 : link.From.Column == 0 ? 0.22 : 0.28,
            });
        }
        foreach (var node in flow.Nodes)
        {
            var block = new Rectangle { Width = BlockWidth, Height = node.Height, RadiusX = 2, RadiusY = 2, Style = Ui.Style(node.Id == Chosen ? "FlowChosenStyle" : StyleOf(node)) };
            Place(block, X(node.Column), node.Top);
            // Up to where the next column begins.
            var end = node.Column == 3 || (node.Column == 2 && !hasParts) ? width : X(node.Column + 1);
            var label = Label(node, isLarge, line);
            label.MaxWidth = Math.Max(40, end - X(node.Column) - BlockWidth - 10);
            Place(label, X(node.Column) + BlockWidth + 4, node.Top + node.Height / 2 - (line + 4) / 2.0);
        }
        AutomationProperties.SetName(_canvas, $"Money flow for {month.Label}. " + string.Join("; ", _list.Children.OfType<TextBlock>().Select(t => t.Text)));
        AutomationProperties.SetAccessibilityView(_canvas, AccessibilityView.Content);

        void Place(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            _canvas.Children.Add(element);
        }
    }

    private static string NameOf(FlowNode node) => node.Name + (node.Members > 0 ? $" ({node.Members})" : "");

    private static string Figure(FlowNode node) => Money.Base(node.Value) + (node.Share is null ? "" : $" · {Percent(node.Share)}{(node.Column == 1 ? " of income" : "")}");

    private FrameworkElement Label(FlowNode node, bool isLarge, double line)
    {
        var text = new TextBlock { Style = Ui.Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = NameOf(node) + "  ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = isLarge && node.Column == 1 ? Money.Base(node.Value) : Figure(node) });
        if (node.Kind != FlowKind.Category)
        {
            AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
            return new Border { Height = line + 4, Child = text };
        }
        var isChosen = node.Id == Chosen;
        var button = new Button { Style = Ui.Style("ChartColumnStyle"), Padding = new Thickness(2, 0, 2, 0), MinHeight = 0, Height = line + 4, Content = text, Tag = node.Id };
        AutomationProperties.SetName(button, $"{NameOf(node)}, {Money.Base(node.Value)}, {Percent(node.Share)} of spending. {(isChosen ? "Hide" : "Show")} its parts.");
        ToolTipService.SetToolTip(button, $"{NameOf(node)}, {Figure(node)}. {(isChosen ? "Hide" : "Show")} its parts.");
        button.Click += (_, _) =>
        {
            var focus = button.FocusState;
            Chosen = isChosen ? null : node.Id;
            Draw();
            // Drawing made another button of it. The keyboard's place stays on the category.
            if (focus != FocusState.Unfocused)
                _canvas.Children.OfType<Button>().FirstOrDefault(b => (string)b.Tag == node.Id)?.Focus(focus);
        };
        return button;
    }

    private void ShowParts(MoneyFlow flow, bool isUnderneath)
    {
        _parts.Children.Clear();
        _parts.Visibility = Ui.Show(isUnderneath && flow.Parts.Count > 0);
        if (!isUnderneath || flow.Parts.Count == 0)
            return;
        var category = flow.Nodes.First(n => n.Id == Chosen);
        _parts.Children.Add(Ui.Text($"{NameOf(category)}: {Money.Base(category.Value)}", "BodyStrongTextBlockStyle"));
        foreach (var part in flow.Parts)
            _parts.Children.Add(Ui.Text($"{part.Name}  {Figure(part)}"));
    }

    private void ShowList(MoneyFlow flow)
    {
        _toggle.Content = _isListed ? "Hide the list" : "Read as a list";
        _list.Visibility = Ui.Show(_isListed && !flow.IsEmpty);
        _list.Children.Clear();
        void Add(string text, int level)
        {
            var line = Ui.Text(text, level == 0 ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
            line.Margin = new Thickness(level * 18, 0, 0, 0);
            _list.Children.Add(line);
        }
        var from = flow.Nodes.Where(n => n.Column == 0).ToList();
        if (from.Count > 0)
        {
            Add($"Money in: {Money.Base(from.Sum(n => n.Value))}", 0);
            from.ForEach(n => Add($"{n.Name}: {Money.Base(n.Value)}", 1));
            Add($"Money out: {Money.Base(from.Sum(n => n.Value))}", 0);
        }
        foreach (var node in flow.Nodes.Where(n => n.Column == 1))
        {
            Add($"{node.Name}: {Figure(node)}", from.Count > 0 ? 1 : 0);
            if (node.Kind != FlowKind.Spending)
                continue;
            foreach (var category in flow.Nodes.Where(n => n.Column == 2))
            {
                Add($"{NameOf(category)}: {Figure(category)} of spending", 2);
                if (category.Id == Chosen)
                    foreach (var part in flow.Parts)
                        Add($"{part.Name}: {Figure(part)}", 3);
            }
        }
    }

#if DEBUG
    internal void DebugChoose(string name)
    {
        Chosen = name == "Other" ? MoneyFlow.Other : _month!.SpendingByCategory.Children.First(c => c.Name == name).Id;
        Draw();
    }

    internal void DebugList()
    {
        _isListed = true;
        Draw();
    }
#endif
}
