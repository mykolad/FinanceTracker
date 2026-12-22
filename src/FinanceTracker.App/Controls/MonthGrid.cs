using System.Globalization;
using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace FinanceTracker.App.Controls;

/// <summary>A month as a calendar: what was spent each day, and beside it the payments of the chosen day.</summary>
public sealed partial class MonthGrid : UserControl
{
    private static readonly string[] Weekdays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private readonly Grid _days = new() { ColumnSpacing = 4, RowSpacing = 4 };
    private readonly StackPanel _panel = new() { Spacing = 2 }, _legend = new() { Spacing = 6 };
    private readonly Grid _body = new() { ColumnSpacing = 20, RowSpacing = 16 };
    private readonly Border _side;
    private MonthCalendar? _month;
    private int _chosen;
    private bool _isNarrow;

    public MonthGrid()
    {
        IsTabStop = false;
        _side = new Border { Child = _panel };
        AutomationProperties.SetLiveSetting(_side, AutomationLiveSetting.Polite);
        for (var i = 0; i < 2; i++)
        {
            _body.ColumnDefinitions.Add(new ColumnDefinition());
            _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var i = 0; i < 7; i++)
            _days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.Children.Add(new StackPanel { Spacing = 10, Children = { _days, _legend } });
        _body.Children.Add(_side);
        Content = _body;
        _days.PreviewKeyDown += OnKey;
        Arrange();
        SizeChanged += (_, e) =>
        {
            if (_isNarrow == (_isNarrow = e.NewSize.Width < 820))
                return;
            Arrange();
        };
    }

    /// <summary>The day whose payments are listed.</summary>
    internal int Chosen => _chosen;

    /// <summary>The next or the previous month was asked for with the keyboard.</summary>
    internal event Action<int>? MonthAsked;

    private void Arrange()
    {
        _body.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        _body.ColumnDefinitions[1].Width = _isNarrow ? new GridLength(0) : new GridLength(280);
        _body.ColumnSpacing = _isNarrow ? 0 : 20;
        Grid.SetColumn(_side, _isNarrow ? 0 : 1);
        Grid.SetRow(_side, _isNarrow ? 1 : 0);
    }

    internal void Show(MonthCalendar month, int? day = null, bool takeFocus = false)
    {
        var isSame = _month?.Month == month.Month;
        _month = month;
        // None was chosen while the month was empty, or another view was shown.
        if (day < 1)
            day = null;
        // The last day anything is known of, as that is what is new.
        _chosen = day is { } asked ? Math.Min(asked, month.Days.Count) : (isSame && _chosen > 0 ? _chosen : Math.Max(1, month.Days.LastOrDefault(d => d.IsKnown && d.Parts.Count > 0)?.Date.Day ?? 1));
        Draw();
        if (takeFocus)
            Cell(_chosen)?.Focus(FocusState.Keyboard);
    }

    private Button? Cell(int day) => _days.Children.OfType<Button>().ElementAtOrDefault(day - 1);

