using System.Globalization;
using System.Security.Cryptography;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <summary>What the setup asks, with what is known already.</summary>
/// <param name="IsDone">Finished on this device, or there are payments, which only come in after it.</param>
/// <param name="IsAnswered">Another device answered it, and its data is here.</param>
/// <param name="Shares">Null until somebody has said.</param>
/// <param name="Mine">The user's share now, such as "3/5".</param>
/// <param name="Goal">Percent of income. Null for none, or for an amount.</param>
public sealed record SetupAnswer(bool IsDone, bool IsAnswered, IReadOnlyList<string> Names, bool? Shares, string Partner, string? Mine, IReadOnlyList<UsuallyShared> Categories, int? Goal, DataState Data)
{
    /// <summary>Another number each time all the data was replaced, by a reset or a snapshot. Every question is sent with the one that Swift knows.</summary>
    public int Generation { get; init; }

    /// <summary>How it was replaced last: null, "here", "reset" or "restored", the last two on another device.</summary>
    public string? Replaced { get; init; }
}

/// <param name="Made">Seconds since 1970.</param>
/// <param name="Why">"you", "import", "reset", "restore", "resetElsewhere" or "restoreElsewhere": the app made the others just before that.</param>
/// <param name="From">The day of the earliest transaction in it, or null.</param>
/// <param name="File">What it is called in the sync folder when another device took it, or null.</param>
/// <param name="IsThere">Whether it can be gone back to already.</param>
public sealed record KeptSnapshot(string Id, long Made, string Why, int Transactions, string? From, string? To, string? File, bool IsThere);

/// <param name="Imports">How many of those before an import are kept.</param>
/// <param name="IsToKeep">Whether there is anything now that going back would keep.</param>
/// <param name="HasKept">Whether what was replaced the last time was kept.</param>
public sealed record SnapshotsAnswer(IReadOnlyList<KeptSnapshot> Snapshots, int Days, int Imports, bool IsToKeep, bool HasKept);

public sealed record UsuallyShared(string Id, string Name, string Icon, bool IsShared);

/// <summary>Where the data is and what protects it.</summary>
/// <param name="Folder">The shared folder, or null while the data is on this device only.</param>
/// <param name="Way">What opens it: null while it isn't encrypted, "passphrase", "face", or "device" where the device does so unasked.</param>
/// <param name="Needs">What the folder waits for: null, "passphrase", "encrypt" (whether to encrypt it), "readable" (whether it may be readable again), "newer" (a newer app) or "emptied" (whether to put the data there again).</param>
/// <param name="Waiting">Why changes aren't getting across.</param>
public sealed record DataState(string? Folder, bool IsEncrypted, string? Way, bool IsFolderEncrypted, string? Needs, string? Waiting);

public sealed record SharingWish(bool Shares, string? Partner, string? Mine, IReadOnlyList<string> Categories);

/// <param name="Folder">Null for this device only.</param>
/// <param name="Passphrase">Null for none, which a folder that is encrypted refuses.</param>
/// <param name="Secret">What the device hands out only after it has recognised the user. With it, that opens the data.</param>
/// <param name="IsKnown">The user comes with data of another device, so a folder without any isn't the right one.</param>
public sealed record DataWish(string? Folder, string? Passphrase, string? Secret, bool IsKnown);

/// <summary>
/// The setup, and the place of the data. The order is the one that Windows has: what the folder holds comes first, so that nothing is written over it, and the
/// data on the device gets the folder's passphrase.
/// </summary>
public static class SetupPage
{
    private const string Done = "setupDone";

    // As on Windows, until the user has said otherwise.
    private static readonly string[] LikelyShared = [.. new[] { "Groceries", "Home loan & rent", "Utilities", "Home", "Kids", "Eating out", "Transport", "Travel", "Subscriptions" }.Select(c => CategoryTree.SeedId("Spending", c))];

