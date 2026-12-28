using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

/// <summary>What the rows in Review are put together by.</summary>
public enum GroupBy { None, Merchant, Category, Tag, Account }

/// <summary>Puts rows in groups for Review. A row is in one group only, as it is filed at the moment: a guess counts as what it guesses.</summary>
public static class RowGroups
{
    /// <summary>The groups that are no category and no tag.</summary>
    public const string Open = "", Split = "split", PaysBack = "pays back", Transfers = "transfers", Invested = "invested";

    /// <summary>Income that is tagged Shared: it isn't divided, although a ratio is set.</summary>
    public const string SharedIncome = "shared income";

    internal const string KindPrefix = "kind ";

    public static string KeyOf(LedgerRow row, GroupBy by, Sharing sharing) =>
        by == GroupBy.Merchant ? Merchant.GroupKey(row.Tx)
        // Two accounts can have one name, at two banks or where their numbers end the same.
        : by == GroupBy.Account ? $"{row.Tx.Account}\n{row.Tx.Bank}\n{row.AccountNumber}"
        : row.IsPayingBack ? PaysBack
        : row.IsSplit ? Split
        : by == GroupBy.Category ? row.CategoryId ?? Open
        // They never get a tag, so they may not be among the payments that wait for one: what is chosen for those is for spending.
        : row.IsTransfer ? Transfers
        : row.SectionId == CategoryTree.Investments ? Invested
        : row.Tag == Tags.Shared && row.Parts.FirstOrDefault()?.KindId is { } kind && (sharing.HasKinds || kind == Sharing.ForPartner) ? KindPrefix + kind
        : row.Tag == Tags.Shared && sharing.HasRatio && row.Parts.FirstOrDefault()?.KindId is null ? SharedIncome
        : row.Tag ?? Open;

    /// <summary>The account that an account's group is for.</summary>
    public static TransferSide AccountOf(string key) => key.Split('\n') is [var name, var bank, var number] ? new(bank, name, number) : TransferSide.NotKnown;

    /// <summary>The kind of shared a tag's group is for, or null.</summary>
    public static string? KindOf(string key) => key.StartsWith(KindPrefix, StringComparison.Ordinal) ? key[KindPrefix.Length..] : null;

    /// <summary>
    /// The groups in the order they are shown, each with its rows in the order they came. Merchants with the most rows are first. Categories and tags
    /// have a place of their own, so that a group stays where it is while rows go in and out: what still needs one is first. Accounts go by their names.
    /// </summary>
    public static List<(string Key, List<LedgerRow> Rows)> Of(IEnumerable<LedgerRow> rows, GroupBy by, CategoryTree tree, Sharing sharing)
    {
        var groups = rows.GroupBy(r => KeyOf(r, by, sharing)).Select(g => (g.Key, Rows: g.ToList()));
        if (by == GroupBy.Merchant)
            return groups.OrderByDescending(g => g.Rows.Count).ToList();
        if (by == GroupBy.Account)
            return groups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var inOrder = new List<string> { Open };
        if (by == GroupBy.Category)
            inOrder.AddRange(tree.Sections.SelectMany(s => Under(tree, s.Id)));
        else
            inOrder.AddRange([Tags.Shared, .. sharing.Choices.Select(k => KindPrefix + k.Id), SharedIncome, Tags.Private, Invested]);
        inOrder.AddRange([Split, PaysBack, Transfers]);
        var places = inOrder.Select((key, place) => (key, place)).ToDictionary(p => p.key, p => p.place);
        return groups.OrderBy(g => places.GetValueOrDefault(g.Key, int.MaxValue)).ToList();
    }

    private static IEnumerable<string> Under(CategoryTree tree, string id) => tree.Children(id).SelectMany(c => Under(tree, c.Id).Prepend(c.Id));
}
