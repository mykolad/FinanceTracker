using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Excel;

/// <summary>Writes a month to Excel in the console app's report format.</summary>
public static class MonthExport
{
    public static string FileName(YearMonth month) => $"FinanceTracker {month.Label}.xlsx";

    public static void Write(string path, IEnumerable<LedgerRow> rows, CategoryTree tree, YearMonth month, EventBook? events = null, Sharing? sharing = null, bool mine = false) =>
<<<<<<< HEAD
        new ReportWriter(WithPayingBack(tree), [Tags.Shared, Tags.Private, Tagger.Untagged], isFromApp: true, sharing is not { HasRatio: true } ? null : mine ? "your share" : "whole cost")
=======
        new ReportWriter(tree.ToConfig(), [Tags.Shared, Tags.Private, Tagger.Untagged], isFromApp: true, sharing is not { HasRatio: true } ? null : mine ? ReportWriter.YourShare : ReportWriter.WholeCost)
>>>>>>> claude/shared-ratios-1797708467
            .Write(path, ToTransactions(rows.Where(r => r.Month == month).OrderBy(r => r.Tx.Date).ToList(), tree, events, sharing));

    // In the workbook every row has a category, and only Transfers are left out of Net.
    private static string PayingBack(CategoryTree tree) => tree.Sections.SelectMany(s => tree.Children(s.Id)).Any(c => c.Name.Equals("Paying back", StringComparison.OrdinalIgnoreCase)) ? "Paying back (shared costs)" : "Paying back";

    private static CategoriesConfig WithPayingBack(CategoryTree tree)
    {
        var config = tree.ToConfig();
        config.Categories[Categorizer.TransfersSection][PayingBack(tree)] = [PayingBack(tree)];
        return config;
    }

    private static Transaction PaidBack(LedgerRow row, CategoryTree tree) => new()
    {
        Date = row.Tx.Date, Bank = row.Tx.Bank, Account = row.Tx.Account, Description = row.Tx.Description, Counterparty = row.Tx.Counterparty, Amount = row.Tx.Amount, Currency = row.Tx.Currency,
        Category = PayingBack(tree), Subcategory = PayingBack(tree), Tag = Tags.Private, Transfer = TransferMatcher.Unmatched, MatchedRule = "Paying back",
    };

    /// <summary>One transaction per row, or per line of a split one, with the classification filled in.</summary>
    public static List<Transaction> ToTransactions(IReadOnlyList<LedgerRow> rows, CategoryTree tree, EventBook? events = null, Sharing? sharing = null)
    {
        // By id: rows with only the user's share are copies, and their other side is the row itself.
        var exported = rows.Select(r => r.Id).ToHashSet();
        return rows.SelectMany(row => row.IsPayingBack ? [PaidBack(row, tree)] : row.Parts.Select(part =>
        {
            var leaf = tree.Leaf(part.CategoryId);
            var isTransfer = part.SectionId == CategoryTree.Transfers;
            // A pair only cancels out when both sides are in the workbook.
            var pair = row.OtherSide is { } other && exported.Contains(other.Id) ? row.PairId! : TransferMatcher.Unmatched;
            return new Transaction
            {
                Date = row.Tx.Date,
                Bank = row.Tx.Bank,
                Account = row.Tx.Account,
                Description = row.Tx.Description,
                Counterparty = row.Tx.Counterparty,
                Amount = part.Amount,
                Currency = row.Tx.Currency,
                Category = leaf is null ? Categorizer.UncategorizedCategory : tree.Find(leaf.ParentId)!.Name,
                Subcategory = leaf?.Name ?? Categorizer.UncategorizedSubcategory,
                Tag = part.Tag ?? (isTransfer ? Tags.Private : Tagger.Untagged),
                Transfer = isTransfer ? pair : "",
                MatchedRule = row.Source is RowSource.Rule or RowSource.Learned ? row.RuleName : row.Source == RowSource.None ? "" : row.Source.ToString(),
                MatchedTagRule = row.TagRuleName,
                Event = events?.Find(part.EventId)?.Name ?? "",
                Ratio = sharing?.Find(part.KindId)?.On(row.Tx.Date).Mine.ToString() ?? "",
                WholeAmount = part.KindId is null ? null : part.Whole,
            };
        })).ToList();
    }
}
