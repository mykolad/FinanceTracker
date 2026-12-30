using FinanceTracker.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>One line of Settings: what it is, how it is now, and at the end what changes it. Kept while its page is open, so that the keyboard's place stays when lines come and go.</summary>
internal sealed class SettingRow
{
    private readonly TextBlock _title, _text;
    private readonly StackPanel _words, _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

    public SettingRow(string title, string text = "", params FrameworkElement[] actions)
    {
        _title = Ui.Text(title);
        _text = Ui.Text("", "MutedCaptionStyle");
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite);
        _words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _text } };
        foreach (var action in actions)
        {
            _actions.Children.Add(action);
            action.VerticalAlignment = VerticalAlignment.Center;
            // A button says what it does. Anything else is called what the line is.
            if (action is not (Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or Panel) && AutomationProperties.GetName(action) == "")
                AutomationProperties.SetName(action, title);
        }
        Grid.SetColumn(_actions, 1);
        View = new Border
        {
            Style = Ui.Style("SettingCardStyle"),
            Child = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { _words, _actions } },
        };
        Text = text;
    }

    public Border View { get; }

    /// <summary>In the setup, where a line stands alone.</summary>
    public string Icon
    {
        set
        {
            var grid = (Grid)View.Child;
            grid.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_words, 1);
            Grid.SetColumn(_actions, 2);
            grid.Children.Add(new FontIcon { Glyph = value, FontSize = 18 });
        }
    }

    public string Title { set => _title.Text = value; }

    public string Text
    {
        set
        {
            SharingDialogs.Say(_text, value);
            _text.Visibility = Ui.Show(value != "");
        }
    }

    public bool IsShown { get => View.Visibility == Visibility.Visible; set => View.Visibility = Ui.Show(value); }

    /// <summary>It depends on the line above it.</summary>
    public SettingRow Under()
    {
        View.Margin = new Thickness(32, 0, 0, 4);
        return this;
    }

    /// <summary>More under the words, in the same card.</summary>
    public SettingRow With(FrameworkElement below)
    {
        _words.Children.Add(below);
        return this;
    }

    /// <summary>Another control for the name of the line, such as one with an icon.</summary>
    public SettingRow Called(FrameworkElement name)
    {
        _words.Children[0] = name;
        return this;
    }

    public static ToggleSwitch Switch(Action<bool> turned, string? name = null)
    {
        var made = new ToggleSwitch { OnContent = "On", OffContent = "Off", MinWidth = 0 };
        if (name is not null)
            AutomationProperties.SetName(made, name);
        made.Toggled += (_, _) => turned(made.IsOn);
        return made;
    }

    /// <param name="name">What a screen reader says where the button alone doesn't say what it is about.</param>
    public static Button Button(string text, Action pressed, string? name = null)
    {
        var made = new Button { Content = text };
        if (name is not null)
            AutomationProperties.SetName(made, name);
        made.Click += (_, _) => pressed();
        return made;
    }

    public static TextBlock Heading(string text) => Ui.Text(text, "SettingGroupStyle");
}
