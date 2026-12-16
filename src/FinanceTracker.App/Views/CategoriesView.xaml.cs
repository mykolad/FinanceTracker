using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI.Text;

namespace FinanceTracker.App.Views;

/// <summary>A node of the category tree.</summary>
public sealed class CategoryItem
{
    internal CategoryItem(CategoryNode node) => Node = node;

    internal CategoryNode Node { get; }
    public required string Counts { get; init; }
    public required ObservableCollection<CategoryItem> Children { get; init; }
    public bool IsExpanded { get; set; }
    public string Name => Node.Name;
    public bool IsMovable => Node.ParentId is not null;
    public Visibility IsLocked => Ui.Show(!IsMovable);
    public FontWeight Weight => IsMovable ? FontWeights.Normal : FontWeights.SemiBold;
    public string Spoken => $"{Name}, {Counts}";
}

public sealed partial class CategoriesView : UserControl
{
    private readonly HashSet<string> _collapsed = [];
    private string _selectedId = CategoryTree.Spending;
    private UndoStep? _undo;
    private bool _isFilling;
    private bool _hasOpened;

    public CategoriesView() => InitializeComponent();

    /// <summary>A rule's link was clicked.</summary>
    public event EventHandler<string>? RuleOpened;

    private static Workspace Data => AppServices.Workspace;

    private CategoryNode Selected => Data.Tree.Find(_selectedId) ?? Data.Tree.Find(CategoryTree.Spending)!;

