using System.Data.Common;
using System.Security.Cryptography;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>
/// The questions about encryption. There is one passphrase and one switch for the data on this PC and the sync folder: turning it on encrypts both, and
/// whichever passphrase is entered for the folder opens the data too from then on (<see cref="FollowAsync"/>). The two can still differ,
/// as another PC has a say about the folder, and <see cref="Status"/> tells so.
/// </summary>
internal static class DataEncryptionDialogs
{
    private static DataFile File => AppServices.DataFile;
    private static SyncFolder Sync => AppServices.Workspace.Sync;

    private static SyncSeal? Seal => Sync.Locked is null ? Sync.InUse : null;

    /// <summary>The passphrase is the sync folder's, so it is changed there.</summary>
    public static bool IsSyncs => Seal is { } seal && File.Note?.SyncKey == seal.Key;

    /// <summary>It was changed while another folder or none was in use, or the change couldn't be written.</summary>
    public static bool IsAnother => File.IsEncrypted && Seal is not null && !IsSyncs;

    public static string Status() => !File.IsEncrypted
        ? Seal is null ? "Off. Your Windows account protects the data, but a copy of the app's folder can be read." : "On for the sync folder only. The data on this PC isn't encrypted yet."
        : (Seal is not null ? "On, for the data on this PC and the sync folder." : Sync.Path is null || Sync.Locked is not null ? "On." : "On for the data on this PC. The sync folder isn't encrypted.")
            + (IsAnother ? " This PC still has a passphrase of its own, and not that of the sync folder." : "")
            + (File.HasReadableCopy ? " The readable data from before is still there, as another program has it open. The app removes it at the next start." : "");

    /// <summary>What opens the data, as the user chooses it. The strictest that works on this PC comes first.</summary>
    internal sealed partial class WayChoice : StackPanel
    {
        private readonly RadioButton _hello = Option("Windows Hello", "Your face, fingerprint or PIN every time. The passphrase works too."),
            _passphrase = Option("Passphrase", "You type it every time."),
            _windows = Option("Windows sign-in, without asking again", "Your data stays encrypted, so copied files can't be read. But anyone who uses this PC while you're signed in to Windows can open the app.");

        public WayChoice(bool hasHello)
        {
            Spacing = 4;
            Children.Add(Ui.Text("How to unlock the app on this PC", "BodyStrongTextBlockStyle"));
            foreach (var option in new[] { _hello, _passphrase, _windows })
                Children.Add(option);
            _hello.IsEnabled = hasHello;
            if (!hasHello)
                ((StackPanel)_hello.Content).Children[1] = Ui.Text("It isn't set up on this PC. You can do that in the settings of Windows, under Accounts.", "MutedCaptionStyle");
            (hasHello ? _hello : _passphrase).IsChecked = true;
        }

        public Unlocking Way => _hello.IsChecked == true ? Unlocking.Hello : _windows.IsChecked == true ? Unlocking.Windows : Unlocking.Passphrase;

        private static RadioButton Option(string name, string about)
        {
            var option = new RadioButton { GroupName = "way", Content = new StackPanel { Children = { Ui.Text(name), Ui.Text(about, "MutedCaptionStyle") } } };
            AutomationProperties.SetName(option, $"{name}. {about}");
            return option;
        }
    }