    public static SetupAnswer Answer(DataFile file, Workspace data)
    {
        var (sharing, hasSaid) = (data.Sharing, data.HasSaidSharesCosts);
        return new(data.GetLocal(Done) is not null || data.Rows.Count > 0, data.Sync.Path is not null && data.HasBaseCurrency, data.OwnNames, hasSaid ? data.SharesCosts : null, sharing.Partner,
            sharing.Usual is { } usual ? $"{usual.Now.Mine}" : null,
            [.. data.Tree.Children(CategoryTree.Spending).Select(c => new UsuallyShared(c.Id, c.Name, TransactionsPage.IconName(CategoryIcons.Of(data.Tree, c.Id)), hasSaid ? data.Tree.DefaultTag(c.Id) == Tags.Shared : LikelyShared.Contains(c.Id)))],
            data.InvestingGoal?.Percent, State(file, data));
    }

    public static void SaveNames(Workspace data, IReadOnlyList<string> names) => data.OwnNames = [.. names.Select(n => n.Trim()).Where(n => n != "")];

    public static void SaveSharing(Workspace data, SharingWish wish)
    {
        if (!wish.Shares)
        {
            data.SharesCosts = false;
            return;
        }
        if (wish.Mine is not { } typed || !Ratio.TryParse(typed, out var mine))
            throw new RefusedException("Choose your share, such as 3/5.");
        var categories = data.Tree.Children(CategoryTree.Spending).ToList();
        // A category that was answered as it is now stays untouched, as its subcategories can differ.
        var isNew = !data.HasSaidSharesCosts || !data.SharesCosts;
        var tags = categories.Select(c => (c.Id, Tag: wish.Categories.Contains(c.Id) ? Tags.Shared : Tags.Private)).Where(t => isNew || data.Tree.DefaultTag(t.Id) != t.Tag).ToList();
        data.StartSharing(wish.Partner ?? "", mine);
        if (tags.Count > 0)
            data.SetUsualTags(tags);
    }

    public static void SaveGoal(Workspace data, int? percent) => data.InvestingGoal = percent is { } of ? InvestingGoal.OfIncome(of) : null;

    /// <summary>The setup isn't something to undo step by step.</summary>
    public static void Finish(Workspace data)
    {
        data.SetLocal(Done, "yes");
        data.ForgetChanges();
    }

    // ------------------------------------------------------------------ the data

    public static DataState State(DataFile file, Workspace data)
    {
        var sync = data.Sync;
        var needs = sync.Locked switch
        {
            { NeedsNewerApp: true } => "newer", { Key: null } => "readable", not null => "passphrase", _ => sync.IsHeld ? "encrypt" : sync.IsEmptied ? "emptied" : null,
        };
        return new(sync.Path, file.IsEncrypted, !file.IsEncrypted ? null : WayName(file.Way), sync.IsEncrypted, needs,
            needs == "emptied" ? "Your files aren’t in the sync folder any more. Settings asks whether to put your data there again." : data.GetLocal(WaitingFor)?.Replace("another PC", "another device").Replace("this PC", "this device"));
    }

    internal const string WaitingFor = "syncWaiting";

    internal static string WayName(Unlocking way) => way switch { Unlocking.Hello => "face", Unlocking.Windows => "device", _ => "passphrase" };

