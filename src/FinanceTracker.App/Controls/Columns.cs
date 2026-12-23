using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>
/// Puts the columns of a list in the order the user chose on this PC. The header and every row are grids of their own that say which column
/// each part is with <c>Columns.Key</c>; <c>Columns.Follow</c> makes a grid follow the choice. The parts themselves move, not only their
/// numbers, so Tab and a screen reader go the same way as the eye.
/// </summary>
public static class Columns
{
    /// <summary>For what stays behind the last column, such as the button with more actions.</summary>
    public const string End = "end";

    private const string Setting = "columns";

    // The grids that follow. Rows come and go with scrolling, so none is kept alive by this.
    private static readonly List<WeakReference<Grid>> Following = [];
    private static ListColumns? _chosen;

    public static ListColumns Chosen => _chosen ??= ListColumns.Read(AppServices.Workspace.GetLocal(Setting));

    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached("Key", typeof(string), typeof(Columns), new PropertyMetadata(""));
    public static string GetKey(DependencyObject part) => (string)part.GetValue(KeyProperty);
    public static void SetKey(DependencyObject part, string key) => part.SetValue(KeyProperty, key);

    public static readonly DependencyProperty FollowProperty = DependencyProperty.RegisterAttached("Follow", typeof(bool), typeof(Columns), new PropertyMetadata(false, OnFollow));
    public static bool GetFollow(DependencyObject grid) => (bool)grid.GetValue(FollowProperty);
    public static void SetFollow(DependencyObject grid, bool follow) => grid.SetValue(FollowProperty, follow);

    // Every part a grid had at first, also those that are hidden now.
    private static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached("Parts", typeof(object), typeof(Columns), new PropertyMetadata(null));

    private sealed record Parts(List<ColumnDefinition> Widths, List<FrameworkElement> Cells)
    {
        public ListColumns Shown { get; set; } = ListColumns.Default;
    }

    private static void OnFollow(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not Grid grid || e.NewValue is not true)
            return;
        Following.RemoveAll(f => !f.TryGetTarget(out _));
        Following.Add(new WeakReference<Grid>(grid));
        // Before it is measured for the first time, when its parts are there.
        grid.Loading += (_, _) => Arrange(grid);
    }

    public static void Choose(ListColumns columns)
    {
        _chosen = columns;
        AppServices.Workspace.SetLocal(Setting, columns.Write() == ListColumns.Default.Write() ? null : columns.Write());
        foreach (var following in Following)
        {
            if (following.TryGetTarget(out var grid))
                Arrange(grid);
        }
    }

    private static void Arrange(Grid grid)
    {
        if (grid.GetValue(PartsProperty) is not Parts parts)
        {
            // Not filled yet.
            if (grid.ColumnDefinitions.Count == 0)
                return;
            parts = new Parts([.. grid.ColumnDefinitions], [.. grid.Children.OfType<FrameworkElement>().Where(c => GetKey(c) != "")]);
            grid.SetValue(PartsProperty, parts);
        }
        if (parts.Shown.Write() == Chosen.Write())
            return;
        parts.Shown = Chosen;
        var shown = Chosen.Of(parts.Widths.Select(GetKey).ToList()).ToList();
        if (parts.Widths.Any(w => GetKey(w) == End))
            shown.Add(End);
        grid.ColumnDefinitions.Clear();
        foreach (var key in shown)
            grid.ColumnDefinitions.Add(parts.Widths.First(w => GetKey(w) == key));
        // What belongs to no column, such as a line under the row, comes after them.
        var others = grid.Children.Except(parts.Cells).ToList();
        grid.Children.Clear();
        foreach (var cell in shown.SelectMany(key => parts.Cells.Where(c => GetKey(c) == key)))
        {
            Grid.SetColumn(cell, shown.IndexOf(GetKey(cell)));
            grid.Children.Add(cell);
        }
        foreach (var other in others)
            grid.Children.Add(other);
    }

    /// <summary>A row in words, in the order of its columns and without those that are hidden.</summary>
    internal static string Spoken(params (string Column, string Text)[] cells) =>
        string.Join(", ", Chosen.Of(cells.Select(c => c.Column).ToList()).Select(k => cells.First(c => c.Column == k).Text));

    internal static string NameOf(string column) => char.ToUpperInvariant(column[0]) + column[1..];

    // -------------------------------------------------------------------- the window

    internal static async Task<bool> EditAsync()
    {
        var editor = new ColumnsEditor(Chosen);
        if (await Ui.ShowAsync(Ui.Dialog("Columns", editor, "Save")) != ContentDialogResult.Primary)
            return false;
        Choose(editor.Edited);
        return true;
    }
}

/// <summary>A column in the window where they are put in order.</summary>
public sealed partial class ColumnChoice(string key, bool isShown) : ObservableObject
{
    public string Key { get; } = key;
    public string Name => Columns.NameOf(Key);
    public bool CanHide => ListColumns.CanHide(Key);
    public string Tip => CanHide ? "" : "Always shown";
    public string UpName => $"Move {Name} up";
    public string DownName => $"Move {Name} down";

    [ObservableProperty]
    public partial bool IsShown { get; set; } = isShown;

    [ObservableProperty]
    public partial bool CanGoUp { get; set; }

    [ObservableProperty]
    public partial bool CanGoDown { get; set; }
}
