namespace FinanceTracker.Ledger;

/// <summary>
/// Which columns the lists of transactions show, and in what order. One choice for every list: each takes the columns it has.
/// </summary>
public sealed class ListColumns
{
    public const string Date = "date", Description = "description", Amount = "amount", Category = "category", Tag = "tag", Account = "account", Source = "source";

    private static readonly string[] All = [Date, Description, Amount, Category, Tag, Account, Source];

    public static readonly ListColumns Default = new(All, []);

    private readonly HashSet<string> _hidden;

    /// <param name="order">What isn't a column is left out, and one that is missing goes after the one it usually follows.</param>
    public ListColumns(IEnumerable<string> order, IEnumerable<string> hidden)
    {
        var columns = order.Where(All.Contains).Distinct().ToList();
        for (var i = 0; i < All.Length; i++)
        {
            if (!columns.Contains(All[i]))
                columns.Insert(i == 0 ? 0 : columns.IndexOf(All[i - 1]) + 1, All[i]);
        }
        Order = columns;
        _hidden = hidden.Where(c => All.Contains(c) && CanHide(c)).ToHashSet();
    }

    /// <summary>Every column, also those that aren't shown.</summary>
    public IReadOnlyList<string> Order { get; }

    /// <summary>A list says nothing without the others.</summary>
    public static bool CanHide(string column) => column is Tag or Account or Source;

    public bool IsShown(string column) => !_hidden.Contains(column);

    /// <summary>What a list with these columns shows, in order.</summary>
    public IReadOnlyList<string> Of(IReadOnlyCollection<string> has) => Order.Where(c => IsShown(c) && has.Contains(c)).ToList();

    /// <summary>As it is stored, with a minus in front of what is hidden.</summary>
    public string Write() => string.Join(',', Order.Select(c => IsShown(c) ? c : "-" + c));

    public static ListColumns Read(string? stored)
    {
        var columns = (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new ListColumns(columns.Select(c => c.TrimStart('-')), columns.Where(c => c.StartsWith('-')).Select(c => c[1..]));
    }
}
