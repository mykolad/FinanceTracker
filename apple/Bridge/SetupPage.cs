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
public sealed record SetupAnswer(bool IsDone, bool IsAnswered, IReadOnlyList<string> Names, bool? Shares, string Partner, string? Mine, IReadOnlyList<UsuallyShared> Categories, int? Goal, DataState Data);

public sealed record UsuallyShared(string Id, string Name, string Icon, bool IsShared);

/// <summary>Where the data is and what protects it.</summary>
/// <param name="Folder">The shared folder, or null while the data is on this device only.</param>
/// <param name="Way">What opens it: null while it isn't encrypted, "passphrase", "face", or "device" where the device does so unasked.</param>
/// <param name="Needs">What the folder waits for: null, "passphrase", "encrypt" (whether to encrypt it), "readable" (whether it may be readable again) or "newer" (a newer app).</param>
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
            { NeedsNewerApp: true } => "newer", { Key: null } => "readable", not null => "passphrase", _ => sync.IsHeld ? "encrypt" : null,
        };
        return new(sync.Path, file.IsEncrypted, !file.IsEncrypted ? null : WayName(file.Way), sync.IsEncrypted, needs, data.GetLocal(WaitingFor));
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
    private static void Sync(Workspace data)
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
