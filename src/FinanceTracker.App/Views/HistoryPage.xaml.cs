using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>One of the four figures at the top, for the whole range.</summary>
public sealed class HistoryKpi
{
    /// <param name="change">Against the year before, or null when there is nothing to compare with.</param>
    /// <param name="isOutflow">Money going out, where a larger negative figure is more, not less.</param>
    internal HistoryKpi(string label, decimal value, decimal perMonth, decimal? change, string comparedWith, bool isOutflow = false)
    {
        Label = label;
        Value = Money.Base(value);
        ValueStyle = Ui.Style(value > 0 ? "IncomingKpiStyle" : "KpiStyle");
        Average = $"{Money.Base(perMonth)} a month";
        if (change is not { } c)
            return;
        var more = isOutflow ? -c : c;
        Change = more == 0 ? $"Same as {comparedWith}" : $"{Money.Base(Math.Abs(more))} {(more > 0 ? "more" : "less")} than {comparedWith}";
        HasChange = Visibility.Visible;
    }

    public string Label { get; }
    public string Value { get; }
    public Style ValueStyle { get; }
    public string Average { get; }
    public string Change { get; } = "";
    public Visibility HasChange { get; } = Visibility.Collapsed;
}

/// <summary>A category or subcategory in the table.</summary>
public sealed class HistoryRow
{
    private readonly Action _click;

