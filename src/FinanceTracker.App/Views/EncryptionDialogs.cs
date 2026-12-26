using System.Security.Cryptography;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>The questions about encrypting the files in the sync folder. Those about the data on this PC, and about both, are in <see cref="DataEncryptionDialogs"/>.</summary>
internal static class EncryptionDialogs
{
    private static SyncFolder Sync => AppServices.Workspace.Sync;

    internal const string Forgotten = "Don't know it any more? Choose another, empty sync folder under Settings › Sync. Everything on this PC goes there, and you decide anew about encryption. Then choose that folder on your other PCs too.";

    /// <summary>Encrypts the folder, and the data on this PC with it, or gives an encrypted folder another passphrase.</summary>
    private static Task TurnOnAsync() =>
        Sync.IsEncrypted ? ChangeAsync() : AppServices.DataFile.IsEncrypted ? DataEncryptionDialogs.EncryptFolderAsync() : DataEncryptionDialogs.TurnOnAsync();

    /// <summary>Another passphrase, for which the one in use is asked.</summary>
    public static async Task ChangeAsync()
    {
        // Not where the user answers what somebody else did to the folder: encrypting it again has to be easy.
        var seal = Sync.Locked is null && !Sync.IsHeld ? Sync.InUse : null;
        const string isNew = "New passphrase";
        var (current, first, second) = (Passphrase("Current passphrase"), Passphrase(isNew), Passphrase(isNew + " again"));
        var askCurrent = Ui.Labelled("Current passphrase", current);
        var problem = Ui.Text("", "BadTextStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        var forgotten = Ui.Text(Forgotten, "MutedCaptionStyle");
        var dialog = Ui.Dialog("Change the passphrase", new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Text("All files in the sync folder are written again with a new key. Your other PCs ask for the new passphrase once."),
                askCurrent, Ui.Labelled(isNew, first), Ui.Labelled(isNew + " again", second), problem,
                forgotten,
                Ui.Text("Write the new one down. Nobody can reset it. Without it a new PC can't read the folder, though a PC that has your data keeps it.", "MutedCaptionStyle"),
                Ui.Text(AppServices.DataFile.IsEncrypted ? "The data on this PC has this passphrase too from then on." : "This is for the files in the sync folder. The data on this PC isn't encrypted yet. Turn that on in Settings.", "MutedCaptionStyle"),
            },
        }, "Change");
        void Check()
        {
            var isShort = first.Password.Length < SyncEncryption.ShortestPassphrase;
            dialog.IsPrimaryButtonEnabled = !isShort && first.Password == second.Password && (seal is null || current.Password != "");
            DataEncryptionDialogs.Tell(problem, first.Password == "" ? "" : isShort ? $"Use at least {SyncEncryption.ShortestPassphrase} characters. A few words are easy to remember."
                : second.Password != "" && first.Password != second.Password ? "The two aren't the same." : "");
        }
        first.PasswordChanged += (_, _) => Check();
        second.PasswordChanged += (_, _) => Check();
        current.PasswordChanged += (_, _) => Check();
        Check();
        if (seal is null)
            forgotten.Visibility = askCurrent.Visibility = Visibility.Collapsed;
        else
            Confirm(dialog, p => SyncEncryption.Open(seal, p) is not null, current, problem, "That isn't the current passphrase.", first, second);
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            await EncryptAsync(first.Password, seal);
    }

    // The dialog stays while the passphrase is tried, and when it is wrong.
    internal static void Confirm(ContentDialog dialog, Func<string, bool> isRight, PasswordBox box, TextBlock problem, string wrong, params PasswordBox[] others) =>
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            PasswordBox[] boxes = [box, .. others];
            dialog.IsPrimaryButtonEnabled = false;
            foreach (var each in boxes)
                each.IsEnabled = false;
            var passphrase = box.Password;
            DataEncryptionDialogs.Tell(problem, "");
            e.Cancel = !await Task.Run(() => isRight(passphrase));
            foreach (var each in boxes)
                each.IsEnabled = true;
            if (e.Cancel)
            {
                DataEncryptionDialogs.Tell(problem, wrong);
                dialog.IsPrimaryButtonEnabled = true;
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            }
            deferral.Complete();
        };

    /// <param name="confirmed">The one in use whose passphrase the user entered. Another one by now wasn't confirmed, and nothing happens.</param>
    internal static async Task EncryptAsync(string passphrase, SyncSeal? confirmed = null)
    {
        using var held = AppLock.Hold();
        SealJob? Prepare(SyncSeal seal, SyncKey key, string folder, bool isAnyway) =>
            Sync.Path == folder && (confirmed is null || Sync.InUse == confirmed) ? Sync.PrepareEncrypting(seal, key, isAnyway) : null;
        var folder = Sync.Path;
        string? syncKey;
        try
        {
            // What the folder holds now first, so that nothing another PC has just done is missed. What waits here goes out under the new key.
            AppServices.Sync.IsReadOnly = true;
            await AppServices.Sync.SyncNowAsync();
            if (folder is null || Sync.Path != folder)
                return;
            var number = Sync.NextNumber();
            var (seal, key) = await Task.Run(() => SyncEncryption.Create(passphrase, number));
            syncKey = seal.Key;
            // Another folder was chosen meanwhile: the question wasn't about that one.
            if (Sync.Path != folder)
                return;
            if (!await AppServices.Sync.AloneAsync(() => Prepare(seal, key, folder, isAnyway: false))
                && !(Sync.IsWaitingForFiles && await EncryptAnywayAsync() && await AppServices.Sync.AloneAsync(() => Prepare(seal, key, folder, isAnyway: true))))
            {
                await AnotherPcAsync();
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("The sync folder isn't encrypted", "Offworld Budget can't write to the sync folder right now. The folder stays as it was. Try again later.");
            return;
        }
        catch (CryptographicException)
        {
            await Ui.MessageAsync("The sync folder isn't encrypted", "Windows couldn't keep the key on this PC. Nothing has changed.");
            return;
        }
        finally
        {
            AppServices.Sync.IsReadOnly = false;
            AppServices.Sync.Soon();
        }
        await DataEncryptionDialogs.FollowAsync(passphrase, syncKey);
        await AppServices.Sync.SyncNowAsync();
        // Something of the old kind came in with it, which goes out in a new file.
        if (Sync.IsSwitching && AppServices.Sync.Waiting is null)
            await AppServices.Sync.SyncNowAsync();
        // Another PC's note can have come in with it, and that one counts now.
        if (Sync.Path != folder || !Sync.IsEncrypted || Sync.Locked is not null)
        {
            await Ui.MessageAsync("The folder has changed", "Something else was decided about the sync folder meanwhile, here or on another of your PCs. Settings › Sync shows how it is now.");
            return;
        }
        if (Sync.IsSwitching)
        {
            await Ui.MessageAsync("Not finished yet", $"From now on this PC encrypts what it writes, but the new files aren't in the folder yet, and the old ones can still be read. The app goes on by itself. {AppServices.Sync.Waiting}");
            return;
        }
        // A new folder, as in the setup, has nothing to say more about.
        if (Sync.TellsOfOldFiles)
            await Ui.MessageAsync("The sync folder is encrypted",
                "The old files are removed about ten minutes after the new ones are there, or when the app runs next. Your cloud service, such as OneDrive, can keep removed files in its recycle bin for some time. Empty it on its website if you don't want to wait.");
    }

    /// <summary>Asks for the passphrase another PC chose. True once the folder can be read.</summary>
    public static async Task<bool> UnlockAsync()
    {
        using var held = AppLock.Hold();
        if (Sync.Locked is null && Sync.IsHeld)
            return await AskToEncryptAsync();
        if (Sync.Locked is not { NeedsNewerApp: false } seal)
            return false;
        if (seal.Key is null)
            return await AskReadableAsync(seal);
        var box = Passphrase("Passphrase");
        var problem = DataEncryptionDialogs.Problem();
        // The passphrase is for the data on this PC as well, and that is never left readable without a word.
        var way = AppServices.DataFile.IsEncrypted ? null : new DataEncryptionDialogs.WayChoice(await WindowsHello.IsSetUpAsync());
        var content = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Text("Enter the passphrase you chose on your other PC. This PC keeps the key from then on, and doesn't ask for the folder again. The data on this PC " + (way is null ? "has the same passphrase after that." : "is encrypted with it too.")),
                Ui.Labelled("Passphrase", box), problem,
                Ui.Text("Don't know it any more? On a PC that still has your data, choose another, empty sync folder under Settings › Sync, and then choose that folder here too. If no PC has your data any more, import your bank statements again. Your categories, rules and splits aren't in those.", "MutedCaptionStyle"),
            },
        };
        if (way is not null)
            content.Children.Insert(3, way);
        var dialog = Ui.Dialog("The sync folder is encrypted", new ScrollViewer { Content = content }, "Open");
        dialog.IsPrimaryButtonEnabled = false;
        box.PasswordChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = box.Password != "";
            DataEncryptionDialogs.Tell(problem, "");
        };
        bool? isOpen = false;
        // The one that was tried, whatever is in the box by then.
        var passphrase = "";
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            // The dialog stays while the passphrase is tried, and when it is wrong.
            var deferral = e.GetDeferral();
            dialog.IsPrimaryButtonEnabled = box.IsEnabled = false;
            passphrase = box.Password;
            var wrong = "That isn't the passphrase.";
            try
            {
                isOpen = await TryAsync(seal, passphrase);
            }
            catch (CryptographicException)
            {
                wrong = "It is right, but Windows couldn't keep the key on this PC.";
            }
            e.Cancel = isOpen == false;
            box.IsEnabled = true;
            if (isOpen == false)
            {
                DataEncryptionDialogs.Tell(problem, wrong);
                dialog.IsPrimaryButtonEnabled = box.Password != "";
                box.SelectAll();
            }
            deferral.Complete();
        };
        await Ui.ShowAsync(dialog);
        if (isOpen is null)
            await Ui.MessageAsync("The folder has changed", "The folder was encrypted anew while you typed, or another one was chosen. If it still needs a passphrase, enter it again.");
        if (isOpen == true)
        {
            if (AppServices.DataFile.IsEncrypted || way is null)
                await DataEncryptionDialogs.FollowAsync(passphrase, seal.Key);
            else
                await DataEncryptionDialogs.EncryptAsync(passphrase, way.Way, seal.Key);
            await AppServices.Sync.SyncNowAsync();
        }
        return isOpen == true;
    }

    private static async Task<bool> AskToEncryptAsync()
    {
        var dialog = Sync.IsHeldUnknown
            ? Ui.Dialog("Encrypt this folder?", Ui.Text("It isn't encrypted as far as this PC can see. If you encrypted it on another PC, cancel and wait until your cloud service has brought all its files. Without encryption, whoever can open the folder can read your transactions."), "Encrypt…")
            : Ui.Dialog("Encrypt this folder too?", Ui.Text("The folder you used before is encrypted, and this one isn't. Nothing has been sent here yet. Without encryption, whoever can open the folder can read your transactions."), "Encrypt…");
        dialog.SecondaryButtonText = "Go on without";
        switch (await Ui.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                await TurnOnAsync();
                return true;
            case ContentDialogResult.Secondary:
                Sync.SendReadable();
                await AppServices.Sync.SyncNowAsync();
                return true;
            default:
                return false;
        }
    }

    // The other PC had a key that this one never got, or somebody else put it there.
    private static async Task<bool> AskReadableAsync(SyncSeal seal)
    {
        var dialog = Ui.Dialog("Did you stop encrypting the sync folder?",
            Ui.Text("The folder says that its files aren't encrypted any more. This PC can't tell whether that comes from you, so it has stopped syncing. If you did that on another PC, go on without encryption. If not, encrypt the folder again."),
            "Encrypt again…");
        dialog.SecondaryButtonText = "Go on without";
        switch (await Ui.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                await TurnOnAsync();
                return true;
            case ContentDialogResult.Secondary when Sync.Locked == seal:
                Sync.AcceptReadable(seal);
                await AppServices.Sync.SyncNowAsync();
                return true;
            default:
                return false;
        }
    }

    /// <returns>Null when it is no longer the one that was asked about.</returns>
    internal static async Task<bool?> TryAsync(SyncSeal seal, string passphrase)
    {
        if (await Task.Run(() => SyncEncryption.Open(seal, passphrase)) is not { } key)
            return false;
        if (Sync.Locked != seal)
            return null;
        Sync.Unlock(seal, key);
        return true;
    }

    /// <param name="title">And the text, where the question is about more than the folder.</param>
    /// <returns>Whether the passphrase was right and the folder is written again.</returns>
    public static async Task<bool> TurnOffAsync(string title = "Stop encrypting the sync folder?",
        string text = "The files are written again so that anybody who can open the sync folder can read them. Your other PCs go along without being asked.")
    {
        using var held = AppLock.Hold();
        if (Sync.InUse is not { } seal)
            return false;
        var folder = Sync.Path;
        var box = Passphrase("Passphrase");
        var problem = Ui.Text("", "BadTextStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        var dialog = Ui.Dialog(title, new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Text(text),
                Ui.Labelled("Enter the passphrase to confirm", box), problem,
                Ui.Text(Forgotten, "MutedCaptionStyle"),
            },
        }, "Turn off");
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.IsPrimaryButtonEnabled = false;
        box.PasswordChanged += (_, _) => DataEncryptionDialogs.Typed(dialog, box, problem);
        Confirm(dialog, p => SyncEncryption.Open(seal, p) is not null, box, problem, "That isn't the passphrase.");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return false;
        // Encrypted anew while the question was open: that passphrase wasn't asked for.
        if (Sync.Path != folder || Sync.InUse != seal)
        {
            await AnotherPcAsync();
            return false;
        }
        try
        {
            await AppServices.Sync.SyncNowAsync();
            if (Sync.Path != folder)
                return false;
            // Asked again once it is this one's turn: a sync or a change of the passphrase can have ended in between.
            if (!await AppServices.Sync.AloneAsync(() => Sync.Path == folder && Sync.InUse == seal ? Sync.PrepareStopping() : null))
            {
                await AnotherPcAsync();
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Ui.MessageAsync("Still encrypted", "Offworld Budget can't write to the sync folder right now. Nothing has changed. Try again later.");
            return false;
        }
        await AppServices.Sync.SyncNowAsync();
        return true;
    }

    private static async Task<bool> EncryptAnywayAsync() =>
        await Ui.ShowAsync(Ui.Dialog("Another PC may have encrypted the folder", Ui.Text("A file from another PC is there only in part. It is best to wait until your cloud service has caught up. If it never comes, encrypt the folder here. The other PC then asks for this passphrase."),
            "Encrypt anyway", "Wait")) == ContentDialogResult.Primary;

    private static Task AnotherPcAsync() =>
        Ui.MessageAsync("Nothing has changed", "Another of your PCs has just encrypted the folder or changed the passphrase, or something from it is still on its way. Try again in a few minutes, and enter that passphrase if you are asked.");

    internal static PasswordBox Passphrase(string name)
    {
        var box = new PasswordBox { PasswordRevealMode = PasswordRevealMode.Peek, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(box, name);
        return box;
    }
}