    /// <summary>Puts the data where the user wants it. It takes as long as the folder's files need, and either all of it is done or the user is told what is missing.</summary>
    public static void Place(DataFile file, Workspace data, DataWish wish)
    {
        var sync = data.Sync;
        if (wish.Folder is not { } folder)
        {
            if (sync.Path is not null)
                sync.Disconnect();
            if (wish.Passphrase is { } own && !file.IsEncrypted)
                Encrypt(file, Long(own), wish.Secret, null);
            return;
        }
        try
        {
            if (wish.IsKnown && SyncFolder.Look(folder, sync.OwnName) is not { HasData: true })
                throw new RefusedException("There is no data of Offworld Budget in this folder yet. Your cloud service may still be bringing it.");
            if (sync.Path != folder)
                sync.Connect(folder, asks: true);
            Sync(data);
            // The name of the note about the encryption can be there before the note itself. Choosing a new passphrase then would lock out the other device.
            if (sync.IsKeyMissing || (sync is { Locked: null, IsEncrypted: false } && SyncFolder.Look(folder, sync.OwnName) is { IsEncrypted: true }))
                throw new RefusedException("This folder is encrypted, but its files aren’t all here yet. Wait for your cloud service, then try again.");
            switch (sync.Locked)
            {
                case { NeedsNewerApp: true }:
                    throw new RefusedException("A newer version of Offworld Budget encrypted this folder. Update the app first.");
                case { Key: null }:
                    throw new RefusedException("This folder was encrypted and says that it isn’t any more. Choose another folder, or look at it on the device that you use it with.");
                case { } seal:
                    Unlock(file, data, seal, wish.Passphrase ?? throw new RefusedException("This folder is encrypted. Enter its passphrase."), wish.Secret);
                    break;
                case null when wish.Passphrase is { } chosen && sync.InUse is { } inUse:
                    if (SyncEncryption.Open(inUse, chosen) is null)
                        throw new RefusedException("That isn’t the passphrase.");
                    Follow(file, chosen, wish.Secret, inUse.Key);
                    break;
                case null when wish.Passphrase is { } chosen:
                    var (made, key) = SyncEncryption.Create(Long(chosen), sync.NextNumber());
                    if (!sync.Encrypt(made, key))
                        throw new RefusedException("Another device has just changed this folder. Try again.");
                    Follow(file, chosen, wish.Secret, made.Key);
                    break;
                case null when sync.InUse is null:
                    sync.SendReadable();
                    break;
            }
            Sync(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RefusedException("Offworld Budget can’t use this folder. Choose another one.");
        }
    }

    private static void Unlock(DataFile file, Workspace data, SyncSeal seal, string passphrase, string? secret)
    {
        data.Sync.Unlock(seal, SyncEncryption.Open(seal, passphrase) ?? throw new RefusedException("That isn’t the passphrase."));
        Follow(file, passphrase, secret, seal.Key);
    }

    /// <summary>The passphrase of a folder that another device encrypted, or encrypted anew.</summary>
    public static void UnlockFolder(DataFile file, Workspace data, string passphrase)
    {
        if (data.Sync.Locked is not { Key: not null, NeedsNewerApp: false } seal)
            throw new RefusedException("The folder doesn’t ask for a passphrase any more.");
        Unlock(file, data, seal, passphrase, null);
    }

    // ------------------------------------------------------------------ later, in Settings

    /// <summary>Puts the data into a folder, or takes it out of the one it is in, whose files stay. What is encrypted on the device goes nowhere readable.</summary>
    /// <param name="passphrase">That of the folder where it is encrypted, and otherwise that of the data.</param>
    public static void Move(DataFile file, Workspace data, string? folder, string? passphrase)
    {
        if (folder is null)
        {
            data.Sync.Disconnect();
            return;
        }
        if (file.IsEncrypted && SyncFolder.Look(folder, data.Sync.OwnName) is not { IsEncrypted: true })
            Check(file, passphrase ?? throw new RefusedException("Enter your passphrase, so that the folder is encrypted too."));
        // Chosen once more while it waits for something, as it says then: that forgets the signs it waits by.
        if (data.Sync.Path == folder && data.GetLocal(WaitingFor) is not null)
            data.Sync.Connect(folder, asks: true);
        Place(file, data, new(folder, passphrase, null, false));
    }

    /// <summary>For the data on the device and the folder with it. Where the folder is encrypted already, its passphrase is the one.</summary>
    public static void TurnOn(DataFile file, Workspace data, string passphrase, string? secret)
    {
        var sync = data.Sync;
        if (sync.Locked is { NeedsNewerApp: true } or { Key: not null })
            throw new RefusedException("The folder waits for its passphrase. Enter that first.");
        // Where the data is encrypted already, only the folder is left.
        if (file.IsEncrypted)
            Check(file, passphrase);
        if (sync.InUse is { } inUse && SyncEncryption.Open(inUse, passphrase) is null)
            throw new RefusedException("That isn’t the passphrase of the folder.");
        if (sync.InUse is null)
            Long(passphrase);
        // The data first: whatever comes in between, this device is what the user asked about.
        if (!file.IsEncrypted)
            Encrypt(file, passphrase, secret, sync.InUse?.Key);
        if (sync.Path is not null && sync.InUse is null)
            Seal(file, data, passphrase);
    }

    /// <summary>For both, where the folder has the same passphrase. Otherwise only for the data on the device.</summary>
    public static void TurnOff(DataFile file, Workspace data, string passphrase)
    {
        var sync = data.Sync;
        var seal = sync.Locked is null ? sync.InUse : null;
        if (file.IsEncrypted)
            Check(file, passphrase);
        else if (seal is null || SyncEncryption.Open(seal, passphrase) is null)
            throw new RefusedException("That isn’t the passphrase.");
        if (seal is not null && (!file.IsEncrypted || file.Note?.SyncKey == seal.Key))
        {
            InFolder(() =>
            {
                Sync(data);
                if (sync.Locked is not null || sync.InUse != seal || !sync.StopEncrypting())
                    throw new RefusedException(Another);
                Sync(data);
            });
        }
        if (file.IsEncrypted)
            file.Decrypt();
    }

    /// <summary>One passphrase opens the data and the folder, so it is changed for both. The files in the folder are written anew.</summary>
    public static void ChangePassphrase(DataFile file, Workspace data, string now, string next)
    {
        var sync = data.Sync;
        if (sync.Locked is not null)
            throw new RefusedException("The folder waits for your answer first.");
        // Another device can have changed the folder's, which then opens this one as well.
        if (sync.InUse is { } seal ? SyncEncryption.Open(seal, now) is null : DataFile.Try(file.Note!, now) is null)
            throw new RefusedException("That isn’t the passphrase you have now.");
        Long(next);
        if (sync.InUse is null)
            Follow(file, next, null, null);
        else
            Seal(file, data, next);
    }

    /// <summary>The user knows that the folder is readable, and goes on so.</summary>
    public static void GoOnReadable(DataFile file, Workspace data)
    {
        if (data.Sync.Locked is { Key: null, NeedsNewerApp: false } seal)
            data.Sync.AcceptReadable(seal);
        else
            data.Sync.SendReadable();
        Sync(data);
    }

    public static SnapshotsAnswer Snapshots(Workspace data) => new([.. data.Snapshots.Select(s => new KeptSnapshot(s.Id, s.Made.ToUnixTimeSeconds(),
        s.Reason switch { SnapshotReason.User => "you", SnapshotReason.Reset => "reset", SnapshotReason.Restore => "restore", SnapshotReason.ResetElsewhere => "resetElsewhere", SnapshotReason.Import => "import", _ => "restoreElsewhere" },
        s.Transactions, s.First?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), s.Last?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        s.IsFromElsewhere ? s.FileName : null, data.IsSnapshotThere(s)))], Snapshot.KeptFor.Days, Snapshot.KeptBeforeImports, data.HasAnythingToKeep, data.HasKeptWhatWas);

