using System.Text.Json;

namespace FinanceTracker.Storage;

/// <summary>A file as the cloud lists it.</summary>
/// <param name="Name">Within the sync folder, such as "device-1a2b3c4d/000001-5e6f7a8b.jsonl".</param>
/// <param name="Tag">Another one when what is in it changed.</param>
public sealed record CloudFile(string Name, string Id, string Tag, long Size);

/// <summary>
/// A sync folder on a device where nobody else keeps it up to date, as OneDrive's app does on a PC. Somebody has to fetch and send the files. This says which,
/// and remembers what the cloud has. <see cref="SyncFolder"/> uses the folder as any other.
///
/// Nothing goes from the cloud because it isn't here: only a file that the sync itself removed does. And one goes from here only when the cloud hasn't listed it
/// for a while, as a list can be a little behind.
///
/// Snapshots are the exception: they are large and seldom needed, so they stay in the cloud, and the app fetches one only to go back to it. One that was made here is
/// here until it was sent, as it is in the data too.
/// </summary>
public sealed class CloudMirror
{
    /// <summary>How long a list may be behind what was done.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Memory = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CoreJson.Default };

    internal sealed record Kept(string Id, string Tag, long Size, DateTimeOffset? MissingSince = null);

    /// <param name="DoneAt">Null until the cloud has removed it too.</param>
    internal sealed record Gone(string Id, DateTimeOffset? DoneAt = null);

    internal sealed class Known
    {
        public string? Root { get; set; }
        public Dictionary<string, Kept> Files { get; set; } = [];
        public Dictionary<string, Gone> Gone { get; set; } = [];
    }

    private readonly Lock _gate = new();
    private readonly string _home;
    private readonly TimeProvider _clock;
    private Known _known;

    private string NoteFile => Path.Combine(_home, "known.json");

    /// <summary>What to sync with.</summary>
    public string Folder { get; }

    /// <param name="home">A folder of its own. What the app keeps about the files is there too, and says nothing of what is in them.</param>
    public CloudMirror(string home, TimeProvider? clock = null)
    {
        (_home, _clock) = (Path.GetFullPath(home), clock ?? TimeProvider.System);
        // By its name the sync knows a folder that it used before, so each cloud folder has one of its own.
        Folder = Path.Combine(_home, Path.GetFileName(_home));
        Directory.CreateDirectory(Folder);
        _known = Read();
    }

