namespace FinanceTracker.Ledger;

/// <summary>A label for payments that belong together, such as a trip. Everything else about it follows from them.</summary>
/// <param name="Into">The event this one was merged into. Its payments still name this one, and count for the other.</param>
public sealed record LedgerEvent(string Id, string Name, string CreatedAt = "", string? Into = null)
{
    /// <summary>The kind of shared its shared payments are, where that isn't the usual one.</summary>
    public string? Kind { get; init; }
}

/// <summary>
/// The user's events. A payment can name one that is gone by now, or that was merged into another, also on
/// another PC that hadn't heard of it: <see cref="Resolve"/> says what that comes to.
/// </summary>
public sealed class EventBook
{
    public static readonly EventBook Empty = new([]);

    private readonly Dictionary<string, LedgerEvent> _stored;

    public EventBook(IEnumerable<LedgerEvent> stored)
    {
        _stored = stored.ToDictionary(e => e.Id);
        All = _stored.Values.Where(e => Resolve(e.Id) == e.Id).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>The events there are, by name.</summary>
    public IReadOnlyList<LedgerEvent> All { get; }

    public LedgerEvent? Find(string? id) => Resolve(id) is { } found ? _stored[found] : null;

    /// <summary>The event a payment belongs to, given the one it names.</summary>
    public string? Resolve(string? id)
    {
        var passed = new List<string>();
        while (id is not null && _stored.TryGetValue(id, out var found))
        {
            if (found.Into is null)
                return id;
            // Two PCs can each merge one event into the other. Both then come to the same one.
            if (passed.IndexOf(id) is >= 0 and var start)
                return passed.Skip(start).Min(StringComparer.Ordinal);
            passed.Add(id);
            id = found.Into;
        }
        return null;
    }

    /// <summary>Why a name can't be used, or null.</summary>
    public string? NameProblem(string name, string? exceptId = null) =>
        string.IsNullOrWhiteSpace(name) ? "Enter a name."
            : All.FirstOrDefault(e => e.Id != exceptId && e.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } taken
                ? $"There's already an event called {taken.Name}." : null;
}