    /// <param name="path">Where the app put the file of another device's snapshot, when it isn't in the sync folder on this device.</param>
    public static void Restore(Workspace data, string id, string? path)
    {
        var fetch = data.Fetch(id, path);
        fetch.Run();
        if (data.Restore(fetch))
            return;
        throw new RefusedException(data.Snapshots.All(s => s.Id != id) ? "This snapshot was deleted on another device. Nothing has changed in your data." : "This snapshot isn’t here in full yet. Nothing has changed. Try again later, or choose another one.");
    }

    private const string Another = "Another device has just changed this folder. Try again.";

    private static void Check(DataFile file, string passphrase)
    {
        if (DataFile.Try(file.Note!, passphrase) is null)
            throw new RefusedException("That isn’t the passphrase.");
    }

    // The folder gets a key of its own, and the data on the device the same passphrase.
    private static void Seal(DataFile file, Workspace data, string passphrase) => InFolder(() =>
    {
        var before = data.Sync.InUse;
        // What the folder holds first, so that nothing another device has just done is missed.
        Sync(data);
        if (data.Sync.InUse != before)
            throw new RefusedException(Another);
        var (made, key) = SyncEncryption.Create(passphrase, data.Sync.NextNumber());
        if (!data.Sync.Encrypt(made, key))
            throw new RefusedException(data.Sync.IsWaitingForFiles ? "Not all files of this folder are here yet. Wait for your cloud service, then try again." : Another);
        if (file.IsEncrypted)
            Follow(file, passphrase, null, made.Key);
        Sync(data);
    });

