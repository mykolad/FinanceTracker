using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>How the kinds of sentences are called in Settings and in their menus.</summary>
internal static class SentenceKinds
{
    public static readonly IReadOnlyList<(SentenceKind Kind, string Setting, string About)> All =
    [
        (SentenceKind.Average, "Category above or below your 6-month average", "category averages"),
        (SentenceKind.Extreme, "Lowest or highest month for a category", "lowest and highest months"),
        (SentenceKind.New, "New regular payments", "new regular payments"),
        (SentenceKind.Price, "Price changes of regular payments", "price changes"),
        (SentenceKind.Missing, "Regular payments that didn't come, or are still expected", "payments that didn't come or are still expected"),
    ];
}

/// <summary>What is worth saying about the month, in plain sentences that each open what they are about.</summary>
public sealed partial class SentenceCard : UserControl
{
    private readonly StackPanel _rows = new();
    private readonly TextBlock _title = Ui.Text("", "BodyStrongTextBlockStyle"), _note = Ui.Text("From fixed rules, not AI", "MutedCaptionStyle");
    private MonthSentences? _said;
    private YearMonth _month;
    private bool _isNarrow;

    public SentenceCard()
    {
        IsTabStop = false;
        (_note.HorizontalAlignment, _note.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Center);
        AutomationProperties.SetHeadingLevel(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        Content = new Border { Style = Ui.Style("CardStyle"), Padding = new Thickness(16, 12, 12, 8), Child = new StackPanel { Spacing = 4, Children = { new Grid { Margin = new Thickness(0, 0, 4, 0), Children = { _title, _note } }, _rows } } };
        SizeChanged += (_, e) =>
        {
            if (_isNarrow != (_isNarrow = e.NewSize.Width < 840))
                Show();
        };
    }

    /// <summary>A category's line in the table was asked for.</summary>
    internal event Action<string>? CategoryAsked;

    /// <summary>A day in the calendar was asked for.</summary>
    internal event Action<DateOnly>? DayAsked;

    /// <summary>A kind was turned off, with what to say about it.</summary>
    internal event Action<string, UndoStep>? TurnedOff;

    internal void Show(MonthSentences said, YearMonth month)
    {
        (_said, _month) = (said, month);
        Visibility = Ui.Show(!said.IsEmpty);
        Show();
    }

    private void Show()
    {
        if (_said is not { } said)
            return;
        _title.Text = said.Sentences.Count == 0 ? $"{_month.Name} isn't complete yet" : $"Noticed in {_month.Name}" + (said.IsIncomplete ? " so far" : "");
        _note.Visibility = Ui.Show(said.Sentences.Count > 0);
        _note.Text = (said.ComparesWhole && said.Sentences.Any(s => s.Kind is SentenceKind.Average or SentenceKind.Extreme) ? "Compared at whole cost, as the ratio changed · " : "") + "From fixed rules, not AI";
        _rows.Children.Clear();
        var columns = _isNarrow ? 1 : 2;
        var table = new Grid { ColumnSpacing = 24 };
        for (var i = 0; i < columns; i++)
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < said.Sentences.Count; i++)
        {
            if (i % columns == 0)
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = Row(said.Sentences[i]);
            Grid.SetColumn(row, i % columns);
            Grid.SetRow(row, i / columns);
            table.Children.Add(row);
        }
        _rows.Children.Add(table);
        var quiet = said.IsWaiting ? Waiting(said) : "";
        if (quiet != "")
        {
            var line = Ui.Text(quiet, "MutedCaptionStyle");
            line.Margin = new Thickness(0, 4, 0, 6);
            _rows.Children.Add(line);
        }
    }

    // What is missing, and what the user gets once it is there.
    private string Waiting(MonthSentences said)
    {
        var why = said.Behind.Count > 0 ? $"{string.Join(", ", said.Behind.Select(b => $"{b.Account} has nothing after {Ui.ShortDate(b.End)}"))}. Import the rest"
            : AppServices.Workspace.Coverage.KnownUntil(_month) is var end && end < StatementCoverage.LastDay(_month) ? $"The statements have nothing after {Ui.ShortDate(end)}. Import the rest"
            : $"Some regular payments are still due in {_month.Name}. Import them";
        return $"{why} to see here how the month compares with the ones before.";
    }

