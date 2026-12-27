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

/// <summary>One regular payment: each time it was paid, and how its price went.</summary>
public sealed partial class RegularOnePage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private const int MostBars = 48, LatestShown = 6;
    private string _rowId = "";
    private RepeatPayment? _payment;

    public RegularOnePage()
    {
        InitializeComponent();
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    private static Workspace Data => AppServices.Workspace;

    public YearMonth ShownMonth => AppServices.Month;

    public string SaveViewState() => ViewStates.Write(new RegularRequest(_rowId));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<RegularRequest>(state) is not { } request)
            return;
        _rowId = request.RowId;
        Refresh();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is RegularRequest request)
        {
            _rowId = request.RowId;
            Refresh();
        }
    }

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isNarrow = e.NewSize.Width < 900;
        StepsColumn.Width = new GridLength(isNarrow ? 0 : 2, GridUnitType.Star);
        Grid.SetColumn(StepsCard, isNarrow ? 0 : 1);
        Grid.SetRow(StepsCard, isNarrow ? 1 : 0);
        Grid.SetColumn(Actions, isNarrow ? 0 : 1);
        Grid.SetRow(Actions, isNarrow ? 1 : 0);
        Grid.SetColumnSpan(Actions, isNarrow ? 2 : 1);
    }

    private void OnAll(object sender, RoutedEventArgs e) => App.MainWindow.Go("regular");

    private void OnRows(object sender, RoutedEventArgs e) => RegularText.ShowRows(_payment!);

    private async void OnSame(object sender, RoutedEventArgs e)
    {
        if (await RegularDialogs.SameServiceAsync(_payment!) is { } done)
            Done.Say(done.Text, done.Undo);
    }

    private void OnNot(object sender, RoutedEventArgs e)
    {
        var payment = _payment!;
        if (Data.Repeats.TurnedDown.Contains(payment))
        {
            var undo = Data.MarkRepeating(payment.Latest.Rows[0], payment.Every, payment.Varies);
            Done.Say($"{payment.Merchant} is a regular payment again.", undo);
            return;
        }
        // Said on the list, where it can be brought back.
        App.MainWindow.Go("regular", RegularDialogs.TurnDown(payment));
    }

    private void Refresh()
    {
        if (Data.Rows.FirstOrDefault(r => r.Id == _rowId) is not { } row || Data.Repeats.Of(row) is not { } payment)
        {
            // Gone meanwhile: its import was undone, or another PC joined it to one that isn't found any more.
            DispatcherQueue.Later(() =>
            {
                if (ReferenceEquals(App.MainWindow.CurrentPage, this))
                {
                    App.MainWindow.ForgetCurrent();
                    App.MainWindow.Go("regular");
                }
            });
            return;
        }
        _payment = payment;
        string M(decimal amount) => Money.Format(amount, payment.Currency);
        Title.Text = payment.Merchant;
        Subtitle.Text = $"{RegularText.Detail(payment)} · {RegularText.When(payment)}";
        var count = payment.Rows.Count();
        RowsButton.Content = $"Show {EventText.Payments(count)} in Transactions";
        NotButton.Content = Data.Repeats.TurnedDown.Contains(payment) ? "Bring back" : "Not a regular payment";

        var last = payment.PriceChanges.LastOrDefault();
        var isEnded = payment.State == RepeatState.Ended;
        Figures.Children.Clear();
        Card(0, "Latest amount", M(payment.Latest.Amount), $"On {EventText.LongDate(payment.Latest.Date)}" + (payment.MaybeChange is null ? "" : $", usually {M(payment.Amount)}"));
        Card(1, payment.Varies ? "Per year" : "Per year at this price", M(payment.PerYear), payment.Varies ? $"From the average of the last year, {M(payment.Amount)}" : last is null ? "The price never changed" : $"{RegularText.PerYear(payment, last).Replace(" a year", "")} than at the old price");
        Card(2, isEnded ? "Ended" : payment.State == RepeatState.NotSeen ? "Was expected" : "Next expected", EventText.LongDate(isEnded ? payment.Latest.Date : payment.Next),
            isEnded ? payment.IsEndedByUser ? "You marked it as ended" : "The two after that didn't come" : payment.State == RepeatState.NotSeen ? $"Not in your statements up to {Ui.ShortDate(payment.KnownUntil)}" : $"Based on the last {Math.Min(6, payment.Paid.Count)} payments");
        Card(3, $"Since {EventText.LongDate(payment.Since)}", M(payment.Paid.Sum(p => p.Amount)), $"{EventText.Payments(count)} in all");
        ShowChart(payment, last);
        ShowSteps(payment);
        ShowLatest(payment, count);
    }

    private void Card(int column, string title, string figure, string note)
    {
        var card = new Border
        {
            Style = Ui.Style("CardStyle"),
            Padding = new Thickness(18, 14, 18, 14),
            Child = new StackPanel { Spacing = 4, Children = { Ui.Text(title, "MutedCaptionStyle"), Ui.Text(figure, "KpiStyle"), Ui.Text(note, "MutedCaptionStyle") } },
        };
        Grid.SetColumn(card, column);
        Figures.Children.Add(card);
    }

    private static StackPanel Key(string style, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children = { new Rectangle { Width = 10, Height = 10, Style = Ui.Style(style), VerticalAlignment = VerticalAlignment.Center }, Ui.Text(text, "MutedCaptionStyle") },
    };

    private void ShowChart(RepeatPayment payment, PriceChange? last)
    {
        string M(decimal amount) => Money.Format(amount, payment.Currency);
        var paid = payment.Paid.TakeLast(MostBars).ToList();
        ChartTitle.Text = paid.Count < payment.Paid.Count ? $"The last {paid.Count} payments" : "Every payment";
        Legend.Children.Clear();
        if (last is not null)
        {
            Legend.Children.Add(Key("SpendBarStyle", M(last.From)));
            Legend.Children.Add(Key("SharedBarStyle", $"{M(last.To)}, since {last.Since.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}"));
        }
        Chart.Children.Clear();
        Chart.ColumnDefinitions.Clear();
        Chart.RowDefinitions.Clear();
        foreach (var height in new[] { new GridLength(150), new GridLength(1), GridLength.Auto, GridLength.Auto })
            Chart.RowDefinitions.Add(new RowDefinition { Height = height });
        var most = paid.Max(p => p.Amount);
        for (var i = 0; i < paid.Count; i++)
        {
            Chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 48 });
            var (date, amount) = (paid[i].Date, paid[i].Amount);
            var bar = new Rectangle { Height = Math.Max(2, (double)(amount / most) * 142), MaxWidth = 28, VerticalAlignment = VerticalAlignment.Bottom, Style = Ui.Style(last is not null && date >= last.Since ? "SharedBarStyle" : "SpendBarStyle") };
            ToolTipService.SetToolTip(bar, $"{EventText.LongDate(date)}: {M(amount)}");
            Put(bar, i, 0);
            if (i == 0 || date.Month != paid[i - 1].Date.Month)
                Put(new TextBlock { Text = date.ToString("MMM", System.Globalization.CultureInfo.InvariantCulture)[..(paid.Count > 14 ? 1 : 3)], Style = Ui.Style("MutedCaptionStyle"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center }, i, 2);
            if (i == 0 || date.Year != paid[i - 1].Date.Year)
            {
                var year = new TextBlock { Text = date.Year.ToString(), Style = Ui.Style("MutedCaptionStyle"), FontSize = 11 };
                Grid.SetColumnSpan(year, Math.Max(1, paid.Skip(i).Count(p => p.Date.Year == date.Year)));
                Put(year, i, 3);
            }
        }
        var line = new Rectangle { Style = Ui.Style("ChartLineStyle") };
        Grid.SetColumnSpan(line, paid.Count);
        Put(line, 0, 1);
        AutomationProperties.SetName(Chart, $"{ChartTitle.Text}: {paid.Count} from {EventText.LongDate(paid[0].Date)} to {EventText.LongDate(paid[^1].Date)}, between {M(paid.Min(p => p.Amount))} and {M(most)}.");
        AutomationProperties.SetAccessibilityView(Chart, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content);

        void Put(FrameworkElement element, int column, int row)
        {
            Grid.SetColumn(element, column);
            Grid.SetRow(element, row);
            Chart.Children.Add(element);
        }
    }

    private void ShowSteps(RepeatPayment payment)
    {
        string M(decimal amount) => Money.Format(amount, payment.Currency);
        Steps.Children.Clear();
        Steps.Children.Add(Ui.Text("Price steps", "BodyStrongTextBlockStyle"));
        if (payment.Varies)
        {
            Steps.Children.Add(Ui.Text($"The amount is different each time, between {M(payment.Paid.Min(p => p.Amount))} and {M(payment.Paid.Max(p => p.Amount))}, so there is no price to follow.", "MutedTextStyle"));
            return;
        }
        var steps = payment.PriceChanges.Select(c => (c.Since, Amount: c.To, Change: (PriceChange?)c)).Prepend((payment.Since, payment.PriceChanges.Count > 0 ? payment.PriceChanges[0].From : payment.Amount, null)).ToList();
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            var (since, amount, change) = steps[i];
            var paid = payment.Paid.Where(p => p.Date >= since && (i == steps.Count - 1 || p.Date < steps[i + 1].Since)).ToList();
            var row = new Grid
            {
                ColumnSpacing = 10,
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            };
            row.Children.Add(new Rectangle { Width = 10, Height = 10, Style = Ui.Style(i == steps.Count - 1 && i > 0 ? "SharedBarStyle" : "SpendBarStyle"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) });
            var words = new StackPanel { Children = { Ui.Text(M(amount), "BodyStrongTextBlockStyle"), Ui.Text(i == steps.Count - 1 ? $"Since {EventText.LongDate(since)}" : EventText.Span(paid[0].Date, paid[^1].Date), "MutedCaptionStyle") } };
            if (change is not null)
                words.Children.Add(Ui.Text($"{M(Math.Abs(change.To - change.From))} {(change.To > change.From ? "more" : "less")} {RegularText.Per(payment.Every)}" + (payment.Every == RepeatInterval.Yearly ? "" : $", {RegularText.PerYear(payment, change)}"), "MutedCaptionStyle"));
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            var count = Ui.Text(EventText.Payments(paid.Count), "MutedCaptionStyle");
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
            Steps.Children.Add(row);
        }
        Steps.Children.Add(Ui.Text(payment.Every == RepeatInterval.Yearly ? "Every new yearly amount is a step." : "A step counts when the new amount comes twice in a row. A single higher payment stays a one-off.", "MutedCaptionStyle"));
    }

    private void ShowLatest(RepeatPayment payment, int count)
    {
        Latest.Children.Clear();
        var all = new HyperlinkButton { Content = $"All {count:N0} in Transactions", Style = Ui.Style("LinkStyle"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        all.Click += OnRows;
        Latest.Children.Add(new Grid { Padding = new Thickness(16, 10, 12, 6), Children = { Ui.Text("Latest payments", "BodyStrongTextBlockStyle"), all } });
        foreach (var paid in payment.Rows.OrderByDescending(r => r.Tx.Date).Take(LatestShown))
        {
            var row = new Grid
            {
                ColumnSpacing = 12,
                ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(96) }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            };
            row.Children.Add(new TextBlock { Text = EventText.LongDate(paid.Tx.Date), Style = Ui.Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
            var (name, detail) = (Ui.Text(paid.Tx.Description, "BodyStrongTextBlockStyle"), Ui.Text(EventText.Detail(paid), "MutedCaptionStyle"));
            foreach (var text in new[] { name, detail })
                (text.TextWrapping, text.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            var words = new StackPanel { Children = { name, detail } };
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            var amount = new TextBlock { Text = EventText.Amount(paid.Tx.Amount, paid.Tx.Currency), Style = Ui.Style("AmountStyle"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(amount, 2);
            row.Children.Add(amount);
            Latest.Children.Add(new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 6, 16, 6), Child = row });
        }
    }

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        if (step == "not")
            OnNot(this, new RoutedEventArgs());
        else if (step == "same")
            OnSame(this, new RoutedEventArgs());
        else if (step == "rows")
            OnRows(this, new RoutedEventArgs());
        return Task.CompletedTask;
    }
#endif
}