    private void Draw()
    {
        var isLarge = Ui.IsLargeText;
        _days.Children.Clear();
        _days.RowDefinitions.Clear();
        _days.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < 7; i++)
            Put(Ui.Text(Weekdays[i], "MutedCaptionStyle"), i, 0);
        AutomationProperties.SetName(_days, $"Spending per day in {_month!.Month.Label}. Use the arrow keys to move between days.");
        for (var i = 0; i < _month.Days.Count; i++)
        {
            var (column, row) = ((_month.Before + i) % 7, 1 + (_month.Before + i) / 7);
            if (_days.RowDefinitions.Count <= row)
                _days.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = isLarge ? 92 : 78 });
            Put(Day(_month.Days[i], isLarge), column, row);
        }
        ShowLegend();
        ShowDay();

        void Put(FrameworkElement element, int column, int row)
        {
            Grid.SetColumn(element, column);
            Grid.SetRow(element, row);
            _days.Children.Add(element);
        }
    }

    private static string Short(decimal amount) => Money.Format(amount, AppServices.Workspace.BaseCurrency, amount == Math.Round(amount) ? 0 : 2);

    private static TextBlock Line(string text, string style)
    {
        var line = Ui.Text(text, style);
        (line.TextWrapping, line.TextTrimming, line.FontSize) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, 11);
        return line;
    }

    // The dashes are given to each: from a style, only the first one to ask gets them.
    private static Rectangle Dashed() => new() { Style = Ui.Style("DashedStyle"), StrokeDashArray = [3, 2] };

    private static Grid Expected(string text)
    {
        var words = Line(text, "MutedCaptionStyle");
        words.Margin = new Thickness(5, 0, 5, 1);
        return new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { Dashed(), words } };
    }

    private Button Day(CalendarDay day, bool isLarge)
    {
        var number = new Grid { Children = { Ui.Text(day.Date.Day.ToString(CultureInfo.InvariantCulture), "CaptionTextBlockStyle") } };
        if (day.Income > 0)
        {
            var income = Line("+" + Money.Whole(day.Income), "IncomingCaptionStyle");
            income.HorizontalAlignment = HorizontalAlignment.Right;
            number.Children.Add(income);
        }
        var content = new StackPanel { Spacing = 1, Padding = new Thickness(7, 4, 7, 5), Children = { number } };
        if (day.IsKnown)
        {
            var amount = Ui.Text(day.Spent == 0 ? "–" : Money.Spent(day.Spent), "BodyStrongTextBlockStyle");
            (amount.TextWrapping, amount.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            content.Children.Add(amount);
        }
        if (!isLarge && day.Regular.Count > 0)
        {
            var name = Line(day.Regular.Count == 1 ? day.Regular[0].Merchant : $"{day.Regular.Count} regular", "CaptionTextBlockStyle");
            Grid.SetColumn(name, 1);
            content.Children.Add(new Grid
            {
                ColumnSpacing = 4,
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
                Children = { new FontIcon { Glyph = RegularText.Glyph, FontSize = 10 }, name },
            });
        }
        else if (!isLarge && day.Expected.Count > 0)
        {
            content.Children.Add(Expected(day.Expected.Count > 1 ? $"{day.Expected.Count} expected" : day.Expected[0].IsIncome ? "+" + Short(day.Expected[0].Payment.Amount) : Short(-day.Expected[0].Payment.Amount)));
        }
        var layers = new Grid();
        if (!day.IsKnown)
            layers.Children.Add(new HatchedBar { IsEvent = false, Opacity = 0.25 });
        layers.Children.Add(content);
        layers.Children.Add(new Border { Style = Ui.Style("DayChosenStyle"), Visibility = Ui.Show(day.Date.Day == _chosen) });
        var cell = new Button { Style = Ui.Style(day.IsKnown && day.Level > 0 ? $"Day{day.Level}Style" : "DayStyle"), Content = layers, IsTabStop = day.Date.Day == _chosen };
        var spoken = Title(day) + ": " + (day.IsKnown ? $"spent {Money.Base(day.Spent)}" + (day.Income > 0 ? $", income {Money.Base(day.Income)}" : "") + (day.Regular.Count > 0 ? $", regular: {string.Join(", ", day.Regular.Select(p => p.Merchant))}" : "") : "not imported yet")
            + string.Concat(day.Expected.Select(e => $", {e.Payment.Merchant} {RegularText.Amount(e.Payment)} expected"));
        AutomationProperties.SetName(cell, spoken);
        if (day.Expected.Count > 0)
            ToolTipService.SetToolTip(cell, string.Join("\n", day.Expected.Select(e => $"{e.Payment.Merchant}: {RegularText.Amount(e.Payment)} expected")));
        cell.Click += (_, _) => Choose(day.Date.Day);
        return cell;
    }

    private static string Title(CalendarDay day) => day.Date.ToString("dddd d MMMM", CultureInfo.InvariantCulture);

    private void Choose(int day)
    {
        foreach (var (number, isChosen) in new[] { (_chosen, false), (day, true) })
        {
            if (Cell(number) is not { } cell)
                continue;
            cell.IsTabStop = isChosen;
            ((Grid)cell.Content).Children[^1].Visibility = Ui.Show(isChosen);
        }
        _chosen = day;
        Cell(day)?.Focus(FocusState.Programmatic);
        ShowDay();
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var column = (_month!.Before + _chosen - 1) % 7;
        var last = _month.Days.Count;
        int? to = e.Key switch
        {
            VirtualKey.Left => _chosen - 1, VirtualKey.Right => _chosen + 1, VirtualKey.Up => _chosen - 7, VirtualKey.Down => _chosen + 7,
            VirtualKey.Home => Math.Max(1, _chosen - column), VirtualKey.End => Math.Min(last, _chosen + 6 - column),
            _ => null,
        };
        if (e.Key is VirtualKey.PageUp or VirtualKey.PageDown)
            MonthAsked?.Invoke(e.Key == VirtualKey.PageUp ? -1 : 1);
        else if (to is null)
            return;
        else if (to >= 1 && to <= last)
        {
            Choose(to.Value);
            Cell(_chosen)?.Focus(FocusState.Keyboard);
        }
        e.Handled = true;
    }

    private void ShowLegend()
    {
        _legend.Children.Clear();
        var keys = new WrapPanel();
        void Key(FrameworkElement mark, string text) => keys.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 10, 0), Children = { mark, Ui.Text(text, "MutedCaptionStyle") } });
        FrameworkElement Shade(int level) => new Button { Style = Ui.Style(level == 0 ? "DayStyle" : $"Day{level}Style"), Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center, IsTabStop = false, IsHitTestVisible = false };
        Key(Shade(0), "nothing");
        var limits = _month!.Limits;
        for (var i = 0; i < limits.Count; i++)
            // Two limits are the same when the days are much alike. Nothing is between them.
            if (i == 0 || limits[i] > limits[i - 1])
                Key(Shade(i + 1), $"up to {Short(limits[i])}");
        Key(Shade(4), "more");
        if (_month.Days.Any(d => !d.IsKnown))
        {
            var dashed = Dashed();
            (dashed.Width, dashed.Height, dashed.VerticalAlignment) = (22, 12, VerticalAlignment.Center);
            Key(dashed, "expected, not paid yet");
        }
        foreach (var hidden in keys.Children.OfType<StackPanel>().Select(k => k.Children[0]))
            AutomationProperties.SetAccessibilityView(hidden, AccessibilityView.Raw);
        _legend.Children.Add(keys);
        _legend.Children.Add(Ui.Text("Shades follow how this month's days compare with each other, so one large day, like rent, doesn't make the rest look empty."
            + (_month.Days.LastOrDefault(d => d.IsKnown) is { } last && last.Date.Day < _month.Days.Count ? $" Days after {Ui.ShortDate(last.Date)} are not imported yet." : ""), "MutedCaptionStyle"));
    }

    private void ShowDay()
    {
        var day = _month!.Days[_chosen - 1];
        _panel.Children.Clear();
        _panel.Children.Add(Ui.Text(Title(day), "BodyStrongTextBlockStyle"));
        _panel.Children.Add(Ui.Text(day.IsKnown ? $"Spent {Money.Base(day.Spent)} · {Ui.Transactions(day.Parts.Count)}" : "Not imported yet" + (day.Expected.Count > 0 ? $" · {day.Expected.Count} expected" : ""), "MutedCaptionStyle"));
        foreach (var part in day.Parts)
        {
            var regular = AppServices.Workspace.Repeats.Of(part.Row) is { } found && day.Regular.Contains(found) ? found : null;
            Add(part.Row.Tx.Description, EventText.Category([part]) + (part.SectionId == CategoryTree.Investments ? " · invested" : "") + (part.Whole == part.Amount ? "" : $" · your share of {Money.Spent(-part.Whole)}") + (part.Row.Added is null ? "" : $" · {SharingText.Partner} paid, added by you") + EventText.Converted(part), EventText.Amount(part.Amount, part.Currency), part.Amount > 0, regular, false,
                () =>
                {
                    if (part.Row.Added is null)
                        App.MainWindow.Go("review", new ReviewRequest([part.Row.Id], part.Row.Tx.Description));
                    else
                        App.MainWindow.Go("owes");
                });
        }
        foreach (var expected in day.Expected)
            Add(expected.Payment.Merchant, $"Expected, not paid yet · {RegularText.When(expected.Payment).ToLowerInvariant()}", (expected.IsIncome ? "+" : "") + RegularText.Amount(expected.Payment), expected.IsIncome, expected.IsIncome ? null : expected.Payment, true, null);
        if (day.IsKnown && day.Parts.Any(p => p.Row.Added is null))
        {
            var link = new HyperlinkButton { Content = "Show this day in Review", Style = Ui.Style("LinkStyle"), Margin = new Thickness(-4, 8, 0, 0) };
            link.Click += (_, _) => App.MainWindow.Go("review", new ReviewRequest(day.Parts.Where(p => p.Row.Added is null).Select(p => p.Row.Id).Distinct().ToList(), Title(day)));
            _panel.Children.Add(link);
        }
        else if (!day.IsKnown)
        {
            var link = new HyperlinkButton { Content = "Open Regular payments", Style = Ui.Style("LinkStyle"), Margin = new Thickness(-4, 8, 0, 0) };
            link.Click += (_, _) => App.MainWindow.Go("regular");
            _panel.Children.Add(link);
        }

        void Add(string name, string detail, string amount, bool isIncoming, RepeatPayment? regular, bool isExpected, Action? open)
        {
            var (title, sub) = (Ui.Text(name, isExpected ? "MutedTextStyle" : "BodyTextBlockStyle"), Ui.Text(detail, "MutedCaptionStyle"));
            (title.TextWrapping, title.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            if (isExpected)
                title.FontStyle = sub.FontStyle = Windows.UI.Text.FontStyle.Italic;
            var head = new Grid { ColumnSpacing = regular is null ? 0 : 5, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
            if (regular is not null)
                head.Children.Add(new FontIcon { Glyph = RegularText.Glyph, FontSize = 11 });
            Grid.SetColumn(title, 1);
            head.Children.Add(title);
            var figure = new TextBlock { Text = amount, Style = Ui.Style(isExpected ? "MutedFigureStyle" : isIncoming ? "IncomingAmountStyle" : "AmountStyle"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(figure, 1);
            var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } }, Children = { new StackPanel { Children = { head, sub } }, figure } };
            // Nothing to open, as for an expected salary.
            if (regular is null && open is null)
            {
                row.Margin = new Thickness(0, 6, 0, 6);
                _panel.Children.Add(row);
                return;
            }
            var button = new Button { Style = Ui.Style("ChartColumnStyle"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 6, 0, 6), Content = row };
            AutomationProperties.SetName(button, $"{name}, {detail}, {amount}" + (regular is null ? "" : ". Open in Regular payments"));
            button.Click += (_, _) =>
            {
                if (regular is not null)
                    App.MainWindow.Go("regular.one", new RegularRequest(regular.Latest.Rows[0].Id));
                else
                    open?.Invoke();
            };
            _panel.Children.Add(button);
        }
    }

#if DEBUG
    internal void DebugChoose(int day) => Choose(day);
#endif
}
