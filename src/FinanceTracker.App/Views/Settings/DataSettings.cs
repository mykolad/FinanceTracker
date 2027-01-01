using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Settings › Data and lock: where the data is, its snapshots, whether it is encrypted, and when the app locks.</summary>
internal sealed partial class DataSettings : SettingsGroup
{
    private static readonly Unlocking[] Ways = [Unlocking.Hello, Unlocking.Passphrase, Unlocking.Windows];
    private static readonly int[] LockTimes = [1, 2, AppLock.Usual, 10, 15, 30, AppLock.WithWindows, AppLock.Never];

    private readonly Button _restore, _syncOff, _syncFolder, _folderAnswer, _passphrase;
    private readonly ToggleSwitch _encrypt;
    private readonly ComboBoxItem _hello = new() { Content = "Windows Hello" };
    private readonly ComboBox _way = new() { MinWidth = 200 }, _lock = new() { MinWidth = 200 };
    private readonly SettingRow _snapshots, _reset, _sync, _folder, _encryption, _passphraseRow, _wayRow, _lockRow, _lockNow;

    public DataSettings()
    {
        _syncOff = SettingRow.Button("Turn off", OnSyncOff, "Turn off sync");
        _syncFolder = SettingRow.Button("", OnSyncFolder);
        _sync = Add(new SettingRow("Sync folder", "", _syncOff, _syncFolder));
        _folderAnswer = SettingRow.Button("", OnFolder);
        _folder = Add(new SettingRow("Encryption of the sync folder", "", _folderAnswer));

        Heading("Snapshots");
        _restore = SettingRow.Button("Go back…", OnRestore, "Go back to a snapshot");
        _snapshots = Add(new SettingRow("Snapshots", "", SettingRow.Button("Take a snapshot", OnSnapshot), _restore));
        _reset = Add(new SettingRow("Reset all data", "", SettingRow.Button("Reset…", OnReset, "Reset all data")));

        Heading("Lock");
        _encrypt = Switch(OnEncrypt);
        _encryption = Add(new SettingRow("Encrypt with a passphrase", "", _encrypt));
        _passphrase = SettingRow.Button("", OnPassphrase);
        _passphraseRow = Add(new SettingRow("Passphrase", "", _passphrase).Under());
        _way.Items.Add(_hello);
        _way.Items.Add(new ComboBoxItem { Content = "Passphrase" });
        _way.Items.Add(new ComboBoxItem { Content = "Windows sign-in" });
        _way.SelectionChanged += OnWayChosen;
        _wayRow = Add(new SettingRow("Unlock the app with", "", _way).Under());
        foreach (var minutes in LockTimes)
            _lock.Items.Add(minutes switch { AppLock.WithWindows => "Only with Windows", AppLock.Never => "Never", 1 => "After 1 minute", _ => $"After {minutes} minutes" });
        _lock.SelectionChanged += (_, _) =>
        {
            if (!IsFilling && _lock.SelectedIndex >= 0)
                AppLock.After = LockTimes[_lock.SelectedIndex];
        };
        _lockRow = Add(new SettingRow("Lock the app", "When you haven't used it for a while. It also locks when you lock Windows.", _lock).Under());
        _lockNow = Add(new SettingRow("Lock now", "", SettingRow.Button("Lock", OnLock, "Lock now")).Under());
    }

    /// <summary>"OneDrive, encrypted, Windows Hello".</summary>
    public static string Status()
    {
        var file = AppServices.DataFile;
        return string.Join(", ", new[]
        {
            Data.Sync.Path is not { } folder ? "Only on this PC" : SyncService.IsInOneDrive(folder) ? "OneDrive" : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder,
            file.IsEncrypted ? "encrypted" : Data.Sync is { IsEncrypted: true, Locked: null } ? "only the sync folder is encrypted" : "not encrypted",
            !file.IsEncrypted ? "" : file.Way switch { Unlocking.Hello => "Windows Hello", Unlocking.Passphrase => "passphrase", _ => "Windows sign-in" },
        }.Where(t => t != ""));
    }

    protected override void Fill()
    {
        _ = ShowHelloAsync();
        var (sync, file) = (Data.Sync, AppServices.DataFile);
        var folder = sync.Path;
        var state = folder is null ? "" : sync.Locked is { NeedsNewerApp: false } asked ? asked.Key is null ? "Waiting for your answer" : "Waiting for the passphrase" : sync.IsHeld ? "Waiting for your answer"
            : AppServices.Sync.Waiting ?? (AppServices.Sync.LastSynced is not { } last ? "Syncing…" : (DateTimeOffset.Now - last).TotalMinutes < 1 ? "Synced just now" : $"Synced {(int)(DateTimeOffset.Now - last).TotalMinutes} min ago");
        _sync.Text = folder is null ? "Off. Your data is only on this PC." : $"{folder}{Environment.NewLine}{state}";
        _syncFolder.Content = folder is null ? "Choose a folder…" : "Change…";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_syncFolder, folder is null ? "Choose a sync folder" : "Change the sync folder");
        _syncOff.Visibility = Ui.Show(folder is not null);

