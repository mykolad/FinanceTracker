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

    public MonthPicker()
    {
        _previous = Arrow("", "Previous month", -1);
        _next = Arrow("", "Next month", 1);
        _label.Background = _previous.Background;
        _label.BorderBrush = _previous.BorderBrush;
        _label.Click += (_, _) => ShowMonths();
        Content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Children = { _previous, _label, _next } };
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

    private void Show()
    {
        _previous.IsEnabled = Among is not { Count: > 0 } || Shown != Among[0];
        _next.IsEnabled = Among is not { Count: > 0 } || Shown != Among[^1];
        var label = IsAnyMonth ? "All months" : Shown.Label;
        _label.Content = label;
        AutomationProperties.SetName(_label, $"Month: {label}. Choose another");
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
        foreach (var month in Among?.Reverse() ?? AppServices.Workspace.Months)
        {
            var item = new ToggleMenuFlyoutItem { Text = month.Label, IsChecked = !IsAnyMonth && month == Shown };
            item.Click += (_, _) => Pick(month);
            flyout.Items.Add(item);
        }
        if (flyout.Items.Count > 0)
            flyout.ShowAt(_label);
    }

    private Button Arrow(string glyph, string name, int step)
    {
        var button = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = glyph, FontSize = 12 } };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => Pick(IsAnyMonth ? Shown : Shown.Add(step));
        return button;
    }
}
