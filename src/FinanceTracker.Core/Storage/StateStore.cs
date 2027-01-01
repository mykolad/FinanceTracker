using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FinanceTracker.Storage;

/// <summary>The address of one stored value: "the category of row 4f2a".</summary>
public readonly record struct Entry(string Kind, string Id, string Field);

/// <summary>One value as it was set at one moment on one PC. Value is JSON, or null when cleared.</summary>
public sealed record Change(string Kind, string Id, string Field, string? Value, string Stamp)
{
    public Entry Entry => new(Kind, Id, Field);
}

/// <summary>
/// The app's data on this PC: a local SQLite file holding the latest value of every entry.
///
/// Every value carries the moment it was set, and the latest one wins wherever it came from. That
/// makes applying changes from another PC safe in any order and any number of times, so two PCs
/// that have seen the same changes hold the same data. The stamp is a hybrid clock (wall time, a
/// counter, the device), so a PC whose clock runs slow still can't put its own edits out of order.
/// </summary>
public sealed partial class StateStore : IDisposable
{
    /// <summary>Older than any edit, so what the app ships with never replaces what a user did.</summary>
    public const string SeedStamp = "000000000000000-00000-seed";

    /// <summary>For the new name of something the app ships with: newer than its first name, and still older than any edit.</summary>
    public const string RenamedStamp = "000000000000000-00001-seed";

    // For what was only written down as it was, where nothing was said before: newer than what the app ships with, and still older than any edit.
    private const string AsItWas = "000000000000000-00002-";

    /// <summary>The kind whose values are large, such as receipts. They stay on the disk and aren't kept in memory like the others.</summary>
    public const string Content = "content";

    private SqliteConnection _connection;
    private readonly Dictionary<Entry, (string? Value, string Stamp)> _state = [];
    private readonly Dictionary<(string Kind, string Id), HashSet<string>> _fields = [];
    private readonly Func<DateTimeOffset> _now;
    private long _lastMilliseconds;
    private int _counter;

    public string DeviceId { get; }

    // Ends every stamp made here. Two PCs with a copy of one database have the same device id, and two
    // edits with the same stamp would each be kept where they were made.
    private readonly string _writer;

    /// <param name="key">For an encrypted database (<see cref="DataFile"/>).</param>
    public StateStore(string path, Func<DateTimeOffset>? now = null, byte[]? key = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        if (path != ":memory:")
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connection = Connect(path, key);

        ReadState();

        DeviceId = GetMeta("device") ?? Guid.NewGuid().ToString("N")[..8];
        SetMeta("device", DeviceId);
        _writer = $"{DeviceId}-{Guid.NewGuid().ToString("N")[..8]}";
    }

    private void ReadState()
    {
        using (var command = Command($"SELECT kind, id, field, CASE WHEN kind = '{Content}' THEN NULL ELSE value END, stamp FROM state"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
                Remember(new Change(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4)));
        }
    }

