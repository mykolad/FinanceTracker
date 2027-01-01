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

    public void DeleteSnapshot(string id) => _store.DeleteSnapshots([id]);

    /// <summary>Deletes those that the app made more than <see cref="Snapshot.KeptFor"/> ago.</summary>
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
