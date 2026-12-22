using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>"Shared" with two people in front of it, or "Private" with one. Any other text stands alone.</summary>
public sealed partial class TagLabel : StackPanel
{
    private readonly FontIcon _icon = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center };

    public TagLabel()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 5;
        // The text beside it says the same.
        AutomationProperties.SetAccessibilityView(_icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Children.Add(_icon);
        _text.TextTrimming = TextTrimming.CharacterEllipsis;
        _text.MaxWidth = 90;
        Children.Add(_text);
    }

    public string Text
    {
        get => _text.Text;
        set
        {
            _text.Text = value;
            _text.FontStyle = value == Mixed ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
            _icon.Glyph = Glyph(value);
            _icon.Visibility = Ui.Show(_icon.Glyph != "");
        }
    }

    /// <summary>How long the words can be before they are cut off.</summary>
    public double TextRoom
    {
        get => _text.MaxWidth;
        set => _text.MaxWidth = value;
    }

    /// <summary>Without the words, where there is no room for them. Whoever uses it gives the tooltip.</summary>
    public bool IsIconOnly
    {
        get => _text.Visibility == Visibility.Collapsed;
        set => _text.Visibility = Ui.Show(!value);
    }

    public double FontSize
    {
        get => _text.FontSize;
        set => _text.FontSize = value;
    }

    /// <summary>The name of a kind of shared, which looks like Shared.</summary>
    public string Shared
    {
        get => Text;
        set
        {
            Text = value;
            _icon.Glyph = Glyph(Tags.Shared);
            _icon.Visibility = Visibility.Visible;
        }
    }

    /// <summary>What a category shows whose subcategories differ.</summary>
    public const string Mixed = "Mixed";

    public static string Glyph(string? tag) => tag switch { Tags.Shared => "\uE716", Tags.Private => "\uE77B", _ => "" };
}
