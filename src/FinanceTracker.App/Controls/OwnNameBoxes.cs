using FinanceTracker.App.Services;
using FinanceTracker.Matching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>The user's name as banks write it: a box for each spelling, and a button for one more.</summary>
public sealed partial class OwnNameBoxes : StackPanel
{
    private readonly StackPanel _rows = new() { Spacing = 6 };

    // What the boxes said when they were filled or last saved. Another PC can have changed other names since.
    private IReadOnlyList<string> _shown = [];

    public OwnNameBoxes()
    {
        Spacing = 4;
        var add = new HyperlinkButton
        {
            Style = Ui.Style("LinkStyle"),
            Padding = new Thickness(0, 4, 0, 4),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "\uE710", FontSize = 12 }, new TextBlock { Text = "Add another spelling" } } },
        };
        AutomationProperties.SetName(add, "Add another spelling of your name");
        add.Click += (_, _) =>
        {
            // One that is still empty will do.
            var box = Boxes.FirstOrDefault(b => string.IsNullOrWhiteSpace(b.Text)) ?? Add("");
            // A box that was just added can't have the focus before it is laid out.
            box.UpdateLayout();
            box.Focus(FocusState.Programmatic);
        };
        Children.Add(_rows);
        Children.Add(add);
        Add("");
    }

    /// <summary>After what the user changed was saved, which is whenever they leave a box or remove one.</summary>
    public event EventHandler? Saved;

    public bool IsBlank => Boxes.All(b => string.IsNullOrWhiteSpace(b.Text));

    private IEnumerable<TextBox> Boxes => _rows.Children.Cast<Grid>().Select(r => (TextBox)r.Children[0]);

    /// <summary>Shows the stored names. Leaves the boxes alone when they are the same, as the user may be typing.</summary>
    public void Fill()
    {
        var names = AppServices.Workspace.OwnNames;
        if (names.ToHashSet().SetEquals(_shown))
            return;
        _shown = names;
        Show(names);
    }

    /// <summary>Shows the stored names whatever was typed, as all the data was replaced.</summary>
    public void FillAnew()
    {
        _shown = AppServices.Workspace.OwnNames;
        Show(_shown);
    }

    public void Save()
    {
        var typed = OwnName.Distinct(Boxes.Select(b => b.Text));
        if (typed.SequenceEqual(_shown))
            return;
        AppServices.Workspace.ChangeOwnNames(_shown, typed);
        _shown = typed;
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private void Show(IReadOnlyList<string> names)
    {
        _rows.Children.Clear();
        foreach (var name in names.DefaultIfEmpty(""))
            Add(name);
    }

    private TextBox Add(string name)
    {
        var box = new TextBox { Text = name, PlaceholderText = "First and last name" };
        var remove = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(remove, "Remove");
        Grid.SetColumn(remove, 1);
        var row = new Grid { ColumnSpacing = 4, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { box, remove } };
        box.SaveOnLeave(Save);
        remove.Click += (_, _) =>
        {
            var at = _rows.Children.IndexOf(row);
            if (at < 0)
                return;
            _rows.Children.RemoveAt(at);
            Number();
            Boxes.ElementAt(Math.Max(0, at - 1)).Focus(FocusState.Programmatic);
            Save();
        };
        _rows.Children.Add(row);
        Number();
        return box;
    }

    // The only box is emptied rather than removed.
    private void Number()
    {
        var count = _rows.Children.Count;
        foreach (var (row, i) in _rows.Children.Cast<Grid>().Select((r, i) => (r, i)))
        {
            AutomationProperties.SetName(row.Children[0], i == 0 ? "Your name on bank statements" : $"Your name on bank statements, spelling {i + 1}");
            AutomationProperties.SetName(row.Children[1], $"Remove spelling {i + 1} of your name");
            row.Children[1].Visibility = Ui.Show(count > 1);
        }
    }

#if DEBUG
    internal void Type(string names) => Show(names.Split('|'));
#endif
}
