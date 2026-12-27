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
        using var held = AppLock.Hold();
        if (!await HasClearNamesAsync())
            return;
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

    // In a workbook a category goes by its name.
    private static async Task<bool> HasClearNamesAsync()
    {
        if (AppServices.Workspace.Tree.NameCollision is not { } collision)
            return true;
        await Ui.MessageAsync("Not exported", $"Two categories have the same name: {collision}. Rename or merge one under Categories, then export again.");
        return false;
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
        var notes = AppServices.Workspace.NotesOf(rows.Where(r => r.Month == month));
        var currency = AppServices.Workspace.BaseCurrency;
        try
        {
            await Task.Run(() => MonthExport.Write(path, rows, tree, month, events, sharing, mine, currency, notes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("Not exported", $"{Path.GetFileName(path)} couldn't be saved. If it's open in Excel, close it and export again.");
            return false;
        }

        Tell($"Exported {month.Label}", path, (!sharing.HasRatio ? "" : mine ? " Shared costs are counted as your share." : " Shared costs are counted in full.") + (rows.Any(r => r.Month == month && r.Converted is not null) ? " Amounts in other currencies are converted, with the original next to them." : ""));
        return true;
    }

    private static void Tell(string title, string path, string note)
    {
        var folder = Path.GetDirectoryName(path)!;
        var place = folder == AppServices.ExportFolder ? "Documents › Offworld Budget" : folder;
        var show = new Button { Content = "Show in folder" };
        var open = new Button { Content = "Open in Excel" };
        show.Click += (_, _) => Pickers.ShowInFolder(path);
        open.Click += (_, _) => Pickers.Open(path);
        // Not waited for: whoever exports is done, and the free month is recorded behind it.
        _ = Ui.ShowAsync(Ui.Dialog(title, new StackPanel
        {
            Spacing = 16,
            Children =
            {
                Ui.Text($"Saved as {Path.GetFileName(path)} in {place}.{note}"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { show, open } },
            },
        }, close: "Done"));
    }

    /// <summary>The shared spending of any period, to put together with the partner's in Excel. Only in the full version.</summary>
    public static async Task RunSharedAsync(YearMonth month)
    {
        using var held = AppLock.Hold();
        if (!await HasClearNamesAsync())
            return;
        await StoreLicense.RefreshAsync();
        if (!TrialAllowance.MayExportShared(StoreLicense.IsPurchased))
        {
            var offer = Ui.Dialog("Export shared spending", new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    Ui.Text($"The shared spending of a month, a year or any dates, in a workbook that you and {SharingText.Partner} can put together. It's part of the full version – one-time {StoreLicense.Price}, no subscription."),
                    Ui.Text("Buying opens the Microsoft Store.", "MutedCaptionStyle"),
                },
            }, $"Buy – {StoreLicense.Price}");
            if (await Ui.ShowAsync(offer) != ContentDialogResult.Primary || !await BuyAsync())
                return;
        }

        var data = AppServices.Workspace;
        var firstOfMonth = new DateOnly(month.Year, month.Month, 1);
        (string Label, DateOnly From, DateOnly To)[] periods =
        [
            (month.Label, firstOfMonth, StatementCoverage.LastDay(month)),
            ($"All of {month.Year}", new(month.Year, 1, 1), new(month.Year, 12, 31)),
            ($"12 months to {month.Label}", firstOfMonth.AddMonths(-11), StatementCoverage.LastDay(month)),
        ];
        var period = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = periods.Select(p => p.Label).Append("Other dates").ToList(), SelectedIndex = 1 };
        var (from, to) = (SharingDialogs.Dates(periods[1].From), SharingDialogs.Dates(periods[1].To));
        var names = new CheckBox { Content = "Say what each payment was for", IsChecked = true };
        var preview = SharingDialogs.Preview();
        var dialog = Ui.Dialog("Export shared spending", null!, "Export");
        var dates = SharingDialogs.Side(Ui.Labelled("From", from), Ui.Labelled("To", to));
        SharedExport? Chosen() => SharingDialogs.Day(from) is { } first && SharingDialogs.Day(to) is { } last && first <= last ? SharedExport.For(data, first, last, names.IsChecked == true) : null;
        void Check()
        {
            var chosen = Chosen();
            dialog.IsPrimaryButtonEnabled = chosen is { Payments.Count: > 0 };
            var count = chosen?.Payments.Count ?? 0;
            SharingDialogs.Say(preview, chosen is null ? "The first date has to come before the last." : count == 0 ? chosen.ForPartner == 0 ? "Nothing is marked Shared in these dates." : $"Nothing to export: what is marked Shared in these dates is for {SharingText.Partner} alone."
                : $"{EventText.Payments(count)}, {Money.Base(chosen.Total)} in all. {(chosen.MissingStatements == "" ? "" : $"Statements are missing: {chosen.MissingStatements}. The workbook says so.")}{(chosen.ForPartner == 0 ? "" : $" {EventText.Payments(chosen.ForPartner)} for {SharingText.Partner} alone {(chosen.ForPartner == 1 ? "is" : "are")} left out.")}");
        }
        period.SelectionChanged += (_, _) =>
        {
            dates.Visibility = Ui.Show(period.SelectedIndex == periods.Length);
            if (period.SelectedIndex < periods.Length)
                (from.Date, to.Date) = (SharingDialogs.Moment(periods[period.SelectedIndex].From), SharingDialogs.Moment(periods[period.SelectedIndex].To));
            Check();
        };
        dates.Visibility = Visibility.Collapsed;
        from.DateChanged += (_, _) => Check();
        to.DateChanged += (_, _) => Check();
        Check();
        dialog.Content = new StackPanel
        {
            Spacing = 14,
            Width = 440,
            Children =
            {
                Ui.Text($"Only what is marked Shared, at its full cost. Nothing private, no income, and no paying each other back."),
                Ui.Labelled("Period", period), dates, names, SharingDialogs.Framed(preview),
                Ui.Text($"{SharingText.Partner} exports the same dates from their own app. Copy the payments from one workbook into the other, and it shows where the money of you both went. This app never reads {SharingText.Partner}'s file.", "MutedCaptionStyle"),
            },
        };
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Chosen() is not { Payments.Count: > 0 } export
            || await Pickers.SaveAsync(export.FileName, "Excel workbook", ".xlsx") is not { } path)
            return;
        await WriteSharedAsync(export, path);
    }

    internal static async Task WriteSharedAsync(SharedExport export, string path)
    {
        try
        {
            await Task.Run(() => export.Write(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("Not exported", $"{Path.GetFileName(path)} couldn't be saved. If it's open in Excel, close it and export again.");
            return;
        }
        Tell("Exported shared spending", path, $" Its sheet “{SharedExport.Theirs}” says how to add {SharingText.Partner}'s.");
    }
}
