using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace FinanceTracker.App.Views;

/// <summary>Settings › Sorting: the AI model, and splits.</summary>
internal sealed partial class SortingSettings : SettingsGroup
{
    private readonly ToggleSwitch _ai, _split;
    private readonly InfoBar _hardware = new() { IsClosable = false, Severity = InfoBarSeverity.Warning, Margin = new(0, 0, 0, 4) };
    private readonly SettingRow _aiRow, _model, _left;
    private readonly Button _download, _change, _delete;
    private readonly ProgressBar _progress = new() { Margin = new(0, 8, 0, 0) };

    // What is on this PC: by model, and what is left of a download that was stopped. Null while it isn't known.
    private (IReadOnlyDictionary<ModelChoice, long> Models, long Left)? _space;
    private int _spaceCount;

    public SortingSettings()
    {
        _ai = Switch(OnAi);
        _aiRow = Add(new SettingRow("AI suggestions", "", _ai));
        Children.Add(_hardware);
        _download = SettingRow.Button("", OnDownload);
        _change = SettingRow.Button("Change…", OnChange, "Change the model");
        AutomationProperties.SetName(_progress, "Model download");
        _model = Add(new SettingRow("Model", "", _download, _change).With(_progress).Under());
        _delete = SettingRow.Button("Delete", OnDelete, "Delete the downloaded model");
        _left = Add(new SettingRow("Downloaded model", "", _delete).Under());
        var privacy = Ui.Text("The AI runs on this PC and never sends your transactions anywhere. The internet is used to download a model. Microsoft's software that runs it also contacts Microsoft when it starts. ", "MutedCaptionStyle");
        var link = new Hyperlink { NavigateUri = new Uri("https://privacy.microsoft.com/privacystatement"), Inlines = { new Run { Text = "Microsoft Privacy Statement" } } };
        privacy.Inlines.Add(link);
        (privacy.Margin, privacy.MaxWidth, privacy.HorizontalAlignment) = (new(16, 4, 16, 16), 640, HorizontalAlignment.Left);
        Children.Add(privacy);

        _split = Switch(isOn => Data.SplitsLikeBefore = isOn);
        Add(new SettingRow("Split like before", "When the merchant and the amount are the same as a transaction you split", _split));
        _ = LookAtSpaceAsync();
    }

    protected override void Fill()
    {
        var model = AppServices.Model;
        var isOn = model is { IsWanted: true, CannotRun: false };
        _split.IsOn = Data.SplitsLikeBefore;
        _ai.IsOn = isOn;
        _ai.IsEnabled = !model.IsBusy && !model.IsDownloading && !model.CannotRun;
        _aiRow.Text = isOn ? "For payments your rules and past choices don't cover. You confirm each one. The model also reads the questions you ask on Search." : "Off. Your rules and past choices still sort payments.";
        _hardware.Message = model.Warning ?? "";
        // Nothing runs slowly while it is off.
        _hardware.IsOpen = model.Warning is not null && (isOn || model.CannotRun);
        _hardware.Visibility = Ui.Show(_hardware.IsOpen);

        _model.IsShown = isOn || model.IsDownloading;
        var name = $"{model.Chosen.Name}{(model.Chosen == ModelService.Choices[0] ? ", the recommended one" : "")}.";
        _progress.Visibility = Ui.Show(model.IsDownloading);
        _progress.Value = model.DownloadPercent;
        _model.Text = model.IsTryingOut ? $"{name} Downloaded. Trying it out on this PC…"
            // Started here or in the setup: either way it can be followed and stopped here.
            : model.IsDownloading ? $"{name} Downloading… {model.DownloadPercent:0}% of {model.SizeOf(model.Chosen)}"
            : model.DownloadProblem is { } problem && !model.IsInstalled ? $"{name} {problem}"
            : model.HasOnlyGraphicsVersion ? $"{name} The version on this PC is for a GPU. The one for the CPU is another download, {model.SizeOf(model.Chosen)}."
            : model.IsInstalled ? $"{name} {(SizeOf(model.Chosen) is { } size ? $"{size} on this PC." : "On this PC.")}" : $"{name} Not downloaded yet.";
        _download.Content = model.IsDownloading ? "Cancel" : $"Download {model.SizeOf(model.Chosen)}";
        _download.Visibility = Ui.Show(model.IsDownloading || !model.IsInstalled);
        _download.IsEnabled = model.IsDownloading || !model.IsBusy;
        _change.IsEnabled = _delete.IsEnabled = !model.IsBusy && !model.IsDownloading;

        var total = _space is { } used ? used.Models.Values.Sum() + used.Left : 0;
        _left.IsShown = !_model.IsShown && total > 0;
        var names = _space is { } known ? string.Join(" and ", known.Models.Keys.Select(m => m.Name)) : "";
        _left.Title = _space is { Models.Count: > 1 } ? "Downloaded models" : "Downloaded model";
        _left.Text = names == "" ? $"Left from a download that was stopped, {Size(total)}" : $"{names} still {(_space is { Models.Count: > 1 } ? "take" : "takes")} {Size(total)} on this PC";
    }

    internal static string Size(long bytes) => bytes >= 100_000_000 ? $"{bytes / 1_000_000_000.0:0.0} GB" : $"{Math.Max(1, bytes / 1_000_000)} MB";

    private string? SizeOf(ModelChoice choice) => _space?.Models.GetValueOrDefault(choice) is > 0 and var bytes ? Size(bytes) : null;

