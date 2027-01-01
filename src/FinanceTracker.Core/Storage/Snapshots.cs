using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace FinanceTracker.Storage;

/// <summary>Why a snapshot was made. All but the user's own are made by the app, just before an import or before the data on this device is replaced.</summary>
public enum SnapshotReason { User, Reset, Restore, ResetElsewhere, RestoreElsewhere, Import }

/// <summary>All the data as it was at one moment, kept in this device's database.</summary>
/// <param name="Transactions">How many there were.</param>
/// <param name="First">The day of the earliest transaction. Null when there were none, or when it was made before the app kept this.</param>
/// <param name="Last">The day of the latest one.</param>
public sealed record Snapshot(string Id, DateTimeOffset Made, SnapshotReason Reason, int Transactions, DateOnly? First = null, DateOnly? Last = null)
{
    /// <summary>How long one is kept that the app made before the data was replaced.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    /// <summary>How many of those made before an import are kept, however old they are: statements come once or twice a month, so after days of any number there could be none.</summary>
    public const int KeptBeforeImports = 6;

    public bool IsAutomatic => Reason != SnapshotReason.User;
}

public sealed partial class StateStore
{
    // The state is packed, as most of it is text that repeats. What is in files such as receipts is apart, once for all snapshots: it never changes.
    // The days are apart as well, as databases from before they were kept have the first table already.
    private const string SnapshotTables = """
            CREATE TABLE IF NOT EXISTS snapshots (id TEXT PRIMARY KEY, made INTEGER NOT NULL, reason TEXT NOT NULL, transactions INTEGER NOT NULL, state BLOB NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS snapshot_files (snapshot TEXT NOT NULL, id TEXT NOT NULL, field TEXT NOT NULL, stamp TEXT NOT NULL, PRIMARY KEY (snapshot, id, field)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS snapshot_content (id TEXT NOT NULL, field TEXT NOT NULL, value TEXT NOT NULL, PRIMARY KEY (id, field)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS snapshot_dates (snapshot TEXT PRIMARY KEY, first TEXT NOT NULL, last TEXT NOT NULL) WITHOUT ROWID;
            """;

    // The month that the trial exported first. It is no data of the user's, and a reset doesn't begin another trial.
    private const string NotReplaced = "export";

    /// <summary>The day of each transaction there is, for the snapshots that are made here.</summary>
    internal Func<IReadOnlyCollection<DateOnly>> TransactionDays { get; set; } = () => [];

    /// <summary>Whether anybody has done anything yet, so that there is something to keep.</summary>
    internal bool HasAnything => _state.Any(s => s.Key.Kind != NotReplaced && !s.Value.Stamp.EndsWith("-seed", StringComparison.Ordinal));

