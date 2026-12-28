using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Excel;
using FinanceTracker.Ledger;
using FinanceTracker.Licensing;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Export to Excel: one dialog that asks what to export and for which dates. The trial exports the full report of one month.</summary>
internal static class ExportDialog
{
    private static Workspace Data => AppServices.Workspace;

    /// <param name="month">The month, or a month of the year, that the page shows. The dialog starts with it.</param>
    public static async Task RunAsync(YearMonth month, bool isYear, bool isShared = false)
    {
        using var held = AppLock.Hold();
        if (!await HasClearNamesAsync())
            return;
        // Read again first: it may have been bought, or refunded, since the app started.
        await StoreLicense.RefreshAsync();

        // The month shown can be without data, such as one in the middle of a year.
        if (isYear && !Data.Months.Contains(month) && Data.Months.Where(m => m.Year == month.Year).ToList() is { Count: > 0 } ofYear)
            month = ofYear.Max();
        var months = Data.Months.Append(month).Distinct().OrderDescending().ToList();
        var years = months.Select(m => m.Year).Distinct().ToList();

        var dialog = Ui.Dialog("Export to Excel", null!, "Export");
        var (full, shared, what) = Choice("What to export", "Full report", "Shared spending", isShared);
        var (byMonth, byYear, byDates) = (Segment("Month", "export dates"), Segment("Year", "export dates"), Segment("Dates", "export dates"));
        (byMonth.IsChecked, byYear.IsChecked) = (!isYear, isYear);
        var (whole, mine, counted) = Choice("Shared costs count as", "Whole cost", "Your share", !CountChoice.IsWhole);
        var monthBox = new ComboBox { Width = 200, ItemsSource = months.Select(m => m.Label).ToList(), SelectedIndex = months.IndexOf(month) };
        var yearBox = new ComboBox { Width = 200, ItemsSource = years.Select(y => $"{y}").ToList(), SelectedIndex = years.IndexOf(month.Year) };
        AutomationProperties.SetName(monthBox, "Month");
        AutomationProperties.SetName(yearBox, "Year");
        var start = isYear ? Period.OfYear(month.Year) : Period.Of(month);
        var (from, to) = (SharingDialogs.Dates(start.First), SharingDialogs.Dates(start.Last));
        var dates = SharingDialogs.Side(Ui.Labelled("From", from), Ui.Labelled("To", to));
        var names = new CheckBox { Content = "Say what each payment was for", IsChecked = true };
        var (about, together, trial, preview) = (Ui.Text(""), Ui.Text($"{SharingText.Partner} exports the same dates from their own app. Copy the payments from one workbook into the other, and it shows where the money of you both went. This app never reads {SharingText.Partner}'s file.", "MutedCaptionStyle"), Ui.Text(""), SharingDialogs.Preview());

        bool IsShared() => shared.IsChecked == true;
        bool IsMine() => Data.Sharing.HasRatio && mine.IsChecked == true;
        Period? Chosen() => byMonth.IsChecked == true ? Period.Of(months[monthBox.SelectedIndex]) : byYear.IsChecked == true ? Period.OfYear(years[yearBox.SelectedIndex])
            : SharingDialogs.Day(from) is { } first && SharingDialogs.Day(to) is { } last && first <= last ? new Period(first, last) : null;
        SharedExport SharedIn(Period period) => SharedExport.For(Data, period.First, period.Last, names.IsChecked == true);
        bool MayExport(Period period) => IsShared() ? TrialAllowance.MayExportShared(StoreLicense.IsPurchased) : TrialAllowance.MayExport(period, StoreLicense.FreeMonth, StoreLicense.IsPurchased);

        void Check()
        {
            about.Text = IsShared() ? "Only what is marked Shared, at its full cost. Nothing private, no income, and no paying each other back."
                : "Every transaction, and a summary by category with a column for each month.";
            names.Visibility = together.Visibility = Ui.Show(IsShared());
            counted.Visibility = Ui.Show(!IsShared() && Data.Sharing.HasRatio);
            (monthBox.Visibility, yearBox.Visibility, dates.Visibility) = (Ui.Show(byMonth.IsChecked == true), Ui.Show(byYear.IsChecked == true), Ui.Show(byDates.IsChecked == true));
            trial.Visibility = Ui.Show(!StoreLicense.IsPurchased);
            dialog.SecondaryButtonText = StoreLicense.IsPurchased ? "" : $"Buy – {StoreLicense.Price}";
            trial.Text = (StoreLicense.FreeMonth is { } free ? $"The trial exports the full report of one month, and yours is {free.Label}." : "The trial exports the full report of one month, as often as you like. The first one you export is your month for good.")
                + $" Other months, longer periods{(Data.SharesCosts ? " and shared spending" : "")} need the full version: one-time {StoreLicense.Price}, no subscription.";

            if (Chosen() is not { } period)
            {
                dialog.IsPrimaryButtonEnabled = false;
                SharingDialogs.Say(preview, "The first date has to come before the last.");
                return;
            }
            var (count, text) = IsShared() ? Describe(SharedIn(period)) : Describe(period);
            var isAllowed = MayExport(period);
            dialog.IsPrimaryButtonEnabled = count > 0 && isAllowed;
            SharingDialogs.Say(preview, text, isAllowed ? "" : "This needs the full version.");
        }

        foreach (var choice in new[] { full, shared, mine, whole, byDates })
            choice.Checked += (_, _) => Check();
        // The dates start with the period that was chosen before.
        monthBox.SelectionChanged += (_, _) => StartDates(Period.Of(months[monthBox.SelectedIndex]));
        yearBox.SelectionChanged += (_, _) => StartDates(Period.OfYear(years[yearBox.SelectedIndex]));
        byMonth.Checked += (_, _) => StartDates(Period.Of(months[monthBox.SelectedIndex]));
        byYear.Checked += (_, _) => StartDates(Period.OfYear(years[yearBox.SelectedIndex]));
        from.DateChanged += (_, _) => Check();
        to.DateChanged += (_, _) => Check();
        names.Click += (_, _) => Check();
        void StartDates(Period period)
        {
            (from.Date, to.Date) = (SharingDialogs.Moment(period.First), SharingDialogs.Moment(period.Last));
            Check();
        }

        what.Visibility = Ui.Show(Data.SharesCosts);
        // The keyboard starts at what is chosen, and not at the first of the two.
        if (isShared)
        {
            full.IsTabStop = false;
            shared.GotFocus += (_, _) => full.IsTabStop = true;
        }
        Check();
        dialog.Content = new StackPanel
        {
            Spacing = 14,
            Width = 440,
            Children =
            {
                trial, what, about,
                new StackPanel { Spacing = 8, Children = { Labelled("For which dates", byMonth, byYear, byDates), monthBox, yearBox, dates } },
                counted, names, SharingDialogs.Framed(preview), together,
            },
        };

        while (true)
        {
            var result = await Ui.ShowAsync(dialog);
            if (result == ContentDialogResult.Secondary)
            {
                // Back to the same choices, now with all of them.
                if (!await BuyAsync())
                    return;
                Check();
                continue;
            }
            if (result != ContentDialogResult.Primary || Chosen() is not { } period || !MayExport(period))
                return;
            if (IsShared())
            {
                var export = SharedIn(period);
                if (export.Payments.Count > 0 && await Pickers.SaveAsync(export.FileName, "Excel workbook", ".xlsx") is { } path)
                    await WriteSharedAsync(export, path);
            }
            else if (StoreLicense.IsPurchased)
            {
                if (await Pickers.SaveAsync(MonthExport.FileName(period), "Excel workbook", ".xlsx") is { } path)
                    await WriteAsync(period, path, IsMine());
            }
            else if (await WriteAsync(period, Path.Combine(AppServices.ExportFolder, MonthExport.FileName(period)), IsMine()))
            {
                Data.RecordFirstExport(period.Month!.Value);
            }
            return;
        }
    }

