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

    /// <param name="picked">The number of the picked period, which is then compared with the average.</param>
    internal HistoryRow(HistoryLine line, HistorySummary history, int? picked, int level, bool isOpen, Action click)
    {
        _click = click;
        Name = line.Name;
        Indent = new Thickness(level * 20, 0, 0, 0);
        Arrow = isOpen ? "\uE70D" : "\uE76C";
        ArrowOpacity = level == 0 ? 1 : 0;
        NameStyle = Ui.Style(level == 0 ? "BodyStrongTextBlockStyle" : "BodyTextBlockStyle");
        TotalStyle = Ui.Style(level == 0 ? "AmountStyle" : "FigureStyle");
        Trend = line.Periods.Select(p => p.Total).ToList();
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

/// <summary>What moved on an account.</summary>
public sealed class HistoryAccount
{
    private readonly Action _click;

    internal HistoryAccount(AccountLine line, string baseCurrency, Action click)
    {
        _click = click;
        string M(decimal amount) => Money.Format(amount, line.Currency);
        Name = Label(line.Account, line.Currency, baseCurrency);
        Count = $"{line.Transactions:N0}";
        (In, Out, Change) = (M(line.In), M(line.Out), M(line.Change));
        ChangeStyle = Ui.Style(line.Change > 0 ? "IncomingAmountStyle" : "AmountStyle");
        Spoken = $"{Name}, {Count} transactions, {In} in, {Out} out, {Change} change";
    }

    /// <summary>With the currency when it isn't the usual one: an account can have several, and three of them are written "kr".</summary>
    internal static string Label(string account, string currency, string baseCurrency) =>
        currency == baseCurrency || account.EndsWith($"({currency})", StringComparison.Ordinal) ? account : $"{account} ({currency})";

    public string Name { get; }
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
    public string Category => _row.IsSplit ? $"Split: {string.Join(", ", _row.Split.Select(l => Name(l.CategoryId)).Distinct())}" : Name(_row.CategoryId);
    public string Account => HistoryAccount.Label(_row.Tx.Account, _row.Tx.Currency, _baseCurrency);
    public string Amount => Money.Format(_row.Tx.Amount, _row.Tx.Currency);
    public Style AmountStyle => Ui.Style(_row.Tx.Amount > 0 ? "IncomingAmountStyle" : "AmountStyle");
    public string Spoken => $"{Date}, {Description}, {Category}, {Account}, {Amount}";

    /// <summary>Opens it in Review, where it can be changed.</summary>
    public void Click() => App.MainWindow.Go("review", new ReviewRequest([_row.Id], Description, IsAnyMonth: true));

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

    private IReadOnlyList<HistoryRange> _ranges = [];
    private HistorySummary? _history;

    /// <summary>The category the chart shows, or null for everything.</summary>
    private string? _selected;

    /// <summary>The account the list of transactions is limited to.</summary>
    private (string Name, string Currency)? _account;
    private bool _isFilling;

    public HistoryPage()
    {
        InitializeComponent();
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

    private static bool MayShow(YearMonth from) => TrialAllowance.MayShowHistory(from, Data.Months[0], StoreLicense.IsPurchased);

    private sealed record ViewState(string? Range, string? Tag, YearMonth? PickedFrom, string View, string? Selected, string? Account, string? Currency);

    public string SaveViewState() => ViewStates.Write(new ViewState(_rangeName, _tag, _pickedFrom, _view, _selected, _account?.Name, _account?.Currency));

    public YearMonth ShownMonth => AppServices.Month;

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        (_rangeName, _tag, _pickedFrom, _view, _selected) = (view.Range, view.Tag, view.PickedFrom, view.View, view.Selected);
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
        var months = MonthCount(range.From, range.To);
        Subtitle.Text = $"{Span(range.From, range.To)} · {Count(history.Rows.Count)}"
            + (history.MonthsWithData < months ? $" · {history.MonthsWithData} of {months} months have data" : "");

        if (_account is { } account && !history.Rows.Any(r => (r.Tx.Account, r.Tx.Currency) == account))
            _account = null;
        ShowChart();
        ShowPicked();

        var (open, other) = (history.Uncategorized.Count, history.OtherCurrency.Count);
        Foot.Visibility = Ui.Show(open + other > 0);
        NotIncludedText.Text = "Not included: " + string.Join(" and ", new[]
        {
            open == 0 ? "" : $"{open:N0} Uncategorized {(open == 1 ? "row" : "rows")}",
            other == 0 ? "" : $"{Ui.Rows(other)} not in {Data.BaseCurrency}",
        }.Where(t => t != "")) + " ·";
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

    private void ShowFigures()
    {
        var history = _history!;
        if (Picked is { } picked)
        {
            HistoryKpi One(string label, decimal value, decimal total, bool isOutflow = false)
            {
                var average = history.Average(total, picked);
                return new($"{label} in {NameOf(picked)}", value, $"Average {Money.Base(average)}", Math.Round(value, 2) - Math.Round(average, 2), "average", isOutflow);
            }
            Kpis.ItemsSource = new[]
            {
                One("Income", picked.Income, history.Income),
                One("Spending", picked.Spending, history.Spending, isOutflow: true),
                One("Invested", -picked.Investments, -history.Investments),
                One("Net", picked.Net, history.Net),
            };
            return;
        }

        var before = history.Before;
        var comparedWith = before is null || before.Months == MonthCount(history.From, history.To) ? "a year before"
            : $"a year before ({(before.Months == 1 ? "1 month" : $"{before.Months} months")} compared)";
        HistoryKpi Kpi(string label, decimal value, decimal? change, bool isOutflow = false) =>
            new(label, value, $"{Money.Base(history.PerMonth(value))} a month", change, comparedWith, isOutflow);
        Kpis.ItemsSource = new[]
        {
            Kpi("Income", history.Income, before?.Income),
            Kpi("Spending", history.Spending, before?.Spending, isOutflow: true),
            Kpi("Invested", -history.Investments, -before?.Investments),
            Kpi("Net (excl. transfers)", history.Net, before?.Net),
        };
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
            (_account, _view, _tag, _selected) = ((a.Account, a.Currency), "transactions", null, null);
            TransactionsView.IsChecked = AllTags.IsChecked = true;
            Refresh();
        })).ToList();
        AccountNote.Text = "Everything that moved, transfers between your own accounts included." + (_tag is null ? "" : $" Not only what is tagged {_tag}.");
    }

    private void ShowTransactions()
    {
        var leaves = _selected is { } id ? Data.Tree.LeavesUnder(id).Select(l => l.Id).ToHashSet() : null;
        var rows = _history!.RowsIn(Picked).Where(r => (_account is not { } a || (r.Tx.Account, r.Tx.Currency) == a)
            && ((leaves is null && _tag is null) || r.Parts.Any(p => (leaves is null || (p.CategoryId is { } c && leaves.Contains(c))) && (_tag is null || p.Tag == _tag)))).ToList();
        // Finding it goes through every transaction, so once rather than for each row.
        var currency = Data.BaseCurrency;
        FilterText.Text = string.Join(" · ", new[] { _selected is { } s ? _history.Find(s)?.Name : null, _account is { } of ? HistoryAccount.Label(of.Name, of.Currency, currency) : null, _tag, Count(rows.Count) }.Where(t => t is not null));
        ClearFilter.Visibility = Ui.Show(_selected is not null || _account is not null);
        TransactionLines.ItemsSource = rows.Select(r => new HistoryTransaction(r, currency)).ToList();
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
        // Spending as one amount, when it isn't split into Shared and Private.
        if (!Data.SharesCosts)
            split = split.Select(s => new SpendingSplit(s.Total, 0, 0)).ToList();
        SharedLegendText.Text = Data.SharesCosts ? "Shared spending" : "Spending";
        SharedLegendMark.Style = Ui.Style(Data.SharesCosts ? "SharedBarStyle" : "SpendBarStyle");
        ChartTitle.Text = $"{line?.Name ?? "Income and spending"} per {(history.IsByYear ? "year" : "month")}";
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
                : $"{Money.Base(p.Income)} in, {Spent(split[i])}, {Money.Base(p.Net)} net";
            return new ChartColumn(history.IsByYear ? year : p.From.Name[..3], !history.IsByYear && (i == 0 || p.From.Month == 1) ? year : "",
                $"{(history.IsByYear ? year : p.From.Label)}: {figures}", line is null ? p.Income : null, split[i], p.MonthsWithData > 0, () => Pick(p.From));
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
        AppServices.Month = picked.From;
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