        // One switch is for both. Here is only what the folder needs an answer to, or where the two differ.
        var isOnlyFolder = !file.IsEncrypted && sync is { IsEncrypted: true, Locked: null };
        _folder.IsShown = folder is not null && (sync.Locked is not null || sync.IsHeld || sync.IsSwitching || sync.TellsOfOldFiles || sync.HasOthersOldFiles || isOnlyFolder || (file.IsEncrypted && !sync.IsEncrypted));
        _folderAnswer.Visibility = Ui.Show(isOnlyFolder || sync.Locked is { NeedsNewerApp: false } || (sync.Locked is null && !sync.IsEncrypted && (sync.IsHeld || file.IsEncrypted)));
        _folderAnswer.Content = sync.Locked is { Key: null } || (sync.Locked is null && sync.IsHeld) ? "Answer…" : sync.Locked is not null ? "Enter passphrase…" : isOnlyFolder ? "Turn off…" : "Encrypt too…";
        _folderAnswer.Style = Ui.Style(sync.Locked is not null || sync.IsHeld ? "AccentButtonStyle" : "DefaultButtonStyle");
        _folder.Text = sync.Locked is { NeedsNewerApp: true } ? "A newer version of the app encrypted the folder. Update the app on this PC."
            : sync.Locked is { Key: null } ? "The folder says that it isn't encrypted any more, and this PC can't tell whether that comes from you. Until you answer, nothing goes there."
            : sync.Locked is not null ? "Another PC encrypted the folder. Until you enter its passphrase, nothing goes there or comes from there."
            : sync.IsHeldUnknown ? "The folder isn't encrypted as far as this PC can see. Until you say whether to encrypt it, nothing goes there."
            : sync.IsHeld ? "The folder you used before is encrypted, and this one isn't. Until you answer, nothing goes there."
            : (sync.IsEncrypted ? sync.TellsOfOldFiles || sync.HasOthersOldFiles ? "On. New files can only be read with your passphrase." : "On. The files in the folder can only be read with your passphrase." : "Off. Whoever can open the folder can read your transactions.")
                + (sync.IsSwitching ? " The files haven't been written anew yet."
                    : sync.HasOthersOldFiles ? " Some files from before can't be read on this PC. The PC that wrote them removes them once the app is open and unlocked there." : sync.TellsOfOldFiles ? " The files from before are still there. The app removes them once it has read them all." : "");

        var snapshots = Data.Snapshots;
        _snapshots.Text = snapshots.Count == 0 ? "A snapshot keeps all your data as it is now, so that you can go back to it. The app also takes one before you import."
            : $"{(snapshots.Count == 1 ? "1 snapshot" : $"{snapshots.Count} snapshots")}, the last from {SnapshotDialogs.When(snapshots[0])}. The app also takes one before you import, and keeps the latest {Snapshot.KeptBeforeImports} of those." + (folder is null ? "" : " Your other devices can use them too.");
        _restore.Visibility = Ui.Show(snapshots.Count > 0);
        _reset.Text = folder is null ? "Deletes everything in the app on this PC, so that you can start again." : "Deletes everything in the app, on this PC and on every other device that uses your sync folder.";

