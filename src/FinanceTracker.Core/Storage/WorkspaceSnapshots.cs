namespace FinanceTracker.Storage;

/// <summary>Snapshots of all the data, and replacing it: with one of them, or with nothing.</summary>
public sealed partial class Workspace
{
    /// <summary>
    /// All the data was replaced, here or on another device, so whatever a page shows or remembers of it is gone. Before <see cref="Changed"/>.
    /// </summary>
    public event Action<DataReplaced>? Replaced;

    /// <summary>Another number each time the data is replaced. What was begun before, such as a text being typed, may not be saved into the data after it.</summary>
    public int Generation { get; private set; }

    private const string Snap = StateStore.SharedSnapshots;

    /// <summary>Those on this device and those that others share with it, newest first.</summary>
    public IReadOnlyList<Snapshot> Snapshots
    {
        get
        {
            // One that was deleted elsewhere is gone as soon as that is known, also when the app was stopped before it was removed.
            var here = _store.Snapshots().Where(s => !IsDeleted(s.Id)).ToList();
            return [.. here.Concat(Shared().Where(s => here.All(h => h.Id != s.Id)).Select(s => s.Snapshot)).OrderByDescending(s => s.Made).ThenBy(s => s.Id, StringComparer.Ordinal)];
        }
    }

    private bool IsDeleted(string id) => Read<bool?>(Snap, id, Deleted) == true;

