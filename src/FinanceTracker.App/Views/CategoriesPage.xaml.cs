using System.Collections.ObjectModel;
using System.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI.Text;

namespace FinanceTracker.App.Views;

/// <summary>A node of the category tree. It stays the same one while the category is there, so the tree keeps what is open and where it is scrolled to.</summary>
public sealed partial class CategoryItem : INotifyPropertyChanged
{
    private bool _isExpanded;

    internal CategoryItem(CategoryNode node) => Node = node;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal CategoryNode Node { get; private set; }
    public string Counts { get; private set; } = "";

    /// <summary>What its rows are usually tagged, "Mixed" when its subcategories differ, or empty.</summary>
    public string Tag { get; private set; } = "";
    public ObservableCollection<CategoryItem> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    internal void Show(CategoryNode node, string counts, string tag, string icon)
    {
        var before = (Name, Counts, Tag, Icon);
        (Node, Counts, Tag, Icon) = (node, counts, tag, icon);
        if (before == (Name, Counts, Tag, Icon))
            return;
        foreach (var name in new[] { nameof(Name), nameof(Counts), nameof(Tag), nameof(Icon), nameof(HasIcon), nameof(Spoken) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public string Name => Node.Name;
    public bool IsMovable => Node.ParentId is not null;
    public Visibility IsLocked => Ui.Show(!IsMovable);
    public string Icon { get; private set; } = "";
    public Visibility HasIcon => Ui.Show(Icon != "");
    public FontWeight Weight => IsMovable ? FontWeights.Normal : FontWeights.SemiBold;
    public string Spoken => $"{Name}{(Tag == "" ? "" : $", {Tag}")}, {Counts}";
}

public sealed partial class CategoriesPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private readonly ObservableCollection<CategoryItem> _items = [];
    private readonly HashSet<string> _collapsed = [];
    private string _selectedId = CategoryTree.Spending;
    private UndoStep? _undo, _undoTag;

    // What was picked for a category whose subcategories differ, until the user says which of them it is for.
    private string? _asked;
    private bool _isFilling;
    private bool _hasOpened;

    // What the click that is being handled selected, as the tree says of it both that it was selected and that it was clicked.
    private string? _justSelected;

    public CategoriesPage()
    {
        InitializeComponent();
        AppServices.Workspace.Changed += OnDataChanged;
        Data.Undone += OnUndone;
        Data.Expired += OnUndone;
        Unloaded += (_, _) =>
        {
            Data.Changed -= OnDataChanged;
            Data.Undone -= OnUndone;
            Data.Expired -= OnUndone;
        };
        DetailIcon.Picked += OnIcon;
        foreach (var bar in new[] { AskBar, TaggedBar })
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => bar.Visibility = Ui.Show(bar.IsOpen));
        AskBar.Visibility = TaggedBar.Visibility = Visibility.Collapsed;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Refresh();

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private sealed record ViewState(string SelectedId, List<string> Collapsed);

    public YearMonth ShownMonth => AppServices.Month;

    public bool HasUnsaved => _asked is not null;

    public string SaveViewState()
    {
        RememberExpanded(_items);
        return ViewStates.Write(new ViewState(_selectedId, [.. _collapsed]));
    }

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        _selectedId = view.SelectedId;
        _collapsed.Clear();
        _collapsed.UnionWith(view.Collapsed);
        Refresh(remembersExpanded: false);
    }

    private static Workspace Data => AppServices.Workspace;

    // The section in place of a category that isn't shown.
    private static string Shown(string id) => Data.Tree.Find(id) is { } node && Data.Tree.IsRepeat(node) ? node.ParentId! : id;

    private CategoryNode Selected => Data.Tree.Find(_selectedId) ?? Data.Tree.Find(CategoryTree.Spending)!;

    /// <param name="remembersExpanded">What is open in the tree now stays open. False when what should be open was just decided.</param>
    private void Refresh(bool remembersExpanded = true)
    {
        _isFilling = true;
        if (Data.Tree.Find(_selectedId) is null)
        {
            // Deleted, here or on another PC.
            _selectedId = Selected.Id;
            _asked = null;
        }
        if (_items.Count > 0)
        {
            if (remembersExpanded)
                RememberExpanded(_items);
        }
        else if (!_hasOpened)
            // Opens on the sections and their categories; subcategories are a click away.
            _collapsed.UnionWith(Data.Tree.Sections.SelectMany(s => Data.Tree.Children(s.Id)).Select(c => c.Id));
        _hasOpened = true;

        var rows = Data.Rows.SelectMany(r => r.Parts.Select(p => p.CategoryId).OfType<string>().Distinct()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var rules = Data.Rules.Where(r => r.CategoryId is not null).GroupBy(r => r.CategoryId!).ToDictionary(g => g.Key, g => g.Count());
        void Fill(ObservableCollection<CategoryItem> items, IEnumerable<CategoryNode> nodes)
        {
            var wanted = nodes.ToList();
            foreach (var gone in items.Where(i => wanted.All(n => n.Id != i.Node.Id)).ToList())
                items.Remove(gone);
            for (var i = 0; i < wanted.Count; i++)
            {
                var node = wanted[i];
                var at = items.TakeWhile(x => x.Node.Id != node.Id).Count();
                var item = at < items.Count ? items[at] : new CategoryItem(node);
                var leaves = Data.Tree.LeavesUnder(node.Id).Select(l => l.Id).ToList();
                // The list keeps to spending, where Shared and Private matter most; the panel has it for the rest.
                item.Show(node, $"{Ui.Transactions(leaves.Sum(l => rows.GetValueOrDefault(l)))} · {Ui.Rules(leaves.Sum(l => rules.GetValueOrDefault(l)))}",
                    Data.Tree.SectionOf(node.Id) == CategoryTree.Spending ? TagOf(node) ?? "" : "", CategoryIcons.Of(Data.Tree, node.Id));
                Fill(item.Children, Data.Tree.ShownChildren(node.Id));
                item.IsExpanded = !_collapsed.Contains(node.Id);
                if (at == i && at < items.Count)
                    continue;
                if (at < items.Count)
                    items.RemoveAt(at);
                items.Insert(i, item);
            }
        }
        // What is selected can be what goes or moves, and the tree would keep it after freeing it: the next selection would crash the app.
        Tree.SelectedItem = null;
        Fill(_items, Data.Tree.Sections);
        Tree.ItemsSource ??= _items;
        if (Find(_items, Selected.Id) is { } now && !ReferenceEquals(Tree.SelectedItem, now))
            Tree.SelectedItem = now;
        _isFilling = false;
        ShowDetails();
    }

    // Transfers are never tagged.
    private static string? TagOf(CategoryNode node)
    {
        if (!Data.SharesCosts || CategoryTree.IsSection(node.Id) || Data.Tree.SectionOf(node.Id) == CategoryTree.Transfers)
            return null;
        var tags = Data.Tree.LeavesUnder(node.Id).Select(l => Data.Tree.DefaultTag(l.Id)).Distinct().ToList();
        return tags.Count == 0 ? Data.Tree.DefaultTag(node.Id) : tags.Count == 1 ? tags[0] : TagLabel.Mixed;
    }

    private void RememberExpanded(IEnumerable<CategoryItem> items)
    {
        foreach (var item in items)
        {
            if (item.IsExpanded)
                _collapsed.Remove(item.Node.Id);
            else
                _collapsed.Add(item.Node.Id);
            RememberExpanded(item.Children);
        }
    }

    private static CategoryItem? Find(IEnumerable<CategoryItem> items, string id) =>
        items.Select(i => i.Node.Id == id ? i : Find(i.Children, id)).FirstOrDefault(i => i is not null);

    private void OnSelectionChanged(TreeView sender, TreeViewSelectionChangedEventArgs args)
    {
        // Not the tree's SelectedItem, which is still the one before while this runs.
        if (_isFilling || args.AddedItems.FirstOrDefault() is not CategoryItem item)
            return;
        _selectedId = _justSelected = item.Node.Id;
        DispatcherQueue.Later(() => _justSelected = null);
        _asked = null;
        TaggedBar.IsOpen = false;
        ShowDetails();
    }

    // A click on a row, or Enter, selects and opens it. Only on the one that was selected already it does what the small arrow does, which
    // doesn't come here itself. Which of the two events comes first isn't documented, so it holds either way.
    private void OnInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is CategoryItem item)
            Click(item);
    }

