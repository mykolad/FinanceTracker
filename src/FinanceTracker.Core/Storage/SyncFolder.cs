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
    private const string FolderMeta = "syncFolder";
    private const string RelayMeta = "relayPending";
    private const string DevicePrefix = "device-";

    public string? Path => store.GetMeta(FolderMeta);

    /// <summary>Starts syncing with a folder: everything here goes there, and the other way round.</summary>
    public void Connect(string folder)
    {
        Directory.CreateDirectory(folder);
        store.QueueEverything();
        store.SetMeta(FolderMeta, folder);
    }

    /// <summary>Stops syncing. The folder's files stay, for the other PCs.</summary>
    public void Disconnect()
    {
        store.SetMeta(FolderMeta, null);
        store.ClearOutbox();
    }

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
        return new SyncJob(folder, DevicePrefix + store.DeviceId, store.AppliedFiles(), changes, last);
    }

    /// <summary>What to look for in a folder this PC wrote to before. Nothing is sent there any more.</summary>
    public SyncJob PrepareReading(string folder) => new(folder, DevicePrefix + store.DeviceId, store.AppliedFiles(), [], 0);

    /// <summary>Takes in what came late to the folder from before, and passes it on to the one in use, where nobody else has it.</summary>
    public SyncResult FinishReading(SyncJob job)
    {
        var received = new List<Change>();
        // Written down first: files that were taken in aren't read again, so if the app ends halfway the passing on is still to do.
        if (job.Files.Count > 0)
            store.SetMeta(RelayMeta, "1");
        foreach (var (name, changes) in job.Files)
            received.AddRange(store.Apply(changes, name));
        if (store.GetMeta(RelayMeta) is not null)
        {
            store.QueueEverything();
            store.SetMeta(RelayMeta, null);
        }
        return new SyncResult(received, job.Waiting);
    }

    /// <summary>Takes in what the job read, once it has run.</summary>
    public SyncResult Finish(SyncJob job)
    {
        var received = new List<Change>();
        // Switched to another folder, or off, while the job ran.
        if (job.Folder != Path)
            return new SyncResult(received, null);
        foreach (var (name, changes) in job.Files)
            received.AddRange(store.Apply(changes, name));
        if (job.IsSent)
            store.RemoveFromOutbox(job.LastNumber);
        if (job.SentFile is { } sent)
            store.Apply([], sent);
        return new SyncResult(received, job.Waiting);
    }
}

/// <summary>
/// The part of a sync that touches the folder. It works on copies and never on the database, so it
/// can run in the background: reading a file OneDrive hasn't downloaded yet can take a while.
/// </summary>
public sealed class SyncJob(string folder, string ownName, IReadOnlySet<string> applied, IReadOnlyList<Change> outbox, long lastNumber)
{
    private const string DevicePrefix = "device-";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal string Folder => folder;
    internal long LastNumber => lastNumber;
    internal bool IsSent { get; private set; }

    /// <summary>The file this run wrote, which needn't be read back.</summary>
    internal string? SentFile { get; private set; }
    internal List<(string Name, List<Change> Changes)> Files { get; } = [];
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
            Receive();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Waiting = "The sync folder can't be read.";
        }
        try
        {
            Send();
            IsSent = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Waiting ??= "Changes couldn't be saved to the sync folder.";
        }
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
            if (TryRead(file) is { } changes)
                Files.Add((name, changes));
            else
                Waiting = "Some changes from another PC haven't arrived yet.";
        }
    }

    private static List<Change>? TryRead(string file)
    {
        try
        {
            var lines = File.ReadAllLines(file, Encoding.UTF8);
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
        File.WriteAllText(path + ".tmp", text.ToString(), new UTF8Encoding(false));
        File.Move(path + ".tmp", path, overwrite: false);
        SentFile = $"{ownName}/{name}";
    }

    private sealed record EndMark(int? End);
}