    // Without it every file is compared with the cloud's list again, which costs nothing but a look.
    private Known Read()
    {
        try
        {
            return JsonSerializer.Deserialize<Known>(File.ReadAllText(NoteFile), Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    private void Save()
    {
        File.WriteAllText(NoteFile + ".tmp", JsonSerializer.Serialize(_known, Json));
        File.Move(NoteFile + ".tmp", NoteFile, overwrite: true);
    }

    /// <summary>Only what a sync folder has. The name becomes a path here, so nothing in it may lead elsewhere.</summary>
    internal static bool IsOurs(string name)
    {
        var parts = name.Split('/');
        return parts.All(p => p is not ("" or "." or "..") && p.IndexOfAny(['\\', ':', '\0']) < 0) && parts switch
        {
            [var note] => note.StartsWith("encryption-", StringComparison.Ordinal) && note.EndsWith(".json", StringComparison.Ordinal),
            [SnapshotFile.FolderName, _] => IsSnapshot(name),
            [var device, var file] => device.StartsWith("device-", StringComparison.Ordinal) && file.EndsWith(".jsonl", StringComparison.Ordinal),
            _ => false,
        };
    }

    internal static bool IsSnapshot(string name) => name.StartsWith(SnapshotFile.FolderName + "/", StringComparison.Ordinal) && name.EndsWith(SnapshotFile.Extension, StringComparison.Ordinal)
        && SnapshotFile.IsId(name[(SnapshotFile.FolderName.Length + 1)..^SnapshotFile.Extension.Length]);

    internal bool IsInCloud(string path)
    {
        lock (_gate)
            return _known.Files.ContainsKey(SyncJob.NameOf(Folder, path));
    }

    internal IReadOnlyList<string> SnapshotsInCloud(string folder)
    {
        lock (_gate)
            return Path.GetFullPath(folder) == Folder ? [.. _known.Files.Keys.Where(IsSnapshot).Select(n => Path.Combine(folder, n))] : [];
    }

    private string PathOf(string name) => Path.Combine(Folder, name);

    private void Delete(string name)
    {
        if (File.Exists(PathOf(name)))
            File.Delete(PathOf(name));
    }

    /// <summary>Takes in a list of everything that the cloud has. Never one that is incomplete.</summary>
    /// <param name="root">Which folder it is, for somebody who signs in with another account.</param>
    /// <returns>What to fetch, in this order. Null when it is another folder than before, and then nothing was done.</returns>
    public IReadOnlyList<CloudFile>? Listed(string root, IReadOnlyCollection<CloudFile> files)
    {
        lock (_gate)
        {
            if (_known.Root is { } before && before != root)
                return null;
            _known.Root = root;
            var now = _clock.GetUtcNow();
            foreach (var (name, _) in _known.Gone.Where(g => g.Value.DoneAt is { } at && now - at > Memory).ToList())
                _known.Gone.Remove(name);
            var fetch = new List<CloudFile>();
            var listed = files.Where(f => IsOurs(f.Name)).DistinctBy(f => f.Name).ToDictionary(f => f.Name);
            foreach (var file in listed.Values)
            {
                if (_known.Gone.TryGetValue(file.Name, out var gone) && gone.Id == file.Id)
                    continue;
                if (IsSnapshot(file.Name))
                {
                    _known.Files[file.Name] = new(file.Id, file.Tag, file.Size);
                    Delete(file.Name);
                    continue;
                }
                var here = new FileInfo(PathOf(file.Name));
                // Without a note about it, it was sent and the answer got lost. Names are never used twice.
                if (here.Exists && (_known.Files.TryGetValue(file.Name, out var kept) ? kept.Tag == file.Tag && kept.Id == file.Id : here.Length == file.Size))
                    _known.Files[file.Name] = new(file.Id, file.Tag, file.Size);
                else
                    fetch.Add(file);
            }
            foreach (var (name, kept) in _known.Files.Where(k => !listed.ContainsKey(k.Key)).ToList())
            {
                if (kept.MissingSince is not { } since)
                    _known.Files[name] = kept with { MissingSince = now };
                else if (now - since >= Patience)
                {
                    Delete(name);
                    _known.Files.Remove(name);
                }
            }
            Save();
            // The notes about the encryption say what the rest is.
            return [.. fetch.OrderBy(f => f.Name.Contains('/')).ThenBy(f => f.Name, StringComparer.Ordinal)];
        }
    }

    /// <summary>Puts a fetched file in its place, where it is seen in full or not at all.</summary>
    /// <returns>False when it isn't what the list said, such as one that was cut short.</returns>
    public bool Arrived(CloudFile file, string fetched)
    {
        lock (_gate)
        {
            if (!IsOurs(file.Name) || IsSnapshot(file.Name) || !File.Exists(fetched) || new FileInfo(fetched).Length != file.Size)
                return false;
            // Removed by the sync meanwhile.
            if (_known.Gone.TryGetValue(file.Name, out var gone) && gone.Id == file.Id)
                return true;
            var path = PathOf(file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(fetched, path, overwrite: true);
            _known.Files[file.Name] = new(file.Id, file.Tag, file.Size);
            Save();
            return true;
        }
    }

    /// <summary>What the cloud doesn't have yet, in the order to send it.</summary>
    public IReadOnlyList<string> ToSend()
    {
        lock (_gate)
        {
            var (seals, coming) = SyncJob.Notes(Folder);
            var isEncrypted = SyncSeal.Last(seals.Concat(coming))?.Key is not null;
            var snapshots = SharedFiles.SnapshotsHere(Folder).Select(f => SyncJob.NameOf(Folder, f));
            return [.. SyncJob.AllNames(Folder).Concat(snapshots).Where(n => IsOurs(n) && !_known.Files.ContainsKey(n) && !_known.Gone.ContainsKey(n))
                // Written just before another device encrypted the folder. The sync writes what is in it anew and removes it.
                .Where(n => !isEncrypted || !n.Contains('/') || IsSnapshot(n) || SyncEncryption.HeadOf(SyncJob.FirstLine(PathOf(n))) is not null)
                // A snapshot can be large, and nothing waits for it.
                .OrderBy(n => n.Contains('/')).ThenBy(IsSnapshot).ThenBy(n => n, StringComparer.Ordinal)];
        }
    }

    public void Sent(CloudFile file)
    {
        lock (_gate)
        {
            // Removed here while it was on its way.
            if (File.Exists(PathOf(file.Name)))
                _known.Files[file.Name] = new(file.Id, file.Tag, file.Size);
            else
                _known.Gone[file.Name] = new(file.Id);
            Save();
            if (IsSnapshot(file.Name))
                Delete(file.Name);
        }
    }

    /// <summary>
    /// What the sync removed, as name and id. Nothing while a file waits to be sent, such as one that couldn't be read or that was written
    /// since: it can be the only one with what was in these. A snapshot holds nothing of them.
    /// </summary>
    public IReadOnlyList<(string Name, string Id)> ToRemove()
    {
        lock (_gate)
            return !ToSend().All(IsSnapshot) ? [] : [.. _known.Gone.Where(g => g.Value.DoneAt is null).Select(g => (g.Key, g.Value.Id))];
    }

    public void Removed(string name)
    {
        lock (_gate)
        {
            if (!_known.Gone.TryGetValue(name, out var gone))
                return;
            Delete(name);
            _known.Gone[name] = gone with { DoneAt = _clock.GetUtcNow() };
            Save();
        }
    }

    /// <summary>The sync is about to change a file. Kept first, so that it isn't forgotten when the app is stopped in between.</summary>
    internal void Changing(string path, bool isDelete)
    {
        var name = SyncJob.NameOf(Folder, path);
        if (!IsOurs(name))
            return;
        lock (_gate)
        {
            if (!isDelete)
            {
                if (!_known.Gone.Remove(name) & !_known.Files.Remove(name))
                    return;
            }
            else if (_known.Files.Remove(name, out var kept))
                _known.Gone[name] = new(kept.Id);
            else
                return;
            Save();
        }
    }
}
