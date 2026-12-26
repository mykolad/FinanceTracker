namespace FinanceTracker.Ledger;

/// <summary>One line of a list of categories.</summary>
/// <param name="Id">Null for no category at all.</param>
/// <param name="Section">What it stands under in the list, or empty.</param>
/// <param name="Name">Its own name, without what it is in.</param>
/// <param name="Path">All that it is found by.</param>
public sealed record CategoryChoice(string? Id, string Label, string Section, string Name, string Path);

/// <summary>What is left of a list of categories while the user types.</summary>
public static class CategorySearch
{
    /// <summary>
    /// Those that have every word that was typed. Typing "gifts" finds Gifts › Gifts and Gifts › Charity, and the one that is called so comes
    /// first, as somebody who wants the other would type "charity". The sections stay together, and otherwise the order stays as it was.
    /// </summary>
    public static IReadOnlyList<CategoryChoice> Find(IEnumerable<CategoryChoice> choices, string typed)
    {
        var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string text) => words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        return choices.Where(c => Has(c.Path)).GroupBy(c => c.Section).OrderBy(s => !s.Any(c => Has(c.Name)))
            .SelectMany(s => s.OrderBy(c => !Has(c.Name))).ToList();
    }
}
