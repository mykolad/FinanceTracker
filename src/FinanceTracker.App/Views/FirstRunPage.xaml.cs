using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A category and whether it is usually Shared. Not ticked means Private.</summary>
public sealed partial class UsualTag(string id, string name, bool isShared) : ObservableObject
{
    internal string Id { get; } = id;
    public string Name { get; } = name;
    public string SharedName => $"{Name} usually Shared";

    [ObservableProperty]
    public partial bool IsShared { get; set; } = isShared;

    /// <summary>How it was ticked when it was shown or last saved.</summary>
    internal bool WasShared { get; set; } = isShared;

    internal string Tag => IsShared ? Tags.Shared : Tags.Private;
}

public sealed partial class FirstRunPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    private static readonly string[] StepNames = ["Data", "About you", "Sharing", "Investing", "AI model"];

    // Ticked to begin with, until the user has said otherwise on this PC or another.
    private static readonly string[] LikelyShared = [.. new[] { "Groceries", "Home loan & rent", "Utilities", "Home", "Kids", "Eating out", "Transport", "Travel", "Subscriptions" }.Select(c => CategoryTree.SeedId("Spending", c))];

    // Up to here the list of banks is all in view, and there is nothing to search.
    private const int BanksInView = 5;

    private readonly IReadOnlyList<SupportedBank> _banks = SupportedBank.All(AppServices.Workspace.Formats);
    private List<UsualTag> _usual = [];

    // What the ticks were made from: a sync can bring other categories when the user goes back a step.
    private string _filledFrom = "";

    // Until sharing has been answered, every tick is written, and not only those that were changed.
    private bool _writesAll;
    private bool _saidNoHere;
    private int _step;
    private string? _folder = SyncService.SuggestedFolder();

    // What is in the folder already. Null while that isn't known, which is never said to be "nothing".
    private SyncFolderLook? _found;
    private string? _lookingAt;
    private readonly DispatcherQueueTimer _lookAgain;

    // The user's own tick for encryption, while the folder's passphrase takes its place.
    private bool? _ownTick;

    public FirstRunPage()
    {
        InitializeComponent();
        // OneDrive can still be bringing the files while the step is open.
        _lookAgain = DispatcherQueue.CreateTimer();
        _lookAgain.Interval = TimeSpan.FromSeconds(3);
        _lookAgain.Tick += (_, _) => Problems.Guard(LookAtFolder);
        // The box tells of its text a moment later. On a page that was left by then, that fails.
        Unloaded += (_, _) =>
        {
            BankSearch.TextChanged -= OnBankSearch;
            _lookAgain.Stop();
        };
        Banks.ItemsSource = _banks;
        BankSearch.Visibility = Ui.Show(_banks.Count > BanksInView);
        FolderText.Text = _folder ?? "No folder picked";
        // With no OneDrive on this PC, the choice that works is the one that's made.
        (_folder is null ? UseThisPc : UseOneDrive).IsChecked = true;
        UseOneDrive.Checked += (_, _) => ShowFound();
        UseThisPc.Checked += (_, _) => ShowFound();
        SharePanel.Visibility = AloneText.Visibility = Visibility.Collapsed;
        DownloadNow.Checked += (_, _) => ModelBox.IsEnabled = true;
        DownloadNow.Unchecked += (_, _) => ModelBox.IsEnabled = false;
        ShowStep();
    }

    private static Task<SyncFolderLook?> LookAsync(string folder)
    {
        var own = AppServices.Workspace.Sync.OwnName;
        return Task.Run(() => SyncFolder.Look(folder, own));
    }

    // In the background, as a cloud folder can take its time. The step can be used meanwhile.
    private async void LookAtFolder()
    {
        if (_isBusy || _folder is not { } folder || _lookingAt == folder)
            return;
        _lookingAt = folder;
        var found = await LookAsync(folder);
        // Another folder was picked meanwhile, and that one is being looked at.
        if (_lookingAt != folder)
            return;
        _lookingAt = null;
        if (_isBusy || _folder != folder || !this.IsStillShown())
            return;
        // What was seen stays when the folder can't be read for a moment.
        _found = found ?? _found;
        ShowFound();
    }

    private void ShowFound()
    {
        var (data, sync) = (AppServices.DataFile, AppServices.Workspace.Sync);
        var found = UseOneDrive.IsChecked == true ? _found : null;
        // Not where it was entered already, before the user came back to this step.
        var needsPassphrase = found?.IsEncrypted == true && !(sync.Path == _folder && sync.IsEncrypted);
        FoundBar.Message = "Your data is already in this folder. Press Next to use it.";
        FoundBar.IsOpen = found?.HasData == true && FolderProblem.Text == "";
        FoundBar.Visibility = Ui.Show(FoundBar.IsOpen);
        // Once it is encrypted, Settings is where that is changed.
        EncryptBox.IsEnabled = !_isBusy && !data.IsEncrypted && !needsPassphrase;
        if (needsPassphrase && _ownTick is null)
            (_ownTick, EncryptBox.IsChecked) = (EncryptBox.IsChecked == true, true);
        else if (!needsPassphrase && _ownTick is { } own)
            (_ownTick, EncryptBox.IsChecked) = (null, own || data.IsEncrypted);
        EncryptText.Text = needsPassphrase ? "This folder is encrypted. You enter its passphrase next."
            : data.IsEncrypted ? "Your data is encrypted already. You can change that later in Settings."
            : "You choose a passphrase next. It protects the data on this PC and in the cloud folder.";
    }

    // Not before its step: Windows is still being asked about the graphics card when the setup opens.
    private void ShowModel()
    {
        var model = AppServices.Model;
        AnsweredBar.IsOpen = _isAnswered;
        AnsweredBar.Visibility = Ui.Show(_isAnswered);
        // What was picked stays when the user goes back a step and returns.
        if (ModelBox.SelectedIndex < 0)
        {
            ModelBox.ItemsSource = model.Names;
            ModelBox.SelectedIndex = ModelService.Choices.ToList().IndexOf(model.Chosen);
        }
        ModelBar.IsOpen = model.IsInstalled;
        ModelBar.Visibility = Ui.Show(model.IsInstalled);
        ModelChoice.Visibility = Ui.Show(!model.IsInstalled && !model.CannotRun);
        SlowBar.Message = model.Warning ?? "";
        SlowBar.IsOpen = model.Warning is not null;
        SlowBar.Visibility = Ui.Show(SlowBar.IsOpen);
    }

    // Only picked here: it counts from Finish on, and only when it is to be downloaded.
    private void OnModelPicked(object sender, SelectionChangedEventArgs e)
    {
        if (ModelBox.SelectedIndex < 0)
            return;
        var picked = ModelService.Choices[ModelBox.SelectedIndex];
        SizeText.Text = $"About {AppServices.Model.SizeOf(picked)}, downloaded once.";
        ModelNote.Text = picked.Note;
    }

    private void ShowStep()
    {
        StackPanel[] panels = [Step0, Step1, Step2, Step3, Step4, Step5];
        for (var i = 0; i < panels.Length; i++)
            panels[i].Visibility = Ui.Show(i == _step);
        if (_step == 2)
            DrawCategories();
        else if (_step == 3)
            Ratios.AskName();
        else if (_step == 5)
            ShowModel();
        Steps.Visibility = BackButton.Visibility = Ui.Show(_step > 0);
        ShortText.Visibility = Ui.Show(_step == 0);
        NextButton.Content = _step switch { 0 => "Get started", 5 => "Finish", _ => "Next" };
        ShowFound();
        if (_step == 1)
        {
            LookAtFolder();
            _lookAgain.Start();
        }
        else
        {
            _lookAgain.Stop();
        }
        NextButton.IsEnabled = _step != 2 || ShareYes.IsChecked == true || ShareNo.IsChecked == true;
        Steps.Children.Clear();
        for (var i = 1; i <= StepNames.Length; i++)
        {
            var number = Ui.Text(i < _step && IsSkipped(i) && !(_isAnswered && i is >= 2 and <= 4) ? "–" : i < _step ? "✓" : i.ToString(), i <= _step ? "StepOnTextStyle" : "MutedCaptionStyle");
            (number.HorizontalAlignment, number.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            var name = Ui.Text(StepNames[i - 1], i == _step ? "BodyStrongTextBlockStyle" : "MutedTextStyle");
            name.VerticalAlignment = VerticalAlignment.Center;
            Steps.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new Border { Style = Ui.Style(i <= _step ? "StepOnStyle" : "StepStyle"), Child = number }, name },
            });
        }
    }

    // What another PC may have answered, and how costs are divided where none are shared.
    private bool IsSkipped(int step) => step switch { 2 or 3 or 4 when _skipsAnswers || _isAnswered => true, 3 => !AppServices.Workspace.SharesCosts, _ => false };

    private void OnBankSearch(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box says so a moment after the typing, when the page can have been left already.
        if (!this.IsStillShown())
            return;
        var text = sender.Text.Trim();
        var found = _banks.Where(b => b.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Banks.ItemsSource = found;
        NoBank.Visibility = Ui.Show(found.Count == 0);
        NoBank.Text = $"No bank called “{text}” yet. You can add its format below.";
    }

    private void OnShareChosen(object sender, RoutedEventArgs e)
    {
        SharePanel.Visibility = Ui.Show(ShareYes.IsChecked == true);
        AloneText.Visibility = Ui.Show(ShareNo.IsChecked == true);
        NextButton.IsEnabled = true;
    }


    // After the folder: another PC may already have answered this, and its answer comes first.
    private void FillSharing()
    {
        var data = AppServices.Workspace;
        if (OwnNames.IsBlank)
            OwnNames.Fill();
        if (_usual.Count > 0 && _filledFrom == Stored())
            return;
        // "No" said a moment ago, in this setup, leaves the categories still to be answered.
        _saidNoHere &= !data.SharesCosts && data.Rows.Count == 0;
        var isAnswered = (data.HasSaidSharesCosts && !_saidNoHere) || data.Rows.Count > 0;
        _writesAll = !isAnswered;
        _filledFrom = Stored();
        if (isAnswered)
            (data.SharesCosts ? ShareYes : ShareNo).IsChecked = true;
        _usual = data.Tree.Children(CategoryTree.Spending)
            .Select(c => new UsualTag(c.Id, c.Name, isAnswered ? data.Tree.DefaultTag(c.Id) == Tags.Shared : LikelyShared.Contains(c.Id))).ToList();
    }

    /// <summary>All the data was replaced, as by a reset on another device. Nothing that was filled in from the data of before may be saved into it, so it goes on after the folder.</summary>
    internal void StartAnew()
    {
        (_usual, _filledFrom, _writesAll, _saidNoHere, _skipsAnswers, _isAnswered) = ([], "", false, false, false, false);
        ShareYes.IsChecked = ShareNo.IsChecked = false;
        SharePanel.Visibility = AloneText.Visibility = Visibility.Collapsed;
        OwnNames.FillAnew();
        // While the folder is being connected, that goes on and fills in the next step itself.
        if (_isBusy || _step <= 1)
            return;
        _step = 1;
        ShowStep();
    }

    // New boxes each time the step is shown: Windows can draw one that was clicked, hidden and shown again with a dash, until the mouse is over it.
    // The list is loaded anew with them, as it would hand out the old boxes again.
    private void DrawCategories()
    {
        if (Categories is not null)
            UnloadObject(Categories);
        FindName(nameof(Categories));
        Categories!.ItemsSource = _usual;
    }

    private void SaveSharing()
    {
        var data = AppServices.Workspace;
        _saidNoHere = ShareNo.IsChecked == true && (_saidNoHere || !data.HasSaidSharesCosts);
        data.SharesCosts = ShareYes.IsChecked == true;
        if (!data.SharesCosts)
        {
            _filledFrom = Stored();
            return;
        }
        // Where this was answered before, only what is changed now: a category can hold both.
        var changed = _usual.Where(c => _writesAll || c.IsShared != c.WasShared).Select(c => (c.Id, c.Tag)).ToList();
        if (changed.Count > 0)
            data.SetUsualTags(changed);
        _writesAll = false;
        foreach (var category in _usual)
            category.WasShared = category.IsShared;
        _filledFrom = Stored();
    }

    private static string Stored()
    {
        var data = AppServices.Workspace;
        return $"{data.HasSaidSharesCosts} {data.SharesCosts} {data.Rows.Count > 0}\n"
            + string.Join("\n", data.Tree.Children(CategoryTree.Spending).Select(c => $"{c.Id}\t{c.Name}\t{data.Tree.DefaultTag(c.Id)}"));
    }

    private async void OnPickFolder(object sender, RoutedEventArgs e)
    {
        // Next can have been pressed while Windows' dialog was opening.
        if (_isBusy || await Pickers.FolderAsync() is not { } folder || _isBusy)
            return;
        UseFolder(folder);
        UseOneDrive.IsChecked = true;
    }

    private void UseFolder(string folder)
    {
        (_folder, _found) = (folder, null);
        FolderText.Text = folder;
        FolderProblem.Text = "";
        ShowFound();
        LookAtFolder();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;
        do
            _step--;
        while (IsSkipped(_step));
        ShowStep();
    }

    // Encrypted in this setup, so there is no other PC whose answer could still come.
    private bool _isBusy, _skipsAnswers, _encryptedHere;

    // On another PC, whose answers are here. A statement is only imported once the setup is done, so with payments, also ones left out, there is nothing left to ask.
    // The answers themselves can still be on their way, and one given here would replace them.
    // One that was left halfway goes on here, with what was answered filled in.
    private bool _isAnswered;

    private async void OnNext(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;
        switch (_step)
        {
            case 1:
                SetBusy(true);
                try
                {
                    if (!await SaveFolderAsync())
                        return;
                }
                finally
                {
                    SetBusy(false);
                }
                // What another PC said about sharing isn't here yet, and an answer given now would replace it. Settings has the question too.
                // A folder that another PC encrypted has its data for certain, and its files can arrive in any order.
                var data = AppServices.Workspace;
                _skipsAnswers = data.Sync.Path is not null && (AppServices.Sync.Waiting is not null || (data.Sync.IsEncrypted && !_encryptedHere && !data.HasSaidSharesCosts));
                _isAnswered = !_skipsAnswers && data.Sync.Path is not null && data.HasBaseCurrency;
                if (!_skipsAnswers && !_isAnswered)
                    FillSharing();
                break;
            case 2:
                OwnNames.Save();
                SaveSharing();
                if (AppServices.Workspace.SharesCosts)
                    AppServices.Workspace.SuggestSharing();
                else
                    AppServices.Workspace.DropSuggestedSharing();
                break;
            case 3:
                AppServices.Workspace.ConfirmSuggestedSharing();
                break;
            case 5:
                Finish();
                return;
        }
        do
            _step++;
        while (IsSkipped(_step));
        ShowStep();
    }

    // What is being saved can't be chosen anew meanwhile.
    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        NextButton.IsEnabled = BackButton.IsEnabled = PickButton.IsEnabled = UseOneDrive.IsEnabled = UseThisPc.IsEnabled = !isBusy;
        ShowFound();
    }

    private async Task<bool> SaveFolderAsync()
    {
        var sync = AppServices.Workspace.Sync;
        await AppServices.Sync.IdleAsync();
        if (UseThisPc.IsChecked == true)
        {
            if (sync.Path is not null)
                sync.Disconnect();
            AppServices.Sync.FolderChanged();
            return EncryptBox.IsChecked != true || AppServices.DataFile.IsEncrypted || await DataEncryptionDialogs.TurnOnAsync();
        }
        if (_folder is not { } folder)
        {
            FolderProblem.Text = "Pick a folder that your cloud service syncs first.";
            return false;
        }
        try
        {
            if (sync.Path != folder)
            {
                sync.Connect(folder, asks: true);
                _encryptedHere = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FolderProblem.Text = "Offworld Budget can't write to that folder. Pick another one.";
            return false;
        }
        await AppServices.Sync.SyncNowAsync();
        // The files, or the name of the note about the encryption, can be there before the note itself. Without this the user would be asked to choose a new passphrase.
        if (sync.IsKeyMissing || (sync is { Locked: null, IsEncrypted: false } && await LookAsync(folder) is { IsEncrypted: true }))
        {
            FolderProblem.Text = "This folder is encrypted, but its files aren't all here yet. Wait for your cloud service, then press Next again.";
            ShowFound();
            return false;
        }
        FolderProblem.Text = "";
        // Later is fine as well: Settings asks for it too.
        var isAsked = sync is { IsHeld: true, Locked: null };
        // One that another PC encrypted asks for that passphrase, which is for the data here too.
        if (EncryptBox.IsChecked == true && sync is { Locked: null, IsEncrypted: false })
        {
            isAsked = true;
            // Cancelled: the tick is still there to take away.
            if (AppServices.DataFile.IsEncrypted)
                await DataEncryptionDialogs.EncryptFolderAsync();
            else if (!await DataEncryptionDialogs.TurnOnAsync())
                return false;
        }
        else
        {
            await EncryptionDialogs.UnlockAsync();
        }
        _encryptedHere = (isAsked || _encryptedHere) && sync.IsEncrypted;
        AppServices.Sync.FolderChanged();
        await AppServices.Sync.SyncNowAsync();
        return true;
    }

    private void Finish()
    {
        // It carries on while the app is used; Import and Settings show how far it is.
        if (!AppServices.Model.IsInstalled && DownloadNow.IsChecked == true)
            _ = DownloadPickedAsync(ModelBox.SelectedIndex);
        App.MainWindow.FinishFirstRun();
    }

    private static async Task DownloadPickedAsync(int picked)
    {
        try
        {
            if (picked >= 0)
                await AppServices.Model.ChooseAsync(ModelService.Choices[picked]);
        }
        catch (Exception ex)
        {
            // Not a model that the user didn't pick: Import and Settings offer the download.
            Problems.Log.Note(ex);
            return;
        }
        await AppServices.Model.DownloadAsync();
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step == "local")
            UseThisPc.IsChecked = true;
        else if (step.StartsWith("folder ", StringComparison.Ordinal))
            UseFolder(step[7..]);
        else if (step == "plain")
            EncryptBox.IsChecked = false;
        else if (step.StartsWith("name ", StringComparison.Ordinal))
            OwnNames.Type(step[5..]);
        else if (step == "next")
            OnNext(this, new RoutedEventArgs());
        else if (step == "back")
            OnBack(this, new RoutedEventArgs());
        else if (step.StartsWith("tick ", StringComparison.Ordinal))
            _usual.First(c => c.Name == step[5..]).IsShared ^= true;
        else if (step is "yes" or "no")
            (step == "yes" ? ShareYes : ShareNo).IsChecked = true;
        else if (step == "ratio")
            _ = Ratios.AskAsync();
        else if (step == "change")
            await Ratios.DebugStepAsync("change");
        else if (step.StartsWith("ratios ", StringComparison.Ordinal))
            await Ratios.DebugStepAsync(step[7..]);
        else if (step == "half")
            AppServices.Workspace.StartSharing("Anna", Ratio.Half, null);
        else if (step == "goal")
            _ = InvestingGoals.AskAsync();
        else if (step == "outside")
            Investing.DebugOutside();
        else if (step == "later")
            DownloadLater.IsChecked = true;
        else if (step.StartsWith("model ", StringComparison.Ordinal))
            ModelBox.SelectedIndex = int.Parse(step[6..]);
        await Task.Delay(300);
    }
#endif
}
