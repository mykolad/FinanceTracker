using FinanceTracker.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>"‹ November 2026 ›": the month Review and Summary share. The name opens a list of the months with data.</summary>
public sealed partial class MonthPicker : UserControl
{
    private readonly Button _label = new() { MinWidth = 150, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    public MonthPicker()
    {
        var previous = Arrow("", "Previous month", -1);
        var next = Arrow("", "Next month", 1);
        _label.Background = previous.Background;
        _label.BorderBrush = previous.BorderBrush;
        _label.Click += (_, _) => ShowMonths();
        Content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Children = { previous, _label, next } };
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

    private void Show()
    {
        var label = IsAnyMonth ? "All months" : AppServices.Month.Label;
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
        foreach (var month in AppServices.Workspace.Months)
        {
            var item = new ToggleMenuFlyoutItem { Text = month.Label, IsChecked = !IsAnyMonth && month == AppServices.Month };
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
        button.Click += (_, _) => Pick(IsAnyMonth ? AppServices.Month : AppServices.Month.Add(step));
        return button;
    }
}
