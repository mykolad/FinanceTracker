using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace FinanceTracker.App.Views;

/// <summary>What can be changed about one payment, the same in the list of transactions and in its details.</summary>
internal static class RowChanges
{
    private static Workspace Data => AppServices.Workspace;

    // Made once for all the rows of a list, until something changes.
    private static (IReadOnlyList<LedgerRow> Rows, CategoryTree Tree, HistorySuggester Suggester)? _history;

    /// <summary>What stands first in the list of categories, and on a row without one.</summary>
    public static IReadOnlyList<OfferedCategory> Guesses(LedgerRow row)
    {
        var (rows, tree) = (Data.Rows, Data.Tree);
        if (_history is not { } made || !ReferenceEquals(made.Rows, rows) || !ReferenceEquals(made.Tree, tree))
            _history = made = (rows, tree, new HistorySuggester(tree, rows));
        return OfferedCategories.For(row, made.Suggester, tree, Data.Sharing);
    }

    public static PickerOptions Offered(LedgerRow row) => new(Guesses(row).Select(o => (o.Id, o.Confidence)).ToList());

    /// <summary>Files a payment. Also in the category it shows already: choosing that makes it the user's own.</summary>
    /// <param name="arrived">For a transfer on one line, the side where the money arrived.</param>
    /// <param name="added">How to take the category out again when it was added just now.</param>
    /// <returns>What to say where only one side was filed, and which of the two that is.</returns>
    public static (UndoStep Undo, string? Text, LedgerRow Filed) File(LedgerRow row, LedgerRow? arrived, string categoryId, UndoStep? added)
    {
        if (arrived is null)
            return (Data.After(added, () => Data.SetCategory([row.Id], categoryId)), null, row);
        if (Data.Tree.SectionOf(categoryId) == CategoryTree.Transfers)
            return (Data.After(added, () => Data.SetCategory([row.Id, arrived.Id], categoryId)), null, row);
        // Two sides in one category that isn't a transfer would cancel out, and the payment would count nowhere. So such a category is about the side where
        // the money left, or for income about the one where it arrived.
        var (filed, rest) = Data.Tree.SectionOf(categoryId) == CategoryTree.Income ? (arrived, row) : (row, arrived);
        static string Name(LedgerRow side) => $"{Money.Signed(side.Tx.Amount, side.Tx.Currency)} in {side.Tx.Account}";
        var undo = Data.After(added, () => Data.SetCategory([filed.Id], categoryId));
        // It may have been a transfer only because of the side that is none any more. Then it is asked about, as it can be real income.
        var now = Data.Rows.FirstOrDefault(r => r.Id == rest.Id) ?? rest;
        var left = now.IsTransfer ? "stays under Transfers" : now.CategoryId is { } other ? $"is now {Data.Tree.Path(other)}" : "has no category now and waits for yours under Money in and out";
        return (undo, $"{Name(filed)} is filed as {Data.Tree.Path(categoryId)}. {Name(rest)} {left}.", filed);
    }

    /// <summary>"Shared as Trips", as it is now.</summary>
    public static string SharedAs(string? kindId) => Data.Sharing.Find(kindId) is not { } kind ? Tags.Shared : kind.Id == Sharing.ForPartner || !Data.Sharing.HasKinds ? $"Tagged {SharingText.Label(kind)}" : $"Shared as {kind.Name}";

    /// <summary>"Shared as": each kind, with its ratio on the day of the payment. Several payments can each have another.</summary>
    public static MenuFlyout KindMenu(string? now, DateOnly? date, Action<string> pick)
    {
        var menu = new MenuFlyout();
        foreach (var kind in Data.Sharing.Choices)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = kind.Id == Sharing.ForPartner || !Data.Sharing.HasKinds ? SharingText.Label(kind) : $"Shared as {kind.Name}", GroupName = "kind", IsChecked = kind.Id == now,
                KeyboardAcceleratorTextOverride = string.Join(" · ", new[] { kind.Id == Sharing.ForPartner ? $"{SharingText.Partner} pays all" : date is { } day ? $"You {kind.On(day).Mine}" : "", Data.Sharing.HasKinds && kind == Data.Sharing.Usual ? "usual" : "" }.Where(t => t != "")),
            };
            item.Click += (_, _) => pick(kind.Id);
            if (kind.Id == Sharing.ForPartner)
                ToolTipService.SetToolTip(item, $"For what you buy for {SharingText.Partner} alone. All of it is theirs, and none of it yours.");
            menu.Items.Add(item);
        }
        // It leaves the page, so not from inside a dialog.
        if (Ui.IsDialogOpen)
            return menu;
        menu.Items.Add(new MenuFlyoutSeparator());
        var settings = new MenuFlyoutItem { Text = "Kinds and ratios…" };
        settings.Click += (_, _) => App.MainWindow.Go(SettingsPage.Sharing);
        menu.Items.Add(settings);
        return menu;
    }

    /// <summary>"Filed as Groceries › Supermarket, Shared."</summary>
    public static string FiledAs(LedgerRow row, bool isTagOnly = false) => isTagOnly || row.CategoryId is not { } id ? $"Tagged {row.Tag}."
        : $"Filed as {Data.Tree.Path(id)}{(row.Tag is null || !Data.SharesCosts || !CategoryTree.HasTags(row.SectionId) ? "" : $", {row.Tag}")}.";

    /// <summary>The menu of a line whose Tag is the id of its payment.</summary>
    public static void ShowMenu(UIElement line, ContextRequestedEventArgs args)
    {
        if (line is FrameworkElement { Tag: string { Length: > 0 } id })
            ShowMenu(line, args, id);
    }

    /// <summary>A menu for a payment in a list that only shows it: its details, and where it can be found among all others.</summary>
    /// <param name="also">What else can be done with it there.</param>
    public static void ShowMenu(UIElement line, ContextRequestedEventArgs args, string rowId, (string Text, string Glyph, Action Run)? also = null)
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action run)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Add("Details…", DetailsDialog.Glyph, () => _ = DetailsDialog.OpenAsync(rowId));
        Add("Show in Transactions", "\uE8FD", () =>
        {
            if (Data.Rows.FirstOrDefault(r => r.Id == rowId) is { } row)
                App.MainWindow.Go("review", new ReviewRequest([row.Id], row.Tx.Description, IsAnyMonth: true));
        });
        if (also is { } more)
            Add(more.Text, more.Glyph, more.Run);
        var options = new FlyoutShowOptions();
        if (args.TryGetPosition(line, out var at))
            options.Position = at;
        menu.ShowAt(line, options);
        args.Handled = true;
    }
}