    public void Refresh()
    {
        _isFilling = true;
        if (Tree.ItemsSource is IEnumerable<CategoryItem> old)
            RememberExpanded(old);
        else if (!_hasOpened)
            // Opens on the sections and their categories; subcategories are a click away.
            _collapsed.UnionWith(Data.Tree.Sections.SelectMany(s => Data.Tree.Children(s.Id)).Select(c => c.Id));
        _hasOpened = true;

        var rows = Data.Rows.SelectMany(r => r.Parts.Select(p => p.CategoryId).OfType<string>().Distinct()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var rules = Data.Rules.Where(r => r.CategoryId is not null).GroupBy(r => r.CategoryId!).ToDictionary(g => g.Key, g => g.Count());
        CategoryItem Item(CategoryNode node)
        {
            var leaves = Data.Tree.LeavesUnder(node.Id).Select(l => l.Id).ToList();
            return new CategoryItem(node)
            {
                Counts = $"{Ui.Rows(leaves.Sum(l => rows.GetValueOrDefault(l)))} · {Ui.Rules(leaves.Sum(l => rules.GetValueOrDefault(l)))}",
                Children = new(Data.Tree.Children(node.Id).Select(Item)),
                IsExpanded = !_collapsed.Contains(node.Id),
            };
        }
        var items = new ObservableCollection<CategoryItem>(Data.Tree.Sections.Select(Item));
        Tree.ItemsSource = items;
        Tree.SelectedItem = Find(items, Selected.Id);
        _isFilling = false;
        ShowDetails();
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
        if (_isFilling || sender.SelectedItem is not CategoryItem item)
            return;
        _selectedId = item.Node.Id;
        ShowDetails();
    }

    private void ShowDetails()
    {
        var node = Selected;
        var isSection = CategoryTree.IsSection(node.Id);
        var rules = Data.RulesUnder(node.Id).ToList();
        DetailPath.Text = isSection ? "Section" : Data.Tree.Path(node.ParentId!);
        DetailName.Text = node.Name;
        DetailRows.Text = $"{Data.RowsUnder(node.Id).Count():N0}";
        DetailRules.Text = $"{rules.Count:N0}";
        LockedText.Visibility = Ui.Show(isSection);
        RenameButton.IsEnabled = MergeButton.IsEnabled = DeleteButton.IsEnabled = !isSection;

        // For one category the rules are worth naming; for a section it would be most of them.
        RulesPanel.Visibility = Ui.Show(!isSection && rules.Count > 0);
        RuleLinks.Children.Clear();
        foreach (var rule in isSection ? [] : rules)
        {
            var link = new HyperlinkButton { Content = rule.Name, Style = Ui.Style("LinkStyle") };
            link.Click += (_, _) => RuleOpened?.Invoke(this, rule.Id);
            RuleLinks.Children.Add(link);
        }

        // Transfers are never tagged.
        UsuallyPanel.Visibility = Ui.Show(!isSection && Data.Tree.SectionOf(node.Id) != CategoryTree.Transfers);
        if (isSection)
            return;
        _isFilling = true;
        var options = new List<string> { Tags.Shared, Tags.Private, "It depends" };
        // A subcategory can also go along with its category.
        if (!CategoryTree.IsSection(node.ParentId!))
            options.Insert(0, $"Same as {Data.Tree.Find(node.ParentId)!.Name}");
        Usually.ItemsSource = options;
        Usually.SelectedIndex = options.Count - node.DefaultTag switch { Tags.Shared => 3, Tags.Private => 2, Tags.Depends => 1, _ => options.Count == 4 ? 4 : 1 };
        _isFilling = false;
    }

    private void OnUsuallyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || Usually.SelectedItem is not string choice)
            return;
        var tag = choice switch { Tags.Shared => Tags.Shared, Tags.Private => Tags.Private, "It depends" => Tags.Depends, _ => null };
        Done($"{Selected.Name} is usually {(tag == Tags.Depends ? "either" : tag ?? "the same as its category")}.", Data.SetDefaultTag(_selectedId, tag));
    }

    // ---------------------------------------------------------------------- edits

    private void Done(string message, UndoStep undo)
    {
        _undo = undo;
        DoneBar.Message = message;
        DoneBar.IsOpen = true;
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        DoneBar.IsOpen = false;
        if (_undo is { } undo)
            Data.Undo(undo);
        _undo = null;
    }

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        if (await CategoryDialogs.AddAsync(underId: _selectedId) is not { } id)
            return;
        _collapsed.ExceptWith(Data.Tree.SelfAndAncestors(id).Select(n => n.Id));
        _selectedId = id;
        // Forgotten first, so what was just opened isn't closed again by how the tree looked before.
        Tree.ItemsSource = null;
        Refresh();
    }

    private async void OnRename(object sender, RoutedEventArgs e) => await CategoryDialogs.RenameAsync(Selected);

    private async void OnMerge(object sender, RoutedEventArgs e) => await RunAsync(CategoryDialogs.MergeAsync);

    private async void OnDelete(object sender, RoutedEventArgs e) => await RunAsync(CategoryDialogs.DeleteAsync);

    private async Task RunAsync(Func<CategoryNode, Task<(string Message, UndoStep Undo)?>> edit)
    {
        var node = Selected;
        // Where to be once it's gone.
        var parent = node.ParentId!;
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
        // A category goes under a section and a subcategory under a category; anything else snaps back.
        var isCategory = CategoryTree.IsSection(item.Node.ParentId!);
        if (parent is not null && isCategory == CategoryTree.IsSection(parent.Id) && tree.Leaf(parent.Id) is null
            && tree.NameProblem(item.Name, parent.Id, item.Node.Id) is null)
        {
            var index = ((CategoryItem)args.NewParentItem!).Children.ToList().FindIndex(c => c.Node.Id == item.Node.Id);
            var undo = Data.MoveNode(item.Node.Id, parent.Id, Math.Max(0, index));
            if (parent.Id != item.Node.ParentId)
                Done($"Moved '{item.Name}' to {tree.Path(parent.Id)}.", undo);
        }
        // Once the drag is over: the tree can't be refilled from inside its own event.
        DispatcherQueue.TryEnqueue(Refresh);
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        _selectedId = CategoryTree.SeedId("Spending", "Eating out", "Takeaway");
        _collapsed.Remove(CategoryTree.SeedId("Spending", "Eating out"));
        Tree.ItemsSource = null;
        Refresh();
        if (step == "delete")
            _ = RunAsync(CategoryDialogs.DeleteAsync);
        await Task.Delay(100);
    }
#endif
}
