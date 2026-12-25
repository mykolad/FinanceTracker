using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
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

    /// <param name="picked">Gets the category, and how to take it out again when it was added just now.</param>
    public static void Show(FrameworkElement anchor, string? currentId, PickerOptions options, Action<string?, UndoStep?> picked)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var (content, search) = Content(currentId, options, flyout.Hide, picked);
        flyout.Content = content;
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    internal static (FrameworkElement Content, TextBox Search) Content(string? currentId, PickerOptions options, Action close, Action<string?, UndoStep?> picked)
    {
        var tree = AppServices.Workspace.Tree;
        var search = new TextBox { PlaceholderText = "Search or add a category", Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetName(search, "Search or add a category");
        var list = new ListView
        {
            MaxHeight = 320,
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
        };
        AutomationProperties.SetName(list, "Categories");
        void Pick(string? id, UndoStep? added = null)
        {
            close();
            picked(id, added);
        }

        var add = new HyperlinkButton { Content = "+ New subcategory…", Style = Ui.Style("LinkStyle") };
        var edit = new HyperlinkButton { Content = "Edit categories", Style = Ui.Style("LinkStyle") };
        // It leaves the page, so not from inside a dialog.
        edit.Visibility = Ui.Show(!Ui.IsDialogOpen);
        edit.Click += (_, _) =>
        {
            close();
            App.MainWindow.Go("categories");
        };
        var isAdding = false;
        var none = Ui.Text("", "MutedCaptionStyle");
        var (form, name) = AddForm(tree, currentId ?? options.Suggested?.Select(s => s.Id).FirstOrDefault(), Pick);
        var nameBox = name;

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
            var isNone = isSearching && list.Items.Count == 0;
            none.Text = $"No category called “{search.Text.Trim()}”.";
            none.Visibility = Ui.Show(isNone);
            list.Visibility = Ui.Show(!isNone);
            if (isNone)
                nameBox.Text = search.Text.Trim();
            form.Visibility = Ui.Show(isNone || isAdding);
            add.Visibility = Ui.Show(!isNone && !isAdding);
        }

        search.TextChanged += (_, _) =>
        {
            isAdding = false;
            Fill();
        };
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
        add.Click += (_, _) =>
        {
            isAdding = true;
            list.MaxHeight = 160;
            Fill();
            nameBox.Focus(FocusState.Programmatic);
        };
        Fill();
        return (new StackPanel { Width = 340, Spacing = 4, Children = { search, none, list, form, add, edit } }, search);
    }

    // "New subcategory", "Under" and a button, inside the picker itself.
    private static (FrameworkElement Form, TextBox Name) AddForm(CategoryTree tree, string? nearId, Action<string?, UndoStep?> added)
    {
        var name = new TextBox();
        var parents = tree.Sections.SelectMany(s => tree.Children(s.Id)).ToList();
        if (parents.Count == 0)
            return (Ui.Text("There is no category to add it to. Add one in Categories first.", "MutedCaptionStyle"), name);
        var under = new ComboBox { ItemsSource = parents.Select(p => tree.Path(p.Id)).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 320 };
        // Next to what the row is filed as, or is thought to be.
        var near = nearId is null ? null : tree.SelfAndAncestors(nearId).Reverse().ElementAtOrDefault(1)?.Id;
        under.SelectedIndex = Math.Max(0, parents.FindIndex(p => near is null ? p.ParentId == CategoryTree.Spending : p.Id == near));
        var problem = Ui.Text("", "BadTextStyle");
        var save = new Button { Content = "Add and file here", Style = Ui.Style("AccentButtonStyle"), HorizontalAlignment = HorizontalAlignment.Right };
        void Check()
        {
            var issue = tree.NameProblem(name.Text, parents[under.SelectedIndex].Id);
            save.IsEnabled = issue is null;
            problem.Text = name.Text.Trim() == "" ? "" : issue ?? "";
            problem.Visibility = Ui.Show(problem.Text != "");
        }
        name.TextChanged += (_, _) => Check();
        under.SelectionChanged += (_, _) => Check();
        save.Click += (_, _) =>
        {
            var (undo, id) = AppServices.Workspace.AddNode(parents[under.SelectedIndex].Id, name.Text, isForNow: true);
            AppServices.Workspace.Describe(undo, $"Added the category {name.Text.Trim()}");
            added(id, undo);
        };
        Check();
        return (new Border
        {
            Style = Ui.Style("CardStyle"),
            Padding = new Thickness(12),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 10, Children = { Ui.Labelled("New subcategory", name), Ui.Labelled("Under", under), problem, save } },
        }, name);
    }

    private static List<Entry> Entries(CategoryTree tree, PickerOptions options)
    {
        var entries = new List<Entry>();
        if (options.AllowUncategorized)
            entries.Add(new Entry(null, Categorizer.UncategorizedCategory, false, Categorizer.UncategorizedCategory));
        foreach (var section in tree.Sections)
        {
            entries.Add(new Entry(null, section.Name, true, ""));
            // The section itself, as the user can have categories of their own beside the one that repeats it.
            if (options.Categories && tree.RepeatOf(section.Id) is not null)
                entries.Add(new Entry(section.Id, $"All {section.Name.ToLowerInvariant()}", false, $"All {section.Name}"));
            foreach (var category in tree.Children(section.Id))
            {
                if (options.Categories && !tree.IsRepeat(category))
                    entries.Add(new Entry(category.Id, category.Name, false, tree.Path(category.Id)));
                entries.AddRange(tree.Children(category.Id).Select(leaf => new Entry(leaf.Id, tree.PathInSection(leaf.Id), false, tree.Path(leaf.Id))));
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
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        content.Children.Add(Ui.CategoryIcon(id));
        var name = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(name, 1);
        content.Children.Add(name);
        if (confidence is { } level)
        {
            var bars = new ConfidenceBars { Level = (int)level };
            Grid.SetColumn(bars, 2);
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
    private readonly FontIcon _icon = Ui.CategoryIcon(null);
    private string? _selectedId;

    public CategoryButton()
    {
        Style = Ui.Style("DefaultButtonStyle");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var arrow = new FontIcon { Glyph = "", FontSize = 10 };
        Grid.SetColumn(_text, 1);
        Grid.SetColumn(arrow, 2);
        content.Children.Add(_icon);
        content.Children.Add(_text);
        content.Children.Add(arrow);
        Content = content;
        Click += (_, _) => CategoryPicker.Show(this, SelectedId, Options, (id, added) =>
        {
            // Whatever comes of the form it is chosen in, the category is there.
            if (added is not null)
                AppServices.Workspace.Confirm(added);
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
        _icon.SetCategory(SelectedId);
        AutomationProperties.SetName(this, $"Category: {_text.Text}. Change");
    }
}
