using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FinanceTracker.App.Controls;

/// <summary>What to show, chosen as in Excel's filters: a search box, one tick for all, and one for each group and each of its lines.</summary>
internal static class TickList
{
    /// <param name="Groups">Each with its name, or "" for a line that belongs to none.</param>
    /// <param name="Off">What has no tick. It can hold more than the lines, and keeps that.</param>
    /// <param name="IsForInvesting">Which lines are accounts for investing, that have an icon.</param>
    public sealed record Lines<T>(IReadOnlyList<(string Name, IReadOnlyList<(string Text, T Value)> Lines)> Groups, IReadOnlySet<T> Off, Func<T, bool>? IsForInvesting = null);

    /// <param name="read">Asked each time it opens.</param>
    /// <param name="changed">Gets all that has no tick, at once with every click.</param>
    public static Flyout Flyout<T>(Func<Lines<T>> read, Action<IReadOnlyList<T>> changed) where T : notnull
    {
        var search = new TextBox { PlaceholderText = "Search" };
        ClearButton.Keep(search);
        AutomationProperties.SetName(search, "Search accounts");
        var list = new StackPanel();
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Content = new StackPanel { Width = 300, Spacing = 8, Children = { search, new ScrollViewer { MaxHeight = 360, Content = list } } },
        };
        WholeText.Follow((UIElement)flyout.Content);
        Lines<T> all = new([], new HashSet<T>());
        HashSet<T> off = [];
        List<(CheckBox Box, List<T> Of)> boxes = [];

        void Mark()
        {
            foreach (var (box, of) in boxes)
            {
                var gone = of.Count(off.Contains);
                box.IsChecked = gone == 0 ? true : gone == of.Count ? false : null;
            }
        }

        void Add(string text, List<T> of, double indent, bool isForInvesting = false)
        {
            // The name has its own tooltip.
            var box = new CheckBox { Content = new AccountName { Text = text, IsForInvesting = isForInvesting }, Margin = new Thickness(indent, 0, 0, 0), MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(box, AccountName.Spoken(text, isForInvesting));
            box.Click += (_, _) =>
            {
                // The click has changed the box already, so it goes by what was ticked before: one that is ticked in part gets the rest.
                if (of.Any(off.Contains))
                    off.ExceptWith(of);
                else
                    off.UnionWith(of);
                Mark();
                changed([.. off]);
            };
            boxes.Add((box, of));
            list.Children.Add(box);
        }

        void Fill()
        {
            list.Children.Clear();
            boxes = [];
            var words = search.Text.Trim();
            bool Has(string text) => text.Contains(words, StringComparison.CurrentCultureIgnoreCase);
            var groups = all.Groups.Select(g => (g.Name, Lines: g.Lines.Where(l => Has(g.Name) || Has(l.Text)).ToList())).Where(g => g.Lines.Count > 0).ToList();
            if (groups.Count == 0)
            {
                list.Children.Add(Ui.Text("Nothing found.", "MutedTextStyle"));
                return;
            }
            Add(words == "" ? "Select all" : "Select all that were found", groups.SelectMany(g => g.Lines).Select(l => l.Value).ToList(), 0);
            foreach (var (name, lines) in groups)
            {
                if (name != "")
                    Add(name, lines.Select(l => l.Value).ToList(), 0);
                foreach (var (text, value) in lines)
                    Add(text, [value], name == "" ? 0 : 28, all.IsForInvesting?.Invoke(value) == true);
            }
            Mark();
        }

        search.TextChanged += (_, _) => Fill();
        flyout.Opening += (_, _) =>
        {
            all = read();
            off = [.. all.Off];
            search.Text = "";
            Fill();
        };
        return flyout;
    }
}