    private Grid Row(Sentence sentence)
    {
        var (glyph, text, open) = Words(sentence);
        var link = new Button { Style = Ui.Style("ChartColumnStyle"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 6, 0, 6), Content = Ui.Text(KeepTogether(text)) };
        AutomationProperties.SetName(link, text);
        link.Click += (_, _) => open();
        var about = SentenceKinds.All.First(k => k.Kind == sentence.Kind).About;
        var hide = new MenuFlyoutItem { Text = $"Don't show sentences about {about}" };
        hide.Click += (_, _) => TurnedOff?.Invoke($"You won't see sentences about {about}. Settings › Sentences on Summary brings them back.", AppServices.Workspace.SetTold([sentence.Kind], false));
        var more = new Button { Style = Ui.Style("IconButtonStyle"), VerticalAlignment = VerticalAlignment.Center, Content = new FontIcon { Glyph = "\uE712", FontSize = 12 }, Flyout = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight, Items = { hide } } };
        AutomationProperties.SetName(more, $"More about: {text}");
        var row = new Grid
        {
            ColumnSpacing = 10,
            MinHeight = 38,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            Children = { new FontIcon { Glyph = glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }, link, more },
        };
        Grid.SetColumn(link, 1);
        Grid.SetColumn(more, 2);
        return row;
    }

    private (string Glyph, string Text, Action Open) Words(Sentence sentence)
    {
        const string up = "\uE74A", down = "\uE74B", info = "\uE946";
        static Action OpenOne(RepeatPayment payment) => () => App.MainWindow.Go("regular.one", new RegularRequest(payment.Latest.Rows[0].Id));
        switch (sentence)
        {
            case PriceSentence { Payment: var p, Change: var c }:
                var isUp = c.To > c.From;
                return (isUp ? up : down, $"{p.Merchant} costs {Money.Base(Math.Abs(c.To - c.From))} {(isUp ? "more" : "less")} {RegularText.Per(p.Every)} since {Ui.ShortDate(c.Since)}: {Money.Base(c.To)} instead of {Money.Base(c.From)}.", OpenOne(p));
            case NewSentence { Payment: var p }:
                return (RegularText.Glyph, $"New regular payment: {p.Merchant}, {RegularText.Amount(p)} {RegularText.Per(p.Every)}.", OpenOne(p));
            case MissingSentence { Payment: var p, Date: var date }:
                return (info, $"{p.Merchant} usually comes around {Ui.ShortDate(date)} ({RegularText.Amount(p)}) and isn't in your statements up to {Ui.ShortDate(p.KnownUntil)}.", OpenOne(p));
            case ExpectedSentence { Payments: var payments } e:
                var sums = new[] { (e.Out, "out"), (e.In, "in") }.Where(s => s.Item1 > 0).Select(s => $"{Money.Base(s.Item1)} {s.Item2}");
                return (RegularText.Glyph, $"{(payments.Count == 1 ? "1 regular payment is" : $"{payments.Count:N0} regular payments are")} still expected this month: {string.Join(" and ", sums)}.", () => DayAsked?.Invoke(payments[0].Date));
            case AverageSentence a:
                var isAbove = a.Spent > a.Average;
                return (isAbove ? up : down, $"{a.Name}: {Math.Round(Math.Abs(a.Spent - a.Average) / a.Average * 100)}% {(isAbove ? "above" : "below")} your 6-month average, {Money.Spent(a.Spent)} against {Money.Base(a.Average)}.", () => CategoryAsked?.Invoke(a.CategoryId));
            case ExtremeSentence x:
                var when = x.Since is { } since ? $"since {(since.Year == _month.Year ? since.Name : since.Label)}" : $"in {x.Months} months";
                return (x.IsLowest ? down : up, $"{(x.IsLowest ? "Lowest" : "Highest")} spending on {x.Name} {when}: {Money.Spent(x.Spent)}.", () => CategoryAsked?.Invoke(x.CategoryId));
            default:
                throw new InvalidOperationException(sentence.GetType().Name);
        }
    }

#if DEBUG
    internal void DebugHide(int index) => TurnedOff?.Invoke("Turned off.", AppServices.Workspace.SetTold([_said!.Sentences[index].Kind], false));
#endif

    // An amount and its currency stay on one line.
    private static string KeepTogether(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"(?<=\d) (?=\p{Sc}|[A-Z]{3}\b|(zł|kr|Kč)(?!\w))|(?<=\p{Sc}|\b[A-Z]{3}|\bzł|\bkr|\bKč) (?=-?\d)", "\u00A0");
}
