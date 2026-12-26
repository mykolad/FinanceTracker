using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>The name of an account, with a small icon in front when the user marked it as being for investing.</summary>
public sealed partial class AccountName : Grid
{
    public const string ForInvesting = "Account for investing";

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(AccountName), new PropertyMetadata("", (d, _) => ((AccountName)d).Show()));
    public static readonly DependencyProperty IsForInvestingProperty = DependencyProperty.Register(nameof(IsForInvesting), typeof(bool), typeof(AccountName), new PropertyMetadata(false, (d, _) => ((AccountName)d).Show()));
    public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(nameof(TextStyle), typeof(Style), typeof(AccountName), new PropertyMetadata(null, (d, e) => ((AccountName)d)._name.Style = (Style)e.NewValue));

    private readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
    // Most accounts have none, and there is one of these in every row.
    private FontIcon? _icon;

    public AccountName()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        SetColumn(_name, 1);
        Children.Add(_name);
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public bool IsForInvesting { get => (bool)GetValue(IsForInvestingProperty); set => SetValue(IsForInvestingProperty, value); }

    public Style? TextStyle { get => (Style?)GetValue(TextStyleProperty); set => SetValue(TextStyleProperty, value); }

    /// <summary>In how many lines it may be written.</summary>
    public int Lines { set => (_name.MaxLines, _name.TextWrapping) = (value, value > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap); }

    /// <summary>What a screen reader says, and what stands where there is no room for the icon.</summary>
    internal static string Spoken(string name, bool isForInvesting) => isForInvesting ? $"{name}, for investing" : name;

    private void Show()
    {
        _name.Text = Text;
        AutomationProperties.SetName(_name, Spoken(Text, IsForInvesting));
        ToolTipService.SetToolTip(this, IsForInvesting ? $"{Text}{Environment.NewLine}{ForInvesting}" : Text);
        if (IsForInvesting && _icon is null)
        {
            _icon = new FontIcon { Glyph = InvestingAccountsDialog.Glyph, FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAccessibilityView(_icon, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Children.Add(_icon);
        }
        if (_icon is not null)
            _icon.Visibility = Ui.Show(IsForInvesting);
    }
}
