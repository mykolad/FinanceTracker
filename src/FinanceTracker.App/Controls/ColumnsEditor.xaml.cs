using System.Collections.ObjectModel;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>The columns of the lists, to drag into order and to show or hide. Nothing changes before Save.</summary>
public sealed partial class ColumnsEditor : UserControl
{
    private readonly ObservableCollection<ColumnChoice> _columns = [];

    // Not shown when costs aren't shared, as no list has it then. It keeps its place.
    private readonly bool _hasTag = AppServices.Workspace.SharesCosts;
    private ListColumns _from = ListColumns.Default;

    public ColumnsEditor(ListColumns columns)
    {
        InitializeComponent();
        _columns.CollectionChanged += (_, _) => ShowWhatCanMove();
        Fill(columns);
        List.ItemsSource = _columns;
    }

    public ListColumns Edited
    {
        get
        {
            var order = _columns.Select(c => c.Key).ToList();
            var hidden = _columns.Where(c => !c.IsShown).Select(c => c.Key).ToList();
            if (_hasTag)
                return new ListColumns(order, hidden);
            // Behind the column it was behind before.
            var before = _from.Order.TakeWhile(c => c != ListColumns.Tag).LastOrDefault();
            order.Insert(before is null ? 0 : order.IndexOf(before) + 1, ListColumns.Tag);
            return new ListColumns(order, _from.IsShown(ListColumns.Tag) ? hidden : hidden.Append(ListColumns.Tag));
        }
    }

    private void Fill(ListColumns columns)
    {
        _from = columns;
        _columns.Clear();
        foreach (var key in columns.Order.Where(c => _hasTag || c != ListColumns.Tag))
            _columns.Add(new ColumnChoice(key, columns.IsShown(key)));
    }

    private void ShowWhatCanMove()
    {
        for (var i = 0; i < _columns.Count; i++)
            (_columns[i].CanGoUp, _columns[i].CanGoDown) = (i > 0, i < _columns.Count - 1);
    }

    private void OnUp(object sender, RoutedEventArgs e) => Move(sender, -1);

    private void OnDown(object sender, RoutedEventArgs e) => Move(sender, 1);

    private void Move(object sender, int by)
    {
        var column = (ColumnChoice)((FrameworkElement)sender).Tag;
        var from = _columns.IndexOf(column);
        var to = from + by;
        // A row that "Reset to default" just replaced can still be on screen.
        if (from < 0 || to < 0 || to >= _columns.Count)
            return;
        _columns.Move(from, to);
        // The row is made anew in its new place, and the keyboard goes along, to the other button at an end of the list.
        List.UpdateLayout();
        DispatcherQueue.Later(() =>
        {
            if (List.ContainerFromItem(column) is ListViewItem { ContentTemplateRoot: Border { Child: Grid row } } && row.Children[^1] is StackPanel { Children: [Button up, Button down] })
                (by < 0 ? column.CanGoUp ? up : down : column.CanGoDown ? down : up).Focus(FocusState.Programmatic);
        });
    }

    private void OnReset(object sender, RoutedEventArgs e) => Fill(ListColumns.Default);
}