    private IEnumerable<(string Id, SharedSnapshot Of, Snapshot Snapshot)> Shared()
    {
        foreach (var id in _store.Ids(Snap).Where(SnapshotFile.IsId))
        {
            if (!IsDeleted(id) && Read<SharedSnapshot>(Snap, id, Doc) is { } of)
                yield return (id, of, new Snapshot(id, DateTimeOffset.FromUnixTimeMilliseconds(of.Made), Enum.TryParse<SnapshotReason>(of.Reason, out var reason) ? reason : SnapshotReason.User, of.Transactions, Day(of.First), Day(of.Last)) { IsFromElsewhere = true });
        }

        static DateOnly? Day(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", out var day) ? day : null;
    }

    public Snapshot TakeSnapshot() => Take(SnapshotReason.User);

    private Snapshot Take(SnapshotReason reason)
    {
        var snapshot = _store.TakeSnapshot(reason);
        ShareSnapshots();
        return snapshot;
    }

    // Tells the other devices of those that they don't know yet. The next sync sends the file.
    private void ShareSnapshots()
    {
        var known = _store.Ids(Snap).ToHashSet();
        Refresh(_store.Write(_store.Snapshots().Where(s => SharedSnapshot.IsShared(s.Reason) && !known.Contains(s.Id)).Select(s => Set(Snap, s.Id, Doc, new SharedSnapshot(
            s.Made.ToUnixTimeMilliseconds(), s.Reason.ToString(), s.Transactions, s.First?.ToString("yyyy-MM-dd"), s.Last?.ToString("yyyy-MM-dd"), _store.DeviceId,
            Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))))).ToList()));
    }

    /// <summary>
    /// The app's own snapshot before an import adds or changes anything. At most one a day on each device, before the first import of it, and only the latest few are kept.
    /// </summary>
    public void KeepBeforeImport()
    {
        var today = Day(_store.Now);
        // Payments that were left out are no rows, and are stored all the same.
        if ((Rows.Count > 0 || Imported.Count > 0) && !_store.Snapshots().Any(s => s.Reason == SnapshotReason.Import && Day(s.Made) == today))
        {
            Take(SnapshotReason.Import);
            DeleteOldSnapshots();
        }

        static DateTime Day(DateTimeOffset time) => time.ToLocalTime().Date;
    }

    /// <summary>Whether going back or a reset would keep what there is now as a snapshot. Not when nobody has done anything yet, as just after a reset.</summary>
    public bool HasAnythingToKeep => _store.HasAnything;

    /// <summary>Whether what there was before the data was replaced the last time was kept as a snapshot.</summary>
    public bool HasKeptWhatWas => _store.HasKept;

    /// <summary>On every device, where it is shared. Nothing brings it back.</summary>
    public void DeleteSnapshot(string id) => DeleteSnapshots([id]);

    private void DeleteSnapshots(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0)
            return;
        _store.DeleteSnapshots(ids);
        var shared = _store.Ids(Snap).ToHashSet();
        // Without what it said, so that the key is gone as well.
        Refresh(_store.Write(ids.Where(shared.Contains).SelectMany(id => new[] { Set(Snap, id, Deleted, true), Set<SharedSnapshot>(Snap, id, Doc, null) }).ToList()));
    }

    /// <summary>
    /// Deletes those that the app made and doesn't keep any longer: <see cref="Snapshot.KeptFor"/>, <see cref="Snapshot.KeptBeforeImports"/>. The second is for all devices together.
    /// And those that were deleted on another device. That is at the start too, as the app can have been stopped just after it heard of it.
    /// </summary>
    public void DeleteOldSnapshots()
    {
        // All of them were deleted with a reset that arrived here. Some of what this device knew until then was not known there.
        if (_store.LastCleared is { } cleared && Sync.TakeReplacedBefore(cleared) is { Count: > 0 } before)
            DeleteSnapshots(Snapshots.Select(s => s.Id).Where(before.Contains).ToList());
        if (_store.Snapshots().Select(s => s.Id).Where(IsDeleted).ToList() is { Count: > 0 } gone)
            _store.DeleteSnapshots(gone);
        ShareSnapshots();
        var all = Snapshots;
        DeleteSnapshots(all.Where(s => s.IsAutomatic && s.Reason != SnapshotReason.Import && _store.Now - s.Made > Snapshot.KeptFor)
            .Concat(all.Where(s => s.Reason == SnapshotReason.Import).Skip(Snapshot.KeptBeforeImports)).Select(s => s.Id).ToList());
    }

    /// <summary>Whether it can be gone back to now, as far as names say. One from another device can still be on its way.</summary>
    public bool IsSnapshotThere(Snapshot snapshot) => !snapshot.IsFromElsewhere || (Sync.Path is { } folder && SharedFiles.Exists(SnapshotFile.PathOf(folder, snapshot.Id)));

    /// <summary>The first step of going back to one. Run it, in the background if it can take a while, and then <see cref="Restore(SnapshotFetch)"/>.</summary>
    /// <param name="file">Where the app has just brought it from the cloud to. Null when it is read in the sync folder.</param>
    public SnapshotFetch Fetch(string snapshotId, string? file = null)
    {
        if (_store.Snapshots().Any(s => s.Id == snapshotId))
            return new SnapshotFetch(snapshotId, true, null, []);
        // It can have been deleted on another device since the list was shown.
        return Sync.Path is { } folder && Shared().FirstOrDefault(s => s.Id == snapshotId).Of is { } of ? new SnapshotFetch(snapshotId, false, file ?? SnapshotFile.PathOf(folder, snapshotId), Convert.FromBase64String(of.Key))
            : new SnapshotFetch(snapshotId, false, null, []);
    }

    /// <summary>Goes back to a snapshot, on this device and every other one that syncs with it. What there is now is kept as a snapshot.</summary>
    /// <returns>False when not all of it is here yet, or it was deleted meanwhile, such as by a sync. Nothing has changed then.</returns>
    public bool Restore(SnapshotFetch fetch)
    {
        if (!fetch.IsReady || Snapshots.All(s => s.Id != fetch.Id) || (fetch.IsHere && _store.Snapshots().All(s => s.Id != fetch.Id)))
            return false;
        Sync.Replace(fetch.IsHere ? fetch.Id : null, fetch.Changes);
        StartAnew(null);
        return true;
    }

    public bool Restore(string snapshotId)
    {
        var fetch = Fetch(snapshotId);
        fetch.Run();
        return Restore(fetch);
    }

    /// <summary>
    /// Deletes all the data, on this device and every other one that syncs with it. It is kept as a snapshot on each, unless those go too. What is of this device only stays, such as the sync folder and how the app is unlocked.
    /// </summary>
    /// <param name="withSnapshots">Every snapshot goes, on every device, and nothing is kept. There is no way back.</param>
    public void Reset(bool withSnapshots = false)
    {
        if (withSnapshots)
            DeleteSnapshots(Snapshots.Select(s => s.Id).ToList());
        Sync.Replace(null, keeps: !withSnapshots);
        // For those that other devices have and this one hasn't heard of.
        if (withSnapshots && Sync.EditionNow is { } edition)
            _store.Write([(StateStore.SnapshotsCleared(edition), "true")]);
        StartAnew(null);
    }

    /// <param name="isResetElsewhere">Null when it was done here.</param>
    private void StartAnew(bool? isResetElsewhere)
    {
        // Nothing of before can be undone: the values it would put back are gone.
        Generation++;
        _before = null;
        ForgetChanges();
        foreach (var values in (System.Collections.IDictionary[])[_transactions, _byHand, _assignments, _nodes, _rules, _imports, _formats, _events, _files])
            values.Clear();
        (_filesByRow, _pairs, _covered, _tree, _book, _isHalfSuggested) = (null, null, null, null, null, false);
        SetInReview([]);
        _store.SetMeta(Adding, null);
        ForgetWorkedOut();
        Load();
        Replaced?.Invoke(isResetElsewhere switch { null => DataReplaced.Here, true => DataReplaced.ResetElsewhere, _ => DataReplaced.RestoredElsewhere });
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Where the data was replaced, and with what.</summary>
public enum DataReplaced { Here, ResetElsewhere, RestoredElsewhere }