    /// <summary>Whether a snapshot was made of what the last <see cref="Replace"/> replaced.</summary>
    internal bool HasKept { get; private set; }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<Snapshot> Snapshots()
    {
        using var command = Command("SELECT id, made, reason, transactions, first, last FROM snapshots LEFT JOIN snapshot_dates ON snapshot = id ORDER BY made DESC, id");
        using var reader = command.ExecuteReader();
        var snapshots = new List<Snapshot>();
        while (reader.Read())
            snapshots.Add(new Snapshot(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)), Enum.TryParse<SnapshotReason>(reader.GetString(2), out var reason) ? reason : SnapshotReason.User, reader.GetInt32(3), Day(4), Day(5)));
        return snapshots;

        DateOnly? Day(int column) => reader.IsDBNull(column) ? null : DateOnly.ParseExact(reader.GetString(column), DayFormat, CultureInfo.InvariantCulture);
    }

    private const string DayFormat = "yyyy-MM-dd";

    public Snapshot TakeSnapshot(SnapshotReason reason)
    {
        Snapshot? made = null;
        AtOnce(() => made = Keep(reason));
        return made!;
    }

    private Snapshot Keep(SnapshotReason reason)
    {
        var days = TransactionDays();
        var snapshot = new Snapshot(Guid.NewGuid().ToString("N"), _now(), reason, days.Count, days.Count > 0 ? days.Min() : null, days.Count > 0 ? days.Max() : null);
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        using (var text = new StreamWriter(zip))
        {
            foreach (var (entry, cell) in _state)
            {
                if (entry.Kind is not (Content or NotReplaced))
                    text.Write(JsonSerializer.Serialize(new Change(entry.Kind, entry.Id, entry.Field, cell.Value, cell.Stamp), CoreJson.Default.Change) + "\n");
            }
        }
        using (var insert = Command("INSERT INTO snapshots VALUES ($id, $made, $reason, $transactions, $state)", ("$id", snapshot.Id), ("$made", snapshot.Made.ToUnixTimeMilliseconds()),
            ("$reason", reason.ToString()), ("$transactions", snapshot.Transactions), ("$state", packed.ToArray())))
            insert.ExecuteNonQuery();
        if (snapshot is { First: { } first, Last: { } last })
        {
            using var dates = Command("INSERT INTO snapshot_dates VALUES ($snapshot, $first, $last)", ("$snapshot", snapshot.Id),
                ("$first", first.ToString(DayFormat, CultureInfo.InvariantCulture)), ("$last", last.ToString(DayFormat, CultureInfo.InvariantCulture)));
            dates.ExecuteNonQuery();
        }
        Execute($"INSERT OR IGNORE INTO snapshot_content SELECT id, field, value FROM state WHERE kind = '{Content}' AND value IS NOT NULL");
        using (var files = Command($"INSERT INTO snapshot_files SELECT $snapshot, id, field, stamp FROM state WHERE kind = '{Content}' AND value IS NOT NULL", ("$snapshot", snapshot.Id)))
            files.ExecuteNonQuery();
        return snapshot;
    }

    public void DeleteSnapshots(IEnumerable<string> ids) => AtOnce(() =>
    {
        foreach (var id in ids)
        {
            foreach (var table in (string[])["snapshots WHERE id", "snapshot_files WHERE snapshot", "snapshot_dates WHERE snapshot"])
            {
                using var command = Command($"DELETE FROM {table} = $id", ("$id", id));
                command.ExecuteNonQuery();
            }
        }
        Execute("DELETE FROM snapshot_content WHERE NOT EXISTS (SELECT 1 FROM snapshot_files f WHERE f.id = snapshot_content.id AND f.field = snapshot_content.field)");
    });

    /// <summary>Deletes those that the app made and doesn't keep any longer.</summary>
    internal void DeleteOldSnapshots()
    {
        var all = Snapshots();
        var old = all.Where(s => s.IsAutomatic && s.Reason != SnapshotReason.Import && _now() - s.Made > Snapshot.KeptFor)
            .Concat(all.Where(s => s.Reason == SnapshotReason.Import).Skip(Snapshot.KeptBeforeImports)).Select(s => s.Id).ToList();
        if (old.Count > 0)
            DeleteSnapshots(old);
    }

    /// <summary>
    /// Puts a snapshot, or nothing, in the place of all there is, in one step that also keeps what there was. All of it is queued for the sync folder when there is one.
    /// </summary>
    /// <param name="snapshotId">The snapshot to go back to, or null to begin empty.</param>
    /// <param name="reason">For the snapshot of what there was. None is made when nobody has done anything yet.</param>
    /// <param name="also">Settings of the store that change with it.</param>
    internal void Replace(string? snapshotId, SnapshotReason reason, Action also)
    {
        var next = snapshotId is null ? [] : Read(snapshotId);
        var isToKeep = HasAnything;
        AtOnce(() =>
        {
            if (isToKeep)
                Keep(reason);
            Execute($"DELETE FROM state WHERE kind <> '{NotReplaced}'; DELETE FROM outbox; DELETE FROM applied_files;");
            using (var insert = Command("INSERT INTO state VALUES ($kind, $id, $field, $value, $stamp)"))
            {
                foreach (var name in (string[])["$kind", "$id", "$field", "$value", "$stamp"])
                    insert.Parameters.Add(name, SqliteType.Text);
                foreach (var change in next)
                {
                    (insert.Parameters[0].Value, insert.Parameters[1].Value, insert.Parameters[2].Value) = (change.Kind, change.Id, change.Field);
                    (insert.Parameters[3].Value, insert.Parameters[4].Value) = ((object?)change.Value ?? DBNull.Value, change.Stamp);
                    insert.ExecuteNonQuery();
                }
            }
            if (snapshotId is not null)
            {
                using var files = Command($"INSERT INTO state SELECT '{Content}', f.id, f.field, c.value, f.stamp FROM snapshot_files f JOIN snapshot_content c ON c.id = f.id AND c.field = f.field WHERE f.snapshot = $snapshot", ("$snapshot", snapshotId));
                files.ExecuteNonQuery();
            }
            if (GetMeta("syncFolder") is not null)
                QueueEverything();
            also();
        });
        // Only once it's on disk.
        HasKept = isToKeep;
        _state.Clear();
        _fields.Clear();
        ReadState();
    }

    private List<Change> Read(string snapshotId)
    {
        using var command = Command("SELECT state FROM snapshots WHERE id = $id", ("$id", snapshotId));
        if (command.ExecuteScalar() is not byte[] packed)
            throw new InvalidOperationException("There is no such snapshot.");
        using var text = new StreamReader(new GZipStream(new MemoryStream(packed), CompressionMode.Decompress));
        var changes = new List<Change>();
        while (text.ReadLine() is { } line)
            changes.Add(JsonSerializer.Deserialize(line, CoreJson.Default.Change)!);
        return changes;
    }
}
