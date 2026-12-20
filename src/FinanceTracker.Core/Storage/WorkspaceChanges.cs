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
    public IReadOnlyList<UndoStep> Changes => _changes.Where(c => !c.IsPartOfAnother).ToList();

    public UndoStep? LastChange => _changes.FindLast(c => !c.IsPartOfAnother);

    /// <summary>There is another last change, or other words for it.</summary>
    public event EventHandler? LastChangeChanged;

    /// <summary>A change was taken back, by whichever button.</summary>
    public event Action<UndoStep>? Undone;

    /// <summary>Says what a change did. Only the first sentence of a message is used: the rest is about what comes next.</summary>
    public UndoStep Describe(UndoStep step, string text)
    {
        step.Text = SentenceEnd().Split(text.Trim(), 2)[0].TrimEnd('.');
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
        return step;
    }

    /// <summary>The rows a change was about.</summary>
    public IReadOnlySet<string> RowsOf(UndoStep step) =>
        AndEarlier(step).SelectMany(s => s.Previous).Where(p => p.Entry.Kind == Assign).Select(p => p.Entry.Id).ToHashSet();

    /// <summary>Off while one action makes many changes, which it then remembers as one.</summary>
    internal bool IsRemembering { get; set; } = true;

    internal void Remember(UndoStep step)
    {
        if (step.IsEmpty || !IsRemembering)
            return;
        _changes.RemoveAll(c => c.IsPartOfAnother);
        _changes.Add(step);
        if (_changes.Count > ChangesKept)
            _changes.RemoveAt(0);
        LastChangeChanged?.Invoke(this, EventArgs.Empty);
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