    private static SqliteConnection Connect(string path, byte[]? key)
    {
        // A key makes SQLite encrypt every page, those in the -wal file too. What it needs room for meanwhile stays in memory, as temporary files aren't encrypted.
        var options = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
        if (key is not null)
            options.Password = Convert.ToHexString(key);
        var connection = new SqliteConnection(options.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = Tables + SnapshotTables;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private const string Tables = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = FULL;
            PRAGMA temp_store = MEMORY;
            PRAGMA secure_delete = ON;
            CREATE TABLE IF NOT EXISTS state (
                kind TEXT NOT NULL, id TEXT NOT NULL, field TEXT NOT NULL, value TEXT, stamp TEXT NOT NULL,
                PRIMARY KEY (kind, id, field)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS outbox (
                number INTEGER PRIMARY KEY AUTOINCREMENT,
                kind TEXT NOT NULL, id TEXT NOT NULL, field TEXT NOT NULL, value TEXT, stamp TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS applied_files (name TEXT PRIMARY KEY) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS meta (name TEXT PRIMARY KEY, value TEXT) WITHOUT ROWID;
            """;

    /// <summary>Goes on in another file, with or without a key, that gets everything first. When any of it fails, all stays as it was.</summary>
    /// <param name="commit">Says that the new file counts from now on. It is complete and on the disk by then.</param>
    internal void MoveTo(string path, byte[]? key, Action commit)
    {
        SqliteConnection? next = null;
        try
        {
            next = Connect(path, key);
            using (var transaction = next.BeginTransaction())
            {
                foreach (var table in (string[])["state", "outbox", "applied_files", "meta", "snapshots", "snapshot_files", "snapshot_content", "snapshot_dates"])
                    Copy(table, next, transaction);
                transaction.Commit();
            }
            using (var check = next.CreateCommand())
            {
                check.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                check.ExecuteNonQuery();
                check.CommandText = "PRAGMA integrity_check";
                if (check.ExecuteScalar() as string != "ok")
                    throw new IOException("The new database isn't right.");
            }
            commit();
        }
        catch
        {
            next?.Dispose();
            foreach (var end in (string[])["-wal", "-shm", ""])
                File.Delete(path + end);
            throw;
        }
        _connection.Dispose();
        _connection = next;
    }

    private void Copy(string table, SqliteConnection to, SqliteTransaction transaction)
    {
        using var from = Command($"SELECT * FROM {table}");
        using var reader = from.ExecuteReader();
        using var insert = to.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"INSERT INTO {table} VALUES ({string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => $"${i}"))})";
        for (var i = 0; i < reader.FieldCount; i++)
            insert.Parameters.AddWithValue($"${i}", DBNull.Value);
        while (reader.Read())
        {
            for (var i = 0; i < reader.FieldCount; i++)
                insert.Parameters[i].Value = reader.GetValue(i);
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>Settings of this PC only, such as the sync folder's path. Never synced.</summary>
    public string? GetMeta(string name)
    {
        using var command = Command("SELECT value FROM meta WHERE name = $name", ("$name", name));
        return command.ExecuteScalar() as string;
    }

    public void SetMeta(string name, string? value)
    {
        using var command = Command("INSERT INTO meta VALUES ($name, $value) ON CONFLICT(name) DO UPDATE SET value = excluded.value",
            ("$name", name), ("$value", value));
        command.ExecuteNonQuery();
    }

    internal DateTimeOffset Now => _now();

    /// <summary>All of it or nothing, also when the app is stopped halfway. For settings of the store and <see cref="QueueEverything"/> only.</summary>
    internal void AtOnce(Action change)
    {
        Execute("BEGIN");
        try
        {
            change();
            Execute("COMMIT");
        }
        catch
        {
            Execute("ROLLBACK");
            throw;
        }
    }

    private const string Newest = "~";

    // What a change would store, while it is only tried out.
    private Dictionary<Entry, string?>? _tried;

    /// <summary>Whatever asks for a value meanwhile gets what it would be with these. Nothing is stored.</summary>
    internal T Try<T>(IEnumerable<(Entry Entry, string? Value)> writes, Func<T> look)
    {
        _tried = writes.GroupBy(w => w.Entry).ToDictionary(g => g.Key, g => g.Last().Value);
        try
        {
            return look();
        }
        finally
        {
            _tried = null;
        }
    }

    public string? Get(Entry entry) => _tried is not null && _tried.TryGetValue(entry, out var tried) ? tried : !_state.TryGetValue(entry, out var cell) ? null : entry.Kind != Content ? cell.Value : OfContent("value", entry) as string;

    /// <summary>Whether there is a value, without reading all of it.</summary>
    internal bool HasContent(Entry entry) => _state.ContainsKey(entry) && OfContent("value IS NOT NULL", entry) is 1L;

    private object? OfContent(string what, Entry entry)
    {
        using var command = Command($"SELECT {what} FROM state WHERE kind = $kind AND id = $id AND field = $field", ("$kind", entry.Kind), ("$id", entry.Id), ("$field", entry.Field));
        return command.ExecuteScalar();
    }

    public string? StampOf(Entry entry) => _tried?.ContainsKey(entry) == true ? Newest : _state.TryGetValue(entry, out var cell) ? cell.Stamp : null;

    /// <summary>Whether it was only written down as it was, and nobody chose it.</summary>
    public bool IsAsItWas(Entry entry) => StampOf(entry)?.StartsWith(AsItWas, StringComparison.Ordinal) == true;

    public IEnumerable<string> Ids(string kind) => _fields.Keys.Where(k => k.Kind == kind).Select(k => k.Id).Union(_tried?.Keys.Where(e => e.Kind == kind).Select(e => e.Id) ?? []).ToList();

    /// <summary>The fields that were ever written of something.</summary>
    public IReadOnlyCollection<string> Fields(string kind, string id) => _fields.TryGetValue((kind, id), out var fields) ? fields : [];

    public IEnumerable<string> Kinds => _fields.Keys.Select(k => k.Kind).Distinct().ToList();

    /// <summary>Saves edits made on this PC, all or nothing, and returns them with their stamps.</summary>
    /// <param name="amended">
    /// Entries to correct without making them newer: just after the value they replace, so that everything that
    /// was later than that still is.
    /// </param>
    /// <param name="isUndo">Before any other correction of the same value, so one made on another PC wins from what is put back here.</param>
    public IReadOnlyList<Change> Write(IEnumerable<(Entry Entry, string? Value)> writes, IReadOnlySet<Entry>? amended = null, bool isUndo = false, IReadOnlySet<Entry>? asItWas = null)
    {
        var changes = writes.Select(w => new Change(w.Entry.Kind, w.Entry.Id, w.Entry.Field, w.Value,
            amended?.Contains(w.Entry) == true && StampOf(w.Entry) is { } stamp ? $"{stamp}+{(isUndo ? "!" : "")}{NextStamp()[..21]}{_writer}"
                : asItWas?.Contains(w.Entry) == true ? AsItWas + _writer : NextStamp())).ToList();
        var isSynced = GetMeta("syncFolder") is not null;
        Save(changes, _ => isSynced);
        return changes;
    }

    /// <summary>Puts in what the app ships with, without replacing anything.</summary>
    public IReadOnlyList<Change> Seed(IEnumerable<(Entry Entry, string? Value)> values, string stamp = SeedStamp) =>
        Apply(values.Select(v => new Change(v.Entry.Kind, v.Entry.Id, v.Entry.Field, v.Value, stamp)));

    /// <summary>Takes in changes from elsewhere: each one counts only if it is newer than what is here.</summary>
    /// <param name="passOn">Whether to queue what is taken in, as the file it came in is going to be removed.</param>
    public IReadOnlyList<Change> Apply(IEnumerable<Change> incoming, string? appliedFile = null, bool passOn = false)
    {
        var changes = incoming.ToList();
        var newer = changes.GroupBy(c => c.Entry).Select(g => g.MaxBy(c => c.Stamp, StringComparer.Ordinal)!)
            .Where(c => !_state.TryGetValue(c.Entry, out var cell) || string.CompareOrdinal(c.Stamp, cell.Stamp) > 0)
            .ToList();
        // Another PC cleaned up a file before it heard that it was put back here. What is in it goes out again, as that PC has none of it now.
        var isAgain = new HashSet<Entry>();
        // What is in a file never changes, so what comes in is right however old it is.
        var contents = changes.Where(c => c is { Kind: Content, Value: not null }).DistinctBy(c => c.Entry).ToDictionary(c => c.Entry, c => c.Value);
        foreach (var emptied in newer.Where(c => c is { Kind: Content, Value: null } && (IsFileInUse(c.Id, newer) || CanBeInUse(c.Id, newer))).ToList())
        {
            if ((Get(emptied.Entry) ?? contents.GetValueOrDefault(emptied.Entry)) is not { } content)
                continue;
            HaveSeen(emptied.Stamp);
            newer[newer.IndexOf(emptied)] = emptied with { Value = content, Stamp = NextStamp() };
            if (IsFileInUse(emptied.Id, newer))
                isAgain.Add(emptied.Entry);
        }
        // Or it was cleaned up before what is in it ever got here.
        foreach (var (entry, content) in contents.Where(c => newer.All(n => n.Entry != c.Key) && (IsFileInUse(c.Key.Id, newer) || CanBeInUse(c.Key.Id, newer)) && !HasContent(c.Key)).ToList())
        {
            newer.Add(new Change(entry.Kind, entry.Id, entry.Field, content, NextStamp()));
            if (IsFileInUse(entry.Id, newer))
                isAgain.Add(entry);
        }
        // Or this PC kept what is in it for when more would be heard of it. That was written here and not sent, and others may have none of it.
        foreach (var id in newer.Where(c => c.Kind == Workspace.FileEntry).Select(c => c.Id).Distinct().Where(id => !IsFileInUse(id, []) && IsFileInUse(id, newer)).ToList())
        {
            var entry = new Entry(Content, id, Workspace.Data);
            if (newer.All(c => c.Entry != entry) && StampOf(entry)?.Contains($"-{DeviceId}-", StringComparison.Ordinal) == true && Get(entry) is { } content)
            {
                newer.Add(new Change(entry.Kind, entry.Id, entry.Field, content, NextStamp()));
                isAgain.Add(entry);
            }
        }
        Save(newer, c => passOn || isAgain.Contains(c.Entry), appliedFile);
        return newer;

        // As it is with what came in too.
        bool IsFileInUse(string id, List<Change> comingIn) => Now(id, Workspace.Doc, comingIn) is { Value: not null } && Now(id, Workspace.Deleted, comingIn)?.Value != "true";

        // Nothing was heard of the file itself yet. It can have been put back, so what is in it stays here until that is known, and isn't sent.
        bool CanBeInUse(string id, List<Change> comingIn) => Now(id, Workspace.Doc, comingIn) is null && Now(id, Workspace.Deleted, comingIn)?.Value != "true";

        (string? Value, string Stamp)? Now(string id, string field, List<Change> comingIn)
        {
            var entry = new Entry(Workspace.FileEntry, id, field);
            return comingIn.FirstOrDefault(c => c.Entry == entry) is { } change ? (change.Value, change.Stamp) : _state.TryGetValue(entry, out var cell) ? cell : null;
        }
    }

    /// <summary>The other PCs' change files already taken in.</summary>
    public IReadOnlySet<string> AppliedFiles()
    {
        using var command = Command("SELECT name FROM applied_files");
        using var reader = command.ExecuteReader();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
            names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>Queues everything this PC knows, for a folder that has none of it.</summary>
    /// <param name="isSameFolder">The folder has it all, but in files that are going to be removed.</param>
    public void QueueEverything(bool isSameFolder = false) => Execute("""
        DELETE FROM outbox;
        INSERT INTO outbox (kind, id, field, value, stamp) SELECT kind, id, field, value, stamp FROM state;
        """ + (isSameFolder ? "" : "DELETE FROM applied_files;"));

    public void ClearOutbox() => Execute("DELETE FROM outbox");

    /// <param name="limit">About how many characters to read at once, so that receipts don't all go in one file. There is always at least one change.</param>
    public (long LastNumber, IReadOnlyList<Change> Changes) ReadOutbox(long limit = long.MaxValue)
    {
        using var command = Command("SELECT number, kind, id, field, value, stamp FROM outbox ORDER BY number");
        using var reader = command.ExecuteReader();
        var changes = new List<Change>();
        var (last, read) = (0L, 0L);
        while (read < limit && reader.Read())
        {
            last = reader.GetInt64(0);
            changes.Add(new Change(reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
            read += changes[^1].Value?.Length ?? 0;
        }
        return (last, changes);
    }

    internal bool HasOutbox
    {
        get
        {
            using var command = Command("SELECT EXISTS (SELECT 1 FROM outbox)");
            return command.ExecuteScalar() is 1L;
        }
    }

    public void RemoveFromOutbox(long upToNumber)
    {
        using var command = Command("DELETE FROM outbox WHERE number <= $number", ("$number", upToNumber));
        command.ExecuteNonQuery();
    }

    private void Save(List<Change> changes, Func<Change, bool> isToSend, string? appliedFile = null)
    {
        if (changes.Count == 0 && appliedFile is null)
            return;
        using (var transaction = _connection.BeginTransaction())
        {
            using var state = Command("""
                INSERT INTO state VALUES ($kind, $id, $field, $value, $stamp)
                ON CONFLICT(kind, id, field) DO UPDATE SET value = excluded.value, stamp = excluded.stamp
                """);
            // What was in a file isn't sent any more once it was removed, nor kept for that.
            foreach (var change in changes.Where(c => c is { Kind: Content, Value: null }))
            {
                using var old = Command("DELETE FROM outbox WHERE kind = $kind AND id = $id AND field = $field AND stamp < $stamp",
                    ("$kind", change.Kind), ("$id", change.Id), ("$field", change.Field), ("$stamp", change.Stamp));
                old.Transaction = transaction;
                old.ExecuteNonQuery();
            }
            using var outbox = Command("INSERT INTO outbox (kind, id, field, value, stamp) VALUES ($kind, $id, $field, $value, $stamp)");
            foreach (var command in new[] { state, outbox })
            {
                command.Transaction = transaction;
                foreach (var name in (string[])["$kind", "$id", "$field", "$value", "$stamp"])
                    command.Parameters.Add(name, SqliteType.Text);
                foreach (var change in command == outbox ? changes.Where(isToSend) : changes)
                {
                    command.Parameters[0].Value = change.Kind;
                    command.Parameters[1].Value = change.Id;
                    command.Parameters[2].Value = change.Field;
                    command.Parameters[3].Value = (object?)change.Value ?? DBNull.Value;
                    command.Parameters[4].Value = change.Stamp;
                    command.ExecuteNonQuery();
                }
            }
            if (appliedFile is not null)
            {
                using var applied = Command("INSERT OR IGNORE INTO applied_files VALUES ($name)", ("$name", appliedFile));
                applied.Transaction = transaction;
                applied.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        // Only once it's on disk, so a failed save leaves the app showing what is really stored.
        foreach (var change in changes)
            Remember(change);
    }

    /// <summary>Forgets an entry here alone, and tells nobody.</summary>
    internal void Forget(Entry entry)
    {
        using var command = Command("DELETE FROM state WHERE kind = $kind AND id = $id AND field = $field", ("$kind", entry.Kind), ("$id", entry.Id), ("$field", entry.Field));
        command.ExecuteNonQuery();
        _state.Remove(entry);
        if (_fields.TryGetValue((entry.Kind, entry.Id), out var fields) && fields.Remove(entry.Field) && fields.Count == 0)
            _fields.Remove((entry.Kind, entry.Id));
    }

    private void Remember(Change change)
    {
        _state[change.Entry] = (change.Kind == Content ? null : change.Value, change.Stamp);
        if (!_fields.TryGetValue((change.Kind, change.Id), out var fields))
            _fields[(change.Kind, change.Id)] = fields = [];
        fields.Add(change.Field);
        HaveSeen(change.Stamp);
    }

    // Never stamp a later edit earlier than something already seen, from this PC or another.
    private void HaveSeen(string stamp)
    {
        var milliseconds = long.Parse(stamp.AsSpan(0, 15), CultureInfo.InvariantCulture);
        var counter = int.Parse(stamp.AsSpan(16, 5), CultureInfo.InvariantCulture);
        if (milliseconds > _lastMilliseconds || (milliseconds == _lastMilliseconds && counter > _counter))
            (_lastMilliseconds, _counter) = (milliseconds, counter);
    }

    /// <summary>A moment later than everything stored so far, for values that have to remember when they were set.</summary>
    public string NextStamp()
    {
        var now = _now().ToUnixTimeMilliseconds();
        if (now > _lastMilliseconds)
            (_lastMilliseconds, _counter) = (now, 0);
        else if (++_counter > 99999)
            (_lastMilliseconds, _counter) = (_lastMilliseconds + 1, 0);
        return string.Create(CultureInfo.InvariantCulture, $"{_lastMilliseconds:D15}-{_counter:D5}-{_writer}");
    }

    private SqliteCommand Command(string sql, params (string Name, string? Value)[] parameters) =>
        Command(sql, parameters.Select(p => (p.Name, (object?)p.Value)).ToArray());

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private SqliteCommand Command(string sql, (string Name, long Value) parameter) =>
        Command(sql, [(parameter.Name, (object?)parameter.Value)]);

    private SqliteCommand Command(string sql) => Command(sql, Array.Empty<(string, object?)>());

    private void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}