    private void Click(CategoryItem item)
    {
        var wasSelected = item.Node.Id == _selectedId && _justSelected != item.Node.Id;
        if (item.Children.Count > 0 && Tree.ContainerFromItem(item) is TreeViewItem row)
            row.IsExpanded = !wasSelected || !row.IsExpanded;
    }

    private void ShowDetails()
    {
        var node = Selected;
        var isSection = CategoryTree.IsSection(node.Id);
        var isCategory = !isSection && Data.Tree.Leaf(node.Id) is null;
        var rows = Data.RowsUnder(node.Id).Count();
        var rules = Data.RulesUnder(node.Id).Count();
        DetailPath.Text = isSection ? "Section" : Data.Tree.Path(node.ParentId!);
        DetailName.Text = node.Name;
        DetailIcon.Visibility = Ui.Show(!isSection);
        DetailIcon.Icon = CategoryIcons.Of(Data.Tree, node.Id);
        DetailIcon.IsChosen = node.Icon is not null;
        DetailRows.Text = $"{rows:N0}";
        RowsLabel.Text = rows == 1 ? "transaction in Review ›" : "transactions in Review ›";
        DetailRules.Text = $"{rules:N0}";
        RulesLabel.Text = rules == 1 ? "rule in Rules ›" : "rules in Rules ›";
        AutomationProperties.SetName(RowsLink, $"{Ui.Transactions(rows)} in Review");
        AutomationProperties.SetName(RulesLink, $"{Ui.Rules(rules)} in Rules");
        ToolTipService.SetToolTip(RowsLink, $"Show the transactions filed under {node.Name}, from all months");
        ToolTipService.SetToolTip(RulesLink, $"Show the rules that file into {node.Name}");
        RowsLink.IsEnabled = rows > 0;
        RulesLink.IsEnabled = rules > 0;
        LockedText.Visibility = Ui.Show(isSection);
        RenameButton.IsEnabled = MergeButton.IsEnabled = DeleteButton.IsEnabled = !isSection;

        var beside = isSection || isCategory ? node : Data.Tree.Find(Shown(node.ParentId!))!;
        ToolTipService.SetToolTip(AddButton, $"Add a {(isSection && Data.Tree.RepeatOf(node.Id) is null ? "category" : "subcategory")} to {beside.Name}.");
        ToolTipService.SetToolTip(RenameButton, $"Rename {node.Name}. Its transactions and rules stay with it.");
        ToolTipService.SetToolTip(MergeButton, $"Move {(rows == 1 ? "the 1 transaction" : $"all {Ui.Transactions(rows)}")} and {Ui.Rules(rules)} of {node.Name} into another category, then remove {node.Name}.");
        ToolTipService.SetToolTip(DeleteButton, $"Remove {node.Name}. You choose where its transactions and rules go.");

        var tag = TagOf(node);
        Legend.Visibility = Ui.Show(Data.SharesCosts);
        UsuallyPanel.Visibility = Ui.Show(Data.SharesCosts && !isSection && Data.Tree.SectionOf(node.Id) != CategoryTree.Transfers);
        UsuallyTitle.Text = isCategory ? "Usually, for its subcategories" : "Usually";
        UsuallyShared.IsChecked = (_asked ?? tag) == Tags.Shared;
        UsuallyPrivate.IsChecked = (_asked ?? tag) == Tags.Private;
        var children = Data.Tree.Children(node.Id).ToList();
        UsuallyNote.Text = !isCategory ? $"New {node.Name} transactions start this way. Payments you tagged yourself stay as they are."
            : tag == TagLabel.Mixed ? $"Mixed now: {string.Join(", ", children.Select(c => $"{c.Name} {Data.Tree.DefaultTag(c.Id) ?? "not set"}"))}. Pick one to set them together."
            : "New subcategories start this way. Payments you tagged yourself stay as they are.";

        ShowKind(node, isCategory, tag);
        AskBar.IsOpen = _asked is not null;
        if (_asked is null)
            return;
        var all = children.Count == 2 ? "both" : $"all {children.Count}";
        var others = children.Where(c => Data.Tree.DefaultTag(c.Id) != _asked).ToList();
        AskBar.Title = children.Count == 1 ? $"Make {children[0].Name} {_asked} too?" : $"Make {all} subcategories of {node.Name} {_asked}?";
        AskBar.Message = $"{string.Join(", ", others.Select(c => $"{c.Name} is {Data.Tree.DefaultTag(c.Id) ?? "not set"}"))} now. Payments you tagged yourself stay as they are.";
        ApplyAllButton.Content = children.Count == 1 ? $"Apply to {children[0].Name}" : $"Apply to {all}";
        ToolTipService.SetToolTip(ApplyAllButton, $"{string.Join(", ", others.Select(c => c.Name))} {(others.Count == 1 ? "becomes" : "become")} {_asked}, in all months.");
    }

