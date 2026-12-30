using System.Text.RegularExpressions;

namespace FinanceTracker.Storage;

/// <summary>How much of a change could be taken back. What was changed again since, such as on another PC, stays.</summary>
public enum UndoResult { All, Part, Nothing }

/// <summary>The last changes the user made, for one Undo that works on every page. Kept until the app closes.</summary>
public sealed partial class Workspace
{
    /// <summary>How many changes can be taken back, one after the other.</summary>
    public const int ChangesKept = 20;

    private readonly List<UndoStep> _changes = [];

    /// <summary>What can be taken back, the oldest first.</summary>
    public IReadOnlyList<UndoStep> Changes => _changes;

    public UndoStep? LastChange => _changes.LastOrDefault();

    /// <summary>There is another last change, or other words for it.</summary>
    public event EventHandler? LastChangeChanged;

    /// <summary>A change was taken back, by whichever button.</summary>
    public event Action<UndoStep>? Undone;

    /// <summary>A change is too long ago now to be taken back.</summary>
    public event Action<UndoStep>? Expired;

    /// <summary>Takes a change back, the last one or another. For any button the user has: nothing happens once it isn't among the <see cref="Changes"/>.</summary>
    public UndoResult TakeBack(UndoStep step) => _changes.Contains(step) ? Undo(step) : UndoResult.Nothing;

    /// <summary>Makes a change one with the step before it that was only made for it, such as adding the category that a payment is then filed under.</summary>
    /// <returns>What takes back both. Where the change itself came to nothing, that is the step before it.</returns>
    public UndoStep After(UndoStep? earlier, Func<UndoStep> change)
    {
        if (earlier is null)
            return change();
        var at = _changes.IndexOf(earlier);
        var wasRemembering = IsRemembering;
        IsRemembering = false;
        UndoStep step;
        try
        {
            step = change();
        }
        finally
        {
            IsRemembering = wasRemembering;
        }
        if (step.IsEmpty)
        {
            Confirm(earlier);
            return earlier;
        }
        if (at >= 0)
            _changes.RemoveAt(at);
        // The change can be made of several itself.
        AndEarlier(step).Last().Earlier = earlier;
        Remember(step);
        return step;
    }

    // What could be taken back before the changes that are gathered now.
    private List<UndoStep>? _before;

    /// <summary>From here on all changes belong together, such as those in one dialog, until they are kept or taken back.</summary>
    public void Gather()
    {
        if (_before is not null)
            throw new InvalidOperationException("Changes are gathered already.");
        _before = [.. _changes];
        _changes.Clear();
    }

    /// <summary>Something was changed since <see cref="Gather"/>.</summary>
    public bool HasGathered => _before is not null && _changes.Count > 0;

    /// <summary>Makes everything since <see cref="Gather"/> one change.</summary>
    /// <returns>What takes all of it back, or null when nothing was changed.</returns>
    public UndoStep? KeepGathered()
    {
        if (_before is null)
            return null;
        var made = _changes.ToList();
        EndGathering();
        if (made.Count == 0)
            return null;
        for (var i = 1; i < made.Count; i++)
            AndEarlier(made[i]).Last().Earlier = made[i - 1];
        Remember(made[^1]);
        return made[^1];
    }

    /// <summary>Takes back everything since <see cref="Gather"/>.</summary>
    public void TakeBackGathered()
    {
        if (_before is null)
            return;
        while (_changes.Count > 0)
            Undo(_changes[^1]);
        EndGathering();
    }

    private void EndGathering()
    {
        _changes.Clear();
        _changes.AddRange(_before!);
        _before = null;
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Says what a change did. Only the first sentence of a message is used: the rest is about what comes next.</summary>
    public UndoStep Describe(UndoStep step, string text)
    {
        step.Text = SentenceEnd().Split(text.Trim(), 2)[0].TrimEnd('.');
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
        return step;
    }

    /// <summary>Something that was added for now stays, so it can be taken back like any other change.</summary>
    public void Confirm(UndoStep step)
    {
        if (!_changes.Contains(step))
            Remember(step);
    }

    /// <summary>Off while one action makes many changes, which it then remembers as one.</summary>
    internal bool IsRemembering { get; set; } = true;

    internal void Remember(UndoStep step)
    {
        if (step.IsEmpty || !IsRemembering)
            return;
        _changes.Add(step);
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
        if (_changes.Count <= ChangesKept || _before is not null)
            return;
        var oldest = _changes[0];
        _changes.RemoveAt(0);
        Expired?.Invoke(oldest);
    }

    /// <summary>Nothing done until now can be taken back any more, such as once the setup is finished.</summary>
    public void ForgetChanges()
    {
        if (_changes.Count == 0)
            return;
        var forgotten = _changes.ToList();
        _changes.Clear();
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
        foreach (var step in forgotten)
            Expired?.Invoke(step);
    }

    private void Forget(UndoStep step)
    {
        if (_changes.Remove(step))
            LastChangeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static IEnumerable<UndoStep> AndEarlier(UndoStep step)
    {
        for (var s = step; s is not null; s = s.Earlier)
            yield return s;
    }

    // Not after an initial or a short form, such as in "A. Le Coq".
    [GeneratedRegex(@"(?<=[^\s.]{3})[.]\s+(?=\p{Lu})")]
    private static partial Regex SentenceEnd();
}
