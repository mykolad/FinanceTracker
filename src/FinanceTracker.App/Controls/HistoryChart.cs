using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace FinanceTracker.App.Controls;

/// <summary>A column of the chart: money in, when there is any to show, next to money spent.</summary>
/// <param name="Spending">Without what was for events, which is drawn on top of it.</param>
internal sealed record ChartColumn(string Label, string SubLabel, string Spoken, decimal? Income, SpendingSplit Spending, decimal Events, bool HasData, Action Pick);

/// <summary>
/// Bars over time. Each column is a button, so the keyboard and Narrator reach every figure. One of them can be
/// picked, which fades the bars of the others. Their labels stay as readable as before.
/// </summary>
public sealed partial class HistoryChart : UserControl
{
    private const double PlotHeight = 190;
    private IReadOnlyList<(Button Button, ChartColumn Column)> _columns = [];

    /// <param name="picked">The picked column's number, or null when none is.</param>
    internal void Pick(int? picked)
    {
        for (var i = 0; i < _columns.Count; i++)
        {
            var (button, column) = _columns[i];
            ((StackPanel)button.Content).Children[0].Opacity = picked is null || picked == i ? 1 : 0.35;
            AutomationProperties.SetName(button, picked == i ? $"{column.Spoken}, picked" : column.Spoken);
        }
    }

    internal void Show(IReadOnlyList<ChartColumn> columns)
    {
        var top = RoundUp(columns.Max(c => Math.Max(c.Income ?? 0, Positive(c.Spending.Shared) + Positive(c.Spending.Private) + Positive(c.Spending.Untagged) + Positive(c.Events))));
        var root = new Grid { ColumnSpacing = 10 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        var scale = new Grid { Height = PlotHeight + 16, VerticalAlignment = VerticalAlignment.Top };
        var lines = new Grid { Height = PlotHeight, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var part in (double[])[1, 0.5, 0])
        {
            var up = part * (PlotHeight - 1);
            lines.Children.Add(new Rectangle { Style = Ui.Style("ChartLineStyle"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, up) });
            scale.Children.Add(new TextBlock
            {
                Text = Money.Whole(top * (decimal)part),
                Style = Ui.Style("MutedCaptionStyle"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 0, up),
            });
        }
        root.Children.Add(scale);
        Grid.SetColumn(lines, 1);
        root.Children.Add(lines);

        var bars = new Grid();
        Grid.SetColumn(bars, 1);
        root.Children.Add(bars);
        _columns = columns.Select(c => (Column(c, top), c)).ToList();
        foreach (var (button, _) in _columns)
        {
            Grid.SetColumn(button, bars.ColumnDefinitions.Count);
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            bars.Children.Add(button);
        }
        Content = root;
    }

    private static Button Column(ChartColumn column, decimal top)
    {
        var plot = new Grid { Height = PlotHeight, ColumnSpacing = 2, MaxWidth = 56 };
        if (column.Income is { } income)
        {
            plot.ColumnDefinitions.Add(new ColumnDefinition());
            plot.Children.Add(Stack(top, (income, "IncomeBarStyle")));
        }
        var spending = Stack(top, (column.Events, null), (column.Spending.Untagged, "UntaggedBarStyle"), (column.Spending.Private, "PrivateBarStyle"), (column.Spending.Shared, AppServices.Workspace.SharesCosts ? "SharedBarStyle" : "SpendBarStyle"));
        Grid.SetColumn(spending, plot.ColumnDefinitions.Count);
        plot.ColumnDefinitions.Add(new ColumnDefinition());
        plot.Children.Add(spending);

        TextBlock Label(string text, double above) => new()
        {
            Text = text,
            Style = Ui.Style("MutedCaptionStyle"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            Opacity = column.HasData ? 1 : 0.5,
            Margin = new Thickness(0, above, 0, 0),
        };
        var button = new Button
        {
            Style = Ui.Style("ChartColumnStyle"),
            IsEnabled = column.HasData,
            Content = new StackPanel { Children = { plot, Label(column.Label, 6), Label(column.SubLabel, 0) } },
        };
        button.Click += (_, _) => column.Pick();
        ToolTipService.SetToolTip(button, column.Spoken);
        return button;
    }

    // Parts on top of each other, the last one lowest. One without a style is striped. What came out ahead on refunds has no bar.
    private static Grid Stack(decimal top, params (decimal Amount, string? Style)[] parts)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = Star(top - parts.Sum(p => Positive(p.Amount))) });
        foreach (var (amount, style) in parts)
        {
            FrameworkElement bar = style is null ? new HatchedBar() : new Rectangle { Style = Ui.Style(style) };
            Grid.SetRow(bar, grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition { Height = Star(Positive(amount)) });
            grid.Children.Add(bar);
        }
        return grid;
    }

    private static GridLength Star(decimal value) => new((double)Math.Max(0, value), GridUnitType.Star);

    private static decimal Positive(decimal amount) => Math.Max(0, amount);

    // A round number at or above the highest bar, so the scale reads easily.
    private static decimal RoundUp(decimal value)
    {
        var unit = 1m;
        while (unit * 10 < value)
            unit *= 10;
        return ((decimal[])[1, 1.5m, 2, 3, 4, 5, 6, 8, 10]).Select(s => s * unit).First(s => s >= value);
    }
}

/// <summary>A category's spending over time, as small bars. The figures next to it say how much.</summary>
public sealed partial class TrendBars : UserControl
{
    private const double Tallest = 22;
    private IReadOnlyList<decimal> _values = [];

    public IReadOnlyList<decimal> Values
    {
        get => _values;
        set
        {
            _values = value;
            var most = value.Append(0).Max();
            var root = new Grid { Height = Tallest, ColumnSpacing = 2 };
            foreach (var amount in value)
            {
                var bar = new Rectangle { Style = Ui.Style("TrendBarStyle"), Height = amount > 0 ? Math.Max(1, (double)(amount / most) * Tallest) : 0 };
                Grid.SetColumn(bar, root.ColumnDefinitions.Count);
                root.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 18 });
                root.Children.Add(bar);
            }
            Content = root;
        }
    }
}