    private void OnOpenRows(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("review", new ReviewRequest(Data.RowsUnder(_selectedId).Select(r => r.Id).ToList(), $"Category: {Selected.Name}", IsAnyMonth: true));

    private void OnOpenRules(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("rules", new RulesRequest(LedgerBuilder.InOrder(Data.RulesUnder(_selectedId), Rules.RuleKind.Category).First().Id));

    // ------------------------------------------------------------ Shared or Private

    private bool _isFillingKind;

    private void ShowKind(CategoryNode node, bool isCategory, string? tag)
    {
        // For what is Shared, also by hand. Nothing to choose where everything starts as Private.
        KindBox.Visibility = Ui.Show(Data.Sharing.HasRatio && tag != Tags.Private && _asked is null);
        if (!Data.Sharing.HasRatio)
            return;
        var now = Data.Tree.LeavesUnder(node.Id).Select(l => Data.Tree.DefaultKind(l.Id)).DefaultIfEmpty(Data.Tree.DefaultKind(node.Id)).Select(k => k == Sharing.AsUsual ? null : k).Distinct().ToList();
        _isFillingKind = true;
        KindBox.ItemsSource = Data.Sharing.Choices.Select((k, i) => k.Id == Sharing.ForPartner ? $"{k.Name}, who pays all of it" : i > 0 ? $"Shared as {k.Name}" : Data.Sharing.HasKinds ? $"Shared as usual ({k.Name})" : "Shared at your usual share").ToList();
        KindBox.PlaceholderText = "Subcategories differ";
        KindBox.SelectedIndex = now.Count > 1 ? -1 : now[0] is not { } id ? 0 : Data.Sharing.Choices.ToList().FindIndex(k => k.Id == Data.Sharing.Resolve(id));
        _isFillingKind = false;
    }

    private void OnKindChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_isFillingKind || KindBox.SelectedIndex < 0)
            return;
        var kind = Data.Sharing.Choices[KindBox.SelectedIndex];
        _undoTag = Data.SetCategoryKind(_selectedId, KindBox.SelectedIndex == 0 ? null : kind.Id);
        TaggedBar.Message = $"Shared payments of {Selected.Name} are {(kind == Data.Sharing.Usual && !Data.Sharing.HasKinds ? "divided as usual" : kind.Name)} now, except where you picked something else.";
        Data.Describe(_undoTag, TaggedBar.Message);
        TaggedBar.IsOpen = true;
        ShowDetails();
    }