        _encrypt.IsOn = file.IsEncrypted;
        _encryption.Text = DataEncryptionDialogs.Status() + (file.IsEncrypted ? " Nobody can reset the passphrase for you." : "");
        _passphraseRow.IsShown = _wayRow.IsShown = file.IsEncrypted;
        _passphrase.Content = DataEncryptionDialogs.IsAnother ? "Use sync passphrase…" : "Change…";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_passphrase, DataEncryptionDialogs.IsAnother ? "Use the sync folder's passphrase" : "Change passphrase");
        _way.SelectedIndex = file.IsEncrypted ? Array.IndexOf(Ways, file.Way) : -1;
        _wayRow.Text = file.Way switch
        {
            Unlocking.Hello => "Your face, fingerprint or PIN every time. The passphrase works too.",
            Unlocking.Passphrase => "You type it every time.",
            _ => "Your data stays encrypted, so copied files can't be read. But anyone who uses this PC while you're signed in to Windows can open the app. It doesn't lock by itself.",
        };
        _lockRow.IsShown = _lockNow.IsShown = AppLock.CanLock;
        _lock.SelectedIndex = Array.IndexOf(LockTimes, AppLock.After);
    }

    private void OnSnapshot()
    {
        Data.TakeSnapshot();
        Show();
    }

    private async void OnRestore()
    {
        await SnapshotDialogs.RestoreAsync();
        Show();
    }

    private async void OnReset()
    {
        await SnapshotDialogs.ResetAsync();
        Show();
    }

    private async Task ShowHelloAsync() => _hello.IsEnabled = AppServices.DataFile.Way == Unlocking.Hello || await WindowsHello.IsSetUpAsync();

    private async void OnFolder()
    {
        var sync = Data.Sync;
        await (sync.Locked is not null || sync.IsHeld ? EncryptionDialogs.UnlockAsync() : sync.IsEncrypted ? DataEncryptionDialogs.TurnOffAsync() : DataEncryptionDialogs.EncryptFolderAsync());
        Show();
    }

    // Whatever comes of the question, the switch then says how it is.
    private async void OnEncrypt(bool isOn)
    {
        await (isOn ? DataEncryptionDialogs.TurnOnAsync() : DataEncryptionDialogs.TurnOffAsync());
        Show();
    }

    private async void OnPassphrase()
    {
        await DataEncryptionDialogs.ChangeAsync();
        Show();
    }

    private async void OnWayChosen(object sender, SelectionChangedEventArgs e)
    {
        if (IsFilling || _way.SelectedIndex < 0 || !AppServices.DataFile.IsEncrypted || Ways[_way.SelectedIndex] == AppServices.DataFile.Way)
            return;
        await DataEncryptionDialogs.SetWayAsync(Ways[_way.SelectedIndex]);
        Show();
    }

    private void OnLock()
    {
#if DEBUG
        // It would go on without the test.
        if (ClickTest.IsRunning)
            return;
#endif
        AppLock.Lock();
    }

    private async void OnSyncFolder()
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
        Show();
        await AppServices.Sync.SyncNowAsync();
        await EncryptionDialogs.UnlockAsync();
        Show();
    }

    private static async Task<bool> UseSuggestedAsync(string folder)
    {
        var dialog = Ui.Dialog("Sync with your OneDrive", Ui.Text($"Keep the data in {folder}?"), "Use this folder", "Pick another…");
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private async void OnSyncOff()
    {
        await AppServices.Sync.IdleAsync();
        Data.Sync.Disconnect();
        AppServices.Sync.FolderChanged();
        Show();
    }

#if DEBUG
    public override async Task<bool> DebugStepAsync(string step)
    {
        // Test passphrases only.
        var (name, rest) = step.Split(' ', 2) is [var first, var second] ? (first, second) : (step, "");
        switch (name)
        {
            case "connect":
                Data.Sync.Connect(rest.TrimEnd('?'), asks: rest.EndsWith('?'));
                AppServices.Sync.FolderChanged();
                await Task.Delay(800);
                break;
            case "snapshot": Data.TakeSnapshot(); break;
            case "askrestore": _ = SnapshotDialogs.RestoreAsync(); break;
            case "askreset": _ = SnapshotDialogs.ResetAsync(); break;
            case "askdata": _ = DataEncryptionDialogs.TurnOnAsync(); break;
            case "changedata": _ = DataEncryptionDialogs.ChangeAsync(); break;
            case "offdata": _ = DataEncryptionDialogs.TurnOffAsync(); break;
            case "asksdata": _ = DataEncryptionDialogs.SetWayAsync(Unlocking.Passphrase); break;
            case "encryptdata" or "encryptdata?" or "encryptdata!":
                await DataEncryptionDialogs.EncryptAsync(rest, name[^1] switch { '?' => Unlocking.Passphrase, '!' => Unlocking.Hello, _ => Unlocking.Windows });
                break;
            case "askencrypt": _ = DataEncryptionDialogs.EncryptFolderAsync(); break;
            case "encrypt": _ = EncryptionDialogs.EncryptAsync(rest); break;
            case "askoff": _ = EncryptionDialogs.TurnOffAsync(); break;
            case "askunlock": _ = EncryptionDialogs.UnlockAsync(); break;
            case "unlock":
                var seal = Data.Sync.Locked!;
                await EncryptionDialogs.TryAsync(seal, rest);
                await DataEncryptionDialogs.FollowAsync(rest, seal.Key);
                await AppServices.Sync.SyncAsync();
                break;
            default: return false;
        }
        Show();
        return true;
    }
#endif
}
