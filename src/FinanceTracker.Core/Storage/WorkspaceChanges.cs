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

    /// <summary>Makes the change that was made just now one with an earlier one, so that both are taken back together, such as all that was changed in one dialog.</summary>
    /// <returns>What takes back both.</returns>
    public UndoStep Join(UndoStep? earlier, UndoStep step)
    {
        if (earlier is null || ReferenceEquals(earlier, step))
            return step;
        if (step.IsEmpty)
            return earlier;
        // Taken back meanwhile.
        if (!_changes.Remove(earlier))
            return step;
        AndEarlier(step).Last().Earlier = earlier;
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
        return step;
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
        if (_changes.Count <= ChangesKept)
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