    private static void InFolder(Action change)
    {
        try
        {
            change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RefusedException("Offworld Budget can’t write to the folder right now. Try again later.");
        }
    }

    // The data on the device goes by the same passphrase as the folder.
    private static void Follow(DataFile file, string passphrase, string? secret, string? syncKey)
    {
        if (file.IsEncrypted)
            file.Use(file.WithPassphrase(passphrase), syncKey);
        else
            Encrypt(file, passphrase, secret, syncKey);
    }

    private static void Encrypt(DataFile file, string passphrase, string? secret, string? syncKey)
    {
        var made = DataFile.Create(passphrase);
        file.Encrypt(made, secret is null ? Unlocking.Passphrase : Unlocking.Hello, syncKey, secret is null ? null : ForFace(made, secret));
    }

    /// <summary>From now on the device's own lock opens the data too, or only the passphrase does.</summary>
    /// <param name="passphrase">Whoever finds the app open can't make it easier to open.</param>
    public static void SetWay(DataFile file, string passphrase, string? secret)
    {
        if (file.Note is not { } note || DataFile.Try(note, passphrase) is null)
            throw new RefusedException("That isn’t the passphrase.");
        file.SetWay(secret is null ? Unlocking.Passphrase : Unlocking.Hello, secret is null ? null : ForFace(file.Opened, secret));
    }

    /// <summary>The key of the data, or null when neither is right.</summary>
    internal static byte[]? Key(DataNote note, string? passphrase, string? secret) =>
        passphrase is not null ? DataFile.Try(note, passphrase) : secret is not null && note.Hello is { } hello ? DataFile.TryHello(note, Sign(secret, Convert.FromBase64String(hello.Challenge))) : null;

    private static HelloNote ForFace((DataNote Note, byte[] Key) made, string secret)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        return DataFile.ForHello(made, challenge, Sign(secret, challenge));
    }

    // Stands for the signature of Windows Hello: only who has the secret can make it, and the device gives that only to the user.
    private static byte[] Sign(string secret, byte[] challenge) => HMACSHA256.HashData(Convert.FromBase64String(secret), challenge);

    private static string Long(string passphrase) => passphrase.Length >= SyncEncryption.ShortestPassphrase ? passphrase
        : throw new RefusedException($"Use at least {SyncEncryption.ShortestPassphrase} characters. A few words are easy to remember.");

    // Until everything is sent and taken in, as nobody uses the app meanwhile.
    internal static void Sync(Workspace data)
    {
        while (data.Sync.Prepare() is { } job)
        {
            job.Run();
            var result = data.FinishSync(job);
            data.SetLocal(WaitingFor, result.Waiting);
            if (!result.IsMore)
                return;
        }
    }

    /// <summary>What the device can keep for this app alone, with a key of its own that is in no copy of the data.</summary>
    internal static (Func<byte[], byte[]> Protect, Func<byte[], byte[]> Unprotect) KeptWith(string? deviceKey)
    {
        const int nonceSize = 12, tagSize = 16;
        byte[] Own() => deviceKey is null ? throw new CryptographicException("The device keeps no key.") : Convert.FromBase64String(deviceKey);
        return (key =>
        {
            using var aes = new AesGcm(Own(), tagSize);
            var kept = new byte[nonceSize + key.Length + tagSize];
            RandomNumberGenerator.Fill(kept.AsSpan(..nonceSize));
            aes.Encrypt(kept.AsSpan(..nonceSize), key, kept.AsSpan(nonceSize, key.Length), kept.AsSpan(nonceSize + key.Length));
            return kept;
        }, kept =>
        {
            if (kept.Length < nonceSize + tagSize)
                throw new CryptographicException("It is damaged.");
            using var aes = new AesGcm(Own(), tagSize);
            var key = new byte[kept.Length - nonceSize - tagSize];
            aes.Decrypt(kept.AsSpan(..nonceSize), kept.AsSpan(nonceSize, key.Length), kept.AsSpan(nonceSize + key.Length), key);
            return key;
        });
    }
}
