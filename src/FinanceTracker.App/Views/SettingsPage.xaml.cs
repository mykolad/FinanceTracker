using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Settings, at the part about sharing.</summary>
internal sealed record SharingRequest;

public sealed partial class SettingsPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    private bool _isFilling;
    private UndoStep? _undoRules;
    private string _space = "";
    private int _spaceCount;

    public SettingsPage()
    {
        InitializeComponent();
        Refresh();
        StoreLicense.Changed += OnLicenseChanged;
        AppServices.Sync.StatusChanged += OnSyncChanged;
        AppServices.Model.ModelsChanged += OnModelsChanged;
        AppServices.Model.DownloadChanged += OnModelsChanged;
        Data.Undone += OnUndone;
        Data.Expired += OnUndone;
        Unloaded += (_, _) =>
        {
            Data.Undone -= OnUndone;
            Data.Expired -= OnUndone;
            StoreLicense.Changed -= OnLicenseChanged;
            AppServices.Sync.StatusChanged -= OnSyncChanged;
            AppServices.Model.ModelsChanged -= OnModelsChanged;
            AppServices.Model.DownloadChanged -= OnModelsChanged;
        };
        _ = StoreLicense.RefreshAsync();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is SharingRequest)
            Loaded += (_, _) => DispatcherQueue.Later(
                () => SharingTitle.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false }), Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
    }

    private static Workspace Data => AppServices.Workspace;

    private void OnLicenseChanged(object? sender, EventArgs e) => Refresh();

    private void OnSyncChanged(object? sender, EventArgs e) => ShowSync();

    private void OnModelsChanged(object? sender, EventArgs e) => FillModel();

    private void Refresh()
    {
        _isFilling = true;
        LicensePanel.Visibility = Ui.Show(StoreLicense.IsLimitedBuild);
        TrialCard.Visibility = Ui.Show(!StoreLicense.IsPurchased);
        FullCard.Visibility = Ui.Show(StoreLicense.IsPurchased);
        FreeMonthText.Text = StoreLicense.FreeMonth?.Label ?? "Not chosen yet";
        PriceText.Text = $"{StoreLicense.Price} once · no subscription";
        BuyButton.Content = $"Buy Offworld Budget – {StoreLicense.Price}";
        // Known only on the PC it was bought on.
        BoughtText.Text = Data.GetLocal("purchasedAt") is { } at ? $"Bought {DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture):d MMM yyyy} in the Microsoft Store" : "Bought in the Microsoft Store";

        ShowSync();
        ShowModel();
        SplitSwitch.IsOn = Data.SplitsLikeBefore;
        SharesSwitch.IsOn = Data.SharesCosts;
        OnSharesToggled(this, new RoutedEventArgs());
        ShowInvesting();
        RatesText.Text = RatesDialog.Status();
        ShowQuestions();
        ShowSentences();
        OwnNames.Fill();
        ShowOwnName();
        var added = Data.Formats.Count;
        var builtIn = string.Join(", ", Importing.SupportedBank.All([]).Select(b => b.Name));
        FormatsText.Text = added == 0 ? builtIn : $"{builtIn}, and {(added == 1 ? "1 format" : $"{added} formats")} you added";
        ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == (Data.GetLocal("theme") ?? "windows"));
        VersionText.Text = $"Version {typeof(SettingsPage).Assembly.GetName().Version!.ToString(2)}";
        _isFilling = false;
    }

    // --------------------------------------------------------------------- license

    private async void OnBuy(object sender, RoutedEventArgs e) => await ExportDialog.BuyAsync();

    // ------------------------------------------------------------------------ sync

    private void ShowSync()
    {
        _ = ShowHelloAsync();
        var folder = Data.Sync.Path;
        SyncFolderText.Text = folder ?? "Off. Data is kept on this PC only.";
        SyncFolderButton.Content = folder is null ? "Turn on…" : "Change…";
        SyncOffButton.Visibility = Ui.Show(folder is not null);
        SyncStatusText.Text = folder is null ? "" : Data.Sync.Locked is { NeedsNewerApp: false } asked ? asked.Key is null ? "Waiting for your answer" : "Waiting for the passphrase" : Data.Sync.IsHeld ? "Waiting for your answer" : AppServices.Sync.Waiting ?? (AppServices.Sync.LastSynced is not { } last ? "Syncing…"
            : (DateTimeOffset.Now - last).TotalMinutes < 1 ? "Synced just now" : $"Synced {(int)(DateTimeOffset.Now - last).TotalMinutes} min ago");

        var sync = Data.Sync;
        // One switch is for both. Here is only what the folder needs an answer to, or that it is behind.
        EncryptionCard.Visibility = Ui.Show(folder is not null && (sync.Locked is not null || sync.IsHeld || sync.HasOldFiles || (AppServices.DataFile.IsEncrypted && !sync.IsEncrypted)));
        EncryptionButton.Visibility = Ui.Show(sync.Locked is { NeedsNewerApp: false } || (sync.Locked is null && !sync.IsEncrypted && (sync.IsHeld || AppServices.DataFile.IsEncrypted)));
        EncryptionButton.Content = sync.Locked is { Key: null } || (sync.Locked is null && sync.IsHeld) ? "Answer…" : sync.Locked is not null ? "Enter passphrase…" : "Encrypt too…";
        EncryptionButton.Style = Ui.Style(sync.Locked is not null || sync.IsHeld ? "AccentButtonStyle" : "DefaultButtonStyle");
        EncryptionText.Text = sync.Locked is { NeedsNewerApp: true } ? "A newer version of the app encrypted the folder. Update the app on this PC."
            : sync.Locked is { Key: null } ? "The folder says that it isn't encrypted any more, and this PC can't tell whether that comes from you. Until you answer, nothing goes there."
            : sync.Locked is not null ? "Another PC encrypted the folder. Until you enter its passphrase, nothing goes there or comes from there."
            : sync.IsHeldUnknown ? "The folder isn't encrypted as far as this PC can see. Until you say whether to encrypt it, nothing goes there."
            : sync.IsHeld ? "The folder you used before is encrypted, and this one isn't. Until you answer, nothing goes there."
            : (sync.IsEncrypted ? sync.HasOldFiles ? "On. New files can only be read with your passphrase." : "On. The files in the folder can only be read with your passphrase." : "Off. Whoever can open the folder can read your transactions.")
                + (sync.IsSwitching ? " The files haven't been written anew yet." : sync.HasOldFiles ? " The files from before are still there. The app removes them once it has read them all." : "");
        // Its passphrase is the folder's, while that has one.
        ShowDataEncryption();
    }

    private async void OnEncryption(object sender, RoutedEventArgs e)
    {
        await (Data.Sync.Locked is not null || Data.Sync.IsHeld ? EncryptionDialogs.UnlockAsync() : DataEncryptionDialogs.EncryptFolderAsync());
        ShowSync();
    }

    private void ShowDataEncryption()
    {
        var file = AppServices.DataFile;
        DataEncryptionText.Text = DataEncryptionDialogs.Status();
        DataEncryptionOffButton.Visibility = Ui.Show(file.IsEncrypted || (Data.Sync.IsEncrypted && Data.Sync.Locked is null));
        DataEncryptionButton.Content = DataEncryptionDialogs.IsAnother ? "Use sync passphrase…" : file.IsEncrypted ? "Change passphrase…" : "Turn on…";
        WayCard.Visibility = Ui.Show(file.IsEncrypted);
        LockCard.Visibility = Ui.Show(AppLock.CanLock);
        WayBox.SelectedIndex = file.IsEncrypted ? Array.IndexOf(Ways, file.Way) : -1;
        WayText.Text = file.Way switch
        {
            Unlocking.Hello => "Your face, fingerprint or PIN every time. The passphrase works too.",
            Unlocking.Passphrase => "You type it every time.",
            _ => "Your data stays encrypted, so copied files can't be read. But anyone who uses this PC while you're signed in to Windows can open the app. It doesn't lock by itself.",
        };
        if (LockBox.Items.Count == 0)
            foreach (var minutes in LockTimes)
                LockBox.Items.Add(minutes switch { AppLock.WithWindows => "Only with Windows", AppLock.Never => "Never", 1 => "After 1 minute", _ => $"After {minutes} minutes" });
        LockBox.SelectedIndex = Array.IndexOf(LockTimes, AppLock.After);
    }

    private static readonly Unlocking[] Ways = [Unlocking.Hello, Unlocking.Passphrase, Unlocking.Windows];
    private static readonly int[] LockTimes = [1, 2, AppLock.Usual, 10, 15, 30, AppLock.WithWindows, AppLock.Never];

    private async void OnDataEncryption(object sender, RoutedEventArgs e)
    {
        await (AppServices.DataFile.IsEncrypted ? DataEncryptionDialogs.ChangeAsync() : DataEncryptionDialogs.TurnOnAsync());
        ShowSync();
    }

    private async void OnDataEncryptionOff(object sender, RoutedEventArgs e)
    {
        await DataEncryptionDialogs.TurnOffAsync();
        ShowSync();
    }

    private async void OnWayChosen(object sender, SelectionChangedEventArgs e)
    {
        // Set back by ShowDataEncryption when it wasn't confirmed, which comes here again.
        if (WayBox.SelectedIndex < 0 || !AppServices.DataFile.IsEncrypted || Ways[WayBox.SelectedIndex] == AppServices.DataFile.Way)
            return;
        await DataEncryptionDialogs.SetWayAsync(Ways[WayBox.SelectedIndex]);
        ShowDataEncryption();
    }

    private void OnLockChosen(object sender, SelectionChangedEventArgs e)
    {
        if (LockBox.SelectedIndex >= 0 && LockTimes[LockBox.SelectedIndex] != AppLock.After)
            AppLock.After = LockTimes[LockBox.SelectedIndex];
    }

    private async Task ShowHelloAsync() => HelloItem.IsEnabled = AppServices.DataFile.Way == Unlocking.Hello || await WindowsHello.IsSetUpAsync();

    private async void OnSyncFolder(object sender, RoutedEventArgs e)
    {
        var folder = Data.Sync.Path is null && SyncService.SuggestedFolder() is { } suggested && await UseSuggestedAsync(suggested) ? suggested : await Pickers.FolderAsync();
        if (folder is null)
            return;
        try
        {
            await AppServices.Sync.IdleAsync();
            Data.Sync.Connect(folder, asks: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("Sync isn't on", "Offworld Budget can't write to that folder. Choose another one.");
            return;
        }
        AppServices.Sync.FolderChanged();
        ShowSync();
        await AppServices.Sync.SyncNowAsync();
        await EncryptionDialogs.UnlockAsync();
        ShowSync();
    }

    private static async Task<bool> UseSuggestedAsync(string folder)
    {
        var dialog = Ui.Dialog("Sync with your OneDrive", Ui.Text($"Keep the data in {folder}?"), "Use this folder", "Pick another…");
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async void OnSyncOff(object sender, RoutedEventArgs e)
    {
        await AppServices.Sync.IdleAsync();
        Data.Sync.Disconnect();
        AppServices.Sync.FolderChanged();
        ShowSync();
    }

    // ---------------------------------------------------------------- categorising

    private void ShowModel()
    {
        var model = AppServices.Model;
        ModelSwitch.IsOn = model.IsWanted;
        ModelCard.Visibility = Ui.Show(model.IsWanted);
        ModelBox.ItemsSource = ModelService.Choices.Select(c => c.Label).ToList();
        ModelBox.SelectedIndex = ModelService.Choices.ToList().IndexOf(model.Chosen);
        ModelProgress.Visibility = Ui.Show(model.IsDownloading);
        _ = ShowSpaceAsync();
        if (model.IsDownloading)
        {
            // Started here or on the first start: either way it can be followed and stopped here.
            ModelProgress.Value = model.DownloadPercent;
            ModelText.Text = $"Downloading… {model.DownloadPercent:0}% of {model.Chosen.DownloadSize}";
            DownloadButton.Content = "Cancel";
            DownloadButton.Visibility = Visibility.Visible;
            DownloadButton.IsEnabled = true;
            ModelBox.IsEnabled = ModelSwitch.IsEnabled = RemoveModelButton.IsEnabled = false;
            return;
        }
        ModelText.Text = model.DownloadProblem is { } problem && !model.IsInstalled ? problem
            : model.Chosen.Note + (model.IsInstalled ? "" : " Not downloaded yet.");
        DownloadButton.Content = "Download";
        DownloadButton.Visibility = Ui.Show(!model.IsInstalled);
        // Until a download or a delete is over, the choice and the switch stay as they are.
        ModelBox.IsEnabled = ModelSwitch.IsEnabled = RemoveModelButton.IsEnabled = DownloadButton.IsEnabled = !model.IsBusy;
    }

    private async Task ShowSpaceAsync()
    {
        var count = ++_spaceCount;
        // Shown once the files are settled.
        SpaceCard.Visibility = Visibility.Collapsed;
        if (AppServices.Model.IsChangingFiles)
            return;
        var names = string.Join(", ", AppServices.Model.Installed.Select(c => c.Name));
        long? counted = null;
        try
        {
            counted = await ModelService.SpaceUsedAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        if (count != _spaceCount)
            return;
        SpaceCard.Visibility = Ui.Show(counted != 0);
        if (counted is not { } bytes)
        {
            (_space, SpaceText.Text) = ("the space they take", names == "" ? "Size unknown" : $"Size unknown · {names}");
            return;
        }
        _space = bytes >= 100_000_000 ? $"{bytes / 1_000_000_000.0:0.0} GB" : $"{Math.Max(1, bytes / 1_000_000)} MB";
        SpaceText.Text = $"{_space} · {(names == "" ? "left from a download that was stopped" : names)}";
    }

    private void OnModelToggled(object sender, RoutedEventArgs e)
    {
        if (_isFilling)
            return;
        AppServices.Model.SetOn(ModelSwitch.IsOn);
        ModelCard.Visibility = Ui.Show(ModelSwitch.IsOn);
    }

    private async void OnModelChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || ModelBox.SelectedIndex < 0)
            return;
        ModelBox.IsEnabled = DownloadButton.IsEnabled = RemoveModelButton.IsEnabled = false;
        try
        {
            await AppServices.Model.ChooseAsync(ModelService.Choices[ModelBox.SelectedIndex]);
        }
        catch (Exception)
        {
            await Ui.MessageAsync("Model not changed", "The model in use couldn't be stopped. Try again after restarting Offworld Budget.");
        }
        FillModel();
    }

    private void FillModel()
    {
        _isFilling = true;
        ShowModel();
        _isFilling = false;
    }

    private void OnSplitToggled(object sender, RoutedEventArgs e)
    {
        if (!_isFilling)
            Data.SplitsLikeBefore = SplitSwitch.IsOn;
    }

    private List<InvestingGoal?> _goals = [];

    private void ShowInvesting()
    {
        var wasFilling = _isFilling;
        _isFilling = true;
        var goal = Data.InvestingGoal;
        // The user's own goal is in the list too, or nothing would be chosen.
        _goals = InvestingGoals.Choices.Contains(goal) ? [.. InvestingGoals.Choices] : [.. InvestingGoals.Choices, goal];
        GoalBox.ItemsSource = _goals.Select(g => g is null ? "No goal" : InvestingGoals.Text(g)).Append("Another goal…").ToList();
        GoalBox.SelectedIndex = _goals.IndexOf(goal);
        var outside = Data.InvestedOutside;
        var now = outside[^1];
        OutsideText.Text = outside.All(o => o.Amount == 0) ? "A fixed amount each month that your statements don't show, such as pension taken from your salary. It counts toward your goal."
            : $"{Money.Format(now.Amount, now.Currency)} a month{(now.From is { } from ? $" from {from.Label}" : "")}. {(now.Amount == 0 || now.Currency == Data.BaseCurrency ? "It counts toward your goal." : InvestingGoals.NotCounted)}";
        var tree = Data.Tree;
        var investing = Data.InvestingAccounts.Count == 0 ? [] : AccountSeen.All(Data.Rows, Data.InvestingAccounts).Where(a => a.CategoryId is not null).ToList();
        SharingDialogs.Say(InvestingAccountsText, investing.Count == 0 ? "Money you put into them counts as invested, not as a transfer. It works without their statements too."
            : string.Join(", ", investing.Select(a => $"{InvestingAccountsDialog.NameOf(a)}{(tree.Leaf(a.CategoryId) is { } leaf ? $" ({leaf.Name})" : "")}")));
        OutsideButton.Content = outside.All(o => o.Amount == 0) ? "Add…" : "Change…";
        _isFilling = wasFilling;
    }

    private async void OnGoalChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || GoalBox.SelectedIndex < 0)
            return;
        if (GoalBox.SelectedIndex < _goals.Count)
            Data.InvestingGoal = _goals[GoalBox.SelectedIndex];
        else
        {
            await InvestingGoals.AskAsync();
            ShowInvesting();
        }
    }

    private async void OnInvestingAccounts(object sender, RoutedEventArgs e)
    {
        if (await InvestingAccountsDialog.AskAsync() is { } done)
            Data.Describe(done.Undo, "Changed which accounts are for investing");
        ShowInvesting();
    }

    private async void OnInvestedOutside(object sender, RoutedEventArgs e)
    {
        await InvestingGoals.AskOutsideAsync();
        ShowInvesting();
    }

    private async void OnRates(object sender, RoutedEventArgs e)
    {
        await RatesDialog.ShowAsync();
        RatesText.Text = RatesDialog.Status();
    }

    private static List<Question> TurnedOff => Question.All.Where(q => !Data.IsAsked(q.Key)).ToList();

    private void ShowSentences()
    {
        // Made once, so that the keyboard's place stays on the one that was changed.
        if (SentenceChoices.Children.Count == 0)
        {
            foreach (var (kind, setting, _) in SentenceKinds.All)
            {
                var choice = new CheckBox { Content = setting, Tag = kind };
                choice.Click += (_, _) =>
                {
                    Data.Describe(Data.SetTold([kind], choice.IsChecked == true), $"Sentences on Summary: {setting} turned {(choice.IsChecked == true ? "on" : "off")}");
                    ShowSentences();
                };
                SentenceChoices.Children.Add(choice);
            }
        }
        foreach (var choice in SentenceChoices.Children.OfType<CheckBox>())
            choice.IsChecked = Data.IsTold((FinanceTracker.Ledger.SentenceKind)choice.Tag);
        TellAllButton.Visibility = Ui.Show(SentenceKinds.All.Any(k => !Data.IsTold(k.Kind)));
    }

    private void OnTellAll(object sender, RoutedEventArgs e)
    {
        Data.Describe(Data.SetTold(SentenceKinds.All.Select(k => k.Kind), true), "Sentences on Summary: all turned on");
        ShowSentences();
    }

    private void ShowQuestions()
    {
        var off = TurnedOff;
        QuestionsTitle.Text = off.Count == 0 ? "All questions are on" : $"You turned off {(off.Count == 1 ? "1 question" : $"{off.Count} questions")}";
        QuestionsText.Text = "Offworld Budget asks before changes to several rows or rules at once." + (off.Count == 0 ? "" : " These are the questions you chose not to see.");
        QuestionsOff.Text = string.Join(Environment.NewLine, off.Select(q => $"•  {q.Label}"));
        QuestionsOff.Visibility = AskAgainButton.Visibility = Ui.Show(off.Count > 0);
    }

    private void OnAskAgain(object sender, RoutedEventArgs e)
    {
        Data.AskAgain(TurnedOff.Select(q => q.Key));
        ShowQuestions();
    }

    private void OnSharesToggled(object sender, RoutedEventArgs e)
    {
        SharesText.Text = SharesSwitch.IsOn ? "Splits spending into what you share and what is yours. Turn it off if you budget alone."
            : "Off. Nothing about sharing shows anywhere in the app. Your choices are kept for when you turn it on again.";
        if (_isFilling)
            return;
        Data.SharesCosts = SharesSwitch.IsOn;
        _ = SharingPart.AskAsync();
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        if (AppServices.Model.IsDownloading)
            AppServices.Model.CancelDownload();
        else
            _ = AppServices.Model.DownloadAsync();
        FillModel();
    }

    private async void OnRemoveModel(object sender, RoutedEventArgs e)
    {
        var dialog = Ui.Dialog("Delete downloaded models?",
            Ui.Text($"This frees {_space}. Suggestions you already have stay. To get new ones you'd download a model again."), "Delete");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return;
        ModelBox.IsEnabled = ModelSwitch.IsEnabled = RemoveModelButton.IsEnabled = DownloadButton.IsEnabled = false;
        SpaceText.Text = "Deleting…";
        try
        {
            await AppServices.Model.RemoveAllAsync();
        }
        catch (Exception)
        {
            await Ui.MessageAsync("Not deleted", "Not everything could be deleted. Try again after restarting Offworld Budget.");
        }
        FillModel();
    }

    private void OnOwnNamesSaved(object? sender, EventArgs e) => ShowOwnName();

    private void ShowOwnName()
    {
        var unused = Data.OwnNames.Where(n => !new Matching.OwnName(n).IsUsable).ToList();
        SharingDialogs.Say(OwnNameText, unused.Count == 0
            ? "First and last name. A payment to or from it is a transfer between your own accounts, not spending or income. If a bank writes it differently, add that spelling too."
            : $"Not used yet: {string.Join(", ", unused)}. Type both your first and last name, as one alone can be somebody else's.");
    }

    private async void OnImportRules(object sender, RoutedEventArgs e)
    {
        var files = await Pickers.OpenFilesAsync(".json");
        if (files.Count == 0)
            return;
        var result = RuleJson.Import(Data, files);
        _undoRules = result.Undo;
        if (_undoRules is not null)
            Data.Describe(_undoRules, "Imported rules and categories from files");
        var parts = new[]
        {
            result.CategoriesAdded == 0 ? "" : $"{result.CategoriesAdded} categories added",
            result.CategoryRules == 0 ? "" : $"{result.CategoryRules} category rules",
            result.TagRules == 0 ? "" : $"{result.TagRules} Shared/Private rules",
        }.Where(p => p != "").ToList();
        RulesBar.Severity = result.Problems.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        RulesBar.Title = parts.Count == 0 ? "Nothing imported" : $"Imported {string.Join(", ", parts)}. They replace the rules you had.";
        RulesBar.Message = string.Join(Environment.NewLine, result.Problems.Take(10).Concat(result.Problems.Count > 10 ? [$"and {result.Problems.Count - 10} more"] : []));
        RulesUndo.Visibility = Ui.Show(_undoRules is not null);
        RulesBar.IsOpen = true;
    }

    private async void OnExportRules(object sender, RoutedEventArgs e)
    {
        if (Data.Tree.NameCollision is { } collision)
        {
            await Ui.MessageAsync("Not exported", $"Two categories have the same name: {collision}. Rename or merge one in Categories, then export again.");
            return;
        }
        if (await Pickers.FolderAsync() is not { } folder)
            return;
        var existing = new[] { "rules.json", "tags.json", "categories.json" }.Where(f => File.Exists(Path.Combine(folder, f))).ToList();
        if (existing.Count > 0 && await Ui.ShowAsync(Ui.Dialog("Replace files?", Ui.Text($"{string.Join(", ", existing)} already {(existing.Count == 1 ? "exists" : "exist")} in {folder}."), "Replace")) != ContentDialogResult.Primary)
            return;
        try
        {
            RuleJson.Export(Data, folder);
            (RulesBar.Severity, RulesBar.Title, RulesBar.Message) = (InfoBarSeverity.Success, "Exported", $"rules.json, tags.json and categories.json are in {folder}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            (RulesBar.Severity, RulesBar.Title, RulesBar.Message) = (InfoBarSeverity.Error, "Not exported", "The files couldn't be written to that folder.");
        }
        RulesUndo.Visibility = Visibility.Collapsed;
        RulesBar.IsOpen = true;
    }

    private void OnUndoRules(object sender, RoutedEventArgs e)
    {
        if (_undoRules is { } undo)
            App.MainWindow.TakeBack(undo);
    }

    // By the button here or the one at the top of the window.
    private void OnUndone(UndoStep step)
    {
        if (step == _undoRules)
            (_undoRules, RulesBar.IsOpen) = (null, false);
        Refresh();
    }

    private async void OnFormats(object sender, RoutedEventArgs e)
    {
        var list = new StackPanel { Spacing = 10, Width = 400 };
        list.Children.Add(Ui.Text("Built in", "BodyStrongTextBlockStyle"));
        foreach (var bank in Importing.SupportedBank.All([]))
            list.Children.Add(new StackPanel { Children = { Ui.Text(bank.Name), Ui.Text($"{bank.Statements} · {bank.FileFormat}", "MutedCaptionStyle") } });
        list.Children.Add(Ui.Text("CAMT.053 XML statements of any other bank work as they are.", "MutedCaptionStyle"));
        list.Children.Add(Ui.Text("Added by you", "BodyStrongTextBlockStyle"));
        var none = Ui.Text("None. For the CSV file of another bank, you show once which columns hold the date, amount and description.", "MutedCaptionStyle");
        none.Visibility = Ui.Show(Data.Formats.Count == 0);
        list.Children.Add(none);
        foreach (var (id, format) in Data.Formats)
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            var remove = new Button { Content = "Remove" };
            Grid.SetColumn(remove, 1);
            remove.Click += (_, _) =>
            {
                Data.Describe(Data.DeleteFormat(id), $"Removed the format of {format.Bank}");
                list.Children.Remove(row);
                none.Visibility = Ui.Show(Data.Formats.Count == 0);
            };
            row.Children.Add(new StackPanel { Children = { Ui.Text(format.Bank), Ui.Text(format.Account, "MutedCaptionStyle") } });
            row.Children.Add(remove);
            list.Children.Add(row);
        }
        if (Data.Formats.Count > 0)
            list.Children.Add(Ui.Text("Rows already imported stay when a format is removed.", "MutedCaptionStyle"));
        var dialog = Ui.Dialog("Bank formats", new ScrollViewer { Content = list }, "Add a format…", "Done");
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            App.MainWindow.Go("import", new ImportPage.SetUpRequest());
        else
            Refresh();
    }

    private async void OnReport(object sender, RoutedEventArgs e) => await ProblemDialogs.ReportAsync();

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || ThemeBox.SelectedItem is not ComboBoxItem { Tag: string theme })
            return;
        Data.SetLocal("theme", theme == "windows" ? null : theme);
        App.MainWindow.ApplyTheme();
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        // Test passphrases only.
        if (step.StartsWith("connect ", StringComparison.Ordinal))
        {
            Data.Sync.Connect(step[8..].TrimEnd('?'), asks: step.EndsWith('?'));
            AppServices.Sync.FolderChanged();
            await Task.Delay(800);
            ShowSync();
        }
        else if (step == "data")
        {
            WayCard.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
            return;
        }
        else if (step == "askdata")
            _ = DataEncryptionDialogs.TurnOnAsync();
        else if (step == "changedata")
            _ = DataEncryptionDialogs.ChangeAsync();
        else if (step == "offdata")
            _ = DataEncryptionDialogs.TurnOffAsync();
        else if (step == "asksdata")
            _ = DataEncryptionDialogs.SetWayAsync(Unlocking.Passphrase);
        else if (step.StartsWith("encryptdata", StringComparison.Ordinal))
        {
            await DataEncryptionDialogs.EncryptAsync(step.Split(' ', 2)[1], step[11] switch { '?' => Unlocking.Passphrase, '!' => Unlocking.Hello, _ => Unlocking.Windows });
            ShowDataEncryption();
        }
        else if (step == "askencrypt")
            _ = DataEncryptionDialogs.EncryptFolderAsync();
        else if (step.StartsWith("encrypt ", StringComparison.Ordinal))
            _ = EncryptionDialogs.EncryptAsync(step[8..]);
        else if (step == "askunlock")
            _ = EncryptionDialogs.UnlockAsync();
        else if (step.StartsWith("unlock ", StringComparison.Ordinal))
        {
            var seal = Data.Sync.Locked!;
            await EncryptionDialogs.TryAsync(seal, step[7..]);
            await DataEncryptionDialogs.FollowAsync(step[7..], seal.Key);
            await AppServices.Sync.SyncAsync();
            ShowSync();
        }
        else if (step.StartsWith("model ", StringComparison.Ordinal))
            ModelBox.SelectedIndex = int.Parse(step[6..]);
        else if (step == "load")
            await AppServices.Model.LoadAsync(default);
        else if (step == "delete")
            await AppServices.Model.RemoveAllAsync();
        else if (step.StartsWith("share ", StringComparison.Ordinal))
        {
            await SharingPart.DebugStepAsync(step[6..]);
            SharingTitle.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            return;
        }
        else if (step == "formats")
        {
            OnFormats(this, new RoutedEventArgs());
            return;
        }
        else if (step == "askoff")
            _ = EncryptionDialogs.TurnOffAsync();
        else if (step == "budget")
        {
            OutsideButton.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
            return;
        }
        else if (step.StartsWith("name ", StringComparison.Ordinal))
        {
            OwnNames.Type(step[5..]);
            OwnNames.Save();
            OwnNames.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5, AnimationDesired = false });
            return;
        }
        else if (step == "alone")
            SharesSwitch.IsOn = false;
        else if (step == "off")
            ModelSwitch.IsOn = false;
        else if (step == "download")
        {
            OnDownload(this, new RoutedEventArgs());
            return;
        }
        FillModel();
    }
#endif
}
