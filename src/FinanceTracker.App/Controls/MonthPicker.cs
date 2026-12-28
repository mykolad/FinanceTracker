using FinanceTracker.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>"‹ November 2026 ›": the month that Transactions, Summary and the page about the two share. The name opens a list of the months with data.</summary>
public sealed partial class MonthPicker : UserControl
{
    private readonly Button _label = new() { MinWidth = 150, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly Button _previous, _next;
    private readonly RadioButton _byMonth, _byYear;
    private readonly Border _choice;

    public MonthPicker()
    {
        _previous = Arrow("", -1);
        _next = Arrow("", 1);
        (_byMonth, _byYear) = (Choice("Month", false), Choice("Year", true));
        _choice = new Border { Style = Ui.Style("SegmentTrackStyle"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _byMonth, _byYear } } };
        _label.Background = _previous.Background;
        _label.BorderBrush = _previous.BorderBrush;
        _label.Click += (_, _) => ShowMonths();
        Content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Children = { _previous, _label, _next, _choice } };
        Show();
        // Until the user picks one the month is the newest there is, and a sync can bring a newer one.
        Loaded += (_, _) => AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    private void OnDataChanged(object? sender, EventArgs e) => Show();

    public event EventHandler? Changed;

    /// <summary>The page shows every month for now. Picking one goes back to a single month.</summary>
    public bool IsAnyMonth
    {
        get;
        set
        {
            field = value;
            Show();
        }
    }

    /// <summary>The only months to choose from, oldest first, where the page has no others. The app's month can be another one, and then the nearest is shown.</summary>
    public IReadOnlyList<Ledger.YearMonth>? Among
    {
        get;
        set
        {
            field = value;
            Show();
        }
    }

    public Ledger.YearMonth Shown => Among is not [var first, ..] ? AppServices.Month
        : AppServices.Month.CompareTo(first) < 0 ? first : AppServices.Month.CompareTo(Among[^1]) > 0 ? Among[^1] : AppServices.Month;

    /// <summary>Whether the page can show a year as well.</summary>
    public bool HasYears
    {
        get;
        set
        {
            field = value;
            Show();
        }
    }

    public bool IsYear => HasYears && AppServices.IsYear;

    /// <summary>"December 2026" or "2026".</summary>
    public string ShownLabel => IsYear ? $"{Shown.Year}" : Shown.Label;

    private IEnumerable<Ledger.YearMonth> Offered => Among ?? AppServices.Workspace.Months;

    private RadioButton Choice(string text, bool isYear)
    {
        var choice = new RadioButton { Content = text, GroupName = "period", Style = Ui.Style("SegmentStyle") };
        AutomationProperties.SetName(choice, isYear ? "Show a year" : "Show a month");
        choice.Click += (_, _) =>
        {
            AppServices.IsYear = isYear;
            // Stepping through years can end in a month that isn't there. Otherwise nobody picked one, and the newest stays the newest after an import.
            if (InYear(Shown.Year) is var month && month != Shown)
                AppServices.Month = month;
            Show();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        return choice;
    }

    // The month being looked at if the year has it, else the last one it has.
    private Ledger.YearMonth InYear(int year)
    {
        var months = Offered.Where(m => m.Year == year).ToList();
        var same = new Ledger.YearMonth(year, Shown.Month);
        return months.Count == 0 || months.Contains(same) ? same : months.Max();
    }

    private bool CanStep(int step) => Among is not { Count: > 0 } among || (IsYear ? among.Any(m => m.Year == Shown.Year + step) : Shown != (step < 0 ? among[0] : among[^1]));

    private void Show()
    {
        (_previous.IsEnabled, _next.IsEnabled) = (CanStep(-1), CanStep(1));
        var unit = IsYear ? "year" : "month";
        foreach (var (arrow, name) in new[] { (_previous, $"Previous {unit}"), (_next, $"Next {unit}") })
        {
            AutomationProperties.SetName(arrow, name);
            ToolTipService.SetToolTip(arrow, name);
        }
        _choice.Visibility = Ui.Show(HasYears);
        (_byMonth.IsChecked, _byYear.IsChecked) = (!AppServices.IsYear, AppServices.IsYear);
        var label = IsAnyMonth ? "All months" : ShownLabel;
        _label.Content = label;
        AutomationProperties.SetName(_label, $"{(IsYear ? "Year" : "Month")}: {label}. Choose another");
    }

    private void Pick(Ledger.YearMonth month)
    {
        AppServices.Month = month;
        Show();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ShowMonths()
    {
        var flyout = new MenuFlyout();
        foreach (var month in IsYear ? Offered.Select(m => m.Year).Distinct().OrderDescending().Select(InYear) : Offered.OrderDescending())
        {
            var item = new ToggleMenuFlyoutItem { Text = IsYear ? $"{month.Year}" : month.Label, IsChecked = !IsAnyMonth && (IsYear ? month.Year == Shown.Year : month == Shown) };
            item.Click += (_, _) => Pick(month);
            flyout.Items.Add(item);
        }
        if (flyout.Items.Count > 0)
            flyout.ShowAt(_label);
    }

    private Button Arrow(string glyph, int step)
    {
        var button = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = glyph, FontSize = 12 } };
        button.Click += (_, _) => Pick(IsAnyMonth ? Shown : IsYear ? InYear(Shown.Year + step) : Shown.Add(step));
        return button;
    }
}
