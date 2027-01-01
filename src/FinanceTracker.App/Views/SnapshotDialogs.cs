using System.Collections.ObjectModel;
using System.Globalization;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Going back to a snapshot, and deleting all data. Both count on every device that syncs.</summary>
internal static class SnapshotDialogs
{
    private static Workspace Data => AppServices.Workspace;

    /// <summary>"1 Jan 2027, 12:30".</summary>
    public static string When(Snapshot snapshot)
    {
        var made = snapshot.Made.ToLocalTime();
        return $"{made.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}, {made.ToString("t", CultureInfo.CurrentCulture)}";
    }

    private static string Why(Snapshot snapshot) => snapshot.Reason switch
    {
        SnapshotReason.User => "Taken by you",
        SnapshotReason.Reset => "Before you reset your data",
        SnapshotReason.Restore => "Before you went back to a snapshot",
        SnapshotReason.ResetElsewhere => "Before a reset on another device",
        _ => "Before another device went back to a snapshot",
    };

    // What becomes of the other devices.
    private static string Elsewhere(string what) => Data.Sync switch
    {
        { Path: null } => "Sync is off, so this is about this PC only.",
        { Locked: not null } or { IsHeld: true } => $"{what} the next time they sync. The sync folder waits for your answer in Settings first.",
        _ => $"{what} the next time they sync, also those that are off or locked now.",
    };

    public static async Task ResetAsync()
    {
        var dialog = Ui.Dialog("Reset all data?", new StackPanel
        {
            Spacing = 12,
            Width = 460,
            Children =
            {
                Ui.Text("This deletes your transactions, categories, rules, events, notes, files and the choices you made in Settings. The app then starts as new."),
                Ui.Text(Elsewhere("Your other devices are emptied too,")),
                Ui.Text($"What was there is kept as a snapshot for {Snapshot.KeptFor.Days} days, on each device its own. You can delete it in Settings."),
            },
        }, "Reset");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            await ReplaceAsync(Data.Reset);
    }

    public static async Task RestoreAsync()
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 300 };
        AutomationProperties.SetName(list, "Snapshots");
        var lines = new ObservableCollection<Grid>();
        list.ItemsSource = lines;
        var said = Ui.Text("", "MutedTextStyle");
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        var dialog = Ui.Dialog("Go back to a snapshot", new StackPanel
        {
            Spacing = 12,
            Width = 520,
            Children =
            {
                Ui.Text("Everything in the app will be as it was then. Later changes and imports are gone."),
                list,
                said,
                Ui.Text(Elsewhere("Your other devices get the same data")),
                Ui.Text($"What there is now is kept as a snapshot for {Snapshot.KeptFor.Days} days."),
            },
        }, "Go back");
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.Resources["ContentDialogMaxWidth"] = 620.0;
        foreach (var snapshot in Data.Snapshots)
        {
            lines.Add(Line(snapshot, line =>
            {
                Data.DeleteSnapshot(snapshot.Id);
                lines.Remove(line);
                SharingDialogs.Say(said, $"Deleted the snapshot of {When(snapshot)}.");
            }));
        }
        dialog.IsPrimaryButtonEnabled = false;
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is not null;
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary && list.SelectedItem is Grid { Tag: string id })
            await ReplaceAsync(() => Data.Restore(id));
    }

    private static Grid Line(Snapshot snapshot, Action<Grid> deleted)
    {
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Text(When(snapshot)), Ui.Text($"{Ui.Transactions(snapshot.Transactions)} · {Why(snapshot)}", "MutedCaptionStyle") },
        };
        var delete = new Button { Content = "Delete", FontSize = 12, Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(delete, $"Delete the snapshot of {When(snapshot)}");
        var line = new Grid
        {
            Tag = snapshot.Id,
            ColumnSpacing = 12,
            Padding = new Thickness(0, 8, 0, 8),
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { words, delete },
        };
        AutomationProperties.SetName(line, $"{When(snapshot)}, {Ui.Transactions(snapshot.Transactions)}, {Why(snapshot)}");
        Grid.SetColumn(delete, 1);
        // Nothing brings it back, and there is no room for another dialog, so it takes a second click.
        var isSure = false;
        delete.Click += (_, _) =>
        {
            if (isSure)
            {
                deleted(line);
                return;
            }
            isSure = true;
            delete.Content = "Delete for good";
            AutomationProperties.SetName(delete, $"Delete the snapshot of {When(snapshot)} for good");
        };
        return line;
    }

    private static async Task ReplaceAsync(Action replace)
    {
        // A sync that runs is about the data from before.
        await AppServices.Sync.IdleAsync();
        replace();
        await AppServices.Sync.SyncNowAsync();
    }
}
