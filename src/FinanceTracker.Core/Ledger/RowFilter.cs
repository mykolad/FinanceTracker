using FinanceTracker.Categorization;

namespace FinanceTracker.Ledger;

/// <summary>
/// Which transactions Review shows, by category and by tag. Both have to be true of the same line of a split payment, and only the
/// lines that fit are added up, so that the total is that of the category or tag.
/// </summary>
/// <param name="CategoryId">A section, a category with its subcategories, a subcategory, or <see cref="None"/> for no category yet.</param>
/// <param name="Tag">Shared of any kind, Private, a group of tags as in <see cref="RowGroups"/>, <see cref="Divided"/>, or <see cref="None"/> for spending that has none yet.</param>
/// <param name="EventId">Only what belongs to this event, as the lines of a split payment can each be in another one.</param>
public sealed record RowFilter(string? CategoryId = null, string? Tag = null, string? EventId = null)
{
    public const string None = RowSearch.None;

    /// <summary>Everything that is divided with the partner, of whichever kind.</summary>
    public const string Divided = "divided";

    public static readonly RowFilter Everything = new();

    public static string OfKind(string kindId) => RowGroups.KindPrefix + kindId;

    public bool IsEverything => CategoryId is null && Tag is null && EventId is null;

    /// <summary>What of a row fits: all of its lines, some or none. Paying back has none.</summary>
    public IReadOnlyList<LedgerPart> PartsOf(LedgerRow row, CategoryTree tree) => IsEverything ? row.Parts : row.Parts.Where(p => (EventId is null || p.EventId == EventId) && IsInCategory(p, tree) && HasTag(p)).ToList();

    public bool Has(LedgerRow row, CategoryTree tree) => IsEverything || PartsOf(row, tree).Count > 0;

    /// <summary>What of a row counts here, as the bank has it.</summary>
    public decimal AmountOf(LedgerRow row, CategoryTree tree) => IsEverything ? row.Tx.Amount : PartsOf(row, tree).Sum(p => p.Original);

    private bool IsInCategory(LedgerPart part, CategoryTree tree) =>
        CategoryId is null || (CategoryId == None ? part.CategoryId is null : part.CategoryId is { } id && tree.LeavesUnder(CategoryId).Any(l => l.Id == id));

    private bool HasTag(LedgerPart part) => Tag switch
    {
        null => true,
        None => part.Tag is null && (part.SectionId == CategoryTree.Spending || (part.SectionId is null && part.Amount < 0)),
        Divided => part.KindId is not null,
        RowGroups.SharedIncome => part.Tag == Tags.Shared && part.KindId is null,
        _ => RowGroups.KindOf(Tag) is { } kind ? part.KindId == kind : part.Tag == Tag,
    };
}