    private void OnUsuallyClick(object sender, RoutedEventArgs e) => PickUsual(ReferenceEquals(sender, UsuallyShared) ? Tags.Shared : Tags.Private);

    private void PickUsual(string tag)
    {
        var node = Selected;
        TaggedBar.IsOpen = false;
        _asked = null;
        if (Data.Tree.Leaf(node.Id) is not null)
        {
            if (Data.Tree.DefaultTag(node.Id) != tag)
                Tagged($"{node.Name} transactions start as {tag} now.", () => Data.SetDefaultTag(node.Id, tag));
        }
        else if (Data.Tree.Children(node.Id).Any(c => Data.Tree.DefaultTag(c.Id) != tag))
        {
            _asked = tag;
            ShowDetails();
        }
        else if (Data.Tree.DefaultTag(node.Id) != tag)
        {
            ApplyToNew(tag);
        }
        else
        {
            ShowDetails();
        }
    }

    private void OnApplyToAll(object sender, RoutedEventArgs e)
    {
        if (_asked is not { } tag)
            return;
        _asked = null;
        var count = Data.Tree.Children(_selectedId).Count();
        Tagged($"{Selected.Name} and its {(count == 1 ? "subcategory" : $"{count} subcategories")} are now {tag}.", () => Data.SetUsualTag(_selectedId, tag, alsoExisting: true));
    }

