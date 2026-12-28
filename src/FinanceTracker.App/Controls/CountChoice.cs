using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>"Your share" or "Whole cost": how Summary and History count what is shared. There is nothing to choose before a ratio is set.</summary>
public sealed partial class CountChoice : UserControl
{
    private static int _made;

    private readonly RadioButton _mine, _whole;
    private readonly Grid _holder;

    public CountChoice()
    {
        IsTabStop = false;
        // One group for the two, so that the arrow keys go from one to the other, and not into the one of another page.
        var group = $"count{++_made}";
        (_mine, _whole) = (Choice("Your share", "\uE77B", group), Choice("Whole cost", "\uE716", group));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _mine, _whole } };
        AutomationProperties.SetName(buttons, "Count shared costs as");
        // Around the buttons, as ones that are turned off have no tooltip of their own.
        _holder = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { new Border { Style = Ui.Style("SegmentTrackStyle"), Child = buttons } } };
        Content = _holder;
        _mine.Click += (_, _) => Choose(false);
        _whole.Click += (_, _) => Choose(true);
    }

    /// <summary>The same on both pages, until the app is closed. Whole costs to begin with, as those are what the statements say.</summary>
    internal static bool IsWhole { get; set; } = true;

    /// <summary>Only the user's share of shared costs counts.</summary>
    internal static bool IsMine => !IsWhole && AppServices.Workspace.Sharing.HasRatio;

    public event EventHandler? Changed;

    private static RadioButton Choice(string text, string glyph, string group)
    {
        var choice = new RadioButton
        {
            Style = Ui.Style("SegmentStyle"), GroupName = group,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = glyph, FontSize = 12 }, new TextBlock { Text = text, FontSize = 12 } } },
        };
        AutomationProperties.SetName(choice, text);
        return choice;
    }

    internal void Choose(bool isWhole)
    {
        IsWhole = isWhole;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Show(string? tag)
    {
        Visibility = Ui.Show(AppServices.Workspace.Sharing.HasRatio);
        (_mine.IsChecked, _whole.IsChecked) = (!IsWhole, IsWhole);
        _mine.IsEnabled = _whole.IsEnabled = tag != Tags.Private;
        ToolTipService.SetToolTip(_holder, tag == Tags.Private ? "Private payments are all yours, so there is nothing to divide."
            : "Your share: shared costs counted at your ratio. Whole cost: the full amounts.");
    }
}
