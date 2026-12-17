using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>How sure a category is, in three steps.</summary>
public sealed partial class ConfidenceBars : UserControl
{
    public ConfidenceBars() => InitializeComponent();

    public int Level
    {
        get;
        set
        {
            field = value;
            Bar2.Opacity = value >= 2 ? 1 : 0.25;
            Bar3.Opacity = value >= 3 ? 1 : 0.25;
            AutomationProperties.SetName(this, value switch { 3 => "High confidence", 2 => "Medium confidence", _ => "Low confidence" });
        }
    } = 3;
}