    private void OnApplyToNew(object sender, RoutedEventArgs e)
    {
        if (_asked is not { } tag)
            return;
        _asked = null;
        ApplyToNew(tag);
    }

    private void ApplyToNew(string tag) =>
        Tagged($"New subcategories of {Selected.Name} will start as {tag}. Existing ones stay as they are.", () => Data.SetUsualTag(_selectedId, tag, alsoExisting: false));

    private void Tagged(string message, Func<UndoStep> change)
    {
        var before = Data.RowsUnder(_selectedId).ToDictionary(r => r.Id, r => r.Tag);
        _undoTag = change();
        var changed = Data.RowsUnder(_selectedId).Count(r => before.GetValueOrDefault(r.Id) != r.Tag);
        TaggedBar.Message = message + (changed == 0 ? "" : $" That changed {Ui.Transactions(changed)}.");
        Data.Describe(_undoTag, message);
        TaggedBar.IsOpen = true;
        ShowDetails();
    }

    private void OnUndoTag(object sender, RoutedEventArgs e)
    {
        if (_undoTag is { } undo)
            App.MainWindow.TakeBack(undo);
    }

    // By the buttons here or the one at the top of the window.
    private void OnUndone(UndoStep step)
    {
        if (step == _undoTag)
            (_undoTag, TaggedBar.IsOpen) = (null, false);
        if (step == _undo)
            (_undo, DoneBar.IsOpen) = (null, false);
    }

    // ---------------------------------------------------------------------- edits

    private void Done(string message, UndoStep undo)
    {
        _undo = undo;
        DoneBar.Message = message;
        Data.Describe(undo, message);
        DoneBar.IsOpen = true;
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        if (_undo is { } undo)
            App.MainWindow.TakeBack(undo);
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        if (await CategoryDialogs.AddAsync(underId: _selectedId) is var (id, undo))
            Added(id, undo);
    }

    private void Added(string id, UndoStep undo)
    {
        Done($"Added {Data.Tree.ShortPath(id)}.", undo);
        _collapsed.ExceptWith(Data.Tree.SelfAndAncestors(id).Select(n => n.Id));
        _selectedId = id;
        _asked = null;
        TaggedBar.IsOpen = false;
        // Or what was just opened is closed again by how the tree looked before.
        Refresh(remembersExpanded: false);
        ShowSelected();
    }

    /// <summary>Scrolls to the selected row. What is out of sight opens only once it is shown, so from the section down.</summary>
    private void ShowSelected()
    {
        if (ListIn(Tree) is not { } list)
            return;
        // The message above the list takes some of its height.
        UpdateLayout();
        foreach (var node in Data.Tree.SelfAndAncestors(_selectedId).Reverse())
        {
            // One that only repeats its section has no row.
            if (Find(_items, node.Id) is not { } item)
                continue;
            // The list holds the category itself or the tree's node of it.
            if (list.Items.FirstOrDefault(i => ReferenceEquals(i, item) || (i as TreeViewNode)?.Content == item) is { } row)
                list.ScrollIntoView(row);
            Tree.UpdateLayout();
        }
        _isFilling = true;
        Tree.SelectedItem = Find(_items, _selectedId);
        _isFilling = false;
    }

