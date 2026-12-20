using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FinanceTracker.Storage;

/// <param name="Received">Changes from other PCs that made a difference here.</param>
/// <param name="Waiting">Why not everything came across yet, or null.</param>
public sealed record SyncResult(IReadOnlyList<Change> Received, string? Waiting);

/// <summary>
/// Shares data between the user's PCs through a folder OneDrive keeps in step.
///
/// The database itself never goes there: OneDrive copies whole files and knows nothing of SQLite,
/// so two PCs writing one file would leave two copies nobody can merge. Instead each PC has its own
/// subfolder of numbered change files. A file is written once by one PC and never touched again, so
/// no file ever has two writers.
///
/// Two PCs can still share a subfolder, when the database was copied or a disk cloned, and one PC can be
/// behind its own, when a backup was put back. So a PC also reads what it doesn't remember writing in its
/// own subfolder, and no two files ever get the same name.
/// </summary>
public sealed class SyncFolder(StateStore store)
{
    private const string FolderMeta = "syncFolder", KeysMeta = "syncKeys", SealMeta = "syncSeal", CleanupMeta = "syncCleanup";
    private const string DevicePrefix = "device-";

    /// <summary>How long the new files are there before the old ones go, so that OneDrive has had time to send them.</summary>
    public static readonly TimeSpan CleanupDelay = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string? Path => store.GetMeta(FolderMeta);

    /// <summary>How a key is kept on this PC, and read again. The Windows app has Windows encrypt it for the user's account.</summary>
    public Func<byte[], byte[]> Protect { private get; set; } = key => key;
    public Func<byte[], byte[]> Unprotect { private get; set; } = key => key;

    /// <summary>The folder is encrypted with a key this PC doesn't have yet. Nothing is sent meanwhile.</summary>
    public SyncSeal? Locked { get; private set; }

    /// <summary>Whether what this PC writes to the folder is encrypted.</summary>
    public bool IsEncrypted => Seal?.Key is not null;

    /// <summary>Files from before the folder was encrypted, or from before it no longer was, are still there.</summary>
    public bool HasOldFiles => store.GetMeta(CleanupMeta) is not null;

    // What the folder said last. Null until it has been looked at.
    private SyncSeal? Seal => store.GetMeta(SealMeta) is { } saved ? JsonSerializer.Deserialize<SyncSeal>(saved, Json) : null;

    /// <summary>Starts syncing with a folder: everything here goes there, and the other way round.</summary>
    public void Connect(string folder)
    {
        Directory.CreateDirectory(folder);
        store.QueueEverything();
        Forget();
        store.SetMeta(FolderMeta, folder);
    }

    /// <summary>Stops syncing. The folder's files stay, for the other PCs.</summary>
    public void Disconnect()
    {
        store.SetMeta(FolderMeta, null);
        store.ClearOutbox();
        Forget();
    }

    // The keys stay: connected to the same folder again, nobody has to be asked.
    private void Forget()
    {
        store.SetMeta(SealMeta, null);
        store.SetMeta(CleanupMeta, null);
        Locked = null;
    }

    // ------------------------------------------------------------------ encryption

    /// <summary>The number for a new note in the folder: above all there are.</summary>
    public int NextNumber() => SyncJob.Seals(Path!).Select(s => s.Number).Append(Seal?.Number ?? 0).Max() + 1;

    // Another PC can have encrypted the folder, or changed the passphrase, since the last sync. Without that key, what is decided here
    // would shut the two out from each other.
    private bool KnowsTheFolder(Dictionary<string, SyncKey> keys) => SyncJob.Seals(Path!).Append(Seal).OfType<SyncSeal>().All(s => s.Key is null || !s.IsAfter(Seal) && s != Seal || keys.ContainsKey(s.Key));