    /// <summary>The files are others than before.</summary>
    public void ModelsChanged() => _ = LookAtSpaceAsync();

    private async Task LookAtSpaceAsync()
    {
        var count = ++_spaceCount;
        // Looked at once the files are settled.
        if (AppServices.Model.IsChangingFiles)
            return;
        (IReadOnlyDictionary<ModelChoice, long>, long)? found = null;
        try
        {
            found = await AppServices.Model.SpaceUsedAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        if (count != _spaceCount)
            return;
        _space = found;
        Show();
    }

    private void OnAi(bool isOn)
    {
        AppServices.Model.SetOn(isOn);
        Show();
    }

    private void OnDownload()
    {
        if (AppServices.Model.IsDownloading)
            AppServices.Model.CancelDownload();
        else
            _ = AppServices.Model.DownloadAsync();
        Show();
    }

    private async void OnDelete() => await DeleteAsync("Delete the downloaded model?", _space is { } used ? used.Models.Values.Sum() + used.Left : 0, AppServices.Model.RemoveAllAsync);

    private async Task DeleteAsync(string title, long bytes, Func<Task> delete)
    {
        var dialog = Ui.Dialog(title, Ui.Text($"This frees {Size(bytes)}. Suggestions you already have stay. To get new ones from it you'd download it again."), "Delete");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return;
        try
        {
            await delete();
        }
        catch (Exception)
        {
            await Ui.MessageAsync("Not deleted", "Not everything could be deleted. Try again after restarting Offworld Budget.");
        }
        await LookAtSpaceAsync();
        Show();
    }

    /// <summary>Which model to use, and what those on this PC take.</summary>
    private async void OnChange()
    {
        var model = AppServices.Model;
        // Deleting asks, and there is one dialog at a time, so this one is shown again after it.
        while (true)
        {
            var chosen = model.Chosen;
            (string Title, long Bytes, Func<Task> Delete)? toDelete = null;
            ContentDialog? dialog = null;
            var list = new StackPanel { Spacing = 4, Width = 440 };
            void Line(FrameworkElement what, long bytes, string name, Func<Task> delete)
            {
                var line = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { what } };
                if (bytes > 0)
                {
                    var button = SettingRow.Button("Delete", () =>
                    {
                        toDelete = ($"Delete {name}?", bytes, delete);
                        dialog?.Hide();
                    }, $"Delete {name}");
                    button.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(button, 1);
                    line.Children.Add(button);
                }
                list.Children.Add(line);
            }
            void Check()
            {
                if (dialog is null)
                    return;
                // Already there, or chosen before: either way nothing is downloaded that the button didn't say.
                dialog.PrimaryButtonText = model.CanUse(chosen) ? "Use this model" : $"Download {model.SizeOf(chosen)}";
                dialog.IsPrimaryButtonEnabled = chosen != model.Chosen || !model.CanUse(chosen);
            }
            foreach (var choice in ModelService.Choices)
            {
                var name = $"{choice.Name}{(choice == ModelService.Choices[0] ? " (recommended)" : "")}";
                var about = $"{choice.Note} {(SizeOf(choice) is { } size ? $"{size} on this PC." : $"{model.SizeOf(choice)} to download.")}";
                var option = new RadioButton { GroupName = "model", IsChecked = choice == chosen, Content = new StackPanel { Children = { Ui.Text(name), Ui.Text(about, "MutedCaptionStyle") } } };
                AutomationProperties.SetName(option, $"{name}. {about}");
                option.Checked += (_, _) =>
                {
                    chosen = choice;
                    Check();
                };
                Line(option, _space?.Models.GetValueOrDefault(choice) ?? 0, choice.Name, () => model.RemoveAsync(choice));
            }
            if (_space is { Left: > 0 } used)
                Line(new StackPanel { Children = { Ui.Text("Left from a download that was stopped"), Ui.Text($"{Size(used.Left)} on this PC", "MutedCaptionStyle") } }, used.Left, "what is left of it", () => model.RemoveAsync(null));
            dialog = Ui.Dialog("Model", new ScrollViewer { Content = list }, "Use this model");
            Check();
            var answer = await Ui.ShowAsync(dialog);
            if (toDelete is { } delete)
            {
                await DeleteAsync(delete.Title, delete.Bytes, delete.Delete);
                continue;
            }
            if (answer == ContentDialogResult.Primary && await UseAsync(chosen) && !model.IsInstalled)
                _ = model.DownloadAsync();
            Show();
            return;
        }
    }

    private static async Task<bool> UseAsync(ModelChoice choice)
    {
        try
        {
            await AppServices.Model.ChooseAsync(choice);
            return true;
        }
        catch (Exception)
        {
            await Ui.MessageAsync("Model not changed", "The model in use couldn't be stopped. Try again after restarting Offworld Budget.");
            return false;
        }
    }

#if DEBUG
    public override async Task<bool> DebugStepAsync(string step)
    {
        switch (step)
        {
            case "load": await AppServices.Model.LoadAsync(default); break;
            case "delete": await AppServices.Model.RemoveAllAsync(); break;
            case "off": _ai.IsOn = false; break;
            case "download": OnDownload(); break;
            case "models": OnChange(); break;
            default:
                if (!step.StartsWith("model ", StringComparison.Ordinal))
                    return false;
                await UseAsync(ModelService.Choices[int.Parse(step[6..])]);
                break;
        }
        Show();
        return true;
    }
#endif
}
