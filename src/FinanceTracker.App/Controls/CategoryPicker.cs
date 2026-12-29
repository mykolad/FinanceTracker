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
    /// <param name="picked">Gets the category, and how to take it out again when it was added just now.</param>
    public static void Show(FrameworkElement anchor, string? currentId, PickerOptions options, Action<string?, UndoStep?> picked)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var (content, search) = Content(currentId, options, flyout.Hide, picked);
        flyout.Content = content;
        WholeText.Follow(content);
        flyout.Opened += (_, _) => search.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    internal static (FrameworkElement Content, TextBox Search) Content(string? currentId, PickerOptions options, Action close, Action<string?, UndoStep?> picked)
    {
        var tree = AppServices.Workspace.Tree;
        var search = new TextBox { PlaceholderText = "Search or add a category", Margin = new Thickness(0, 0, 0, 4) };
        ClearButton.Keep(search);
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
            var isSearching = !string.IsNullOrWhiteSpace(search.Text);
            list.Items.Clear();
            ListViewItem? current = null;
            if (!isSearching && options.Suggested is { Count: > 0 } suggested)
            {
                list.Items.Add(Header("Suggested"));
                foreach (var (id, confidence) in suggested.Where(s => tree.Find(s.Id) is not null))
                    list.Items.Add(Item(id, tree.Path(id), confidence, 8));
            }
            var section = "";
            foreach (var entry in CategorySearch.Find(entries, search.Text))
            {
                if (entry.Section != section)
                    list.Items.Add(Header(section = entry.Section));
                var item = Item(entry.Id, entry.Label, null, 20);
                list.Items.Add(item);
                if (entry.Id == currentId && currentId is not null)
                    current = item;
            }
            // Marked once it is in the list, which wouldn't know of it otherwise.
            list.SelectedItem = current;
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
            if (e.Key == VirtualKey.Down && (list.SelectedItem as ListViewItem ?? list.Items.OfType<ListViewItem>().FirstOrDefault(i => i.IsEnabled)) is { } first)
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
        list.Loaded += (_, _) =>
        {
            // With a little of what is above it. The lines have to be laid out first (see StartOver in ReviewPage).
            if (list.SelectedIndex < 0)
                return;
            list.UpdateLayout();
            list.ScrollIntoView(list.Items[Math.Max(0, list.SelectedIndex - 3)], ScrollIntoViewAlignment.Leading);
        };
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

    private static List<CategoryChoice> Entries(CategoryTree tree, PickerOptions options)
    {
        var entries = new List<CategoryChoice>();
        if (options.AllowUncategorized)
            entries.Add(new CategoryChoice(null, Categorizer.UncategorizedCategory, "", Categorizer.UncategorizedCategory, Categorizer.UncategorizedCategory));
        foreach (var section in tree.Sections)
        {
            // The section itself, as the user can have categories of their own beside the one that repeats it.
            if (options.Categories && tree.RepeatOf(section.Id) is not null)
                entries.Add(new CategoryChoice(section.Id, $"All {section.Name.ToLowerInvariant()}", section.Name, $"All {section.Name}", $"All {section.Name}"));
            foreach (var category in tree.Children(section.Id))
            {
                if (options.Categories && !tree.IsRepeat(category))
                    entries.Add(new CategoryChoice(category.Id, category.Name, section.Name, category.Name, tree.Path(category.Id)));
                entries.AddRange(tree.Children(category.Id).Select(leaf => new CategoryChoice(leaf.Id, tree.PathInSection(leaf.Id), section.Name, leaf.Name, tree.Path(leaf.Id))));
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

    private static ListViewItem Item(string? id, string label, Confidence? confidence, double indent)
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
            MinHeight = 32,
            Padding = new Thickness(indent, 0, 8, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(item, label);
        return item;
    }
}

/// <summary>
/// A button that shows a category and opens the picker. It leaves out "Spending" as the list of transactions does. Where there still isn't room
/// for all of it, the group in front gives way before the category does.
/// </summary>
internal sealed partial class CategoryButton : Button
{
    private readonly TextBlock _start = new() { Style = Ui.Style("MutedTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _end = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly FontIcon _icon = Ui.CategoryIcon(null);
    private string? _selectedId;

    public CategoryButton()
    {
        Style = Ui.Style("DefaultButtonStyle");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var arrow = new FontIcon { Glyph = "", FontSize = 10 };
        Grid.SetColumn(_end, 1);
        var path = new Grid { HorizontalAlignment = HorizontalAlignment.Left, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { _start, _end } };
        var room = new Grid { Children = { path } };
        room.SizeChanged += (_, e) => _end.MaxWidth = e.NewSize.Width;
        Grid.SetColumn(room, 1);
        Grid.SetColumn(arrow, 2);
        content.Children.Add(_icon);
        content.Children.Add(room);
        content.Children.Add(arrow);
        Content = content;
        Click += (_, _) => CategoryPicker.Show(this, SelectedId, Offer?.Invoke() ?? Options, (id, added) =>
        {
            if (Filing is { } file)
            {
                file(id, added);
                return;
            }
            // Whatever comes of the form it is chosen in, the category is there.
            if (added is not null)
                AppServices.Workspace.Confirm(added);
            SelectedId = id;
            Picked?.Invoke(this, EventArgs.Empty);
        });
        ShowSelected();
    }

    public PickerOptions Options { get; set; } = new();

    /// <summary>In place of <see cref="Options"/>, for what takes a while to work out and is needed only once the list opens.</summary>
    public Func<PickerOptions>? Offer { get; set; }

    /// <summary>For a category that counts as soon as it is picked: gets it, and how to take it out again when it was added just now.</summary>
    public Action<string?, UndoStep?>? Filing { get; set; }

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
        var full = tree.Find(SelectedId) is { } node ? tree.Path(node.Id) : EmptyText;
        // A rule can be about a whole section, which has nothing but its name.
        var shown = tree.Find(SelectedId) is { } found && !CategoryTree.IsSection(found.Id) ? ReviewRow.Short(tree, found.Id) : full;
        var at = shown == EmptyText ? 0 : Math.Max(0, shown.LastIndexOf('›') + 2);
        (_start.Text, _end.Text) = at > 1 ? (shown[..at].TrimEnd(), shown[at..]) : ("", shown);
        // A space at the end of a text takes no room.
        _start.Margin = new Thickness(0, 0, at > 1 ? 4 : 0, 0);
        ToolTipService.SetToolTip(this, SelectedId is null ? null : full);
        _icon.SetCategory(SelectedId);
        AutomationProperties.SetName(this, $"Category: {full}. Change");
    }
}