    /// <summary>Encrypts the data on this PC, and the sync folder if there is one.</summary>
    /// <returns>Whether the data on this PC is encrypted now.</returns>
    public static async Task<bool> TurnOnAsync()
    {
        using var held = AppLock.Hold();
        // Where the folder may be readable again, encrypting it anew is one of the answers.
        if (Sync.Locked is { Key: not null } or { NeedsNewerApp: true })
        {
            await Ui.MessageAsync("Answer about the sync folder first", "The data gets the same passphrase as the sync folder, and that one is waiting for you under Settings › Sync.");
            return false;
        }
        var seal = Seal;
        var hasFolder = Sync.Path is not null && seal is null;
        var way = new WayChoice(await WindowsHello.IsSetUpAsync());
        var (first, second) = (EncryptionDialogs.Passphrase("Passphrase"), EncryptionDialogs.Passphrase("Passphrase again"));
        var problem = Problem();
        var content = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Text(seal is not null ? "The sync folder is encrypted already. After this the data on this PC is too, with the same passphrase. Enter that one."
                    : hasFolder ? "The data on this PC and the files in the sync folder can then only be read with your passphrase."
                    : "The data on this PC can then only be read with your passphrase, also in a copy or a backup of it. If you turn on sync later, the same passphrase is for the sync folder."),
                Ui.Labelled("Passphrase", first),
            },
        };
        if (seal is null)
            content.Children.Add(Ui.Labelled("Passphrase again", second));
        content.Children.Add(problem);
        content.Children.Add(way);
        content.Children.Add(Ui.Text("Write the passphrase down. Nobody can reset it, and without it the data on this PC is lost once nothing else opens it, such as after Windows was installed anew. Excel files you export stay readable.", "MutedCaptionStyle"));
        if (hasFolder)
            content.Children.Add(Ui.Text("Update the app on all your PCs first, as an older version goes on writing files that anybody can read. Each of them asks for the passphrase once.", "MutedCaptionStyle"));
        var dialog = Ui.Dialog("Encrypt your data", new ScrollViewer { Content = content }, "Encrypt");
        void Check()
        {
            var isShort = first.Password.Length < SyncEncryption.ShortestPassphrase;
            dialog.IsPrimaryButtonEnabled = seal is not null ? first.Password != "" : !isShort && first.Password == second.Password;
            Tell(problem, seal is not null || first.Password == "" ? "" : isShort ? $"Use at least {SyncEncryption.ShortestPassphrase} characters. A few words are easy to remember."
                : second.Password != "" && first.Password != second.Password ? "The two aren't the same." : "");
        }
        first.PasswordChanged += (_, _) => Check();
        second.PasswordChanged += (_, _) => Check();
        Check();
        if (seal is not null)
            EncryptionDialogs.Confirm(dialog, p => SyncEncryption.Open(seal, p) is not null, first, problem, "That isn't the passphrase of the sync folder.");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || !await EncryptAsync(first.Password, way.Way, seal?.Key))
            return false;
        // The data first: whatever comes in between, this PC is what the user asked about.
        if (hasFolder && Sync.Path is not null)
            await EncryptionDialogs.EncryptAsync(first.Password);
        return true;
    }

    internal static async Task<bool> EncryptAsync(string passphrase, Unlocking way, string? syncKey = null)
    {
        using var held = AppLock.Hold();
        var made = await Task.Run(() => DataFile.Create(passphrase));
        var (hello, problem) = way == Unlocking.Hello ? await WindowsHello.SetUpAsync(made) : default;
        if (!File.IsEncrypted)
            await DoAsync(() => File.Encrypt(made, way == Unlocking.Hello && hello is null ? Unlocking.Passphrase : way, syncKey, hello));
        if (File.IsEncrypted && way == Unlocking.Hello && hello is null)
            await Ui.MessageAsync("Encrypted, without Windows Hello", $"{problem ?? "Windows Hello was cancelled."} The app asks for the passphrase instead. You can choose Windows Hello again in Settings.");
        return File.IsEncrypted;
    }

    /// <summary>The sync folder too, where only the data on this PC is encrypted. It gets the same passphrase.</summary>
    public static async Task EncryptFolderAsync()
    {
        if (await ConfirmAsync("Encrypt the sync folder too?", "The files in the sync folder can then only be read with your passphrase. Update the app on all your PCs first. Each of them asks for the passphrase once.", "Encrypt") is { } passphrase)
            await EncryptionDialogs.EncryptAsync(passphrase);
    }

    /// <summary>For the data on this PC, and the sync folder with it.</summary>
    public static async Task TurnOffAsync()
    {
        using var held = AppLock.Hold();
        if (!File.IsEncrypted)
        {
            await EncryptionDialogs.TurnOffAsync();
            return;
        }
        const string title = "Turn off encryption?", text = "The data is written again so that a copy of the app's folder can be read.";
        // The folder's passphrase is the data's too. While it waits for an answer it stays as it is.
        if (IsSyncs)
        {
            if (!await EncryptionDialogs.TurnOffAsync(title, text + " So are the files in the sync folder, for anybody who can open it. Your other PCs go along without being asked."))
                return;
        }
        // While Windows opens it for whoever is at the PC, the passphrase wouldn't keep anybody from the data. Somebody who forgot it can go on this way.
        else if (!File.AsksAtStart)
        {
            var dialog = Ui.Dialog(title, Ui.Text(text), "Turn off");
            dialog.DefaultButton = ContentDialogButton.Close;
            if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
                return;
        }
        else if (await ConfirmAsync(title, text, "Turn off") is null)
        {
            return;
        }
        if (!File.IsEncrypted)
            return;
        await DoAsync(File.Decrypt);
        if (!File.IsEncrypted)
            await WindowsHello.RemoveAsync();
    }

    /// <summary>What opens the app from now on. The passphrase is asked for, so that nobody locks themselves out with one they don't know, and nobody
    /// who finds the app open makes it easier to open.</summary>
    public static async Task SetWayAsync(Unlocking way)
    {
        using var held = AppLock.Hold();
        var (title, text, action) = way switch
        {
            Unlocking.Hello => ("Unlock with Windows Hello?", "The app asks for your face, fingerprint or PIN every time. The passphrase works too, and is the only way in if Windows Hello is set up anew.", "Use Windows Hello"),
            Unlocking.Passphrase => ("Unlock with the passphrase?", "The app asks for it every time. If you forget it, the data on this PC is lost.", "Use the passphrase"),
            _ => ("Open with your Windows sign-in?", "Windows keeps the key for your account. Your data stays encrypted, so copied files can't be read. But anyone who uses this PC while you're signed in to Windows can open the app, and it doesn't lock by itself.", "Use Windows sign-in"),
        };
        if (await ConfirmAsync(title, text, action) is null)
            return;
        HelloNote? hello = null;
        if (way == Unlocking.Hello)
        {
            (hello, var problem) = await WindowsHello.SetUpAsync(File.Opened);
            if (hello is null)
            {
                if (problem is not null)
                    await Ui.MessageAsync("Nothing has changed", problem);
                return;
            }
        }
        await DoAsync(() => File.SetWay(way, hello));
        if (File.Way != Unlocking.Hello)
            await WindowsHello.RemoveAsync();
    }

    public static async Task ChangeAsync()
    {
        using var held = AppLock.Hold();
        if (File.Note is not { } note)
            return;
        if (IsSyncs)
        {
            await EncryptionDialogs.ChangeAsync();
            return;
        }
        if (IsAnother)
        {
            await UseSyncsAsync(Seal!);
            return;
        }
        var (current, first, second) = (EncryptionDialogs.Passphrase("Current passphrase"), EncryptionDialogs.Passphrase("New passphrase"), EncryptionDialogs.Passphrase("New passphrase again"));
        var problem = Problem();
        var dialog = Ui.Dialog("Change the passphrase", new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Labelled("Current passphrase", current), Ui.Labelled("New passphrase", first), Ui.Labelled("New passphrase again", second), problem,
                Ui.Text(Forgotten, "MutedCaptionStyle"),
                Ui.Text("Write the new one down. Nobody can reset it. A backup of the app's folder from before still opens with the old one.", "MutedCaptionStyle"),
            },
        }, "Change");
        void Check()
        {
            var isShort = first.Password.Length < SyncEncryption.ShortestPassphrase;
            dialog.IsPrimaryButtonEnabled = !isShort && first.Password == second.Password && current.Password != "";
            Tell(problem, first.Password == "" ? "" : isShort ? $"Use at least {SyncEncryption.ShortestPassphrase} characters. A few words are easy to remember."
                : second.Password != "" && first.Password != second.Password ? "The two aren't the same." : "");
        }
        foreach (var box in new[] { current, first, second })
            box.PasswordChanged += (_, _) => Check();
        Check();
        EncryptionDialogs.Confirm(dialog, p => DataFile.Try(note, p) is not null, current, problem, "That isn't the current passphrase.", first, second);
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            await FollowAsync(first.Password, null);
    }

    private static async Task UseSyncsAsync(SyncSeal seal)
    {
        var box = EncryptionDialogs.Passphrase("Passphrase of the sync folder");
        var problem = Problem();
        var dialog = Ui.Dialog("Use the sync folder's passphrase?", new StackPanel
        {
            Spacing = 12, Width = 420,
            Children = { Ui.Text("The data on this PC still opens with another passphrase. After this, one passphrase opens both."), Ui.Labelled("Passphrase of the sync folder", box), problem },
        }, "Use it");
        dialog.IsPrimaryButtonEnabled = false;
        box.PasswordChanged += (_, _) => Typed(dialog, box, problem);
        EncryptionDialogs.Confirm(dialog, p => SyncEncryption.Open(seal, p) is not null, box, problem, "That isn't the passphrase of the sync folder.");
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            await FollowAsync(box.Password, seal.Key);
    }

    /// <summary>The passphrase was chosen or entered for the sync folder: it opens the data on this PC too, if that is encrypted.
    /// Not while a dialog is open, as it can have something to say.</summary>
    /// <param name="syncKey">The folder's key, or null when it was chosen for the data alone.</param>
    internal static async Task FollowAsync(string passphrase, string? syncKey)
    {
        using var held = AppLock.Hold();
        if (!File.IsEncrypted)
            return;
        var note = await Task.Run(() => File.WithPassphrase(passphrase));
        await DoAsync(() => File.Use(note, syncKey), "The data on this PC still has its old passphrase");
    }

    private static string Forgotten => File.AsksAtStart
        ? "Don't know it any more? Don't close the app yet, and turn off locking in Settings. Choose another, empty sync folder under Settings › Sync first: everything on this PC goes there, and you can start over from it."
        : IsSyncs ? EncryptionDialogs.Forgotten
        : "Don't know it any more? Turn the encryption off, which works without it, and on again with another one.";

    /// <returns>The passphrase, or null when it wasn't confirmed.</returns>
    private static async Task<string?> ConfirmAsync(string title, string text, string action)
    {
        if (File.Note is not { } note)
            return null;
        var box = EncryptionDialogs.Passphrase("Passphrase");
        var problem = Problem();
        var dialog = Ui.Dialog(title, new StackPanel
        {
            Spacing = 12, Width = 420,
            Children = { Ui.Text(text), Ui.Labelled("Enter the passphrase to confirm", box), problem, Ui.Text(Forgotten, "MutedCaptionStyle") },
        }, action);
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.IsPrimaryButtonEnabled = false;
        box.PasswordChanged += (_, _) => Typed(dialog, box, problem);
        EncryptionDialogs.Confirm(dialog, p => DataFile.Try(note, p) is not null, box, problem, "That isn't the passphrase.");
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary ? box.Password : null;
    }

    internal static TextBlock Problem()
    {
        var problem = Ui.Text("", "BadTextStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        problem.Visibility = Visibility.Collapsed;
        return problem;
    }

    // Something else is in the box than what was wrong.
    internal static void Typed(ContentDialog dialog, PasswordBox box, TextBlock problem)
    {
        dialog.IsPrimaryButtonEnabled = box.Password != "";
        Tell(problem, "");
    }

    // Takes no room while there is nothing to say.
    internal static void Tell(TextBlock problem, string text)
    {
        problem.Visibility = Ui.Show(text != "");
        SharingDialogs.Say(problem, text);
    }

    private static async Task DoAsync(Action change, string failed = "Nothing has changed")
    {
        string? why = null;
        try
        {
            change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException)
        {
            why = "The app couldn't write to its folder. Check that the disk has room, and try again.";
        }
        catch (CryptographicException)
        {
            why = "Windows couldn't keep the key on this PC.";
        }
        if (why is not null)
            await Ui.MessageAsync(failed, why);
    }
}
