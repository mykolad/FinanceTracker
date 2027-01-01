using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FinanceTracker.Storage;

/// <param name="Received">Changes from other PCs that made a difference here.</param>
/// <param name="Waiting">Why not everything came across yet, or null.</param>
/// <param name="IsMore">There was too much for one go, to send or to take in. Sync again right away for the rest.</param>
public sealed record SyncResult(IReadOnlyList<Change> Received, string? Waiting, bool IsMore = false)
{
    /// <summary>The data was reset, or a snapshot put in its place, on another device. Nothing is left here of what there was, except a snapshot of it.</summary>
    public bool IsReplaced { get; init; }
}

/// <param name="HasData">Files are there that this PC didn't write.</param>
/// <param name="IsEncrypted">Its passphrase is needed to open them.</param>
public sealed record SyncFolderLook(bool HasData, bool IsEncrypted);

/// <summary>
/// Shares data between the user's PCs through a folder OneDrive keeps in step.
///
/// The database itself never goes there: OneDrive copies whole files and knows nothing of SQLite,
/// so two PCs writing one file would leave two copies nobody can merge. Instead each PC has its own
/// subfolder of numbered change files. A file is written once by one PC and never touched again, so
/// no file ever has two writers. Now and then a PC writes what is in many small files of its own in one, and removes them a day later.
///
/// Two PCs can still share a subfolder, when the database was copied or a disk cloned, and one PC can be
/// behind its own, when a backup was put back. So a PC also reads what it doesn't remember writing in its
/// own subfolder, and no two files ever get the same name.
/// </summary>
public sealed class SyncFolder(StateStore store)
{
    private const string FolderMeta = "syncFolder", KeysMeta = "syncKeys", SealMeta = "syncSeal", AheadMeta = "syncAhead", LastKeyMeta = "syncLastKey", FoldersMeta = "syncFolders", UnclearMeta = "syncUnclear", NextMeta = "syncNext", FolderKeysMeta = "syncFolderKeys", NewFilesMeta = "syncNewFiles", WasEncryptedMeta = "syncWasEncrypted", HoldMeta = "syncHold", CoveredMeta = "syncCovered", CleanupMeta = "syncCleanup", ResetMeta = "syncReset", NoOldFilesMeta = "syncNoOldFiles", TriedMeta = "syncCleanupTried",
        EditionMeta = "syncEdition", EditionFolderMeta = "syncEditionFolder", EditionSentMeta = "syncEditionSent", EditionAtMeta = "syncEditionAt", EditionGoneMeta = "syncEditionGone", EditionsMeta = "syncEditions", CombinedMeta = "syncCombined", ReplacedFromMeta = "syncReplacedFrom";
    private const string DevicePrefix = "device-";

    /// <summary>How long the new files are there before the old ones go, so that OneDrive has had time to send them.</summary>
    public static readonly TimeSpan CleanupDelay = TimeSpan.FromMinutes(10);

    /// <summary>About how many characters go in one file, and are taken in at once.</summary>
    internal long FileLimit { get; set; } = 8_000_000;

    /// <summary>With how many files of its own a PC combines them. Each pause in the work makes one, and another device has to fetch every one of them.</summary>
    internal int CombineFrom { get; set; } = 20;

