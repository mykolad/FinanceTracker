using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>Every payment that repeats: what it costs a year, when it comes next, and what changed.</summary>
public sealed partial class RegularPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private bool _isNarrow, _isHiddenShown;

    public RegularPage()
    {
        InitializeComponent();
        // The box tells of its text a moment later. On a page that was left by then, that fails.
        Unloaded += (_, _) => SearchBox.TextChanged -= OnSearchChanged;
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    private static Workspace Data => AppServices.Workspace;

    public YearMonth ShownMonth => AppServices.Month;

    private sealed record ViewState(string Search, bool IsHiddenShown);

    public string SaveViewState() => ViewStates.Write(new ViewState(SearchBox.Text, _isHiddenShown));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        _isHiddenShown = view.IsHiddenShown;
        SearchBox.Text = view.Search;
        Refresh();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Refresh();
        if (e.Parameter is EventDone { IsTold: false } done)
        {
            done.IsTold = true;
            Tell(done);
        }
    }

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box says so a moment after the typing, when the page can have been left already.
        if (this.IsStillShown())
            Refresh();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isNarrow != (_isNarrow = e.NewSize.Width < 900))
            Refresh();
    }

    private void OnImport(object sender, RoutedEventArgs e) => App.MainWindow.Go("import");

    private void OnHidden(object sender, RoutedEventArgs e)
    {
        _isHiddenShown = !_isHiddenShown;
        Refresh();
    }

    private void Tell(EventDone? done)
    {
        if (done is null)
            return;
        Done.Say(done.Text, done.Undo);
        Body.ChangeView(null, 0, null);
    }

    private static void Open(RepeatPayment payment) => App.MainWindow.Go("regular.one", new RegularRequest(payment.Latest.Rows[0].Id));

    private void Refresh()
    {
        var found = Data.Repeats;
        var isEmpty = found.All.Count == 0 && found.TurnedDown.Count == 0 && found.Waiting.Count == 0;
        Listed.Visibility = SearchBox.Visibility = Ui.Show(!isEmpty);
        Empty.Visibility = Ui.Show(isEmpty);
        Subtitle.Text = "Payments that repeat: the same merchant, at a regular interval, for a similar amount." + (isEmpty || Data.Coverage.IsEmpty ? "" : $" Found in your statements up to {EventText.LongDate(found.End)}.");
        if (isEmpty)
        {
            var months = Data.Months.OrderBy(m => m).ToList();
            EmptyText.Text = "Regular payments show up after 3 months of statements. " + (months.Count switch
            {
                0 => "You have none so far.",
                1 => $"You have 1 so far: {months[0].Label}.",
                2 => $"You have 2 so far: {(months[0].Year == months[1].Year ? months[0].Name : months[0].Label)} and {months[1].Label}.",
                _ => $"You have {months.Count}, and nothing in them repeats.",
            }) + " Yearly ones need two years.";
            return;
        }
        ShowHints(found);
        ShowTotals(found);
        ShowChanges(found);
        ShowGroups(found);
        ShowHidden(found);
    }

    // -------------------------------------------------------------------- above the list

    private void ShowHints(RepeatPayments found)
    {
        Hints.Children.Clear();
        foreach (var hint in found.Hints(Data).Take(1))
        {
            var join = new Button { Content = "Join them", Style = Ui.Style("AccentButtonStyle") };
            join.Click += (_, _) => Join(hint);
            var apart = new Button { Content = "Keep apart" };
            apart.Click += (_, _) => Tell(new EventDone($"{hint.New.Merchant} and {hint.Old.Merchant} stay two.", Data.KeepApart(hint)));
            Hints.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Title = $"{hint.New.Merchant} looks like {hint.Old.Merchant}.",
                Message = $"Same amount, and it started when {hint.Old.Merchant} stopped.",
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children = { join, apart } },
            });
        }
        Hints.Visibility = Ui.Show(Hints.Children.Count > 0);
    }

    private void Join(SameServiceHint hint)
    {
        var others = Data.SameService.Where(s => s.Value == hint.New.Key || s.Value == hint.Old.Key).Select(s => s.Key).Append(hint.Old.Key);
        Tell(new EventDone($"{hint.Old.Merchant} and {hint.New.Merchant} count as one now.", Data.SetSameService(hint.New.Key, others)));
    }

    private void ShowTotals(RepeatPayments found)
    {
        // Amounts of other currencies can't be added to these.
        var active = found.Active.Where(p => p.Currency == Data.BaseCurrency).ToList();
        var others = found.Active.Count() - active.Count;
        var until = found.End.AddDays(30);
        var expected = active.SelectMany(p => found.Upcoming(p, 30).Select(_ => p.Amount)).ToList();
        var shared = active.Count(p => p.Tag == Tags.Shared);
        Totals.Children.Clear();
        Card(0, "Per month", Money.Base(active.Sum(p => p.PerMonth)), Count(active.Count) + (Data.SharesCosts ? $", {shared:N0} of them Shared" : "") + (others > 0 ? $". {others:N0} in other currencies left out" : ""));
        Card(1, "Per year", Money.Base(active.Sum(p => p.PerYear)), "Weekly, 3-monthly and yearly ones counted at their monthly rate");
        Card(2, "Next 30 days", Money.Base(expected.Sum()), $"{EventText.Payments(expected.Count)} expected by {EventText.LongDate(until)}");

        void Card(int column, string title, string figure, string note)
        {
            var card = new Border
            {
                Style = Ui.Style("CardStyle"),
                Padding = new Thickness(18, 14, 18, 14),
                Child = new StackPanel { Spacing = 4, Children = { Ui.Text(title, "MutedCaptionStyle"), Ui.Text(figure, "KpiStyle"), Ui.Text(note, "MutedCaptionStyle") } },
            };
            Grid.SetColumn(card, column);
            Totals.Children.Add(card);
        }
    }

    private static string Count(int count) => count == 1 ? "1 regular payment" : $"{count:N0} regular payments";

    private static Grid Head(string title, string note)
    {
        var name = Ui.Text(title, "BodyStrongTextBlockStyle");
        AutomationProperties.SetHeadingLevel(name, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var text = Ui.Text(note, "MutedCaptionStyle");
        (text.HorizontalAlignment, text.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Center);
        return new Grid { Padding = new Thickness(16, 12, 16, 8), Children = { name, text } };
    }

    private void ShowChanges(RepeatPayments found)
    {
        var changes = found.Changes;
        ChangesCard.Visibility = Ui.Show(changes.Count > 0);
        Changes.Children.Clear();
        Changes.Children.Add(Head("What changed in the last 12 months", changes.Count == 1 ? "1 change" : $"{changes.Count:N0} changes"));
        foreach (var change in changes)
        {
            var payment = change.Payment;
            var amount = Money.Format(payment.Amount, payment.Currency);
            var (kind, text) = change switch
            {
                { Kind: RepeatChangeKind.NotSeen } => ("Not seen", $"usually around {Ui.ShortDate(payment.Next)} ({amount}). Not in your statements up to {Ui.ShortDate(payment.KnownUntil)}."),
                { Kind: RepeatChangeKind.Ended } => ("Ended", $"last on {EventText.LongDate(payment.Latest.Date)}. The two after that didn't come."),
                { Price: { } price } => (price.To > price.From ? "↑ Price up" : "↓ Price down",
                    $"{Money.Format(price.From, payment.Currency)} → {Money.Format(price.To, payment.Currency)} since {EventText.LongDate(price.Since)}, {RegularText.PerYear(payment, price)}"),
                _ => ("New", $"{RegularText.Amount(payment)} {RegularText.Per(payment.Every)}, first on {EventText.LongDate(payment.Since)}"),
            };
            var row = new Grid
            {
                ColumnSpacing = 12,
                RowSpacing = 6,
                ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(104) }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
                RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto } },
            };
            row.Children.Add(Badge(kind));
            var words = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children = { NameLink(payment), Ui.Text(text, "MutedTextStyle") } };
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            if (change.Kind == RepeatChangeKind.NotSeen)
            {
                var end = new Button { Content = "Mark as ended" };
                ToolTipService.SetToolTip(end, "Moves it to Ended. If it comes again, it comes back by itself.");
                end.Click += (_, _) => Tell(RegularDialogs.End(payment));
                var keep = new Button { Content = "Still active" };
                ToolTipService.SetToolTip(keep, "Stops asking until another one doesn't come.");
                keep.Click += (_, _) => Tell(RegularDialogs.Keep(payment));
                AutomationProperties.SetName(end, $"Mark {payment.Merchant} as ended");
                AutomationProperties.SetName(keep, $"{payment.Merchant} is still active");
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { end, keep } };
                Grid.SetColumn(buttons, _isNarrow ? 1 : 2);
                Grid.SetRow(buttons, _isNarrow ? 1 : 0);
                row.Children.Add(buttons);
            }
            Changes.Children.Add(new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 6, 16, 6), MinHeight = 44, Child = row });
        }
    }

    private static Border Badge(string text) => new()
    {
        Style = Ui.Style("ChipStyle"),
        Padding = new Thickness(8, 1, 8, 2),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Style = Ui.Style("CaptionTextBlockStyle") },
    };

    private static HyperlinkButton NameLink(RepeatPayment payment)
    {
        var name = new HyperlinkButton
        {
            Style = Ui.Style("LinkStyle"),
            Padding = new Thickness(0),
            Content = new TextBlock { Text = payment.Merchant, Style = Ui.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap },
        };
        AutomationProperties.SetName(name, $"Open {payment.Merchant}");
        ToolTipService.SetToolTip(name, $"{payment.Merchant}, {RegularText.When(payment).ToLowerInvariant()}");
        name.Click += (_, _) => Open(payment);
        return name;
    }

    // -------------------------------------------------------------------- the list

    private void ShowGroups(RepeatPayments found)
    {
        Groups.Children.Clear();
        var words = SearchBox.Text.Trim();
        bool IsWanted(string name) => words == "" || name.Contains(words, StringComparison.CurrentCultureIgnoreCase);
        var active = found.Active.Where(p => IsWanted(p.Merchant)).ToList();
        Group("Subscriptions", active.Where(p => !p.IsCommitment).ToList());
        Group("Bills and commitments", active.Where(p => p.IsCommitment).ToList());

        var waiting = found.Waiting.Where(r => IsWanted(Merchant.Text(r.Tx))).ToList();
        if (waiting.Count > 0)
            Groups.Children.Add(Card([Head("Waiting for a second year", "Yearly payments show above once they come twice"), .. waiting.Select(WaitingRow)]));
        var ended = found.All.Where(p => p.State == RepeatState.Ended && IsWanted(p.Merchant)).OrderByDescending(p => p.Latest.Date).ToList();
        if (ended.Count > 0)
            Groups.Children.Add(Card([Head("Ended", "Not counted in the totals"), .. ended.Select(p => Row(p))]));
        if (words != "" && active.Count + waiting.Count + ended.Count == 0)
            Groups.Children.Add(Card([new Border { Padding = new Thickness(16, 14, 16, 14), Child = Ui.Text($"No regular payment called \"{words}\".", "MutedTextStyle") }]));

        void Group(string title, List<RepeatPayment> payments)
        {
            if (payments.Count == 0)
                return;
            var counted = payments.Where(p => p.Currency == Data.BaseCurrency).ToList();
            Groups.Children.Add(Card([Head(title, $"{Money.Base(counted.Sum(p => p.PerMonth))} a month · {Money.Base(counted.Sum(p => p.PerYear))} a year"), Titles(), .. payments.Select(p => Row(p))]));
        }
    }

    private static Border Card(IEnumerable<UIElement> rows)
    {
        var table = new StackPanel();
        foreach (var row in rows)
            table.Children.Add(row);
        return new Border { Style = Ui.Style("CardStyle"), Child = table };
    }

    private Grid Columns() => new()
    {
        ColumnSpacing = 14,
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(_isNarrow ? 0 : 110) }, new ColumnDefinition { Width = new GridLength(150) },
            new ColumnDefinition { Width = new GridLength(110) }, new ColumnDefinition { Width = new GridLength(120) }, new ColumnDefinition { Width = new GridLength(32) },
        },
    };

    private static void Add(Grid row, int column, FrameworkElement cell)
    {
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private Border Titles()
    {
        var head = Columns();
        string[] titles = ["Merchant and category", _isNarrow ? "" : "How often", "Latest amount", "Per year", "Next expected"];
        for (var i = 0; i < titles.Length; i++)
            Add(head, i, new TextBlock { Text = titles[i], Style = Ui.Style("ColumnHeadStyle"), HorizontalAlignment = i > 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left });
        return new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 0, 16, 0), Height = 32, Child = head };
    }

    private static TextBlock Figure(string text, string style = "CaptionTextBlockStyle") =>
        new() { Text = text, Style = Ui.Style(style), HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

    private Border Row(RepeatPayment payment)
    {
        var isEnded = payment.State == RepeatState.Ended;
        var row = Columns();
        var badge = payment.State switch
        {
            RepeatState.NotSeen => $"Not seen in {payment.Next.ToString("MMM", System.Globalization.CultureInfo.InvariantCulture)}",
            RepeatState.New => "New",
            _ when !isEnded && payment.PriceChanges.LastOrDefault() is { } change && change.Since > Data.Repeats.End.AddYears(-1) => $"{(change.To > change.From ? "↑" : "↓")} {Money.Format(Math.Abs(change.To - change.From), payment.Currency)}",
            _ => null,
        };
        var name = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } }, HorizontalAlignment = HorizontalAlignment.Left };
        name.Children.Add(NameLink(payment));
        if (badge is not null)
            Add(name, 1, Badge(badge));
        var detail = Ui.Text(RegularText.Detail(payment), "MutedCaptionStyle");
        (detail.TextWrapping, detail.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        Add(row, 0, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } });
        if (!_isNarrow)
            Add(row, 1, new TextBlock { Text = RegularText.Every(payment.Every), Style = Ui.Style("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        var amount = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Figure(RegularText.Amount(payment), isEnded ? "FigureStyle" : "AmountStyle") } };
        if (payment.Varies || payment.MaybeChange is not null)
        {
            amount.Children.Add(Figure((payment.Varies ? "average · last " : "last ") + Money.Format(payment.Latest.Amount, payment.Currency), "MutedCaptionStyle"));
            ToolTipService.SetToolTip(amount, payment.Varies ? "The amount varies. This is the average of the last 12 months." : "The last one cost something else. It becomes the new amount when it comes twice.");
        }
        Add(row, 2, amount);
        Add(row, 3, Figure(isEnded ? "–" : Money.Format(payment.PerYear, payment.Currency)));
        var next = Figure(isEnded ? $"Last on {EventText.LongDate(payment.Latest.Date)}" : payment.State == RepeatState.NotSeen ? $"Was due {Ui.ShortDate(payment.Next)}" : EventText.LongDate(payment.Next));
        if (payment.State == RepeatState.NotSeen)
            next.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
        if (isEnded)
            Grid.SetColumnSpan(next, 2);
        Add(row, isEnded ? 3 : 4, next);
        if (isEnded)
            row.Children.RemoveAt(row.Children.Count - 2);
        var more = new Button { Style = Ui.Style("IconButtonStyle"), VerticalAlignment = VerticalAlignment.Center, Content = new FontIcon { Glyph = "\uE712", FontSize = 14 } };
        AutomationProperties.SetName(more, $"More for {payment.Merchant}");
        more.Click += (_, _) => Menu(payment).ShowAt(more);
        Add(row, 5, more);
        return new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 6, 16, 6), MinHeight = 52, Child = row };
    }

    private MenuFlyout Menu(RepeatPayment payment)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Item(string text, string glyph, Action run)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Item("Open", "\uE8A7", () => Open(payment));
        Item("Show its payments in Transactions", "\uE9D5", () => RegularText.ShowRows(payment));
        Item("Same service as…", "\uE71B", async () => Tell(await RegularDialogs.SameServiceAsync(payment)));
        if (payment.State == RepeatState.Ended)
            Item("It goes on", RegularText.Glyph, () => Tell(RegularDialogs.Keep(payment)));
        else
        {
            Item(payment.IsCommitment ? "Move to Subscriptions" : "Move to Bills and commitments", "\uE8DE", () => Tell(RegularDialogs.Move(payment)));
            Item("Mark as ended", "\uE71A", () => Tell(RegularDialogs.End(payment)));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Not a regular payment", "\uE711", () => Tell(RegularDialogs.TurnDown(payment)));
        return menu;
    }

    private Border WaitingRow(LedgerRow paid)
    {
        var row = Columns();
        var (name, next) = (Merchant.Stem(Merchant.Text(paid.Tx)), paid.Tx.Date.AddYears(1));
        Add(row, 0, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(name, "MutedTextStyle"), Ui.Text(RegularText.Category(paid.CategoryId), "MutedCaptionStyle") } });
        if (!_isNarrow)
            Add(row, 1, new TextBlock { Text = "Maybe yearly", Style = Ui.Style("MutedCaptionStyle"), VerticalAlignment = VerticalAlignment.Center });
        Add(row, 2, Figure(Money.Format(-paid.Tx.Amount, paid.Tx.Currency), "MutedFigureStyle"));
        var when = Figure($"Around {EventText.LongDate(next)}?", "MutedCaptionStyle");
        Grid.SetColumnSpan(when, 2);
        Add(row, 3, when);
        var confirm = new Button { Style = Ui.Style("IconButtonStyle"), VerticalAlignment = VerticalAlignment.Center, Content = new FontIcon { Glyph = "\uE710", FontSize = 14 } };
        AutomationProperties.SetName(confirm, $"Mark {name} as yearly");
        ToolTipService.SetToolTip(confirm, $"Paid once, on {EventText.LongDate(paid.Tx.Date)}. Mark it as yearly now if you know it is.");
        confirm.Click += (_, _) => Tell(RegularDialogs.Marked(paid, RepeatInterval.Yearly));
        Add(row, 5, confirm);
        return new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 6, 16, 6), MinHeight = 52, Child = row };
    }

    private void ShowHidden(RepeatPayments found)
    {
        var hidden = found.TurnedDown;
        HiddenLink.Visibility = Ui.Show(hidden.Count > 0);
        HiddenCard.Visibility = Ui.Show(hidden.Count > 0 && _isHiddenShown);
        HiddenLink.Content = _isHiddenShown ? "Hide the list of hidden payments" : $"Hidden: {hidden.Count:N0} not counted as regular · Show";
        Hidden.Children.Clear();
        foreach (var payment in hidden)
        {
            var back = new Button { Content = "Bring back", VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(back, $"Bring {payment.Merchant} back");
            back.Click += (_, _) => Tell(new EventDone($"{payment.Merchant} is a regular payment again.", Data.MarkRepeating(payment.Latest.Rows[0], payment.Every, payment.Varies)));
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            row.Children.Add(new StackPanel { Children = { Ui.Text(payment.Merchant, "MutedTextStyle"), Ui.Text($"{RegularText.Category(payment.CategoryId)} · {RegularText.Every(payment.Every)}, {RegularText.Amount(payment)}", "MutedCaptionStyle") } });
            Add(row, 1, back);
            Hidden.Children.Add(new Border { Style = Ui.Style("RowStyle"), Padding = new Thickness(16, 6, 16, 6), MinHeight = 52, Child = row });
        }
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        RepeatPayment Named(string name) => Data.Repeats.All.Concat(Data.Repeats.TurnedDown).First(p => p.Merchant.StartsWith(name, StringComparison.Ordinal));
        var (word, rest) = step.Split(' ', 2) is [var a, var b] ? (a, b) : (step, "");
        switch (word)
        {
            case "open": Open(Named(rest)); break;
            case "hide": Tell(RegularDialogs.TurnDown(Named(rest))); break;
            case "end": Tell(RegularDialogs.End(Named(rest))); break;
            case "keep": Tell(RegularDialogs.Keep(Named(rest))); break;
            case "move": Tell(RegularDialogs.Move(Named(rest))); break;
            case "same": _ = RegularDialogs.SameServiceAsync(Named(rest)); break;
            case "join": Join(Data.Repeats.Hints(Data)[0]); break;
            case "hidden": OnHidden(this, new RoutedEventArgs()); break;
            case "search": SearchBox.Text = rest; break;
            case "bottom": Body.ChangeView(null, 10000, null, true); break;
            case "to": Body.ChangeView(null, double.Parse(rest), null, true); break;
            case "undo" when Done.Step is { } undo: Data.Undo(undo); break;
        }
        await Task.CompletedTask;
    }
#endif
}