    internal HistoryRow(HistoryLine line, HistorySummary history, int level, bool isOpen, Action click)
    {
        _click = click;
        Name = line.Name;
        Indent = new Thickness(level * 20, 0, 0, 0);
        Arrow = isOpen ? "" : "";
        ArrowOpacity = level == 0 ? 1 : 0;
        NameStyle = Ui.Style(level == 0 ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
        TotalStyle = Ui.Style(level == 0 ? "AmountStyle" : "FigureStyle");
        Trend = line.Periods.Select(p => p.Total).ToList();
        Average = Money.Base(history.PerMonth(line.Total));
        Total = Money.Base(line.Total);
        Change = line.Change switch
        {
            null => "",
            0 => "the same",
            > 0 => $"{Money.Base(line.Change.Value)} more",
            _ => $"{Money.Base(-line.Change.Value)} less",
        };
        Spoken = $"{line.Name}, {Total}, {Average} a month{(Change == "" ? "" : $", {Change} than a year before")}{(level > 0 ? "" : isOpen ? ", expanded" : ", collapsed")}";
    }

    public string Name { get; }
    public Thickness Indent { get; }
    public string Arrow { get; }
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

/// <summary>Many months together: how they compare, and where the money goes over time.</summary>
public sealed partial class HistoryPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    // Kept while the app runs, so coming back from a month's summary shows the same.
    private static string? _rangeName;
    private static string? _tag;

    private IReadOnlyList<HistoryRange> _ranges = [];
    private HistorySummary? _history;

    /// <summary>The category the chart shows, or null for everything.</summary>
    private string? _selected;
    private bool _isFilling;

    public HistoryPage()
    {
        InitializeComponent();
        (_tag switch { Tags.Shared => SharedTag, Tags.Private => PrivateTag, _ => AllTags }).IsChecked = true;
        Refresh();
        Data.Changed += OnDataChanged;
        StoreLicense.Changed += OnDataChanged;
        Unloaded += (_, _) =>
        {
            Data.Changed -= OnDataChanged;
            StoreLicense.Changed -= OnDataChanged;
        };
    }

    private static Workspace Data => AppServices.Workspace;

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private static bool MayShow(YearMonth from) => TrialAllowance.MayShowHistory(from, Data.Months[0], StoreLicense.IsPurchased);

    private void Refresh()
    {
        _ranges = HistoryRange.For(Data.Months);
        var hasData = _ranges.Count > 0;
        Empty.Visibility = Ui.Show(!hasData);
        Body.Visibility = Subtitle.Visibility = TagChoice.Visibility = Ranges.Visibility = Ui.Show(hasData);
        Foot.Visibility = Visibility.Collapsed;
        if (!hasData)
            return;

        var range = _ranges.FirstOrDefault(r => r.Name == _rangeName && MayShow(r.From)) ?? _ranges[0];
        _isFilling = true;
        Ranges.ItemsSource = _ranges.Select(r => MayShow(r.From) ? r.Name : $"{r.Name} · full version").ToList();
        Ranges.SelectedIndex = _ranges.ToList().IndexOf(range);
        _isFilling = false;

        TrialBar.IsOpen = _ranges.Any(r => !MayShow(r.From));
        BuyButton.Content = $"Buy – {StoreLicense.Price}";

        var history = _history = HistorySummary.For(Data, range.From, range.To, _tag, compare: MayShow(range.From.Add(-12)));
        if (_selected is { } id && history.Find(id) is null)
            _selected = null;
        var months = MonthCount(range);
        Subtitle.Text = $"{Span(range.From, range.To)} · {(history.Transactions == 1 ? "1 transaction" : $"{history.Transactions:N0} transactions")}"
            + (history.MonthsWithData < months ? $" · {history.MonthsWithData} of {months} months have data" : "");

        var before = history.Before;
        var comparedWith = before is null || before.Months == months ? "a year before"
            : $"a year before ({(before.Months == 1 ? "1 month" : $"{before.Months} months")} compared)";
        HistoryKpi Kpi(string label, decimal value, decimal? change, bool isOutflow = false) =>
            new(label, value, history.PerMonth(value), change, comparedWith, isOutflow);
        Kpis.ItemsSource = new[]
        {
            Kpi("Income", history.Income, before?.Income),
            Kpi("Spending", history.Spending, before?.Spending, isOutflow: true),
            Kpi("Investments", history.Investments, before?.Investments, isOutflow: true),
            Kpi("Net (excl. transfers)", history.Net, before?.Net),
        };
        TrendHead.Text = history.IsByYear ? "By year" : "By month";
        ChangeHead.Visibility = Ui.Show(before is not null);
        CategoryCard.Visibility = Ui.Show(history.SpendingByCategory.Count > 0);
        ShowChart();
        ShowLines();

        var (open, other) = (history.Uncategorized.Count, history.OtherCurrency.Count);
        Foot.Visibility = Ui.Show(open + other > 0);
        NotIncludedText.Text = "Not included: " + string.Join(" and ", new[]
        {
            open == 0 ? "" : $"{open:N0} Uncategorized {(open == 1 ? "row" : "rows")}",
            other == 0 ? "" : $"{Ui.Rows(other)} not in {Data.BaseCurrency}",
        }.Where(t => t != "")) + " ·";
    }

    private static int MonthCount(HistoryRange range) => (range.To.Year - range.From.Year) * 12 + range.To.Month - range.From.Month + 1;

    private static string Span(YearMonth from, YearMonth to) =>
        from == to ? from.Label : from.Year == to.Year ? $"{from.Name}–{to.Label}" : $"{from.Label}–{to.Label}";

    private void ShowChart()
    {
        var history = _history!;
        var line = _selected is { } id ? history.Find(id) : null;
        var split = line?.Periods ?? history.Periods.Select(p => p.Split).ToList();
        ChartTitle.Text = $"{line?.Name ?? "Income and spending"} per {(history.IsByYear ? "year" : "month")}";
        AllSpending.Visibility = Ui.Show(line is not null);
        IncomeLegend.Visibility = Ui.Show(line is null);
        SharedLegend.Visibility = Ui.Show(_tag != Tags.Private);
        PrivateLegend.Visibility = Ui.Show(_tag != Tags.Shared);
        UntaggedLegend.Visibility = Ui.Show(split.Any(s => s.Untagged != 0));

        Chart.Show(history.Periods.Select((p, i) =>
        {
            var year = $"{p.From.Year}";
            var figures = p.MonthsWithData == 0 ? "no data"
                : line is not null ? Spent(split[i])
                : $"{Money.Base(p.Income)} in, {Spent(split[i])}, {Money.Base(p.Net)} net";
            return new ChartColumn(history.IsByYear ? year : p.From.Name[..3], !history.IsByYear && (i == 0 || p.From.Month == 1) ? year : "",
                $"{(history.IsByYear ? year : p.From.Label)}: {figures}", line is null ? p.Income : null, split[i], p.MonthsWithData > 0, () => Open(p));
        }).ToList());
    }

    private static string Spent(SpendingSplit split)
    {
        var parts = new[] { ("Shared", split.Shared), ("Private", split.Private), ("not tagged", split.Untagged) }.Where(p => p.Item2 != 0).ToList();
        return $"{Money.Base(split.Total)} spent" + (parts.Count == 0 ? "" : $" ({string.Join(", ", parts.Select(p => $"{Money.Base(p.Item2)} {p.Item1}"))})");
    }

    // A month opens its summary, a year shows its months.
    private void Open(HistoryPeriod period)
    {
        if (_history!.IsByYear)
        {
            _rangeName = $"{period.From.Year}";
            Refresh();
            return;
        }
        AppServices.Month = period.From;
        App.MainWindow.Go("summary");
    }

    private void ShowLines()
    {
        var rows = new List<HistoryRow>();
        foreach (var category in _history!.SpendingByCategory)
        {
            var isOpen = _selected is not null && (category.Id == _selected || category.Children.Any(c => c.Id == _selected));
            rows.Add(Row(category, 0, isOpen, isOpen && category.Id == _selected ? null : category.Id));
            if (isOpen)
                rows.AddRange(category.Children.Select(c => Row(c, 1, false, c.Id == _selected ? category.Id : c.Id)));
        }
        Lines.ItemsSource = rows;

        HistoryRow Row(HistoryLine line, int level, bool isOpen, string? next) => new(line, _history, level, isOpen, () => Select(next));
    }

    // The chart follows what is chosen in the table.
    private void Select(string? id)
    {
        _selected = id;
        ShowChart();
        ShowLines();
    }

    private async void OnRange(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || Ranges.SelectedIndex < 0)
            return;
        var range = _ranges[Ranges.SelectedIndex];
        if (MayShow(range.From) || await AskToBuyAsync(range))
            _rangeName = range.Name;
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
        else if (step == "excluded")
            OnNotIncluded(this, new RoutedEventArgs());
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