    private static TreeViewList? ListIn(DependencyObject under) =>
        under as TreeViewList ?? Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(under)).Select(i => ListIn(VisualTreeHelper.GetChild(under, i))).FirstOrDefault(l => l is not null);

    private void OnIcon(string? icon)
    {
        var node = Selected;
        // One that it has anyway is no choice, so it goes on following its category.
        var undo = Data.SetIcon(node.Id, icon == CategoryIcons.UsualOf(Data.Tree, node.Id) ? null : icon);
        if (!undo.IsEmpty)
            Done($"Changed the icon of '{node.Name}'.", undo);
    }

    private async void OnRename(object sender, RoutedEventArgs e)
    {
        if (await CategoryDialogs.RenameAsync(Selected) is var (message, undo))
            Done(message, undo);
    }

    private async void OnMerge(object sender, RoutedEventArgs e) => await RunAsync(CategoryDialogs.MergeAsync);

    private async void OnDelete(object sender, RoutedEventArgs e) => await RunAsync(CategoryDialogs.DeleteAsync);

    private async Task RunAsync(Func<CategoryNode, Task<(string Message, UndoStep Undo)?>> edit)
    {
        var node = Selected;
        // Where to be once it's gone.
        var parent = Shown(node.ParentId!);
        if (await edit(node) is not var (message, undo))
            return;
        _selectedId = parent;
        Done(message, undo);
        Refresh();
    }

    private void OnMoved(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
    {
        if (args.Items.FirstOrDefault() is not CategoryItem item || args.DropResult == Windows.ApplicationModel.DataTransfer.DataPackageOperation.None)
            return;
        var tree = Data.Tree;
        var parent = (args.NewParentItem as CategoryItem)?.Node;
        // A category goes under a section and a subcategory under a category; anything else snaps back, also within the same one, as they are shown by name.
        var isCategory = CategoryTree.IsSection(item.Node.ParentId!);
        if (!isCategory && parent is not null)
            parent = tree.RepeatOf(parent.Id) ?? parent;
        if (parent is not null && isCategory == CategoryTree.IsSection(parent.Id) && tree.Leaf(parent.Id) is null
            && tree.NameProblem(item.Name, parent.Id, item.Node.Id) is null)
        {
            var undo = Data.MoveNode(item.Node.Id, parent.Id);
            if (!undo.IsEmpty)
                Done($"Moved '{item.Name}' to {tree.Path(parent.Id)}.", undo);
        }
        // Once the drag is over: the tree can't be refilled from inside its own event.
        DispatcherQueue.Later(() => Refresh());
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step.StartsWith("usual ", StringComparison.Ordinal))
        {
            _selectedId = CategoryTree.SeedId("Spending", "Eating out");
            _collapsed.Remove(_selectedId);
            Refresh(remembersExpanded: false);
            PickUsual(step[6..]);
            return;
        }
        if (step.StartsWith("toggle ", StringComparison.Ordinal))
        {
            Click(Find(_items, CategoryTree.SeedId("Spending", step[7..]))!);
            return;
        }
        if (step == "apply")
        {
            OnApplyToAll(this, new RoutedEventArgs());
            return;
        }
        if (step == "icon")
        {
            // In a dialog, as a flyout is not in the picture.
            _ = Ui.ShowAsync(Ui.Dialog("Icons", DetailIcon.Choices(OnIcon), close: "Cancel"));
            await Task.Delay(300);
            return;
        }
        if (step.StartsWith("icon ", StringComparison.Ordinal))
        {
            OnIcon(step[5..]);
            return;
        }
        if (step == "add")
        {
            OnAdd(this, new RoutedEventArgs());
            await Task.Delay(300);
            return;
        }
        if (step.StartsWith("new ", StringComparison.Ordinal))
        {
            var (undo, id) = Data.AddNode(_selectedId, step[4..]);
            Added(id, undo);
            return;
        }
        if (step.StartsWith("rename ", StringComparison.Ordinal))
        {
            Data.RenameNode(_selectedId, step[7..]);
            return;
        }
        if (step.StartsWith("under ", StringComparison.Ordinal))
        {
            _selectedId = CategoryTree.SeedId(step[6..].Split('/'));
            return;
        }
        if (step.StartsWith("select ", StringComparison.Ordinal))
        {
            Tree.SelectedItem = Find(_items, CategoryTree.SeedId(step[7..].Split('/')));
            return;
        }
        if (step == "undo")
        {
            OnUndo(this, new RoutedEventArgs());
            return;
        }
        if (step == "rows")
        {
            OnOpenRows(this, new RoutedEventArgs());
            return;
        }
        _selectedId = CategoryTree.SeedId("Spending", "Eating out", "Takeaway");
        _collapsed.Remove(CategoryTree.SeedId("Spending", "Eating out"));
        Refresh(remembersExpanded: false);
        if (step == "delete")
            _ = RunAsync(CategoryDialogs.DeleteAsync);
        await Task.Delay(100);
    }
#endif
}
