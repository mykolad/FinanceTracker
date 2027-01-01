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

    /// <summary>Those on this device, newest first.</summary>
    public IReadOnlyList<Snapshot> Snapshots => _store.Snapshots();

    public Snapshot TakeSnapshot() => _store.TakeSnapshot(SnapshotReason.User);

    /// <summary>
    /// The app's own snapshot before an import adds or changes anything. At most one a day, before the first import of it, and only the latest few are kept.
    /// </summary>
    public void KeepBeforeImport()
    {
        var today = Day(_store.Now);
        // Payments that were left out are no rows, and are stored all the same.
        if ((Rows.Count > 0 || Imported.Count > 0) && !Snapshots.Any(s => s.Reason == SnapshotReason.Import && Day(s.Made) == today))
        {
            _store.TakeSnapshot(SnapshotReason.Import);
            _store.DeleteOldSnapshots();
        }

        static DateTime Day(DateTimeOffset time) => time.ToLocalTime().Date;
    }

    /// <summary>Whether going back or a reset would keep what there is now as a snapshot. Not when nobody has done anything yet, as just after a reset.</summary>
    public bool HasAnythingToKeep => _store.HasAnything;

    /// <summary>Whether what there was before the data was replaced the last time was kept as a snapshot.</summary>
    public bool HasKeptWhatWas => _store.HasKept;

    public void DeleteSnapshot(string id) => _store.DeleteSnapshots([id]);

    /// <summary>Deletes those that the app made and doesn't keep any longer: <see cref="Snapshot.KeptFor"/>, <see cref="Snapshot.KeptBeforeImports"/>.</summary>
    public void DeleteOldSnapshots() => _store.DeleteOldSnapshots();

    /// <summary>Goes back to a snapshot, on this device and every other one that syncs with it. What there is now is kept as a snapshot.</summary>
    public void Restore(string snapshotId)
    {
        Sync.Replace(snapshotId);
        StartAnew(null);
    }

    /// <summary>Deletes all the data, on this device and every other one that syncs with it. It is kept as a snapshot on each. What is of this device only stays, such as the sync folder and how the app is unlocked.</summary>
    public void Reset()
    {
        Sync.Replace(null);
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