    private static RadioButton Segment(string text, string group) => new() { Content = text, GroupName = group, Style = Ui.Style("SegmentStyle") };

    private static StackPanel Labelled(string label, params RadioButton[] choices)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var choice in choices)
            buttons.Children.Add(choice);
        AutomationProperties.SetName(buttons, label);
        return new StackPanel { Spacing = 4, Children = { Ui.Text(label, "MutedCaptionStyle"), new Border { Style = Ui.Style("SegmentTrackStyle"), Child = buttons } } };
    }

    private static (RadioButton First, RadioButton Second, StackPanel All) Choice(string label, string first, string second, bool isSecond)
    {
        var (one, other) = (Segment(first, label), Segment(second, label));
        (one.IsChecked, other.IsChecked) = (!isSecond, isSecond);
        return (one, other, Labelled(label, one, other));
    }

    private static (int Count, string Text) Describe(Period period)
    {
        var rows = Data.RowsAs(false).Where(r => period.Contains(r.Tx.Date)).ToList();
        var added = rows.Count(r => r.Added is not null);
        return (rows.Count, rows.Count == 0 ? "There are no transactions in these dates." : $"{Ui.Transactions(rows.Count - added)}{(added == 0 ? "" : $" and {EventText.Payments(added)} {SharingText.Partner} made")}, {period.Label}.");
    }

    private static (int Count, string Text) Describe(SharedExport chosen)
    {
        var count = chosen.Payments.Count;
        return (count, count == 0 ? chosen.ForPartner == 0 ? "Nothing is marked Shared in these dates." : $"Nothing to export: what is marked Shared in these dates is for {SharingText.Partner} alone."
            : $"{EventText.Payments(count)}, {Money.Base(chosen.Total)} in all. {(chosen.MissingStatements == "" ? "" : $"Statements are missing: {chosen.MissingStatements}. The workbook says so.")}{(chosen.ForPartner == 0 ? "" : $" {EventText.Payments(chosen.ForPartner)} for {SharingText.Partner} alone {(chosen.ForPartner == 1 ? "is" : "are")} left out.")}");
    }

    // In a workbook a category goes by its name.
    private static async Task<bool> HasClearNamesAsync()
    {
        if (AppServices.Workspace.Tree.NameCollision is not { } collision)
            return true;
        await Ui.MessageAsync("Not exported", $"Two categories have the same name: {collision}. Rename or merge one under Categories, then export again.");
        return false;
    }

    /// <summary>Opens the Store's purchase window. True once the app is bought.</summary>
    public static async Task<bool> BuyAsync()
    {
        var (outcome, error) = await StoreLicense.PurchaseAsync();
        if (outcome == PurchaseOutcome.Failed)
            await Ui.MessageAsync("Not bought", error ?? "The purchase didn't go through.");
        return outcome == PurchaseOutcome.Purchased;
    }

    private static async Task<bool> WriteAsync(Period period, string path, bool mine)
    {
        var (rows, tree, events, sharing) = (Data.RowsAs(mine), Data.Tree, Data.Events, Data.Sharing);
        var chosen = rows.Where(r => period.Contains(r.Tx.Date)).ToList();
        var (notes, currency) = (Data.NotesOf(chosen), Data.BaseCurrency);
        try
        {
            await Task.Run(() => MonthExport.Write(path, chosen, tree, period, events, sharing, mine, currency, notes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("Not exported", $"{Path.GetFileName(path)} couldn't be saved. If it's open in Excel, close it and export again.");
            return false;
        }

        Tell($"Exported {period.Label}", path, (!sharing.HasRatio ? "" : mine ? " Shared costs are counted as your share." : " Shared costs are counted in full.") + (chosen.Any(r => r.Converted is not null) ? " Amounts in other currencies are converted, with the original next to them." : ""));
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