    /// <summary>How long the small files stay once what is in them is in one. Nothing is lost when they go too soon, but a new device could have a part of the data for a while.</summary>
    public static readonly TimeSpan CombinedDelay = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default };

    public string? Path => store.GetMeta(FolderMeta);

    /// <summary>How a key is kept on this PC, and read again. The Windows app has Windows encrypt it for the user's account.</summary>
    public Func<byte[], byte[]> Protect { private get; set; } = key => key;
    public Func<byte[], byte[]> Unprotect { private get; set; } = key => key;

    /// <summary>
    /// The folder is encrypted with a key this PC doesn't have yet. Or, without a key in it, something there says that the files are readable
    /// again, and this PC can't tell whether that comes from the user. Nothing is sent meanwhile.
    /// </summary>
    public SyncSeal? Locked { get; private set; }

    /// <summary>Whether what this PC writes to the folder is encrypted.</summary>
    public bool IsEncrypted => Seal?.Key is not null;

    /// <summary>Another PC encrypted the folder, as the last sync saw, but what the passphrase opens isn't here yet.</summary>
    public bool IsKeyMissing => Locked is null && !IsEncrypted && Ahead?.Key is not null;

    /// <summary>Files from before the folder was encrypted, or from before it no longer was, are still there.</summary>
    public bool HasOldFiles => store.GetMeta(CleanupMeta) is not null;

    /// <summary>The same for the user, and not where the last look at the folder found none, as in a new one. The app looks for them after every switch.</summary>
    public bool TellsOfOldFiles => HasOldFiles && store.GetMeta(NoOldFilesMeta) is null;

    /// <summary>Encrypted, or readable again, but the files written anew for it aren't there yet.</summary>
    public bool IsSwitching => store.GetMeta(CleanupMeta) == "";

    /// <summary>Old files are there that this PC can't open. The PC that wrote them has sent all of it again since, and removes them.</summary>
    public bool HasOthersOldFiles { get; private set; }

    /// <summary>The last sync could write to the folder, whether or not something from another PC is still on its way.</summary>
    public bool CouldSend { get; private set; }

    /// <summary>Changes wait to be sent, and nothing that only the user can settle keeps them here.</summary>
    public bool HasUnsent => Path is not null && Locked is null && !IsHeld && store.HasOutbox;

    /// <summary>
    /// When this PC removes the old files at the earliest, for a locked app that waits for it. Null when there is nothing to wait for, also when it was tried
    /// and something was left, as that can stay so for good.
    /// </summary>
    public DateTimeOffset? RemovesOldFilesAt =>
        Path is null || Locked is not null || IsHeld || !TellsOfOldFiles || store.GetMeta(CleanupMeta) is not { } saved || saved == store.GetMeta(TriedMeta) ? null
        : long.TryParse(saved, CultureInfo.InvariantCulture, out var since) ? DateTimeOffset.FromUnixTimeSeconds(since) + CleanupDelay
        // Everything has to be written anew first.
        : store.Now + CleanupDelay;

    // How the files are encrypted that were looked at since the app started, so that each is opened once.
    private Dictionary<string, SyncEncryption.Head?> _headOfFile = [];

    // What the folder said last. Null until it has been looked at.
    private SyncSeal? Seal => Saved(SealMeta);

    // What was seen there since and can't be followed yet. OneDrive can show a folder in part, also after the app was started again, and nothing
    // may go there the old way meanwhile.
    private SyncSeal? Ahead => Saved(AheadMeta);

    // What the user decided here, from just before it is written to the folder until it counts.
    private SyncSeal? Next => Saved(NextMeta);

    // What this PC wrote since the last change of the encryption. The old files may only go while these are there.
    private List<string> NewFiles => store.GetMeta(NewFilesMeta) is { } saved ? JsonSerializer.Deserialize<List<string>>(saved, Json)! : [];

    // Damaged files of this PC whose changes are in what it wrote later.
    private List<string> Covered => store.GetMeta(CoveredMeta) is { } saved ? JsonSerializer.Deserialize<List<string>>(saved, Json)! : [];

    /// <summary>The small files that hold too much to be combined, so that each is read for it only once while the app runs.</summary>
    internal HashSet<string> TooLarge { get; } = new(StringComparer.Ordinal);

    // The small files that are in one now, until they are removed.
    internal CombinedFiles? Combined => store.GetMeta(CombinedMeta) is { } saved ? JsonSerializer.Deserialize<CombinedFiles>(saved, Json) : null;

    // The last key that was seen there, whether this PC has it or not. Stored apart from the rest, as a note that says "readable again" has to be
    // proven with it, also when OneDrive doesn't show the other note any more.
    private SyncSeal? LastKey => Saved(LastKeyMeta);

    // Encrypted files of which only the beginning was seen, so not with which key. They can be out of sight again before the note is there.
    private HashSet<string> Unclear => store.GetMeta(UnclearMeta) is { } saved ? JsonSerializer.Deserialize<HashSet<string>>(saved, Json)! : [];

    private void SaveUnclear(IReadOnlyCollection<string>? files) => store.SetMeta(UnclearMeta, files is { Count: > 0 } ? JsonSerializer.Serialize(files, Json) : null);

    private void Save(string name, SyncSeal? seal) => store.SetMeta(name, seal is null ? null : JsonSerializer.Serialize(seal, Json));

    private SyncSeal? Saved(string name) => store.GetMeta(name) is { } saved ? JsonSerializer.Deserialize<SyncSeal>(saved, Json) : null;

    /// <summary>What this PC's own subfolder is called.</summary>
    public string OwnName => DevicePrefix + store.DeviceId;

    /// <summary>
    /// What is in a folder that isn't connected yet. It goes by the files' names alone, so nothing is written and OneDrive needn't download anything.
    /// It can still take a while, so run it in the background. A folder that OneDrive shows only in part can hold more than this says.
    /// </summary>
    /// <param name="ownName">The <see cref="OwnName"/> of this PC, whose files aren't news.</param>
    /// <returns>Null when the folder can't be read.</returns>
    public static SyncFolderLook? Look(string folder, string ownName)
    {
        try
        {
            var last = SyncSeal.Last(Directory.EnumerateFiles(folder, SyncSeal.Pattern).Select(SyncSeal.Expected));
            return new SyncFolderLook(SyncJob.DataFiles(folder).Any(f => !SyncJob.NameOf(folder, f).StartsWith(ownName + "/", StringComparison.Ordinal)), last?.Key is not null);
        }
        // Not asked with Exists, which says no as well where the folder can't be read.
        catch (DirectoryNotFoundException)
        {
            return new SyncFolderLook(false, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether files are there that a sync hasn't seen. Windows doesn't always tell of those that OneDrive brings, so the app has to look. It goes
    /// by the names alone, so it is quick and OneDrive downloads nothing for it.
    /// </summary>
    /// <param name="seen">The <see cref="SyncJob.Names"/> of the last sync.</param>
    /// <returns>False as well when the folder can't be read.</returns>
    public static bool HasNews(string folder, IReadOnlySet<string> seen)
    {
        try
        {
            return SyncJob.AllNames(folder).Any(n => !seen.Contains(n));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts syncing with a folder: everything here goes there, and the other way round.</summary>
    /// <param name="asks">Nothing goes unasked to a folder that says nothing about encryption. Empty or with readable files, OneDrive can be about to show
    /// that another PC encrypted it. Also on a new PC, where the first import would follow.</param>
    public void Connect(string folder, bool asks = false)
    {
        SharedFiles.CreateDirectory(folder);
        store.AtOnce(() =>
        {
            KeepEdition();
            // That a reset deleted all snapshots was said of the data in the folder before. In another one its edition means nothing, and could be above those that are made there.
            if (store.GetMeta(EditionGoneMeta) is not null || store.GetMeta(EditionFolderMeta) != NameOf(folder))
                store.ForgetCleared();
            if (store.GetMeta(EditionGoneMeta) is not null)
                SaveReplacedFrom(ReplacedFrom().Where(r => r.Folder != store.GetMeta(EditionFolderMeta)));
            store.QueueEverything();
            Forget();
            store.SetMeta(FolderMeta, folder);
            // In another folder the data here joins what is there. So it does where the folder was emptied since. Back in one it was in before, it is
            // still known which data this was, or a reset meanwhile would be undone.
            if (store.GetMeta(EditionGoneMeta) is not null)
                ForgetEdition();
            if (store.GetMeta(EditionFolderMeta) is var last && last != NameOf(folder))
            {
                var editions = KnownEditions();
                // One that was begun here and not sent in full is of no use later: what is here then is something else.
                if (last is not null && Edition is { } left && store.GetMeta(EditionSentMeta) is not null)
                    editions[last] = left;
                else if (last is not null)
                    editions.Remove(last);
                store.SetMeta(EditionsMeta, JsonSerializer.Serialize(editions, Json));
                ForgetEdition();
                if (editions.TryGetValue(NameOf(folder), out var back))
                    SetEdition(back);
            }
            store.SetMeta(EditionFolderMeta, NameOf(folder));
            // Connected before: what was known of it still counts, also while OneDrive shows only a part of it.
            if (KnownFolders().TryGetValue(NameOf(folder), out var known))
            {
                Save(SealMeta, known.Seal);
                Save(AheadMeta, known.Ahead);
                Save(LastKeyMeta, known.LastKey);
                SaveUnclear(known.Unclear);
                Save(NextMeta, known.Next);
            }
            // The user chose another place and not to go without encryption, so that is asked first.
            store.SetMeta(HoldMeta, IsEncrypted ? null : store.GetMeta(WasEncryptedMeta) is not null ? "1" : asks && Seal is null ? HoldUnknown : null);
        });
    }

    /// <summary>The same folder is found somewhere else now, as on an iPad after an update of the app. What is known of it holds.</summary>
    public void IsNowAt(string folder)
    {
        if (Path is not { } path)
            return;
        // Everything about the folder is kept by its path. An earlier version changed only the first of these, so the edition's own says where it was before that.
        var (now, before) = (NameOf(folder), new[] { NameOf(path), store.GetMeta(EditionFolderMeta) }.OfType<string>().ToHashSet());
        before.Remove(now);
        store.AtOnce(() =>
        {
            store.SetMeta(FolderMeta, folder);
            if (before.Count == 0)
                return;
            if (store.GetMeta(EditionFolderMeta) is not null)
                store.SetMeta(EditionFolderMeta, now);
            if (ReplacedFrom() is { Count: > 0 } replaced)
                SaveReplacedFrom(replaced.Select(r => before.Contains(r.Folder) ? r with { Folder = now } : r));
            var (editions, folders, keys) = (KnownEditions(), KnownFolders(), FolderKeys());
            // All it ever had, as a device that was away since the first of them only believes that one.
            HashSet<string> had = [.. before.Append(now).SelectMany(name => keys.GetValueOrDefault(name) ?? [])];
            if (Move(keys))
            {
                keys[now] = had;
                store.SetMeta(FolderKeysMeta, JsonSerializer.Serialize(keys, Json));
            }
            if (Move(editions))
                store.SetMeta(EditionsMeta, JsonSerializer.Serialize(editions, Json));
            if (Move(folders))
                store.SetMeta(FoldersMeta, JsonSerializer.Serialize(folders, Json));
        });

        bool Move<T>(Dictionary<string, T> known)
        {
            var isChanged = false;
            foreach (var name in before)
            {
                if (!known.Remove(name, out var value))
                    continue;
                known[now] = value;
                isChanged = true;
            }
            return isChanged;
        }
    }

    /// <summary>Stops syncing. The folder's files stay, for the other PCs.</summary>
    public void Disconnect()
    {
        store.AtOnce(() =>
        {
            KeepEdition();
            store.ClearOutbox();
            Forget();
            store.SetMeta(FolderMeta, null);
        });
    }

    private const string HoldUnknown = "unknown";

    /// <summary>It is held as it says nothing about encryption so far, and not for the folder before it.</summary>
    public bool IsHeldUnknown => IsHeld && store.GetMeta(HoldMeta) == HoldUnknown;

    /// <summary>The folder before this one was encrypted and this one isn't, or it isn't known yet whether this one is. Nothing is sent until the
    /// user encrypts it, or says that it may be readable.</summary>
    public bool IsHeld => store.GetMeta(HoldMeta) is not null && !IsEncrypted;

    /// <summary>The user's answer to <see cref="IsHeld"/>.</summary>
    public void SendReadable() => store.SetMeta(HoldMeta, null);

    // The keys stay: connected to the same folder again, nobody has to be asked.
    private void Forget()
    {
        if (Path is { } folder && ((Ahead ?? Seal ?? LastKey ?? Next) is not null || Unclear.Count > 0))
        {
            var known = KnownFolders();
            known[NameOf(folder)] = new KnownFolder(Seal, Ahead, LastKey, Unclear, Next);
            store.SetMeta(FoldersMeta, JsonSerializer.Serialize(known, Json));
        }
        if (Path is not null)
            {
            // Also where this PC never had the key, or saw no more than a first sign of it.
            var isEncrypted = IsEncrypted || (IsHeld && !IsHeldUnknown) || Unclear.Count > 0 || Next?.Key is not null || store.GetMeta(ResetMeta) is not null || (LastKey is { } seen && seen.IsAfter(Seal));
            store.SetMeta(WasEncryptedMeta, isEncrypted ? "1" : null);
        }
        store.SetMeta(SealMeta, null);
        store.SetMeta(AheadMeta, null);
        store.SetMeta(LastKeyMeta, null);
        SaveUnclear(null);
        Save(NextMeta, null);
        store.SetMeta(ResetMeta, null);
        store.SetMeta(NewFilesMeta, null);
        store.SetMeta(CoveredMeta, null);
        store.SetMeta(CombinedMeta, null);
        store.SetMeta(CleanupMeta, null);
        Locked = null;
        (HasOthersOldFiles, CouldSend) = (false, false);
        _headOfFile = [];
    }

    // ------------------------------------------------------------------ reset and snapshots

    /// <summary>
    /// Which data this PC has (<see cref="Storage.Edition"/>). Null until it has sent something to this folder or taken something in: only then is its data a part of
    /// what the folder holds, and not more that is added to it.
    /// </summary>
    /// <remarks>Where an earlier version of the app synced with the folder, its data is a part of it too, and nothing says so but the files it took in.</remarks>
    private string? Edition => store.GetMeta(EditionMeta)
        ?? (Path is not null && store.GetMeta(EditionFolderMeta) is null && store.AppliedFiles().Count > 0 ? Storage.Edition.First : null);

    /// <summary>None of the files that this device's data is a part of are there any more. Nothing is sent until the folder is chosen again.</summary>
    public bool IsEmptied => store.GetMeta(EditionGoneMeta) is not null;

    // What only the files say that an earlier version took in, before they are forgotten.
    private void KeepEdition()
    {
        if (Path is not { } folder || store.GetMeta(EditionFolderMeta) is not null || Edition is not { } edition)
            return;
        SetEdition(edition);
        store.SetMeta(EditionFolderMeta, NameOf(folder));
    }

    // By the folder, for those that were left for another one.
    private Dictionary<string, string> KnownEditions() => store.GetMeta(EditionsMeta) is { } saved ? JsonSerializer.Deserialize<Dictionary<string, string>>(saved, Json)! : [];

    private void ForgetEdition()
    {
        foreach (var name in (string[])[EditionMeta, EditionSentMeta, EditionAtMeta, EditionGoneMeta])
            store.SetMeta(name, null);
    }

    /// <summary>
    /// Puts a snapshot, or nothing, in the place of all the data: here now, and on the user's other devices when they sync the next time. Without a sync folder,
    /// here only. What there was is kept as a snapshot. Not while a sync runs, as that one would have to begin again.
    /// </summary>
    /// <param name="fetched">For a snapshot of another device.</param>
    /// <param name="keeps">False when nothing of it is to be left.</param>
    internal void Replace(string? snapshotId, IReadOnlyList<Change>? fetched = null, bool keeps = true)
    {
        var isReset = snapshotId is null && fetched is null;
        // Above all that are there, also one from another device that wasn't taken in yet.
        var last = Path is null ? null : EditionsIn(Path).Append(Edition ?? Storage.Edition.First).Max(StringComparer.Ordinal);
        store.Replace(snapshotId, fetched, isReset ? SnapshotReason.Reset : SnapshotReason.Restore, keeps, () =>
        {
            if (Path is not null && Edition is { } before)
                AddReplacedFrom(before);
            ForgetEdition();
            ForgetFiles();
            if (last is not null)
                store.SetMeta(EditionMeta, Storage.Edition.After(last, isReset));
        });
    }

    internal string? EditionNow => Edition;

    /// <summary>
    /// The snapshots that were known here while this device had data from before an edition, those of other devices too. None when it was asked already. Each replacing is
    /// kept for it, as the word that one of them deleted all snapshots can arrive after the next, or once the folder is chosen again.
    /// </summary>
    internal IReadOnlySet<string> TakeReplacedBefore(string edition)
    {
        var earlier = ReplacedFrom().Where(r => Path is { } folder && r.Folder == NameOf(folder) && Storage.Edition.IsAfter(edition, r.Edition)).ToList();
        if (earlier.Count > 0)
            SaveReplacedFrom(ReplacedFrom().Where(r => earlier.All(e => (e.Folder, e.Edition) != (r.Folder, r.Edition))));
        return earlier.SelectMany(r => r.Snapshots).ToHashSet();
    }

    // Which snapshots there were, and not until when: the clocks of other devices can be wrong, and they can have taken one of the new data already.
    internal sealed record Replaced(string Folder, string Edition, IReadOnlyList<string> Snapshots);

    private List<Replaced> ReplacedFrom() => store.GetMeta(ReplacedFromMeta) is { } saved ? JsonSerializer.Deserialize<List<Replaced>>(saved, Json)! : [];

    private void SaveReplacedFrom(IEnumerable<Replaced> all) => store.SetMeta(ReplacedFromMeta, all.ToList() is { Count: > 0 } some ? JsonSerializer.Serialize(some, Json) : null);

    // While the data is replaced, with what was just kept of it.
    private void AddReplacedFrom(string edition) =>
        SaveReplacedFrom(ReplacedFrom().Append(new Replaced(NameOf(Path!), edition, [.. store.Snapshots().Select(s => s.Id).Union(store.Ids(StateStore.SharedSnapshots).Where(SnapshotFile.IsId))])));

    private static List<string> EditionsIn(string folder)
    {
        try
        {
            return SyncJob.DataFiles(folder).Select(Storage.Edition.Of).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // All that this PC wrote before is of the data that is gone.
    private void ForgetFiles()
    {
        store.SetMeta(NewFilesMeta, null);
        store.SetMeta(CoveredMeta, null);
        store.SetMeta(CombinedMeta, null);
        // The time until old files go starts anew, once the new ones are there.
        if (HasOldFiles)
            store.SetMeta(CleanupMeta, "");
    }

    private bool IsTimeToCleanEditions => long.TryParse(store.GetMeta(EditionAtMeta), out var since) && store.Now.ToUnixTimeSeconds() - since >= CleanupDelay.TotalSeconds;

    internal sealed record KnownFolder(SyncSeal? Seal, SyncSeal? Ahead, SyncSeal? LastKey, HashSet<string>? Unclear, SyncSeal? Next);

    private Dictionary<string, KnownFolder> KnownFolders() => store.GetMeta(FoldersMeta) is { } saved ? JsonSerializer.Deserialize<Dictionary<string, KnownFolder>>(saved, Json)! : [];

    private static string NameOf(string folder)
    {
        var path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
        return OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    }

    // ------------------------------------------------------------------ encryption

    /// <summary>What a passphrase can be checked against with <see cref="SyncEncryption.Open"/>, or null while the folder isn't encrypted.</summary>
    public SyncSeal? InUse => Seal is { Key: not null } seal ? seal : null;

    /// <summary>The number for a new note in the folder: above all there are.</summary>
    public int NextNumber() => Directory.EnumerateFiles(Path!, SyncSeal.Pattern).Select(SyncSeal.Expected).Append(Seal).Append(Ahead).Append(Next).Max(s => s?.Number ?? 0) + 1;

    /// <summary>
    /// From now on the folder's files are encrypted with this key. All of this PC's data goes there again, and the files
    /// there were before are removed a while after. Other PCs are asked for the passphrase.
    /// </summary>
    /// <returns>False when another PC has just encrypted it: sync first, and enter that passphrase.</returns>
    public bool Encrypt(SyncSeal seal, SyncKey key) => Do(PrepareEncrypting(seal, key));

    /// <summary>The same in three steps: the job can run in the background, as it looks at files that OneDrive may have to fetch.</summary>
    /// <param name="isAnyway">The user doesn't want to wait for a file any more of which only the beginning was ever seen.</param>
    public SealJob PrepareEncrypting(SyncSeal seal, SyncKey key, bool isAnyway = false)
    {
        // Kept first: the others may not hear of a key that this PC couldn't keep.
        Keep(key);
        return Preparing(seal, isAnyway);
    }

    /// <summary>The folder wasn't encrypted just now only because of a file that isn't here in full, and may never be.</summary>
    public bool IsWaitingForFiles { get; private set; }

    // Stored before it is in the folder. Should the app be stopped in between, the next sync goes on with it, also when OneDrive doesn't show the note.
    private SealJob Preparing(SyncSeal seal, bool isAnyway = false)
    {
        var job = new SealJob(Path!, Seal, Ahead, isAnyway ? null : Unclear, Keys(), seal);
        Save(NextMeta, seal);
        return job;
    }

    /// <summary>Also for a job that failed.</summary>
    /// <returns>False as for <see cref="Encrypt"/>.</returns>
    public bool Finish(SealJob job)
    {
        IsWaitingForFiles = false;
        if (job.Folder != Path)
            return false;
        IsWaitingForFiles = job.IsWaitingForFiles;
        if (!job.IsWritten)
        {
            Save(NextMeta, null);
            return false;
        }
        Switch(job.New);
        return true;
    }

    private bool Do(SealJob? job)
    {
        if (job is null)
            return false;
        try
        {
            job.Run();
        }
        catch
        {
            Finish(job);
            throw;
        }
        return Finish(job);
    }

    /// <summary>The key of a folder that another PC encrypted.</summary>
    public void Unlock(SyncSeal seal, SyncKey key)
    {
        Keep(key);
        // What was known of the folder before says nothing about this one.
        if (store.GetMeta(ResetMeta) is not null)
        {
            Save(AheadMeta, null);
            Save(LastKeyMeta, seal);
        }
        Switch(seal);
    }

    /// <summary>The files are readable again, on every PC.</summary>
    /// <returns>False as for <see cref="Encrypt"/>.</returns>
    public bool StopEncrypting() => Do(PrepareStopping());

    /// <summary>As <see cref="PrepareEncrypting"/>, or null when it isn't encrypted.</summary>
    public SealJob? PrepareStopping()
    {
        if (Seal is not { Key: { } now })
            return null;
        // Those of this folder only, or it would count as proof in another one too.
        var here = FolderKeys().GetValueOrDefault(NameOf(Path!)) ?? [];
        return Preparing(SyncEncryption.Off(Keys().Values.Where(k => k.Id == now || here.Contains(k.Id)), NextNumber()));
    }

    private Dictionary<string, HashSet<string>> FolderKeys() => store.GetMeta(FolderKeysMeta) is { } saved ? JsonSerializer.Deserialize<Dictionary<string, HashSet<string>>>(saved, Json)! : [];

    /// <summary>The user says that the files are meant to be readable again, where this PC couldn't tell.</summary>
    public void AcceptReadable(SyncSeal seal)
    {
        Switch(seal);
        SendReadable();
    }

    // Everything is written anew. What other PCs wrote is in it too, as far as it has arrived, so their old files can go as well.
    private void Switch(SyncSeal seal)
    {
        store.AtOnce(() =>
        {
            store.QueueEverything(isSameFolder: true);
            store.SetMeta(SealMeta, JsonSerializer.Serialize(seal, Json));
            // Something newer can have been seen while the user typed the passphrase for this one.
            if (Ahead?.IsAfter(seal) != true)
                Save(AheadMeta, null);
            if (seal.Key is not null && seal.IsAfter(LastKey))
                Save(LastKeyMeta, seal);
            SaveUnclear(null);
            Save(NextMeta, null);
            store.SetMeta(ResetMeta, null);
            store.SetMeta(NewFilesMeta, null);
            // All of them are of the kind from before now, and go together.
            store.SetMeta(CombinedMeta, null);
            if (seal.Key is not null)
            {
                store.SetMeta(HoldMeta, null);
                var (keys, name) = (FolderKeys(), NameOf(Path!));
                keys[name] = [.. keys.GetValueOrDefault(name) ?? [], seal.Key];
                store.SetMeta(FolderKeysMeta, JsonSerializer.Serialize(keys, Json));
            }
            store.SetMeta(CleanupMeta, "");
            store.SetMeta(NoOldFilesMeta, null);
        });
        Locked = null;
    }

    private void Keep(SyncKey key)
    {
        var kept = KeptKeys();
        kept[key.Id] = Convert.ToBase64String(Protect(key.Secret));
        store.SetMeta(KeysMeta, JsonSerializer.Serialize(kept, Json));
    }

    private Dictionary<string, string> KeptKeys() => store.GetMeta(KeysMeta) is { } saved ? JsonSerializer.Deserialize<Dictionary<string, string>>(saved, Json)! : [];

    // Old ones too, for files from before the passphrase was changed. One that Windows can't read, as the database came from
    // another PC or account, is as good as none: the passphrase is asked for again.
    private Dictionary<string, SyncKey> Keys()
    {
        var keys = new Dictionary<string, SyncKey>();
        foreach (var (id, secret) in KeptKeys())
        {
            try
            {
                keys[id] = new SyncKey(id, Unprotect(Convert.FromBase64String(secret)));
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException)
            {
            }
        }
        return keys;
    }

    // ------------------------------------------------------------------ syncing

    /// <summary>All three steps at once, until everything is sent, for callers that don't mind waiting on the folder.</summary>
    public SyncResult Sync()
    {
        var received = new List<Change>();
        while (Prepare() is { } job)
        {
            job.Run();
            var result = Finish(job);
            received.AddRange(result.Received);
            if (!result.IsMore)
                return result with { Received = received };
        }
        return new SyncResult(received, null);
    }

    /// <summary>What to look for and what to send; null when sync is off.</summary>
    public SyncJob? Prepare()
    {
        if (Path is not { } folder)
            return null;
        var (last, changes) = store.ReadOutbox(FileLimit);
        var isTimeToClean = long.TryParse(store.GetMeta(CleanupMeta), out var since) && store.Now.ToUnixTimeSeconds() - since >= CleanupDelay.TotalSeconds;
        // Two reasons to remove files at once would be hard to keep apart, and the other one makes a few new files of everything anyway.
        var combined = HasOldFiles ? null : Combined;
        // All was written again to take the place of a damaged one, which goes only once that is there.
        if (combined is { Old.Count: 0 } && store.HasOutbox)
            combined = null;
        var (shared, gone) = store.SnapshotsToShare();
        (string, byte[], byte[], IReadOnlyList<Change>)? toWrite = null;
        // One at a time, and only once the folder was seen to have none of it.
        if (_missing.FirstOrDefault(shared.ContainsKey) is { } missing && store.Pack(missing) is var (state, content))
            toWrite = (missing, shared[missing], state, content);
        return new SyncJob(folder, OwnName, store.AppliedFiles(), changes, last, Seal, Ahead, LastKey, Unclear, Next, NewFiles, Covered, Keys(), isTimeToClean, _headOfFile) { IsHeld = IsHeld, IsHeldUnknown = IsHeldUnknown, WasSetUpAgain = store.GetMeta(ResetMeta) is not null, Limit = FileLimit,
            Snapshots = [.. shared.Keys], SnapshotsGone = gone, SnapshotToWrite = toWrite,
            TooLarge = TooLarge, CombineFrom = HasOldFiles || Combined is not null ? int.MaxValue : CombineFrom, ToRemove = combined is not null && store.Now.ToUnixTimeSeconds() - combined.At >= CombinedDelay.TotalSeconds ? combined : null,
            OwnEdition = Edition, Edition = Edition ?? Storage.Edition.First, IsEditionSent = store.GetMeta(EditionSentMeta) is not null, IsTimeToCleanEditions = IsTimeToCleanEditions };
    }

    /// <summary>Takes in what the job read, once it has run.</summary>
    public SyncResult Finish(SyncJob job)
    {
        var received = new List<Change>();
        // Switched to another folder, or off, while the job ran.
        if (job.Folder != Path)
            return new SyncResult(received, null);
        // The data was replaced here meanwhile, so whatever the job read or wrote is of what is gone.
        if (job.OwnEdition != Edition)
            return new SyncResult(received, null, IsMore: true);
        // Encrypted, or something else, here while the job ran: that is newer than what the job found.
        var isStillSo = job.Seal == Seal || (job.Seal is { } found && found.IsAfter(Seal)) || (job.IsSetUpAgain && job.LastSeal == Seal);
        // What came in a file of the old kind goes on in a new one, so that the old one can be removed.
        var keyNow = isStillSo ? job.Seal?.Key : Seal?.Key;
        // Nothing from a folder that waits for a passphrase or an answer, whatever the files look like. They are read again once that is settled.
        var files = job.IsLocked && job.Ahead is not null ? [] : job.Files;
        // What this PC has belongs with the data that is about to arrive, and not with what that replaces.
        if (job.OwnEdition is null && job.IsEditionComing)
            files = [];
        var isReplaced = false;
        if (job.Replaces)
        {
            // Nobody may have all data deleted who can't read it, so not while it is unclear how the folder is encrypted.
            if (job.IsLocked || !isStillSo)
            {
                files = [];
            }
            else
            {
                // Nothing is kept where all snapshots were deleted too. Should that only arrive later, the one that is made now goes then.
                var isCleared = files.SelectMany(f => f.Changes).Any(c => StateStore.ClearedWith(c.Entry) is { } cleared && Storage.Edition.IsAfter(cleared, job.OwnEdition!));
                store.Replace(null, null, Storage.Edition.IsReset(job.Edition) ? SnapshotReason.ResetElsewhere : SnapshotReason.RestoreElsewhere, !isCleared, () =>
                {
                    AddReplacedFrom(job.OwnEdition!);
                    ForgetEdition();
                    ForgetFiles();
                    SetEdition(job.Edition);
                });
                isReplaced = true;
            }
        }
        var hasOld = files.Any(f => f.KeyId != keyNow);
        // Before any of it is taken in: stopped in between, an old timer would have the old file removed as soon as the new one is written.
        if (hasOld)
            store.SetMeta(CleanupMeta, "");
        foreach (var (name, changes, keyId) in files)
            received.AddRange(store.Apply(changes, name, passOn: keyId != keyNow));
        if (job.SentFile is { } sent)
        {
            // Before the outbox is cleared. Stopped in between, it is sent once more.
            var written = NewFiles;
            if (written.Count == 0 || HasOldFiles)
                store.SetMeta(NewFilesMeta, JsonSerializer.Serialize(written.Append(sent), Json));
            store.Apply([], sent);
        }
        _missing = job.MissingSnapshots;
        if (job.IsSent)
            store.RemoveFromOutbox(job.LastNumber);
        // From here on the data here is a part of what is in the folder. What was begun here counts as sent once all of it is there.
        if (Edition is null ? job.IsSent || files.Count > 0 : store.GetMeta(EditionSentMeta) is null && job.IsSent && !store.HasOutbox)
            SetEdition(job.Edition);
        if (job.IsRead)
            store.SetMeta(EditionGoneMeta, job.IsEditionGone && !isReplaced ? "1" : null);

        // Before what it waits for, so that a stop in between leaves more to prove and not less.
        if (job.LastKey is { } lastKey && lastKey.IsAfter(LastKey))
            Save(LastKeyMeta, lastKey);
        if (isStillSo)
            SaveUnclear(job.Unclear);
        // OneDrive can show it and then hide it again, and the note from before may not go back meanwhile.
        if (isStillSo && (job.IsRead || job.SeesReset))
            store.SetMeta(ResetMeta, job.SeesReset ? "1" : null);
        if (job.IsLocked && job.Ahead is { } ahead && ahead.IsAfter(Seal))
            Save(AheadMeta, ahead);
        else if (isStillSo && job.IsRead && (!job.IsLocked || job.IsSetUpAgain))
            Save(AheadMeta, null);
        // Not from a folder that couldn't be read.
        if (isStillSo && job.IsRead)
        {
            // Not when the passphrase was entered while the job ran, or the question answered.
            Locked = job.Seal is { } asked && (asked.NeedsNewerApp || (asked.Key is { } needed ? !Keys().ContainsKey(needed) : job.IsUnproven && asked != Seal)) ? asked : null;
            if (!job.IsLocked && job.Seal is { } seal && seal != Seal)
            {
                // Also the first one: this PC can have written that note itself and been stopped before it wrote its data anew.
                Switch(seal);
            }
        }
        // A note settles it, also one that says "readable".
        if (IsHeldUnknown && Seal is not null)
            SendReadable();
        if (Next is { } next && (!next.IsAfter(Seal) || (job.IsNextOver && next == job.Next)))
            Save(NextMeta, null);
        if (isStillSo && job.IsNewFileGone)
        {
            store.AtOnce(() =>
            {
                store.SetMeta(CoveredMeta, JsonSerializer.Serialize(job.Damaged, Json));
                store.QueueEverything(isSameFolder: true);
                store.SetMeta(NewFilesMeta, null);
                store.SetMeta(CleanupMeta, "");
            });
        }
        // Not where the encryption was changed or the folder chosen again while the job ran: those files go for another reason then.
        if (isStillSo && job.Seal == Seal && !HasOldFiles)
            KeepCombined(job);
        // Looked at anew each time, as one can arrive later.
        if (isStillSo && job.IsRead && !job.IsLocked)
            store.SetMeta(NoOldFilesMeta, job.HasOldFiles || job.HasOther ? null : "1");
        CouldSend = job.IsSent;
        if (isStillSo && job.IsRead)
            HasOthersOldFiles = !job.IsLocked && job.HasOthersOldFiles;
        // Timed from when all of it was sent.
        if (hasOld || (isStillSo && job.HasOldFiles && !HasOldFiles))
            store.SetMeta(CleanupMeta, "");
        else if (isStillSo && job.IsClean)
            store.SetMeta(CleanupMeta, null);
        // With a new file gone the time starts once all of it was sent again.
        else if (isStillSo && job.HasCleaned && !job.IsNewFileGone)
        {
            // Something is left that can't be read here. Another look in a while.
            var now = store.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            store.SetMeta(CleanupMeta, now);
            store.SetMeta(TriedMeta, now);
        }
        else if (store.GetMeta(CleanupMeta) == "" && job.IsSent && !store.HasOutbox)
            store.SetMeta(CleanupMeta, store.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return new SyncResult(received, job.Waiting, isReplaced || (files.Count > 0 && job.IsMore) || (job.IsSent && (store.HasOutbox || _missing.Count > 0))) { IsReplaced = isReplaced };
    }

    // Snapshots of this device that aren't in the folder, as the last sync saw.
    private IReadOnlyList<string> _missing = [];

    private void KeepCombined(SyncJob job)
    {
        if (job.CombinedFile is { } made)
            store.SetMeta(CombinedMeta, JsonSerializer.Serialize(made with { At = store.Now.ToUnixTimeSeconds() }, Json));
        else if (job.ToRemove is { } last && job.Removal is not Removal.Waits && Combined?.File == last.File)
        {
            store.AtOnce(() =>
            {
                store.SetMeta(CombinedMeta, null);
                // What is in some of them may be nowhere else in the folder now. All of it is here. The damaged one is looked at once more after that, or the other
                // devices would wait for the rest of it for good.
                if (job.Removal is Removal.Lost)
                {
                    store.QueueEverything(isSameFolder: true);
                    store.SetMeta(CombinedMeta, JsonSerializer.Serialize(new CombinedFiles(last.File, [], (store.Now - CombinedDelay + CleanupDelay).ToUnixTimeSeconds()), Json));
                }
                // Or it would look as if one of those that replace others was gone.
                else if (job.Removal is Removal.Done && NewFiles is var written && written.Intersect(last.Old).Any())
                    store.SetMeta(NewFilesMeta, JsonSerializer.Serialize(written.Except(last.Old).Append(last.File).Distinct(), Json));
            });
        }
    }

    private void SetEdition(string edition)
    {
        store.SetMeta(EditionMeta, edition);
        store.SetMeta(EditionSentMeta, "1");
        store.SetMeta(EditionAtMeta, store.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
    }
}

/// <param name="File">Holds all that is in the others.</param>
/// <param name="At">When it was written, in seconds.</param>
internal sealed record CombinedFiles(string File, IReadOnlyList<string> Old, long At = 0);

/// <summary>What came of removing the small files.</summary>
internal enum Removal
{
    /// <summary>It wasn't time, or the one that replaces them can't be read right now.</summary>
    Waits,
    Done,
    /// <summary>The one that replaces them is no good, and they are all still there.</summary>
    Dropped,
    /// <summary>It is no good, and some of them are gone.</summary>
    Lost,
}

/// <summary>Puts a new note about the encryption in the folder, if this PC knows how the folder is encrypted now.</summary>
/// <param name="unclear">Files that were seen only in part before. Null when the user doesn't want to wait for such files.</param>
public sealed class SealJob(string folder, SyncSeal? seal, SyncSeal? ahead, IReadOnlyCollection<string>? unclear, IReadOnlyDictionary<string, SyncKey> keys, SyncSeal next)
{
    internal string Folder => folder;
    internal SyncSeal New => next;
    internal bool IsWritten { get; private set; }
    internal bool IsWaitingForFiles { get; private set; }

    public void Run()
    {
        if (!KnowsTheFolder())
            return;
        SyncJob.Write(folder, next);
        IsWritten = true;
    }

    // Another PC can have encrypted the folder, or changed the passphrase, since the last sync. Without that key, what is decided here
    // would shut the two out from each other.
    private bool KnowsTheFolder()
    {
        // The notes come last, as OneDrive may have to fetch the files first.
        var files = SyncJob.DataFiles(folder).ToList();
        // Of each only what it says about itself: the line can be a whole receipt.
        var lines = files.ConvertAll(f => File.ReadLines(f).FirstOrDefault() is var line ? (Head: SyncEncryption.HeadOf(line), IsUnclear: SyncEncryption.IsUnclear(line)) : default);
        var (seals, coming) = SyncJob.Notes(folder);
        if (ahead is { IsExpected: true })
            coming.Add(ahead);
        var last = SyncSeal.Last(seals.Append(seal).Append(ahead is { IsExpected: true } ? null : ahead));
        var isKnown = (last is null || (!last.NeedsNewerApp && (last.Key is null || (keys.ContainsKey(last.Key) && !last.IsExpected))))
            // One can have arrived since this one got its number.
            && next.IsAfter(last) && !coming.Concat(lines.Select(l => l.Head).OfType<SyncEncryption.Head>().Select(h => SyncSeal.Expected(h.Number, h.Key))).Any(s => s.IsAfter(last) && !s.IsSameKey(next));
        // Here in part, or seen in part earlier and gone for now.
        IsWaitingForFiles = isKnown && unclear is not null && (lines.Any(l => l.IsUnclear) || unclear.Except(files.Select(f => SyncJob.NameOf(folder, f))).Any());
        return isKnown && !IsWaitingForFiles;
    }
}

/// <summary>
/// The part of a sync that touches the folder. It works on copies and never on the database, so it
/// can run in the background: reading a file OneDrive hasn't downloaded yet can take a while.
/// </summary>
public sealed class SyncJob(string folder, string ownName, IReadOnlySet<string> applied, IReadOnlyList<Change> outbox, long lastNumber,
    SyncSeal? lastSeal, SyncSeal? ahead, SyncSeal? lastKey, HashSet<string> unclear, SyncSeal? next, IReadOnlyList<string> newFiles, IReadOnlyList<string> covered, IReadOnlyDictionary<string, SyncKey> keys, bool isTimeToClean, Dictionary<string, SyncEncryption.Head?> headOfFile)
{
    private const string DevicePrefix = "device-";

    private readonly SyncSeal? _lastSeal = lastSeal;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default };

    internal string Folder => folder;
    internal long LastNumber => lastNumber;
    internal bool IsSent { get; private set; }

    /// <summary>The file this run wrote, which needn't be read back.</summary>
    internal string? SentFile { get; private set; }
    internal List<(string Name, List<Change> Changes, string? KeyId)> Files { get; } = [];

    /// <summary>What the folder says about its files.</summary>
    internal SyncSeal? Seal { get; private set; } = lastSeal;

    /// <summary>Files of the kind from before are there whose changes were taken in long ago. OneDrive can bring one back.</summary>
    internal bool HasOldFiles { get; private set; }

    /// <summary>As <see cref="SyncFolder.HasOthersOldFiles"/>.</summary>
    internal bool HasOthersOldFiles { get; private set; }

    /// <summary>There is a file that isn't of the kind the folder's files are now, or that doesn't say which kind it is, such as one still on its way.</summary>
    internal bool HasOther { get; private set; }

    /// <summary>It is encrypted, or may be, and this PC can't write there.</summary>
    internal bool IsLocked { get; private set; }

    /// <summary>What it waits for, when that is newer than what this PC followed until now.</summary>
    internal SyncSeal? Ahead { get; private set; }

    /// <summary>It says that the files are readable again, but not with a key that this PC has.</summary>
    internal bool IsUnproven { get; private set; }

    /// <summary>
    /// The folder was emptied and encrypted anew by another PC, so its note counts here although what this PC knew has a higher number, or the same one.
    /// Putting that back instead would have the others ask for it.
    /// </summary>
    internal bool IsSetUpAgain { get; private set; }

    /// <summary>There are signs of that, or there were and nothing has settled it yet.</summary>
    internal bool SeesReset { get; private set; }
    internal bool WasSetUpAgain { get; init; }

    // The notes that this PC knows of are gone from the folder.
    private bool _areNotesGone;

    private bool AreNotesGone(IEnumerable<SyncSeal> there) => next is null && new[] { _lastSeal, ahead }.OfType<SyncSeal>().ToList() is { Count: > 0 } known
        && !there.Any(s => known.Any(k => k.Key == s.Key && k.Number == s.Number));

    // Nothing goes there until it is clear.
    private void WaitForReset() => (IsLocked, SeesReset, Waiting) = (true, true, MaybeSetUpAgain);

    /// <summary>The note that the job began with.</summary>
    internal SyncSeal? LastSeal => _lastSeal;

    /// <summary>The last key that the folder was encrypted with, as far as this PC has seen.</summary>
    internal SyncSeal? LastKey { get; private set; } = SyncSeal.Last(new[] { lastKey, lastSeal, ahead }.Where(s => s?.Key is not null));
    private readonly HashSet<string> _seen = [];

    /// <summary>Files that are encrypted for certain, but nobody knows yet with which key.</summary>
    internal HashSet<string> Unclear { get; } = unclear;

    /// <summary>What the user decided on this PC, if the app was stopped before it counted.</summary>
    internal SyncSeal? Next => next;

    /// <summary>It can't be done any more.</summary>
    internal bool IsNextOver { get; private set; }

    /// <summary>Takes in what is there and sends nothing: right before the folder is encrypted, what waits goes out under the new key.</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>As <see cref="SyncFolder.IsHeld"/>.</summary>
    internal bool IsHeld { get; init; }
    internal bool IsHeldUnknown { get; init; }

    /// <summary>For tests: what happens in the folder while this one is at work.</summary>
    internal Action? Received { get; set; }

    /// <summary>About how many characters to read before the rest is left for the next run. Receipts are too large to have them all in memory.</summary>
    internal long Limit { get; init; } = long.MaxValue;

    /// <summary>Files are left that weren't read, which counts as if they hadn't arrived yet.</summary>
    internal bool IsMore { get; private set; }

    /// <summary>The whole folder was looked at.</summary>
    internal bool IsRead { get; private set; }

    /// <summary>No file is left of the kind from before.</summary>
    internal bool IsClean { get; private set; }
    internal bool HasCleaned { get; private set; }

    /// <summary>One of this PC's files isn't there any more, or is damaged, so all of it has to be written again.</summary>
    internal bool IsNewFileGone { get; private set; }

    /// <summary>Those of this PC that stay damaged.</summary>
    internal List<string> Damaged { get; } = [];
    internal string? Waiting { get; private set; }

    /// <summary>The data that this PC had when the job began, or null while it isn't a part of what is in the folder yet.</summary>
    internal string? OwnEdition { get; init; }

    /// <summary>The last there is in the folder, or that of this PC.</summary>
    internal string Edition { get; set; } = Storage.Edition.First;

    /// <summary>It was sent once, or came from there, so files of it have to be there.</summary>
    internal bool IsEditionSent { get; init; }

    /// <summary>None of its files are there any more: OneDrive shows only a part of the folder, or somebody emptied it.</summary>
    internal bool IsEditionGone { get; private set; }
    internal bool IsTimeToCleanEditions { get; init; }

    /// <summary>What this PC has was deleted on another one, by a reset or by going back to a snapshot.</summary>
    public bool Replaces => OwnEdition is not null && Storage.Edition.IsAfter(Edition, OwnEdition);

    /// <summary>A file of later data is there that can't be followed yet, such as one that isn't here in full.</summary>
    internal bool IsEditionComing => Storage.Edition.IsAfter(_coming, Edition);
    private string _coming = Storage.Edition.First;

    private void WaitForEdition(string edition) => _coming = Storage.Edition.IsAfter(edition, _coming) ? edition : _coming;

    /// <summary>Those that this PC has in its database and shares.</summary>
    internal IReadOnlyList<string> Snapshots { get; init; } = [];
    internal IReadOnlySet<string> SnapshotsGone { get; init; } = new HashSet<string>();
    internal (string Id, byte[] Key, byte[] State, IReadOnlyList<Change> Content)? SnapshotToWrite { get; init; }

    /// <summary>Of <see cref="Snapshots"/>, those that the folder doesn't have. Empty also when it can't be written to.</summary>
    internal IReadOnlyList<string> MissingSnapshots { get; private set; } = [];

    internal int CombineFrom { get; init; } = int.MaxValue;

    /// <summary>The files that hold too much to be combined, though they are small: the next job doesn't read them again for it.</summary>
    internal HashSet<string> TooLarge { get; init; } = [];
    internal CombinedFiles? ToRemove { get; init; }

    /// <summary>What was made of many small files now.</summary>
    internal CombinedFiles? CombinedFile { get; private set; }
    internal Removal Removal { get; private set; }

    /// <summary>The files that were there when the job began, and the one it wrote, for <see cref="SyncFolder.HasNews"/>.</summary>
    public IReadOnlySet<string> Names => _names;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    internal static IEnumerable<string> AllNames(string folder) =>
        DataFiles(folder).Concat(Directory.EnumerateFiles(folder, SyncSeal.Pattern)).Select(f => NameOf(folder, f));

    public void Run()
    {
        if (!Directory.Exists(folder))
        {
            Waiting = "The sync folder can't be found.";
            return;
        }
        try
        {
            // First, so that what arrives meanwhile counts as new.
            _names.UnionWith(AllNames(folder));
            FindSeal();
            Receive();
            IsRead = true;
            Received?.Invoke();
            if (!IsLocked)
                LookAgain();
            if (!IsLocked)
                GoOn();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Waiting = "The sync folder can't be read.";
            // Without knowing whether it is encrypted, nothing may go there.
            return;
        }
        var isHeld = IsHeld && Seal?.Key is null && !(IsHeldUnknown && Seal is not null);
        if (!IsLocked && isHeld)
            Waiting ??= "Nothing is sent to the sync folder until you say whether to encrypt it. Settings asks you about it.";
        if (!IsLocked && IsEditionGone && !Replaces)
            Waiting = EditionMissing;
        // What this PC would send is of data that is gone, or may belong with data that is about to arrive.
        if (IsLocked || IsReadOnly || isHeld || Replaces || IsEditionGone || (OwnEdition is null && IsEditionComing))
            return;
        try
        {
            Send();
            IsSent = true;
            // What is old was decided by the note there was when the new files were written.
            if (isTimeToClean && Seal == _lastSeal)
                Clean();
            if (IsTimeToCleanEditions && OwnEdition == Edition)
                CleanEditions();
            if (Seal == _lastSeal && OwnEdition == Edition)
            {
                if (ToRemove is not null)
                    Removal = RemoveCombined(ToRemove);
                Combine();
            }
            ShareSnapshots();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Waiting ??= "Changes couldn't be saved to the sync folder.";
        }
    }

    internal static IEnumerable<string> DataFiles(string folder) => DeviceFolders(folder).SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl"));

    // Not one that leads somewhere else, as files are removed there too. What OneDrive hasn't downloaded yet is no such link.
    private static IEnumerable<string> DeviceFolders(string folder) => Directory.EnumerateDirectories(folder, DevicePrefix + "*").Where(IsHere);

    private static bool IsHere(string folder) => new DirectoryInfo(folder).LinkTarget is null;

    /// <summary>The notes in the folder, and what is known of those that haven't arrived in full.</summary>
    internal static (List<SyncSeal> Seals, List<SyncSeal> Coming) Notes(string folder) => Notes(folder, out _);

    private static (List<SyncSeal> Seals, List<SyncSeal> Coming) Notes(string folder, out List<(string File, SyncSeal Seal)> files)
    {
        files = [];
        var (seals, coming) = (new List<SyncSeal>(), new List<SyncSeal>());
        foreach (var file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, SyncSeal.Pattern) : [])
        {
            try
            {
                if (JsonSerializer.Deserialize<SyncSeal>(File.ReadAllText(file), Json) is { IsComplete: true } seal)
                {
                    seals.Add(seal);
                    files.Add((file, seal));
                    continue;
                }
            }
            catch (JsonException)
            {
            }
            if (SyncSeal.Expected(file) is { } expected)
                coming.Add(expected);
        }
        return (seals, coming);
    }

    internal static void Write(string folder, SyncSeal seal)
    {
        var path = Path.Combine(folder, seal.FileName);
        var written = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            SharedFiles.Write(path, () =>
            {
                File.WriteAllText(written, JsonSerializer.Serialize(seal, Json));
                File.Move(written, path, overwrite: true);
            });
        }
        catch
        {
            try
            {
                File.Delete(written);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The cleanup finds it.
            }
            throw;
        }
    }

    private void FindSeal()
    {
        var (seals, coming) = Notes(folder);
        _areNotesGone = AreNotesGone(seals.Concat(coming));
        if (ahead is { IsExpected: true })
            coming.Add(ahead);
        var newest = SyncSeal.Last(ahead is { IsExpected: false } ? seals.Append(ahead) : seals);
        // Otherwise older than what is known already, which hasn't arrived here in the folder or was removed.
        if (newest is not null && newest.IsAfter(_lastSeal))
            Seal = newest;
        // OneDrive can be about to show them again, which settles it. Until then nothing goes there.
        if (_areNotesGone && SyncSeal.Last(seals.Where(IsUnknown)) is { } anew && Seal is not null && !anew.IsAfter(Seal) && anew != Seal)
        {
            (Seal, IsSetUpAgain, SeesReset) = (anew, true, true);
            coming.RemoveAll(s => s == ahead);
        }
        // That files are readable again has to come from somebody who could read them, and with the last key there was: whoever knows only one from
        // before may have been shut out since. A PC that doesn't have that key can't tell, and the user is asked. One that went along with
        // "readable again" once needs no proof for what was before that.
        LastKey = SyncSeal.Last(seals.Where(s => s.Key is not null).Append(LastKey));
        IsUnproven = NeedsAnswer();
        IsLocked = Seal is not null && (Seal.NeedsNewerApp || IsUnproven || (Seal.Key is { } key && !keys.ContainsKey(key)));
        if (IsLocked)
        {
            Ahead = Seal;
            Waiting = Seal!.NeedsNewerApp ? "A newer version of the app encrypted the sync folder. Update the app on this PC."
                : IsUnproven ? Unproven : IsSetUpAgain ? "The sync folder was set up again on another PC. Enter its passphrase in Settings." : "The sync folder is encrypted. Enter its passphrase in Settings.";
        }
        foreach (var expected in coming)
            WaitFor(expected);
    }

    private bool IsUnknown(SyncSeal seal) => seal.Key is { } key && !keys.ContainsKey(key);

    private const string Unproven = "The sync folder may not be encrypted any more. Settings asks you about it.";

    // It can stay like this, such as when that folder was emptied once more. Connecting it again is the way out, as that forgets the signs.
    private const string MaybeSetUpAgain = "The sync folder may have been set up again on another PC. If this stays after OneDrive has finished, choose the same folder again in Settings.";

    // Encrypting it is the way out here, as what was seen of that file is remembered.
    private const string EncryptedFileMissing = "An encrypted file from another PC hasn't arrived yet. If this stays after OneDrive has finished, encrypt the sync folder in Settings.";

    private const string EditionMissing = "The files with your data aren't in the sync folder. It may have been emptied. If this stays after OneDrive has finished, choose the same folder again in Settings.";

    private const string NotHereYet = "The sync folder is encrypted, and what is needed to read it hasn't arrived yet.";

    private bool NeedsAnswer() => Seal is { NeedsNewerApp: false, Key: null } && Seal != _lastSeal && LastKey is { Key: { } last } && (_lastSeal is null || _lastSeal.Key is not null || LastKey.IsAfter(_lastSeal))
            && !(keys.TryGetValue(last, out var signer) && SyncEncryption.IsSigned(Seal, [signer]));

    // With what the user decided before the app was stopped, after the same look at the folder as the first time.
    private void GoOn()
    {
        if (next is null || !next.IsAfter(Seal))
            return;
        var job = new SealJob(folder, Seal, null, Unclear, keys, next);
        if (next.Key is null || keys.ContainsKey(next.Key))
            job.Run();
        if (job.IsWritten)
            Seal = next;
        // Others may have seen the note already, so nothing readable goes out until it is settled.
        else if (Seal?.Key is null)
            (IsLocked, Waiting) = (true, Waiting ?? "The encryption of the sync folder is being changed. Something from another PC hasn't arrived yet.");
        else
            IsNextOver = true;
    }

    // Reading the files can take long, and nothing may go out the old way once the folder has changed.
    private void LookAgain()
    {
        // A file can be there before its note. The notes come last, as OneDrive may have to fetch the files first.
        var lines = DataFiles(folder).Where(f => !_seen.Contains(f)).ToList().ConvertAll(f => (Name: NameOf(f), Line: FirstLine(f)));
        var (seals, coming) = Notes(folder);
        _areNotesGone = AreNotesGone(seals.Concat(coming));
        foreach (var note in seals.Concat(coming))
            WaitFor(note);
        foreach (var (name, line) in lines)
            WaitForWhatItNeeds(name, line);
        // The files can tell of a key whose note is gone.
        if (!IsLocked && NeedsAnswer())
            (IsLocked, IsUnproven, Ahead, Waiting) = (true, true, Seal, Unproven);
        // One seen earlier, of which nothing more has come since. A note that is new here settles it.
        if (!IsLocked && Seal?.Key is null && Seal == _lastSeal && Unclear.Count > 0)
            (IsLocked, Waiting) = (true, Waiting ?? EncryptedFileMissing);
        // OneDrive can bring an old note back too.
        HasOldFiles |= Seal is not null && seals.Any(s => Seal.IsAfter(s));
        if (!IsLocked && _areNotesGone && WasSetUpAgain)
            WaitForReset();
        // Removed by somebody. Without it no other PC could open the files.
        // Not one that says "readable" while the user is asked about just that.
        if (!IsLocked && Seal is not null && Seal == _lastSeal && !seals.Contains(Seal) && (!IsHeld || IsHeldUnknown))
            Write(folder, Seal);
    }

    private void Receive()
    {
        // The latest data first, so that nothing is taken in that it replaces.
        var files = DataFiles(folder).OrderByDescending(Storage.Edition.Of, StringComparer.Ordinal).ThenBy(f => f, StringComparer.Ordinal).ToList();
        _seen.UnionWith(files);
        // Of the first one a folder can have had no files yet: a new device has nothing to send.
        IsEditionGone = OwnEdition is not null && (Edition == Storage.Edition.First ? applied.Count > 0 : IsEditionSent) && !files.Any(f => Storage.Edition.Of(f) == Edition);
        // OneDrive can bring one long after the rest was cleaned up.
        HasOldFiles = Seal is not null && HalfWritten().Any(IsAbandoned);
        HasOther = HalfWritten().Any() || files.Any(f => !TryHeadOf(NameOf(f), f, out var head) || head?.Key != Seal?.Key);
        var read = 0L;
        foreach (var file in files)
        {
            var name = NameOf(file);
            // One of data that was replaced is as good as taken in.
            if (applied.Contains(name) || IsReplaced(name))
            {
                Unclear.Remove(name);
                // Only where there was a change of kind.
                if (Seal is not null && TryHeadOf(name, file, out var known))
                {
                    if (known is not null)
                        WaitFor(SyncSeal.Expected(known.Number, known.Key));
                    HasOldFiles |= known?.Key != Seal.Key;
                }
                continue;
            }
            if (read >= Limit)
            {
                IsMore = true;
                // What it says about the encryption counts already.
                if (!TryHeadOf(name, file, out var later))
                    WaitForWhatItNeeds(name, FirstLine(file));
                else if (later is not null)
                {
                    Unclear.Remove(name);
                    WaitFor(SyncSeal.Expected(later.Number, later.Key));
                }
                continue;
            }
            // A file still on its way (OneDrive paused, or offline) fails to read or is cut short.
            // It's tried again next time, and since order doesn't matter the files after it needn't wait.
            var changes = TryRead(file, out var head, out var edition);
            // What says how the folder is encrypted can arrive after the first files. Until then nothing goes there.
            if (head is not null)
                WaitFor(SyncSeal.Expected(head.Number, head.Key));
            if (head is not null || changes is not null)
                Unclear.Remove(name);
            if (changes is null)
                WaitForEdition(Storage.Edition.Of(name));
            // By its name it was something else.
            if (changes is not null && Storage.Edition.IsAfter(Edition, edition))
                continue;
            if (changes is not null && Storage.Edition.IsAfter(edition, Edition))
            {
                // That deletes all there is here, so it has to come from somebody who has the key, where there is one. Who wrote it before the folder
                // was encrypted writes it again.
                if (head?.Key != Seal?.Key)
                {
                    WaitForEdition(edition);
                    Waiting ??= NotHereInFull;
                    continue;
                }
                Edition = edition;
                Files.Clear();
                read = 0;
            }
            if (changes is not null)
            {
                Files.Add((name, changes, head?.Key));
                read += changes.Sum(c => (long)(c.Value?.Length ?? 0));
            }
            else if (head is not null && !keys.ContainsKey(head.Key))
            {
                if (Seal is not null && !SyncSeal.Expected(head.Number, head.Key).IsAfter(Seal))
                {
                    // Who follows a new key sends everything again, so nothing is missing once that PC has a later file with it. Until then its
                    // last changes can be in this one only, as after it was offline.
                    if (files.Any(f => Path.GetDirectoryName(f) == Path.GetDirectoryName(file) && string.CompareOrdinal(f, file) > 0 && TryHeadOf(NameOf(f), f, out var later) && later?.Key == Seal.Key))
                        HasOthersOldFiles = true;
                    else
                        Waiting ??= "Something from another PC can't be read yet. Open and unlock the app there.";
                }
                else
                    Waiting ??= NotHereYet;
            }
            else
            {
                Waiting ??= NotHereInFull;
                // It can be the first sign that the folder is encrypted, and it can have arrived by now.
                if (head is null)
                    WaitForWhatItNeeds(name, FirstLine(file));
            }
        }
    }

    private const string NotHereInFull = "Some changes from another PC haven't arrived yet.";

    private bool IsReplaced(string file) => Storage.Edition.IsAfter(Edition, Storage.Edition.Of(file));

    // The files of data that was reset or replaced. All PCs leave them alone, and one that was away meanwhile finds the later ones.
    private void CleanEditions()
    {
        // Not while nothing would tell the others.
        if (!DataFiles(folder).Any(f => Storage.Edition.Of(f) == Edition))
            return;
        foreach (var file in DataFiles(folder).Concat(HalfWritten().Where(f => f.Contains(".jsonl", StringComparison.Ordinal) && IsAbandoned(f))).Where(IsReplaced).ToList())
            SharedFiles.Delete(file);
    }

    private IEnumerable<string> HalfWritten() => DeviceFolders(folder).SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl.tmp")).Concat(Directory.EnumerateFiles(folder, SyncSeal.Pattern + ".*.tmp"));

    private static bool IsAbandoned(string file) => DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > SyncFolder.CleanupDelay;

    private string NameOf(string file) => NameOf(folder, file);

    internal static string NameOf(string folder, string file) => Path.GetRelativePath(folder, file).Replace('\\', '/');

    internal static string? FirstLine(string file)
    {
        try
        {
            return File.ReadLines(file).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WaitForWhatItNeeds(string name, string? firstLine)
    {
        if (SyncEncryption.HeadOf(firstLine) is { } head)
        {
            Unclear.Remove(name);
            WaitFor(SyncSeal.Expected(head.Number, head.Key));
        }
        else if ((_areNotesGone || Seal?.Key is null) && SyncEncryption.IsUnclear(firstLine))
        {
            var isMarked = Seal?.Key is null && SyncEncryption.IsMarked(firstLine);
            if (isMarked)
                Unclear.Add(name);
            // Also where the files were readable: they may not be any more, and this can be out of sight again next time.
            if (_areNotesGone && !IsLocked)
                WaitForReset();
            if (Seal?.Key is not null)
                return;
            if (isMarked)
                Waiting = EncryptedFileMissing;
            IsLocked = true;
            Waiting ??= NotHereInFull;
        }
    }

    // False for a file that isn't here in full, which looks like a readable one at first.
    private bool TryHeadOf(string name, string file, out SyncEncryption.Head? head)
    {
        if (headOfFile.TryGetValue(name, out head))
            return true;
        var line = FirstLine(file);
        head = SyncEncryption.HeadOf(line);
        if (head is null && !SyncEncryption.IsReadable(line))
            return false;
        headOfFile[name] = head;
        return true;
    }

    private void WaitFor(SyncSeal expected)
    {
        if (expected.Key is not null && expected.IsAfter(LastKey))
            LastKey = expected;
        if (!expected.IsAfter(Seal) || !expected.IsAfter(Ahead))
        {
            // The first sign that the folder was set up again: a file, or a note that isn't here in full.
            if (_areNotesGone && !IsLocked && IsUnknown(expected))
                WaitForReset();
            return;
        }
        // Written here, before the app was stopped: GoOn puts the note back.
        if (next is not null && expected.IsSameKey(next) && keys.ContainsKey(next.Key!))
            return;
        Ahead = expected;
        // When it waits for the user already, that can be answered meanwhile.
        if (!IsLocked)
            Waiting = NotHereYet;
        IsLocked = true;
    }

    private List<Change>? TryRead(string file, out SyncEncryption.Head? head) => TryRead(file, out head, out _);

    private List<Change>? TryRead(string file, out SyncEncryption.Head? head, out string edition)
    {
        (head, edition) = (null, Storage.Edition.First);
        try
        {
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            head = SyncEncryption.HeadOf(lines.FirstOrDefault());
            if (head is not null)
            {
                if (!keys.TryGetValue(head.Key, out var key) || SyncEncryption.Decrypt(lines, key) is not { } text)
                    return null;
                lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }
            if (lines.Length == 0 || JsonSerializer.Deserialize<EndMark>(lines[^1], Json) is not { End: { } count } end || count != lines.Length - 1 || !Storage.Edition.IsValid(end.Edition ?? Storage.Edition.First))
                return null;
            edition = end.Edition ?? Storage.Edition.First;
            return lines[..^1].Select(l => JsonSerializer.Deserialize<Change>(l, Json)!).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Send()
    {
        // A reset is sent also when it left nothing to send.
        if (outbox.Count == 0 && (IsEditionSent || Edition == Storage.Edition.First))
            return;
        SentFile = WriteFile(outbox);
    }

    // Returns its name.
    private string WriteFile(IReadOnlyCollection<Change> changes)
    {
        var own = Path.GetFullPath(Path.Combine(folder, ownName));
        SharedFiles.CreateDirectory(own);
        // No PC would read it there.
        if (!IsHere(own))
            throw new IOException("This PC's folder leads somewhere else.");
        var number = Directory.EnumerateFiles(own, "*.jsonl")
            .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f).Split('-')[0], CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max() + 1;

        // Written under a name nobody reads and then renamed, so a half-written file is never picked
        // up. The last line counts the others, which catches one OneDrive delivered in part.
        var text = new StringBuilder();
        foreach (var change in changes)
            text.Append(JsonSerializer.Serialize(change, Json)).Append('\n');
        text.Append(JsonSerializer.Serialize(new EndMark(changes.Count, Edition == Storage.Edition.First ? null : Edition), Json)).Append('\n');
        var name = $"{number.ToString("D6", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..8]}{(Edition == Storage.Edition.First ? "" : "-" + Edition)}.jsonl";
        var path = Path.Combine(own, name);
        var written = Seal?.Key is { } key ? SyncEncryption.Encrypt(text.ToString(), keys[key], Seal.Number) : text.ToString();
        SharedFiles.Write(path, () =>
        {
            File.WriteAllText(path + ".tmp", written, new UTF8Encoding(false));
            File.Move(path + ".tmp", path, overwrite: false);
        });
        _names.Add($"{ownName}/{name}");
        return $"{ownName}/{name}";
    }

    // They are only named here: reading one would have OneDrive download it.
    private void ShareSnapshots()
    {
        var own = Path.Combine(folder, SnapshotFile.FolderName);
        if (Directory.Exists(own) && !IsHere(own))
            return;
        foreach (var file in SharedFiles.Snapshots(folder).Where(f => SnapshotsGone.Contains(Path.GetFileNameWithoutExtension(f))))
            SharedFiles.Delete(file);
        if (Directory.Exists(own))
        {
            foreach (var file in Directory.EnumerateFiles(own, "*" + SnapshotFile.Extension + ".tmp").Where(IsAbandoned).ToList())
                SharedFiles.Delete(file);
        }
        if (SnapshotToWrite is var (id, key, state, content) && SnapshotFile.PathOf(folder, id) is var path && !SharedFiles.Exists(path))
        {
            SharedFiles.CreateDirectory(own);
            SharedFiles.Write(path, () => SnapshotFile.Write(path, id, key, state, content));
        }
        MissingSnapshots = Snapshots.Where(s => !SharedFiles.Exists(SnapshotFile.PathOf(folder, s))).ToList();
    }

    // Many small files of this PC become one. Only those that were taken in here, so that all of it can be written again should anything go wrong, and of the
    // data and the kind that the folder has now. Nobody has to know: who has the small ones finds nothing new in it, and who doesn't needs only this one.
    private void Combine()
    {
        var own = Path.Combine(folder, ownName);
        if (CombineFrom == int.MaxValue || !Directory.Exists(own) || !IsHere(own))
            return;
        // The smallest first. Large ones, such as receipts, stay as they are, or they would be sent again and again.
        var small = Directory.EnumerateFiles(own, "*.jsonl").Where(f => applied.Contains(NameOf(f)) && !TooLarge.Contains(NameOf(f)) && Storage.Edition.Of(f) == Edition)
            .Select(f => (File: f, Size: new FileInfo(f).Length)).Where(f => f.Size < Limit / 2).OrderBy(f => f.Size).ThenBy(f => f.File, StringComparer.Ordinal).ToList();
        if (small.Count < CombineFrom)
            return;
        var (size, old, changes, isFull) = (0L, new List<string>(), new List<Change>(), false);
        foreach (var file in small)
        {
            if (TryRead(file.File, out var head, out var edition) is not { } read || head?.Key != Seal?.Key || edition != Edition)
                continue;
            // As it is when read: an encrypted file is compressed, and can hold many times its own size.
            var length = read.Sum(c => 150L + (c.Value?.Length ?? 0));
            if (length >= Limit / 2)
            {
                TooLarge.Add(NameOf(file.File));
                continue;
            }
            if (isFull = (size += length) > Limit)
                break;
            old.Add(NameOf(file.File));
            changes.AddRange(read);
        }
        // Mostly files that can't be read: not worth it, and it would be tried again at every sync.
        if (old.Count > 1 && (isFull || old.Count >= CombineFrom / 2))
        {
            var merged = Merge(changes);
            CombinedFile = new CombinedFiles(WriteFile(merged), old);
            // Taken in here like any other: OneDrive, or another PC in the same subfolder, can have put more into one since it was read.
            Files.Add((CombinedFile.File, merged, Seal?.Key));
        }
    }

    /// <summary>What counts of these, whoever takes them in and whatever they have already.</summary>
    internal static List<Change> Merge(IEnumerable<Change> changes) => changes.GroupBy(c => c.Entry).SelectMany(of =>
    {
        var last = of.MaxBy(c => c.Stamp, StringComparer.Ordinal)!;
        // What was in a file that was emptied is still needed where another PC put it back (StateStore.Apply).
        return last is { Kind: StateStore.Content, Value: null } && of.Where(c => c.Value is not null).MaxBy(c => c.Stamp, StringComparer.Ordinal) is { } content ? [content, last] : new[] { last };
    }).ToList();

    // Only what is in the one that replaces them, as both are in the folder now. Another PC can use the same subfolder, and OneDrive can have changed something.
    private Removal RemoveCombined(CombinedFiles combined)
    {
        var path = Path.Combine(folder, combined.File);
        var isThere = File.Exists(path) && IsHere(Path.GetDirectoryName(path)!);
        if (!isThere || TryRead(path, out _) is not { } all)
        {
            // It is there and OneDrive can't hand it over, such as when the PC is offline.
            if (isThere && FirstLine(path) is null && new FileInfo(path).Length > 0)
                return Removal.Waits;
            foreach (var file in combined.Old.Select(o => Path.Combine(folder, o)))
            {
                if (!File.Exists(file))
                    return Removal.Lost;
                if (TryRead(file, out _) is null)
                    return FirstLine(file) is null && new FileInfo(file).Length > 0 ? Removal.Waits : Removal.Lost;
            }
            // The other devices would wait for the rest of it for good.
            if (isThere)
                SharedFiles.Delete(path);
            return Removal.Dropped;
        }
        var last = all.GroupBy(c => c.Entry).ToDictionary(g => g.Key, g => g.Select(c => c.Stamp).Max(StringComparer.Ordinal)!);
        // What is in a file counts also when it was emptied later, as in Merge.
        var contents = all.Where(c => c is { Kind: StateStore.Content, Value: not null }).Select(c => c.Entry).ToHashSet();
        foreach (var file in combined.Old.Select(o => Path.Combine(folder, o)).Where(File.Exists))
        {
            // One that is left is combined the next time.
            if (TryRead(file, out _)?.All(c => last.TryGetValue(c.Entry, out var stamp) && string.CompareOrdinal(c.Stamp, stamp) <= 0
                && (c is not { Kind: StateStore.Content, Value: not null } || contents.Contains(c.Entry))) == true)
                SharedFiles.Delete(file);
        }
        return Removal.Done;
    }

    // The files from before the folder was encrypted, or encrypted with another key. Only those whose changes were taken in here
    // before all of it was sent again. One that can't be read here is left, as it may be the only place with what is in it.
    private void Clean()
    {
        HasCleaned = true;
        // One of this PC's own that stays in pieces would have the others wait for the rest for good. What is in it can be newer than all that
        // was written again, so that is done once more before it goes.
        Damaged.AddRange(applied.Where(n => n.StartsWith(ownName + "/", StringComparison.Ordinal)).Where(n => IsDamaged(Path.Combine(folder, n))));
        if (Damaged.Except(covered).Any())
        {
            IsNewFileGone = true;
            return;
        }
        // Not while one of those that replace them is out of sight or in pieces.
        foreach (var file in newFiles.Select(n => Path.Combine(folder, n)))
        {
            // Nobody looks for it behind a link.
            var isThere = File.Exists(file) && IsHere(Path.GetDirectoryName(file)!);
            if (isThere && TryRead(file, out _) is not null)
                continue;
            IsNewFileGone = !isThere;
            return;
        }
        var isAnyLeft = false;
        foreach (var file in DataFiles(folder).ToList())
        {
            var name = NameOf(file);
            var isKnown = TryHeadOf(name, file, out var head);
            var isCovered = Damaged.Contains(name);
            if (isKnown && head?.Key == Seal?.Key && !isCovered)
                continue;
            // Read in full once more: OneDrive can be in the middle of bringing it back, and then it may hold more than it does now.
            if (isCovered || IsReplaced(name) || (isKnown && applied.Contains(name) && TryRead(file, out _) is not null))
                SharedFiles.Delete(file);
            else
                isAnyLeft = true;
        }
        // Half-written ones, from when a PC was stopped or the disk was full. What is in them was never taken off that PC's list, so it is sent again.
        foreach (var file in HalfWritten().ToList())
        {
            if (IsAbandoned(file))
                SharedFiles.Delete(file);
            else
                isAnyLeft = true;
        }
        if (isAnyLeft)
            return;
        // Notes about keys that no file needs any more. With the old passphrase one of them would still give away what OneDrive kept.
        // Nor does a file that arrives later need one: it is taken in by the PCs that kept its key, and its writer sends all it has again.
        Notes(folder, out var notes);
        // By the name it was found under: OneDrive can have renamed a copy.
        foreach (var (file, _) in notes.Where(n => Seal!.IsAfter(n.Seal)))
            SharedFiles.Delete(file);
        IsClean = true;
    }

    // Not one whose key is gone, as nobody can tell then. And it gets an hour to be whole again.
    private bool IsDamaged(string file) => File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromHours(1)
        && TryRead(file, out var head) is null && (head is null || keys.ContainsKey(head.Key));

    internal sealed record EndMark(int? End, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Edition = null);
}
