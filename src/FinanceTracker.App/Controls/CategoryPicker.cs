using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FinanceTracker.App.Controls;

/// <summary>What the picker offers besides the tree.</summary>
/// <param name="Suggested">Up to three categories to show first, with how sure each is.</param>
/// <param name="AllowUncategorized">Whether "Uncategorized" can be chosen; it is passed on as null.</param>
/// <param name="Categories">Also whole categories, for a tag rule.</param>
internal sealed record PickerOptions(IReadOnlyList<(string Id, Confidence Confidence)>? Suggested = null,
    bool AllowUncategorized = false, bool Categories = false);

/// <summary>The searchable list of categories behind every category chip.</summary>
internal static class CategoryPicker
{
    private sealed record Entry(string? Id, string Label, bool IsHeader, string SearchText);

    public static void Show(FrameworkElement anchor, string? currentId, PickerOptions options, Action<string?> picked)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var (content, search) = Content(currentId, options, flyout.Hide, picked);
        flyout.Content = content;
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    internal static (FrameworkElement Content, TextBox Search) Content(string? currentId, PickerOptions options, Action close, Action<string?> picked)
    {
        var tree = AppServices.Workspace.Tree;
        var search = new TextBox { PlaceholderText = "Search categories", Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetName(search, "Search categories");
        var list = new ListView
        {
            MaxHeight = 320,
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
        };
        AutomationProperties.SetName(list, "Categories");
        var add = new HyperlinkButton { Style = Ui.Style("LinkStyle"), Visibility = Visibility.Collapsed };
        void Pick(string? id)
        {
            close();
            picked(id);
        }

        var entries = Entries(tree, options);
        void Fill()
        {
            var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var isSearching = words.Length > 0;
            list.Items.Clear();
            if (!isSearching && options.Suggested is { Count: > 0 } suggested)
            {
                list.Items.Add(Header("Suggested"));
                foreach (var (id, confidence) in suggested.Where(s => tree.Find(s.Id) is not null))
                    list.Items.Add(Item(id, tree.Path(id), id == currentId, confidence, 8));
            }
            // A header is kept only when something under it is.
            Entry? header = null;
            foreach (var entry in entries)
            {
                if (entry.IsHeader)
                {
                    header = entry;
                    continue;
                }
                if (isSearching && !words.All(w => entry.SearchText.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                    continue;
                if (header is not null)
                    list.Items.Add(Header(header.Label));
                header = null;
                list.Items.Add(Item(entry.Id, entry.Label, entry.Id == currentId && currentId is not null, null, 20));
            }
            add.Visibility = isSearching && list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // From inside a dialog a second one can't open, so there the picker only says so.
            add.IsEnabled = !Ui.IsDialogOpen;
            add.Content = Ui.IsDialogOpen ? "No category matches." : $"No category matches. Add “{search.Text.Trim()}”…";
        }

        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down && list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.IsEnabled) is { } first)
            {
                first.Focus(FocusState.Keyboard);
                e.Handled = true;
            }
            // Enter takes the only match, so typing "super" and Enter is enough.
            else if (e.Key == VirtualKey.Enter && list.Items.OfType<ListViewItem>().Where(i => i.IsEnabled).ToList() is [var only])
            {
                Pick((string?)only.Tag);
                e.Handled = true;
            }
        };
        list.ItemClick += (_, e) =>
        {
            // The clicked item is the content of the container that holds the id.
            if (list.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i, e.ClickedItem) || ReferenceEquals(i.Content, e.ClickedItem)) is { IsEnabled: true } item)
                Pick((string?)item.Tag);
        };
        add.Click += async (_, _) =>
        {
            var name = search.Text.Trim();
            close();
            if (await CategoryDialogs.AddAsync(name) is { } id)
                picked(id);
        };
        Fill();
        return (new StackPanel { Width = 340, Children = { search, list, add } }, search);
    }

    private static List<Entry> Entries(CategoryTree tree, PickerOptions options)
    {
        var entries = new List<Entry>();
        if (options.AllowUncategorized)
            entries.Add(new Entry(null, Categorizer.UncategorizedCategory, false, Categorizer.UncategorizedCategory));
        foreach (var section in tree.Sections)
        {
            entries.Add(new Entry(null, section.Name, true, ""));
            foreach (var category in tree.Children(section.Id))
            {
                if (options.Categories)
                    entries.Add(new Entry(category.Id, category.Name, false, tree.Path(category.Id)));
                entries.AddRange(tree.Children(category.Id).Select(leaf => new Entry(leaf.Id, tree.ShortPath(leaf.Id), false, tree.Path(leaf.Id))));
            }
        }
        return entries;
    }

    // Not focusable or clickable: it only names the group below it.
    private static ListViewItem Header(string text) => new()
    {
        Content = new TextBlock { Text = text, Style = Ui.Style("ColumnHeadStyle") },
        IsEnabled = false,
        MinHeight = 28,
        Padding = new Thickness(8, 4, 8, 0),
    };

    private static ListViewItem Item(string? id, string label, bool isCurrent, Confidence? confidence, double indent)
    {
        var content = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        content.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis });
        if (confidence is { } level)
        {
            var bars = new ConfidenceBars { Level = (int)level };
            Grid.SetColumn(bars, 1);
            content.Children.Add(bars);
        }
        var item = new ListViewItem
        {
            Content = content,
            Tag = id,
            IsSelected = isCurrent,
            MinHeight = 32,
            Padding = new Thickness(indent, 0, 8, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(item, label);
        return item;
    }
}

/// <summary>A button that shows a category and opens the picker.</summary>
internal sealed partial class CategoryButton : Button
{
    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private string? _selectedId;

    public CategoryButton()
    {
        Style = Ui.Style("DefaultButtonStyle");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var arrow = new FontIcon { Glyph = "", FontSize = 10 };
        Grid.SetColumn(arrow, 1);
        content.Children.Add(_text);
        content.Children.Add(arrow);
        Content = content;
        Click += (_, _) => CategoryPicker.Show(this, SelectedId, Options, id =>
        {
            SelectedId = id;
            Picked?.Invoke(this, EventArgs.Empty);
        });
        ShowSelected();
    }

    public PickerOptions Options { get; set; } = new();

    public string EmptyText { get; set { field = value; ShowSelected(); } } = "Choose a category";

    public string? SelectedId
    {
        get => _selectedId;
        set
        {
            _selectedId = value;
            ShowSelected();
        }
    }

    public event EventHandler? Picked;

    private void ShowSelected()
    {
        var tree = AppServices.Workspace.Tree;
        _text.Text = tree.Find(SelectedId) is { } node ? tree.Path(node.Id) : EmptyText;
        AutomationProperties.SetName(this, $"Category: {_text.Text}. Change");
    }
}
