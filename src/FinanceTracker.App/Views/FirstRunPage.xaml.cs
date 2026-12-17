using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A category and whose money it usually is. Neither box ticked means Private.</summary>
public sealed partial class UsualTag : ObservableObject
{
    internal UsualTag(CategoryNode node)
    {
        Id = node.Id;
        Name = node.Name;
        IsShared = node.DefaultTag == Tags.Shared;
        Depends = node.DefaultTag is null or Tags.Depends;
    }

    internal string Id { get; }
    public string Name { get; }
    public string SharedName => $"{Name} usually Shared";
    public string DependsName => $"{Name}: it depends";

    [ObservableProperty]
    public partial bool IsShared { get; set; }

    [ObservableProperty]
    public partial bool Depends { get; set; }

    internal string Tag => IsShared ? Tags.Shared : Depends ? Tags.Depends : Tags.Private;

    partial void OnIsSharedChanged(bool value) => Depends &= !value;

    partial void OnDependsChanged(bool value) => IsShared &= !value;
}

public sealed partial class FirstRunPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    private static readonly string[] StepNames = ["Sync", "Shared or Private", "AI model"];

    private int _step = 1;
    private string? _folder = SyncService.SuggestedFolder();

    public FirstRunPage()
    {
        InitializeComponent();
        FolderText.Text = _folder ?? "No folder picked";
        // With no OneDrive on this PC, the choice that works is the one that's made.
        (_folder is null ? UseThisPc : UseOneDrive).IsChecked = true;
        ModelText.Text = "It suggests categories for rows your rules don't cover. The AI runs on this PC and never sends your transactions anywhere.\n\n"
            + $"The download is about {AppServices.Model.Chosen.DownloadSize}. Microsoft's software that runs the model also contacts Microsoft when it starts. You can choose another model or turn AI off in Settings.";
        DownloadButton.Content = $"Download model ({AppServices.Model.Chosen.DownloadSize})";
        ShowStep();
    }

    private void ShowStep()
    {
        Step1.Visibility = Ui.Show(_step == 1);
        Step2.Visibility = Ui.Show(_step == 2);
        Step3.Visibility = Ui.Show(_step == 3);
        BackButton.IsEnabled = _step > 1;
        NextButton.Content = _step < 3 ? "Next" : "Finish and import files";
        Steps.Children.Clear();
        for (var i = 1; i <= StepNames.Length; i++)
        {
            var text = Ui.Text($"{(i < _step ? "✓" : i.ToString())}  {StepNames[i - 1]}", i == _step ? "BodyStrongTextBlockStyle" : "MutedTextStyle");
            Steps.Children.Add(text);
        }
    }

    private async void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if (await Pickers.FolderAsync() is not { } folder)
            return;
        _folder = folder;
        FolderText.Text = folder;
        FolderProblem.Text = "";
        UseOneDrive.IsChecked = true;
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        _step--;
        ShowStep();
    }

    private async void OnNext(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case 1 when !await SaveFolderAsync():
                return;
            case 1:
                // After the folder: another PC may already have answered these, and its answers come first.
                Categories.ItemsSource = AppServices.Workspace.Tree.Children(CategoryTree.Spending).Select(c => new UsualTag(c)).ToList();
                break;
            case 2:
                AppServices.Workspace.SetDefaultTags(((IEnumerable<UsualTag>)Categories.ItemsSource).Select(c => (c.Id, (string?)c.Tag)).ToList());
                break;
            default:
                Finish();
                return;
        }
        _step++;
        ShowStep();
    }

    private async Task<bool> SaveFolderAsync()
    {
        var sync = AppServices.Workspace.Sync;
        if (UseThisPc.IsChecked == true)
        {
            if (sync.Path is not null)
                sync.Disconnect();
            AppServices.Sync.FolderChanged();
            return true;
        }
        if (_folder is null)
        {
            FolderProblem.Text = "Pick a folder in your OneDrive first.";
            return false;
        }
        try
        {
            if (sync.Path != _folder)
                sync.Connect(_folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FolderProblem.Text = "FinanceTracker can't write to that folder. Pick another one.";
            return false;
        }
        NextButton.IsEnabled = false;
        await AppServices.Sync.SyncAsync();
        AppServices.Sync.FolderChanged();
        NextButton.IsEnabled = true;
        return true;
    }

    private async void OnDownload(object sender, RoutedEventArgs e)
    {
        var model = AppServices.Model;
        ModelBar.IsOpen = false;
        ModelButtons.Visibility = Visibility.Collapsed;
        ModelRunning.Visibility = Visibility.Visible;
        ModelProgressText.Text = "Starting… You can finish now: the download goes on, and Settings shows how far it is.";
        model.DownloadChanged += OnDownloadChanged;
        await model.DownloadAsync();
        model.DownloadChanged -= OnDownloadChanged;
        ModelRunning.Visibility = Visibility.Collapsed;
        if (model.IsInstalled)
            (ModelBar.Severity, ModelBar.Message) = (InfoBarSeverity.Success, "Model ready");
        else
        {
            (ModelBar.Severity, ModelBar.Message) = (InfoBarSeverity.Error, model.DownloadProblem ?? "The download was stopped. You can download the model later in Settings.");
            ModelButtons.Visibility = Visibility.Visible;
        }
        ModelBar.IsOpen = true;
    }

    private void OnDownloadChanged(object? sender, EventArgs e)
    {
        var model = AppServices.Model;
        ModelProgress.Value = model.DownloadPercent;
        ModelProgressText.Text = $"{model.DownloadPercent:0}% of {model.Chosen.DownloadSize}. You can finish now: the download goes on, and Settings shows how far it is.";
    }

    private void OnFinish(object sender, RoutedEventArgs e) => Finish();

    private void Finish()
    {
        // The download, if one is going on, carries on.
        AppServices.Model.DownloadChanged -= OnDownloadChanged;
        App.MainWindow.FinishFirstRun();
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step == "local")
            UseThisPc.IsChecked = true;
        else if (step == "next")
            OnNext(this, new RoutedEventArgs());
        else if (step == "download")
            OnDownload(this, new RoutedEventArgs());
        else if (step == "finish")
            Finish();
        await Task.Delay(300);
    }
#endif
}
