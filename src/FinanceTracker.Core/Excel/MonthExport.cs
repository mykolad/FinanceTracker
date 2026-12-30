using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Excel;

/// <summary>Writes a month, or any other period, to Excel in the console app's report format. Its Summary has a column for each month.</summary>
public static class MonthExport
{
    public static string FileName(Period period) => $"Offworld Budget {period.Label}.xlsx";

    /// <param name="currency">What the totals are in. Payments in another one that have no rate are then in the workbook, but not in its totals.</param>
    public static void Write(string path, IEnumerable<LedgerRow> rows, CategoryTree tree, Period period, EventBook? events = null, Sharing? sharing = null, bool mine = false, string? currency = null, IReadOnlyDictionary<string, string>? notes = null) =>
        new ReportWriter(WithPayingBack(tree), [Tags.Shared, Tags.Private, Tagger.Untagged], isFromApp: true, sharing is not { HasRatio: true } ? null : mine ? ReportWriter.YourShare : ReportWriter.WholeCost) { BaseCurrency = currency }
            .Write(path, ToTransactions(rows.Where(r => period.Contains(r.Tx.Date)).OrderBy(r => r.Tx.Date).ToList(), tree, events, sharing, currency, notes));

    // As the app would share it: at the kind of its event, else of its category, else the usual one.
    private static string RatioIfShared(LedgerPart part, CategoryTree tree, EventBook? events, Sharing? sharing)
    {
        if (sharing is not { Usual: { } usual })
            return "";
        var kind = part.KindId ?? sharing.Resolve(events?.Find(part.EventId)?.Kind ?? (part.CategoryId is { } category ? tree.DefaultKind(category) : null));
        return (sharing.Find(kind) ?? usual).On(part.Row.Tx.Date).Mine.ToString();
    }

    // In the workbook every row has a category, and only Transfers are left out of Net.
    // The user can have a category of that name already.
    private static string PayingBack(CategoryTree tree)
    {
        var taken = tree.Sections.SelectMany(s => tree.Children(s.Id)).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Enumerable.Range(1, int.MaxValue).Select(i => i == 1 ? "Paying back" : $"Paying back {i}").First(n => !taken.Contains(n));
    }

    private static CategoriesConfig WithPayingBack(CategoryTree tree)
    {
        var config = tree.ToConfig();
        var name = PayingBack(tree);
        config.Categories[Categorizer.TransfersSection][name] = [name];
        return config;
    }

    private static Transaction PaidBack(LedgerRow row, string category, string ratio, string note) => new()
    {
        Date = row.Tx.Date, Bank = row.Tx.Bank, Account = row.Tx.Account, Description = row.Tx.Description, Counterparty = row.Tx.Counterparty, Amount = row.Tx.Amount, Currency = row.Tx.Currency,
        Category = category, Subcategory = category, Tag = Tags.Private, Transfer = TransferMatcher.Unmatched, MatchedRule = "Paying back", RatioIfShared = ratio, Notes = note,
    };

    /// <summary>One transaction per row, or per line of a split one, with the classification filled in.</summary>
    public static List<Transaction> ToTransactions(IReadOnlyList<LedgerRow> rows, CategoryTree tree, EventBook? events = null, Sharing? sharing = null, string? currency = null, IReadOnlyDictionary<string, string>? notes = null)
    {
        // By id: rows with only the user's share are copies, and their other side is the row itself.
        var exported = rows.Select(r => r.Id).ToHashSet();
        var payingBack = PayingBack(tree);
        return rows.SelectMany(row => row.IsPayingBack ? [PaidBack(row, payingBack, sharing?.Usual?.On(row.Tx.Date).Mine.ToString() ?? "", notes?.GetValueOrDefault(row.Id) ?? "")] : row.Parts.Select(part =>
        {
            var leaf = tree.Leaf(part.CategoryId);
            var isTransfer = part.SectionId == CategoryTree.Transfers;
            // A pair only cancels out when both sides are in the workbook.
            var pair = row.OtherSide is { } other && other.Tx.Currency == row.Tx.Currency && exported.Contains(other.Id) ? row.PairId! : TransferMatcher.Unmatched;
            // The app leaves it out of its totals too, and says so.
            var hasNoRate = currency is not null && part.Currency != currency && !isTransfer;
            return new Transaction
            {
                Date = row.Tx.Date,
                Bank = row.Tx.Bank,
                Account = row.Tx.Account,
                Description = row.Tx.Description,
                Counterparty = row.Tx.Counterparty,
                Amount = hasNoRate ? 0 : part.Amount,
                Currency = part.Currency,
                OriginalAmount = hasNoRate || part.Converted is not null ? part.Original : null,
                OriginalCurrency = part.Converted is null && !hasNoRate ? "" : row.Tx.Currency,
                Category = leaf is null ? Categorizer.UncategorizedCategory : tree.Find(leaf.ParentId)!.Name,
                Subcategory = leaf?.Name ?? Categorizer.UncategorizedSubcategory,
                Tag = part.Tag ?? (isTransfer ? Tags.Private : Tagger.Untagged),
                Transfer = isTransfer ? pair : "",
                MatchedRule = row.Source is RowSource.Rule or RowSource.Learned ? row.RuleName : row.Source == RowSource.None ? "" : row.Source.ToString(),
                MatchedTagRule = row.TagRuleName,
                Notes = notes?.GetValueOrDefault(row.Id) ?? "",
                Event = events?.Find(part.EventId)?.Name ?? "",
                Ratio = part.KindId == Sharing.ForUser ? "All yours" : sharing?.Find(part.KindId)?.On(row.Tx.Date).Mine.ToString() ?? "",
                RatioIfShared = RatioIfShared(part, tree, events, sharing),
                WholeAmount = part.KindId is null ? null : hasNoRate ? 0 : part.Whole,
            };
        })).ToList();
    }
}
