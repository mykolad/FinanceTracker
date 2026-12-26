using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>Shows a category's icon, and opens the ones to choose from. An emoji can be typed there too.</summary>
internal sealed partial class IconButton : Button
{
    private readonly FontIcon _icon = new() { FontSize = 20 };

    public IconButton()
    {
        Width = Height = 44;
        Padding = new Thickness(0);
        Content = _icon;
        ToolTipService.SetToolTip(this, "Choose an icon or an emoji");
        AutomationProperties.SetName(this, "Icon. Change");
        Click += (_, _) => Open();
    }

    /// <summary>The icon shown.</summary>
    public string Icon { get => _icon.Glyph; set => _icon.SetIcon(value); }

    /// <summary>Whether it was chosen by the user, and can be given up for the usual one.</summary>
    public bool IsChosen { get; set; }

    /// <summary>With the icon chosen, or null for the usual one.</summary>
    public event Action<string?>? Picked;

    private void Open()
    {
        var flyout = new Flyout();
        flyout.Content = Choices(icon =>
        {
            flyout.Hide();
            Picked?.Invoke(icon);
        });
        flyout.ShowAt(this);
    }

    internal FrameworkElement Choices(Action<string?> pick)
    {
        var grid = new GridView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, MaxHeight = 300 };
        AutomationProperties.SetName(grid, "Icons");
        foreach (var (name, glyph) in CategoryIcons.Library)
        {
            var item = new GridViewItem { Content = new FontIcon { Glyph = glyph, FontFamily = Ui.IconFont(glyph), FontSize = 18 }, Tag = glyph, Width = 40, Height = 40, MinWidth = 0, MinHeight = 0, IsSelected = glyph == Icon };
            AutomationProperties.SetName(item, name);
            ToolTipService.SetToolTip(item, name);
            grid.Items.Add(item);
        }
        grid.ItemClick += (_, e) =>
        {
            // The clicked item is the content of the container that holds the character.
            if (grid.Items.OfType<GridViewItem>().FirstOrDefault(i => ReferenceEquals(i, e.ClickedItem) || ReferenceEquals(i.Content, e.ClickedItem)) is { } item)
                pick((string)item.Tag);
        };

        var box = new TextBox { PlaceholderText = "Press Windows and . for emoji", Text = CategoryIcons.EmojiIn(Icon) ?? "" };
        AutomationProperties.SetName(box, "Emoji");
        var use = new Button { Content = "Use", VerticalAlignment = VerticalAlignment.Stretch };
        var problem = Ui.Text("", "BadTextStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        void Check()
        {
            use.IsEnabled = CategoryIcons.EmojiIn(box.Text) is not null;
            var isWrong = !use.IsEnabled && box.Text.Trim() != "";
            problem.Visibility = Ui.Show(isWrong);
            SharingDialogs.Say(problem, isWrong ? "That isn’t an emoji." : "");
        }
        box.TextChanged += (_, _) => Check();
        use.Click += (_, _) => pick(CategoryIcons.EmojiIn(box.Text));
        Check();
        var emoji = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(use, 1);
        emoji.Children.Add(box);
        emoji.Children.Add(use);
        var usual = new HyperlinkButton { Content = "Use the usual icon", Style = Ui.Style("LinkStyle"), Visibility = Ui.Show(IsChosen) };
        usual.Click += (_, _) => pick(null);
        return new StackPanel { Width = 372, Spacing = 8, Children = { grid, Ui.Text("Or an emoji", "MutedCaptionStyle"), emoji, problem, usual } };
    }
}
