using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Excel;
using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Export to Excel: straight away in the full version, through a choice of month in the trial.</summary>
internal static class ExportDialog
{
    public static async Task RunAsync(YearMonth month)
    {
        if (AppServices.Workspace.Tree.NameCollision is { } collision)
        {
            await Ui.MessageAsync("Not exported", $"Two categories have the same name: {collision}. Rename or merge one under Rules › Categories, then export again.");
            return;
        }
        // Read again first: it may have been bought, or refunded, since the app started.
        await StoreLicense.RefreshAsync();
        if (StoreLicense.IsPurchased)
        {
            if (await Pickers.SaveAsync(MonthExport.FileName(month), "Excel workbook", ".xlsx") is { } path)
                await WriteAsync(month, path);
            return;
        }
        if (StoreLicense.FreeMonth is { } free && free != month)
            await AskToBuyAsync(month, free);
        else
            await ChooseFreeMonthAsync(month);
    }

    private static async Task ChooseFreeMonthAsync(YearMonth month)
    {
        if (StoreLicense.FreeMonth is not null)
        {
            await ExportFreeAsync(month);
            return;
        }
        var months = AppServices.Workspace.Months;
        var box = new ComboBox { Width = 240, ItemsSource = months.Select(m => m.Label).ToList(), SelectedIndex = Math.Max(0, months.ToList().IndexOf(month)) };
        var dialog = Ui.Dialog("Export to Excel", new StackPanel
        {
            Spacing = 12,
            Children = { Ui.Text("Your free export: choose one month to export as often as you like. Other months need the full version."), Ui.Labelled("Month", box) },
        }, "Export");
        dialog.SecondaryButtonText = $"Buy – {StoreLicense.Price}";
        void Name() => dialog.PrimaryButtonText = $"Export {months[box.SelectedIndex].Label}";
        box.SelectionChanged += (_, _) => Name();
        Name();
        switch (await Ui.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                await ExportFreeAsync(months[box.SelectedIndex]);
                break;
            case ContentDialogResult.Secondary:
                await BuyThenExportAsync(month);
                break;
        }
    }

    private static async Task AskToBuyAsync(YearMonth month, YearMonth free)
    {
        var dialog = Ui.Dialog("Export to Excel", new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Text($"{free.Label} is your free month. To export {month.Name} and every other month, buy the full version – one-time {StoreLicense.Price}, no subscription."),
                Ui.Text("Buying opens the Microsoft Store.", "MutedCaptionStyle"),
            },
        }, $"Buy – {StoreLicense.Price}");
        dialog.SecondaryButtonText = $"Export {free.Name} again";
        switch (await Ui.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                await BuyThenExportAsync(month);
                break;
            case ContentDialogResult.Secondary:
                await ExportFreeAsync(free);
                break;
        }
    }

    private static async Task BuyThenExportAsync(YearMonth month)
    {
        if (await BuyAsync())
            await RunAsync(month);
    }

    /// <summary>Opens the Store's purchase window. True once the app is bought.</summary>
    public static async Task<bool> BuyAsync()
    {
        var (outcome, error) = await StoreLicense.PurchaseAsync();
        if (outcome == PurchaseOutcome.Failed)
            await Ui.MessageAsync("Not bought", error ?? "The purchase didn't go through.");
        return outcome == PurchaseOutcome.Purchased;
    }

    private static async Task ExportFreeAsync(YearMonth month)
    {
        // Checked here as well as by the dialogs: this is the one place a trial writes a file.
        if (!TrialAllowance.MayExport(month, StoreLicense.FreeMonth, StoreLicense.IsPurchased))
            return;
        if (await WriteAsync(month, Path.Combine(AppServices.ExportFolder, MonthExport.FileName(month))))
            AppServices.Workspace.RecordFirstExport(month);
    }

    private static async Task<bool> WriteAsync(YearMonth month, string path)
    {
        var mine = CountChoice.IsMine;
        var (rows, tree, events, sharing) = (AppServices.Workspace.RowsAs(mine), AppServices.Workspace.Tree, AppServices.Workspace.Events, AppServices.Workspace.Sharing);
        try
        {
            await Task.Run(() => MonthExport.Write(path, rows, tree, month, events, sharing, mine));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("Not exported", $"{Path.GetFileName(path)} couldn't be saved. If it's open in Excel, close it and export again.");
            return false;
        }

        var folder = Path.GetDirectoryName(path)!;
        var place = folder == AppServices.ExportFolder ? "Documents › Offworld Budget" : folder;
        var show = new Button { Content = "Show in folder" };
        var open = new Button { Content = "Open in Excel" };
        show.Click += (_, _) => Pickers.ShowInFolder(path);
        open.Click += (_, _) => Pickers.Open(path);
        // Not waited for: whoever exports is done, and the free month is recorded behind it.
        _ = Ui.ShowAsync(Ui.Dialog($"Exported {month.Label}", new StackPanel
        {
            Spacing = 16,
            Children =
            {
                Ui.Text($"Saved as {Path.GetFileName(path)} in {place}." + (!sharing.HasRatio ? "" : mine ? " Shared costs are counted as your share." : " Shared costs are counted in full.")),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { show, open } },
            },
        }, close: "Done"));
        return true;
    }
}
