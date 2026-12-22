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
/// The questions about encrypting the data on this PC. There is one passphrase for it and the sync folder: whichever is entered for the
/// folder opens the data too from then on (<see cref="FollowAsync"/>).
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

    public static string Status() => !File.IsEncrypted ? "Off. Your Windows account protects the data, but a copy of the app's folder can be read."
        : (File.AsksAtStart ? "On. The app asks for the passphrase at every start." : "On. Windows keeps the key, so the app opens without asking. A copy of the data can't be read elsewhere.")
            + (IsSyncs ? " The passphrase is that of the sync folder." : IsAnother ? " It still has a passphrase of its own, and not that of the sync folder." : "")
            + (File.HasReadableCopy ? " The readable data from before is still there, as another program has it open. The app removes it at the next start." : "");

    public static async Task TurnOnAsync()
    {
        if (Sync.Locked is not null)
        {
            await Ui.MessageAsync("Answer about the sync folder first", "The data gets the same passphrase as the sync folder, and that one is waiting for you under Settings › Sync.");
            return;
        }
        var seal = Sync.InUse;
        var (first, second) = (EncryptionDialogs.Passphrase("Passphrase"), EncryptionDialogs.Passphrase("Passphrase again"));
        var asks = new CheckBox { Content = "Ask for the passphrase every time the app starts" };
        var problem = Problem();
        var content = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Text("Somebody who copies the app's folder, or a backup of it, can then not read your transactions without the passphrase."),
                Ui.Text(seal is null ? "If you encrypt the sync folder later, both have the same passphrase." : "It has the same passphrase as the sync folder. Enter that one."),
                Ui.Labelled("Passphrase", first),
            },
        };
        if (seal is null)
            content.Children.Add(Ui.Labelled("Passphrase again", second));
        content.Children.Add(problem);
        content.Children.Add(asks);
        content.Children.Add(Ui.Text("Without this, Windows keeps the key for your account, and whoever uses this PC while you are signed in can open the app.", "MutedCaptionStyle"));
        content.Children.Add(Ui.Text("Write the passphrase down. Nobody can reset it. Without it the data on this PC is lost if the app asks for it, or once Windows is installed anew. Excel files you export stay readable.", "MutedCaptionStyle"));
        var dialog = Ui.Dialog("Encrypt the data on this PC", new ScrollViewer { Content = content }, "Encrypt");
        void Check()
        {
            var isShort = first.Password.Length < SyncEncryption.ShortestPassphrase;
            dialog.IsPrimaryButtonEnabled = seal is not null ? first.Password != "" : !isShort && first.Password == second.Password;
            SharingDialogs.Say(problem, seal is not null || first.Password == "" ? "" : isShort ? $"Use at least {SyncEncryption.ShortestPassphrase} characters. A few words are easy to remember."
                : second.Password != "" && first.Password != second.Password ? "The two aren't the same." : "");
        }
        first.PasswordChanged += (_, _) => Check();
        second.PasswordChanged += (_, _) => Check();
        Check();
        if (seal is not null)
            EncryptionDialogs.Confirm(dialog, p => SyncEncryption.Open(seal, p) is not null, first, problem, "That isn't the passphrase of the sync folder.");
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            await EncryptAsync(first.Password, asks.IsChecked == true, seal?.Key);
    }

    internal static async Task EncryptAsync(string passphrase, bool asks, string? syncKey = null)
    {
        var made = await Task.Run(() => DataFile.Create(passphrase));
        if (!File.IsEncrypted)
            await DoAsync(() => File.Encrypt(made, asks, syncKey));
    }

    public static async Task TurnOffAsync()
    {
        const string title = "Stop encrypting the data on this PC?", text = "The data is written again so that a copy of the app's folder can be read.";
        // While Windows opens it for whoever is at the PC, the passphrase wouldn't keep anybody from the data. Somebody who forgot it can go on this way.
        if (!File.AsksAtStart)
        {
            var dialog = Ui.Dialog(title, Ui.Text(text), "Stop encrypting");
            dialog.DefaultButton = ContentDialogButton.Close;
            if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
                return;
        }
        else if (!await ConfirmAsync(title, text, "Stop encrypting"))
        {
            return;
        }
        if (File.IsEncrypted)
            await DoAsync(File.Decrypt);
    }

    /// <summary>Whether the app asks at every start. The passphrase is asked for, so that nobody locks themselves out with one they don't know.</summary>
    public static async Task SetAsksAsync(bool asks)
    {
        if (await ConfirmAsync(asks ? "Ask for the passphrase at every start?" : "Open without the passphrase?",
            asks ? "Windows doesn't keep the key any more. If you forget the passphrase, the data on this PC is lost." : "Windows keeps the key for your account. Whoever uses this PC while you are signed in can open the app.", asks ? "Ask at every start" : "Don't ask"))
            await DoAsync(() => File.SetAsks(asks));
    }

    public static async Task ChangeAsync()
    {
        if (File.Note is not { } note)
            return;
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
            SharingDialogs.Say(problem, first.Password == "" ? "" : isShort ? $"Use at least {SyncEncryption.ShortestPassphrase} characters. A few words are easy to remember."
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
        box.PasswordChanged += (_, _) => (dialog.IsPrimaryButtonEnabled, problem.Text) = (box.Password != "", "");
        EncryptionDialogs.Confirm(dialog, p => SyncEncryption.Open(seal, p) is not null, box, problem, "That isn't the passphrase of the sync folder.");
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            await FollowAsync(box.Password, seal.Key);
    }

    /// <summary>The passphrase was chosen or entered for the sync folder: it opens the data on this PC too, if that is encrypted.
    /// Not while a dialog is open, as it can have something to say.</summary>
    /// <param name="syncKey">The folder's key, or null when it was chosen for the data alone.</param>
    internal static async Task FollowAsync(string passphrase, string? syncKey)
    {
        if (!File.IsEncrypted)
            return;
        var note = await Task.Run(() => File.WithPassphrase(passphrase));
        await DoAsync(() => File.Use(note, syncKey), "The data on this PC still has its old passphrase");
    }

    private static string Forgotten => File.AsksAtStart
        ? "Don't know it any more? Don't close the app yet. Choose another, empty sync folder under Settings › Sync first: everything on this PC goes there, and you can start over from it."
        : "Don't know it any more? Turn the encryption off, which works without it, and on again with another one.";

    private static async Task<bool> ConfirmAsync(string title, string text, string action)
    {
        if (File.Note is not { } note)
            return false;
        var box = EncryptionDialogs.Passphrase("Passphrase");
        var problem = Problem();
        var dialog = Ui.Dialog(title, new StackPanel
        {
            Spacing = 12, Width = 420,
            Children = { Ui.Text(text), Ui.Labelled("Enter the passphrase to confirm", box), problem, Ui.Text(Forgotten, "MutedCaptionStyle") },
        }, action);
        dialog.DefaultButton = ContentDialogButton.Close;
        dialog.IsPrimaryButtonEnabled = false;
        box.PasswordChanged += (_, _) => (dialog.IsPrimaryButtonEnabled, problem.Text) = (box.Password != "", "");
        EncryptionDialogs.Confirm(dialog, p => DataFile.Try(note, p) is not null, box, problem, "That isn't the passphrase.");
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private static TextBlock Problem()
    {
        var problem = Ui.Text("", "BadTextStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        return problem;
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