    /// <summary>
    /// From now on the folder's files are encrypted with this key. All of this PC's data goes there again, and the files
    /// there were before are removed a while after. Other PCs are asked for the passphrase.
    /// </summary>
    /// <returns>False when another PC has just encrypted it: sync first, and enter that passphrase.</returns>
    public bool Encrypt(SyncSeal seal, SyncKey key)
    {
        if (!KnowsTheFolder(Keys()))
            return false;
        SyncJob.Write(Path!, seal);
        Keep(key);
        Switch(seal);
        return true;
    }

    /// <summary>The key of a folder that another PC encrypted.</summary>
    public void Unlock(SyncSeal seal, SyncKey key)
    {
        Keep(key);
        Switch(seal);
    }

    /// <summary>The files are readable again, on every PC.</summary>
    /// <returns>False as for <see cref="Encrypt"/>.</returns>
    public bool StopEncrypting()
    {
        var keys = Keys();
        if (Seal is not { Key: not null } || !KnowsTheFolder(keys))
            return false;
        var seal = SyncEncryption.Off(keys.Values, NextNumber());
        SyncJob.Write(Path!, seal);
        Switch(seal);
        return true;
    }

    // Everything is written anew. What other PCs wrote is in it too, as far as it has arrived, so their old files can go as well.
    private void Switch(SyncSeal seal)
    {
        store.QueueEverything(isSameFolder: true);
        store.SetMeta(SealMeta, JsonSerializer.Serialize(seal, Json));
        store.SetMeta(CleanupMeta, "");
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

    /// <summary>All three steps at once, for callers that don't mind waiting on the folder.</summary>
    public SyncResult Sync()
    {
        if (Prepare() is not { } job)
            return new SyncResult([], null);
        job.Run();
        return Finish(job);
    }

    /// <summary>What to look for and what to send; null when sync is off.</summary>
    public SyncJob? Prepare()
    {
        if (Path is not { } folder)
            return null;
        var (last, changes) = store.ReadOutbox();
        var isTimeToClean = long.TryParse(store.GetMeta(CleanupMeta), out var since) && store.Now.ToUnixTimeSeconds() - since >= CleanupDelay.TotalSeconds;
        return new SyncJob(folder, DevicePrefix + store.DeviceId, store.AppliedFiles(), changes, last, Seal, Keys(), isTimeToClean);
    }

    /// <summary>Takes in what the job read, once it has run.</summary>
    public SyncResult Finish(SyncJob job)
    {
        var received = new List<Change>();
        // Switched to another folder, or off, while the job ran.
        if (job.Folder != Path)
            return new SyncResult(received, null);
        // Encrypted, or something else, here while the job ran: that is newer than what the job found.
        var isStillSo = job.Seal == Seal || (job.Seal is { } found && found.IsAfter(Seal));
        // What came in a file of the old kind goes on in a new one, so that the old one can be removed.
        var keyNow = isStillSo ? job.Seal?.Key : Seal?.Key;
        var hasOld = false;
        foreach (var (name, changes, keyId) in job.Files)
        {
            var isOld = !job.IsLocked && keyId != keyNow;
            received.AddRange(store.Apply(changes, name, passOn: isOld));
            hasOld |= isOld;
        }
        if (job.IsSent)
            store.RemoveFromOutbox(job.LastNumber);
        if (job.SentFile is { } sent)
            store.Apply([], sent);

        if (isStillSo)
        {
            Locked = job.IsLocked ? job.Seal : null;
            if (!job.IsLocked && job.Seal is { } seal && seal != Seal)
            {
                // Found for the first time after connecting, everything that went there just now was written in its way already.
                if (Seal is null)
                {
                    store.SetMeta(SealMeta, JsonSerializer.Serialize(seal, Json));
                    store.SetMeta(CleanupMeta, "");
                }
                else
                {
                    Switch(seal);
                }
            }
        }
        // Timed from when all of it was sent.
        if (hasOld)
            store.SetMeta(CleanupMeta, "");
        else if (isStillSo && job.IsClean)
            store.SetMeta(CleanupMeta, null);
        else if (isStillSo && job.HasCleaned)
            // Something is left that can't be read here. Another look in a while.
            store.SetMeta(CleanupMeta, store.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        else if (store.GetMeta(CleanupMeta) == "" && job.IsSent && store.ReadOutbox().Changes.Count == 0)
            store.SetMeta(CleanupMeta, store.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return new SyncResult(received, job.Waiting);
    }
}

/// <summary>
/// The part of a sync that touches the folder. It works on copies and never on the database, so it
/// can run in the background: reading a file OneDrive hasn't downloaded yet can take a while.
/// </summary>
public sealed class SyncJob(string folder, string ownName, IReadOnlySet<string> applied, IReadOnlyList<Change> outbox, long lastNumber,
    SyncSeal? lastSeal, IReadOnlyDictionary<string, SyncKey> keys, bool isTimeToClean)
{
    private const string DevicePrefix = "device-";

    private readonly SyncSeal? _lastSeal = lastSeal;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal string Folder => folder;
    internal long LastNumber => lastNumber;
    internal bool IsSent { get; private set; }

    /// <summary>The file this run wrote, which needn't be read back.</summary>
    internal string? SentFile { get; private set; }
    internal List<(string Name, List<Change> Changes, string? KeyId)> Files { get; } = [];

    /// <summary>What the folder says about its files.</summary>
    internal SyncSeal? Seal { get; private set; } = lastSeal;

    /// <summary>It is encrypted, and this PC can't read it.</summary>
    internal bool IsLocked { get; private set; }

    /// <summary>No file is left of the kind from before.</summary>
    internal bool IsClean { get; private set; }
    internal bool HasCleaned { get; private set; }
    internal string? Waiting { get; private set; }

    public void Run()
    {
        if (!Directory.Exists(folder))
        {
            Waiting = "The sync folder can't be found.";
            return;
        }
        try
        {
            FindSeal();
            Receive();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Waiting = "The sync folder can't be read.";
            // Without knowing whether it is encrypted, nothing may go there.
            return;
        }
        if (IsLocked)
            return;
        try
        {
            Send();
            IsSent = true;
            if (isTimeToClean)
                Clean();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Waiting ??= "Changes couldn't be saved to the sync folder.";
        }
    }

    internal static List<SyncSeal> Seals(string folder)
    {
        var seals = new List<SyncSeal>();
        foreach (var file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, SyncSeal.Pattern) : [])
        {
            try
            {
                if (JsonSerializer.Deserialize<SyncSeal>(File.ReadAllText(file), Json) is { } seal)
                    seals.Add(seal);
            }
            catch (JsonException)
            {
                // Not all of it is here yet.
            }
        }
        return seals;
    }

    internal static void Write(string folder, SyncSeal seal)
    {
        var path = Path.Combine(folder, seal.FileName);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(seal, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private void FindSeal()
    {
        var seals = Seals(folder);
        foreach (var seal in seals.OrderByDescending(s => s.Number).ThenByDescending(s => s.Key ?? "", StringComparer.Ordinal))
        {
            // Older than what is known already, which hasn't arrived here in the folder or was removed.
            if (!seal.IsAfter(_lastSeal))
                break;
            // That files are readable again has to come from somebody who could read them. A PC that never could has no way to tell.
            if (seal is { Version: SyncSeal.Known, Key: null } && keys.Count > 0 && !SyncEncryption.IsSigned(seal, keys.Values))
                continue;
            Seal = seal;
            break;
        }
        // Removed by somebody. Without it no other PC could open the files.
        if (Seal is not null && Seal == _lastSeal && !seals.Any(s => s == Seal || s.IsAfter(Seal)))
            Write(folder, Seal);
        IsLocked = Seal is not null && (Seal.Version > SyncSeal.Known || (Seal.Key is { } key && !keys.ContainsKey(key)));
        if (IsLocked)
            Waiting = Seal!.Version > SyncSeal.Known ? "A newer version of the app encrypted the sync folder. Update the app on this PC." : "The sync folder is encrypted. Enter its passphrase in Settings.";
    }

    private void Receive()
    {
        var files = Directory.EnumerateDirectories(folder, DevicePrefix + "*")
            .SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl"))
            .Order(StringComparer.Ordinal).ToList();
        foreach (var file in files)
        {
            var name = Path.GetRelativePath(folder, file).Replace('\\', '/');
            if (applied.Contains(name))
                continue;
            // A file still on its way (OneDrive paused, or offline) fails to read or is cut short.
            // It's tried again next time, and since order doesn't matter the files after it needn't wait.
            if (TryRead(file, out var keyId) is { } changes)
            {
                Files.Add((name, changes, keyId));
                WaitForSeal(keyId);
            }
            else if (keyId is not null && !keys.ContainsKey(keyId))
            {
                WaitForSeal(keyId);
                Waiting ??= "The sync folder is encrypted, and what is needed to read it hasn't arrived yet.";
            }
            else
            {
                Waiting ??= "Some changes from another PC haven't arrived yet.";
            }
        }
    }

    // What says that the folder is encrypted can arrive after the first files. Until then nothing readable goes there.
    private void WaitForSeal(string? keyId)
    {
        if (keyId is null || Seal is not null)
            return;
        IsLocked = true;
        Waiting = "The sync folder is encrypted, and what is needed to read it hasn't arrived yet.";
    }

    private List<Change>? TryRead(string file, out string? keyId)
    {
        keyId = null;
        try
        {
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            keyId = SyncEncryption.KeyOf(lines.FirstOrDefault());
            if (keyId is not null)
            {
                if (!keys.TryGetValue(keyId, out var key) || SyncEncryption.Decrypt(lines, key) is not { } text)
                    return null;
                lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            }
            if (lines.Length == 0 || JsonSerializer.Deserialize<EndMark>(lines[^1], Json) is not { End: { } count } || count != lines.Length - 1)
                return null;
            return lines[..^1].Select(l => JsonSerializer.Deserialize<Change>(l, Json)!).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Send()
    {
        if (outbox.Count == 0)
            return;
        var own = Directory.CreateDirectory(Path.Combine(folder, ownName)).FullName;
        var number = Directory.EnumerateFiles(own, "*.jsonl")
            .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f).Split('-')[0], CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0).Max() + 1;

        // Written under a name nobody reads and then renamed, so a half-written file is never picked
        // up. The last line counts the others, which catches one OneDrive delivered in part.
        var text = new StringBuilder();
        foreach (var change in outbox)
            text.Append(JsonSerializer.Serialize(change, Json)).Append('\n');
        text.Append(JsonSerializer.Serialize(new EndMark(outbox.Count), Json)).Append('\n');
        var name = $"{number.ToString("D6", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..8]}.jsonl";
        var path = Path.Combine(own, name);
        File.WriteAllText(path + ".tmp", Seal?.Key is { } key ? SyncEncryption.Encrypt(text.ToString(), keys[key]) : text.ToString(), new UTF8Encoding(false));
        File.Move(path + ".tmp", path, overwrite: false);
        SentFile = $"{ownName}/{name}";
    }

    // The files from before the folder was encrypted, or encrypted with another key. Only those whose changes were taken in here
    // before all of it was sent again. One that can't be read here is left, as it may be the only place with what is in it.
    private void Clean()
    {
        HasCleaned = true;
        var isAnyLeft = false;
        foreach (var file in Directory.EnumerateDirectories(folder, DevicePrefix + "*").SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl")).ToList())
        {
            if (SyncEncryption.KeyOf(File.ReadLines(file).FirstOrDefault()) == Seal?.Key)
                continue;
            if (applied.Contains(Path.GetRelativePath(folder, file).Replace('\\', '/')))
                File.Delete(file);
            else
                isAnyLeft = true;
        }
        if (isAnyLeft)
            return;
        // Notes about keys that no file needs any more. With the old passphrase one of them would still give away what OneDrive kept.
        foreach (var old in Seals(folder).Where(s => Seal!.IsAfter(s)))
            File.Delete(Path.Combine(folder, old.FileName));
        IsClean = true;
    }

    private sealed record EndMark(int? End);
}
