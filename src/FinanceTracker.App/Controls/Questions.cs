using FinanceTracker.App.Services;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>A question the app asks before a larger change, and that the user can turn off.</summary>
/// <param name="Key">Stored, so it never changes.</param>
/// <param name="Label">What Settings calls it.</param>
/// <param name="When">Ends "Don't ask again when I".</param>
internal sealed record Question(string Key, string Label, string When)
{
    public static readonly Question BulkChange = new("review.bulkChange", "Changing several rows in Transactions", "change several rows");

    public static readonly Question DeleteRule = new("rules.delete", "Deleting a rule", "delete rules");

    public static readonly IReadOnlyList<Question> All = [BulkChange, DeleteRule];

    /// <summary>Asks, unless the user said not to. True to go on.</summary>
    public async Task<bool> AskAsync(string title, string text, string yes)
    {
        var data = AppServices.Workspace;
        if (!data.IsAsked(Key))
            return true;
        var stop = new CheckBox { Content = $"Don't ask again when I {When}" };
        var dialog = Ui.Dialog(title, new StackPanel
        {
            Spacing = 12,
            Width = 440,
            Children =
            {
                Ui.Text(text),
                new StackPanel { Children = { stop, Ui.Text("You can turn this question back on in Settings › Confirmations.", "MutedCaptionStyle") } },
            },
        }, yes);
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return false;
        if (stop.IsChecked == true)
            data.StopAsking(Key);
        return true;
    }
}
