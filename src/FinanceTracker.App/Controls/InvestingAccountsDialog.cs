using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>Asks which of the user's accounts are for investing, and where the money put into them counts.</summary>
internal static class InvestingAccountsDialog
{
    public const string Glyph = "\uEAFC";

    private static Workspace Data => AppServices.Workspace;

    /// <summary>The account's name, or the end of its number.</summary>
    public static string NameOf(AccountSeen account) => NameOf(account.Name, account.Number);

    public static string NameOf(string name, string number) => name != "" ? name : $"Account …{number[Math.Max(0, number.Length - 4)..]}";

    /// <param name="first">The number of the account to show at the top.</param>
    /// <returns>What was changed, or null when nothing was.</returns>
    public static async Task<EventDone?> AskAsync(string? first = null)
    {
        var tree = Data.Tree;
        var accounts = AccountSeen.All(Data.Rows, Data.InvestingAccounts).OrderBy(a => a.Number != first).ToList();
        var leaves = tree.LeavesUnder(CategoryTree.Investments).Select(l => l.Id).ToList();
        var chosen = new Dictionary<string, string?>();
        var lines = new StackPanel { Spacing = 12, Margin = new Thickness(4, 4, 16, 4) };
        foreach (var account in accounts)
        {
            // Also a category that was moved out of Investments since.
            List<string?> ids = [null, .. leaves, .. account.CategoryId is { } now && !leaves.Contains(now) && tree.Leaf(now) is not null ? [now] : Array.Empty<string>()];
            var box = new ComboBox { Width = 200, VerticalAlignment = VerticalAlignment.Center, ItemsSource = ids.Select(id => id is null ? "Not for investing" : tree.Leaf(id)!.Name).ToList() };
            // One that was deleted counts as the first there is, until the user chooses.
            box.SelectedIndex = ids.Contains(account.CategoryId) ? ids.IndexOf(account.CategoryId) : Math.Min(ids.Count - 1, Math.Max(1, ids.IndexOf(CategoryTree.Securities)));
            AutomationProperties.SetName(box, $"{NameOf(account)}: where money put into it counts");
            box.SelectionChanged += (_, _) => chosen[account.Number] = ids[Math.Max(0, box.SelectedIndex)];
            var about = account.Payments == 0 ? "" : $"{(account.Example == "" ? "" : $"\u201c{account.Example}\u201d · ")}{(account.Payments == 1 ? "1 payment" : $"{account.Payments:N0} payments")}";
            var caption = Ui.Text(about, "MutedCaptionStyle");
            (caption.TextWrapping, caption.TextTrimming, caption.Visibility) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, Ui.Show(about != ""));
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(NameOf(account)), caption } };
            var line = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { words, box } };
            Grid.SetColumn(box, 1);
            lines.Children.Add(line);
        }
        if (accounts.Count == 0)
            lines.Children.Add(Ui.Text("Import a statement first. The accounts it names as yours are listed here."));
        var dialog = Ui.Dialog("Accounts for investing", new StackPanel
        {
            Spacing = 16,
            Width = 480,
            Children =
            {
                Ui.Text("What you put into an account for investing counts as invested, in the category you choose. What comes back is subtracted."),
                new ScrollViewer { MaxHeight = 320, Content = lines },
                Ui.Text("What happens inside such an account, like buying shares and paying fees, isn't counted again. If the money goes on to another account to be invested, choose a category for that one too.", "MutedCaptionStyle"),
            },
        }, accounts.Count == 0 ? null : "Save", accounts.Count == 0 ? "Close" : "Cancel");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || chosen.Count == 0)
            return null;
        return Save(chosen, "Changed which accounts are for investing.");
    }

    /// <param name="accounts">Those that change, by number, with their category or null for one that isn't for investing.</param>
    /// <param name="what">What was done. How many rows it changed is added.</param>
    internal static EventDone? Save(IReadOnlyDictionary<string, string?> accounts, string what)
    {
        var before = Data.Rows.ToDictionary(r => r.Id);
        var undo = Data.SetInvestingAccounts(accounts);
        if (undo.IsEmpty)
            return null;
        var changed = Data.Rows.Count(r => before.TryGetValue(r.Id, out var old) && !r.LooksLike(old));
        return new EventDone($"{what} {(changed == 0 ? "No row is filed differently." : $"{Ui.Rows(changed)} {(changed == 1 ? "is" : "are")} filed differently, in all months.")}", undo);
    }
}
