using ClosedXML.Excel;
using FinanceTracker.Categorization;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Excel;

/// <summary>
/// Writes the report workbook. The guiding rule here: everything downstream of
/// the transaction sheets is a formula, never a baked-in value. Re-assigning a
/// category or inserting a split row updates the Summary automatically.
/// </summary>
public sealed class ReportWriter
{
    // Column layout, shared by the Transactions and Transfers sheets.
    //
    // "Category path" is the ONLY editable classification cell: one dropdown
    // holding "Section > Category > Subcategory". Section, Category and
    // Subcategory are all derived from it, so classifying a row is one choice
    // that cannot leave the three levels contradicting each other.
    private const int ColDate = 1;          // A
    private const int ColMonth = 2;         // B
    private const int ColBank = 3;          // C
    private const int ColAccount = 4;       // D
    private const int ColDescription = 5;   // E
    private const int ColCounterparty = 6;  // F
    private const int ColAmount = 7;        // G
    private const int ColCurrency = 8;      // H
    private const int ColCategoryPath = 9;  // I  <- the one selector
    private const int ColSection = 10;      // J  (derived)
    private const int ColCategory = 11;     // K  (derived)
    private const int ColSubcategory = 12;  // L  (derived)
    private const int ColTag = 13;          // M
    private const int ColTransfer = 14;     // N
    private const int ColRule = 15;         // O
    private const int ColTagRule = 16;      // P
    private const int ColNotes = 17;        // Q
    private const int ColEvent = 18;        // R

    // Only in a report that says how shared costs are counted.
    private const int ColRatio = 19;        // S
    private const int ColWhole = 20;        // T

    // Two transaction sheets, not one. Transfers are mostly machine-matched
    // noise (160+ pocket legs in a typical month) and drown the rows that
    // actually need review, so they get a sheet of their own. The split is by
    // section at WRITE time only - the Summary always sums both sheets, so a
    // row re-categorised across the boundary still counts correctly; it just
    // stays on the sheet it was written to.
    private const string TxSheetName = "Transactions";
    private const string TransferSheetName = "Transfers";

    /// <summary>Separator in the category path. Spaces around it keep the parts
    /// visually distinct and stop one category name prefixing another.</summary>
    private const string PathSeparator = " > ";

    public static string BuildPath(string section, string category, string subcategory) =>
        $"{section}{PathSeparator}{category}{PathSeparator}{subcategory}";

    /// <summary>
    /// Column letter for a column index. Formulas derive their letters from the
    /// constants above rather than hard-coding them - inserting a column used to
    /// silently point conditional formats and dropdowns at the wrong data.
    /// </summary>
    private static string L(int column) => XLHelper.GetColumnLetterFromNumber(column);

    /// <summary>
    /// Formulas and dropdowns cover this many rows past the data so that rows
    /// added by hand (e.g. splitting a transaction) are picked up with no edits.
    /// </summary>
    private const int SpareRows = 500;

    private const string MoneyFormat = "#,##0.00;[Red]-#,##0.00";

    /// <summary>Same, but zeros render as a dim dash. Most detail leaves are
    /// empty in any given month, and a wall of 0.00 buries the real numbers.</summary>
    private const string MoneyFormatDashZero = "#,##0.00;[Red]-#,##0.00;\"–\"";

    private readonly CategoriesConfig _tree;
    private readonly List<string> _tags;

    // The notes in the workbook point at where a lasting change is made: the app, or the config files.
    private readonly bool _isFromApp;

    /// <summary>What shared costs can be counted as.</summary>
    public const string YourShare = "your share", WholeCost = "whole cost";

    private readonly string? _countedAs;

    /// <summary>What the totals are in, where that is known. Otherwise it is the one most rows are in.</summary>
    public string? BaseCurrency { get; init; }

    // Whether amounts were converted from another currency. Then what the bank has is in two more columns, after all others.
    private bool _hasOriginals;
    private int ColOriginal => (_countedAs is null ? ColEvent : ColWhole) + 1;
    private int LastColumn => _hasOriginals ? ColOriginal + 1 : ColOriginal - 1;

    /// <param name="countedAs">What shared costs are counted as, where the user set a ratio: <see cref="YourShare"/> or <see cref="WholeCost"/>.</param>
    public ReportWriter(CategoriesConfig tree, IEnumerable<string> tags, bool isFromApp = false, string? countedAs = null)
    {
        _countedAs = countedAs;
        _isFromApp = isFromApp;
        _tree = tree;
        _tags = tags.ToList();
    }

    public void Write(string path, IReadOnlyList<Transaction> transactions)
    {
        _hasOriginals = transactions.Any(t => t.OriginalAmount is not null);
        var sectionOf = _tree.SectionOfCategory;
        var main = new List<Transaction>();
        var transfers = new List<Transaction>();
        foreach (var tx in transactions)
            (sectionOf.GetValueOrDefault(tx.Category) == Categorizer.TransfersSection
                ? transfers : main).Add(tx);

        using var wb = new XLWorkbook();

        var categoriesSheet = wb.AddWorksheet("Categories");
        var txSheet = wb.AddWorksheet(TxSheetName);
        var transferSheet = wb.AddWorksheet(TransferSheetName);
        var summarySheet = wb.AddWorksheet("Summary");

        // Order matters: the transaction sheets reference Categories, and the
        // Summary references both transaction sheets.
        WriteCategories(categoriesSheet, out var lookup);
        WriteTransactionSheet(txSheet, "TxTable", main, lookup);
        WriteTransactionSheet(transferSheet, "TfTable", transfers, lookup);
        WriteSummary(summarySheet, main.Count, transfers.Count, transactions);

        txSheet.Position = 1;
        transferSheet.Position = 2;
        summarySheet.Position = 3;
        categoriesSheet.Position = 4;
        txSheet.SetTabActive();

        // Tab colours: the editing sheet, the noise sheet and the reading sheet
        // are told apart at a glance.
        txSheet.SetTabColor(XLColor.FromHtml("#1F3864"));
        transferSheet.SetTabColor(XLColor.FromHtml("#8EAADB"));
        summarySheet.SetTabColor(XLColor.FromHtml("#375623"));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        wb.SaveAs(path);
    }

    // ---------------------------------------------------------------- Categories

    /// <summary>Ranges on the Categories sheet that the transaction sheets look up.</summary>
    private sealed record CategoryLookup(
        string PathList, string Sections, string Categories, string Subcategories, string TagList);

    private void WriteCategories(IXLWorksheet ws, out CategoryLookup lookup)
    {
        ws.Cell(1, 1).Value = "Category path";
        ws.Cell(1, 2).Value = "Section";
        ws.Cell(1, 3).Value = "Category";
        ws.Cell(1, 4).Value = "Subcategory";
        ws.Cell(1, 6).Value = "Tag list";
        ws.Range(1, 1, 1, 6).Style.Font.Bold = true;

        // One row per leaf of the tree. Column A is what the transaction sheets'
        // dropdown offers; B/C/D are what each choice resolves to. A flat lookup
        // table, so the three levels can never disagree and there is no dependent
        // dropdown to keep in step.
        var row = 2;
        foreach (var (section, category, subs) in _tree.Flatten())
        {
            foreach (var sub in subs)
            {
                ws.Cell(row, 1).Value = BuildPath(section, category, sub);
                ws.Cell(row, 2).Value = section;
                ws.Cell(row, 3).Value = category;
                ws.Cell(row, 4).Value = sub;
                row++;
            }
        }
        var lastPathRow = row - 1;

        // Column F: the tag list. Tags are the second, independent axis - any tag
        // can pair with any category, so this is a flat list of its own.
        var f = 2;
        foreach (var tag in _tags)
            ws.Cell(f++, 6).Value = tag;

        lookup = new CategoryLookup(
            PathList: $"Categories!$A$2:$A${lastPathRow}",
            Sections: $"Categories!$B$2:$B${lastPathRow}",
            Categories: $"Categories!$C$2:$C${lastPathRow}",
            Subcategories: $"Categories!$D$2:$D${lastPathRow}",
            TagList: $"Categories!$F$2:$F${f - 1}");

        wb_DefineName(ws, "CategoryPaths", lookup.PathList);
        wb_DefineName(ws, "TagList", lookup.TagList);

        ws.Columns(1, 6).AdjustToContents();
        ws.Cell(1, 8).Value = "This sheet feeds the dropdowns in Transactions and Transfers. It is generated from "
            + (_isFromApp ? "Offworld Budget - to change the tree for good, edit it there and export again. "
                : "config/categories.json - to change the tree for good, edit that file and re-run. ")
            + "Editing here only affects this one workbook, and column A must keep matching B/C/D.";
        ws.Cell(1, 8).Style.Font.Italic = true;
        ws.Cell(1, 8).Style.Font.FontColor = XLColor.Gray;
    }

    private static void wb_DefineName(IXLWorksheet ws, string name, string refersTo)
    {
        var wb = ws.Workbook;
        if (wb.DefinedNames.TryGetValue(name, out var existing))
            existing.Delete();
        wb.DefinedNames.Add(name, refersTo);
    }

    // --------------------------------------------- Transactions / Transfers sheets

    private void WriteTransactionSheet(IXLWorksheet ws, string tableName,
        IReadOnlyList<Transaction> transactions, CategoryLookup lookup)
    {
        string[] headers =
        [
            "Date", "Month", "Bank", "Account", "Description", "Counterparty",
            "Amount", "Currency", "Category path", "Section", "Category", "Subcategory",
            "Tag", "Transfer", "Rule", "Tag rule", "Notes", "Event",
            .. _countedAs is null ? Array.Empty<string>() : ["Ratio", "Whole amount"],
            .. _hasOriginals ? ["Original amount", "Original currency"] : Array.Empty<string>(),
        ];

        for (var i = 0; i < headers.Length; i++)
            ws.Cell(1, i + 1).Value = headers[i];

        var header = ws.Range(1, 1, 1, headers.Length);
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F3864");
        header.Style.Font.FontColor = XLColor.White;

        var sectionOf = _tree.SectionOfCategory;
        var pathCol = L(ColCategoryPath);

        // All three levels are derived from the one path cell. A category not in
        // the tree resolves to blank, which the Summary's "Rows outside a section"
        // check counts - the path text still shows, so nothing goes invisible.
        string Derive(int r, string range) =>
            $"=IFERROR(INDEX({range},MATCH(${pathCol}{r},{lookup.PathList},0)),\"\")";

        var row = 2;
        foreach (var tx in transactions)
        {
            ws.Cell(row, ColDate).Value = tx.Date.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, ColMonth).FormulaA1 = $"=IF($A{row}=\"\",\"\",TEXT($A{row},\"yyyy-mm\"))";
            ws.Cell(row, ColBank).Value = tx.Bank;
            ws.Cell(row, ColAccount).Value = tx.Account;
            ws.Cell(row, ColDescription).Value = tx.Description;
            ws.Cell(row, ColCounterparty).Value = tx.Counterparty;
            // The user's share of what is shared, from the whole next to it. So a row made Private, or moved out of Spending, in the
            // workbook counts in full again, and one made Shared counts for the share.
            if (_countedAs == YourShare && tx is { RatioIfShared: { Length: > 0 } ratio })
                ws.Cell(row, ColAmount).FormulaA1 = $"=IF(AND(${L(ColTag)}{row}=\"Shared\",${L(ColSection)}{row}=\"{Categorizer.SpendingSection}\"),ROUND(${L(ColWhole)}{row}*{ratio},2),${L(ColWhole)}{row})";
            else
                ws.Cell(row, ColAmount).Value = tx.Amount;
            ws.Cell(row, ColCurrency).Value = tx.Currency;
            // "?" rather than a guessed section when the category is not in the
            // tree: the row stays visible and obviously wrong instead of quietly
            // being filed somewhere plausible.
            ws.Cell(row, ColCategoryPath).Value =
                BuildPath(sectionOf.GetValueOrDefault(tx.Category, "?"), tx.Category, tx.Subcategory);
            ws.Cell(row, ColSection).FormulaA1 = Derive(row, lookup.Sections);
            ws.Cell(row, ColCategory).FormulaA1 = Derive(row, lookup.Categories);
            ws.Cell(row, ColSubcategory).FormulaA1 = Derive(row, lookup.Subcategories);
            ws.Cell(row, ColTag).Value = tx.Tag;
            ws.Cell(row, ColTransfer).Value = tx.Transfer;
            ws.Cell(row, ColRule).Value = tx.MatchedRule;
            ws.Cell(row, ColTagRule).Value = tx.MatchedTagRule;
            if (tx.Notes != "")
                ws.Cell(row, ColNotes).Value = tx.Notes;
            ws.Cell(row, ColEvent).Value = tx.Event;
            if (_countedAs is not null)
            {
                ws.Cell(row, ColRatio).Value = tx.Ratio;
                if (tx.Ratio != "" || (_countedAs == YourShare && tx.RatioIfShared != ""))
                    ws.Cell(row, ColWhole).Value = tx.WholeAmount ?? tx.Amount;
            }
            if (tx.OriginalAmount is { } original)
            {
                ws.Cell(row, ColOriginal).Value = original;
                ws.Cell(row, ColOriginal + 1).Value = tx.OriginalCurrency;
            }
            row++;
        }

        var lastDataRow = Math.Max(row - 1, 2);
        var lastRow = lastDataRow + SpareRows;

        ws.Column(ColDate).Style.DateFormat.Format = "yyyy-mm-dd";
        ws.Column(ColAmount).Style.NumberFormat.Format = MoneyFormat;

        // Make the data a real Excel table. This is what makes hand-editing safe:
        // Month is a calculated column, so inserting a row to split a transaction
        // (or typing a new row under the table) auto-fills the formula. Without a
        // table, Excel copies formatting but not formulas, and a split row would
        // silently drop out of the per-month columns of the Summary.
        // Table names ("TxTable" / "TfTable") deliberately differ from the sheet
        // names: a table name shares a namespace with defined names, and
        // colliding with a sheet name makes formulas ambiguous.
        var table = ws.Range(1, 1, lastDataRow, headers.Length).CreateTable(tableName);
        table.Theme = XLTableTheme.TableStyleMedium2;
        table.ShowAutoFilter = true;

        AddCategoryDropdowns(ws, lastRow, lookup);
        HighlightUncategorized(ws, lastRow);
        HighlightUntagged(ws, lastRow);
        HighlightUnmatchedTransfers(ws, lastRow);

        // Freeze through Amount as well as the header row: the columns you edit
        // (Category path, Tag) sit to the right, and assigning a category with
        // the date, description and amount scrolled off-screen is guesswork.
        ws.SheetView.Freeze(1, ColAmount);

        // Grey italics on the three derived columns: they are read-outs of the
        // path, and typing over one would replace its formula with a value that
        // no longer follows the selector.
        var derived = ws.Range(2, ColSection, lastRow, ColSubcategory).Style;
        derived.Font.FontColor = XLColor.FromHtml("#808080");
        derived.Font.Italic = true;

        ws.Column(ColDescription).Width = 45;
        ws.Column(ColCounterparty).Width = 28;
        ws.Column(ColAccount).Width = 20;
        ws.Column(ColCategoryPath).Width = 42;
        ws.Column(ColSection).Width = 12;
        ws.Column(ColCategory).Width = 16;
        ws.Column(ColSubcategory).Width = 18;
        ws.Column(ColTag).Width = 10;
        ws.Column(ColTransfer).Width = 11;
        ws.Column(ColRule).Width = 22;
        ws.Column(ColTagRule).Width = 22;
        ws.Column(ColNotes).Width = 30;
        ws.Column(ColEvent).Width = 22;
        if (_countedAs is not null)
        {
            ws.Column(ColRatio).Width = 10;
            ws.Column(ColWhole).Width = 14;
            ws.Column(ColWhole).Style.NumberFormat.Format = MoneyFormat;
        }
        if (_hasOriginals)
        {
            ws.Column(ColOriginal).Width = 15;
            ws.Column(ColOriginal).Style.NumberFormat.Format = MoneyFormat;
            ws.Column(ColOriginal + 1).Width = 16;
        }
        ws.Columns(ColDate, ColBank).AdjustToContents();

        // Rule / Tag rule explain why a row was filed where it was - diagnostics,
        // not workflow. Grouped and collapsed, so they are one click away instead
        // of always in view.
        var diagnostics = ws.Columns(ColRule, ColTagRule);
        diagnostics.Group();
        diagnostics.Collapse();
    }

    /// <summary>
    /// Two dropdowns, and only two: the category path (which settles section,
    /// category and subcategory at once) and the tag. There is deliberately no
    /// dependent dropdown any more - picking one leaf cannot contradict itself,
    /// so nothing has to be kept in step by hand.
    /// </summary>
    private void AddCategoryDropdowns(IXLWorksheet ws, int lastRow, CategoryLookup lookup)
    {
        var pathValidation = ws.Range(2, ColCategoryPath, lastRow, ColCategoryPath).CreateDataValidation();
        pathValidation.List($"={lookup.PathList}", true);
        pathValidation.IgnoreBlanks = true;
        pathValidation.ErrorStyle = XLErrorStyle.Warning;
        pathValidation.ErrorTitle = "Unknown category";
        pathValidation.ErrorMessage =
            _isFromApp ? "Pick one from the list. To add a new category, add it in Offworld Budget and export again."
                : "Pick one from the list. To add a new category, edit config/categories.json and re-run.";

        var tagValidation = ws.Range(2, ColTag, lastRow, ColTag).CreateDataValidation();
        tagValidation.List($"={lookup.TagList}", true);
        tagValidation.IgnoreBlanks = true;
        tagValidation.ErrorStyle = XLErrorStyle.Warning;
        tagValidation.ErrorTitle = "Unknown tag";
        tagValidation.ErrorMessage = _isFromApp ? "Pick a tag from the list."
            : "Pick a tag from the list, or add it in config/tags.json first.";
    }

    private void HighlightUncategorized(IXLWorksheet ws, int lastRow)
    {
        ws.Range(2, 1, lastRow, LastColumn)
            .AddConditionalFormat()
            .WhenIsTrue($"=AND($A2<>\"\",${L(ColCategory)}2=\"{Categorizer.UncategorizedCategory}\")")
            .Fill.SetBackgroundColor(XLColor.FromHtml("#FFF2CC"));
    }

    /// <summary>
    /// Only the Tag cell is highlighted, not the whole row: an untagged row is a
    /// smaller problem than an uncategorised one, and colouring both across the
    /// full width would make the sheet unreadable.
    /// </summary>
    private static void HighlightUntagged(IXLWorksheet ws, int lastRow)
    {
        ws.Range(2, ColTag, lastRow, ColTag)
            .AddConditionalFormat()
            .WhenIsTrue($"=AND($A2<>\"\",${L(ColTag)}2=\"{Tagger.Untagged}\")")
            .Fill.SetBackgroundColor(XLColor.FromHtml("#FCE4D6"));
    }

    /// <summary>
    /// A one-sided internal transfer is usually benign (the other account is not
    /// in the export), so this marks the Transfer cell only rather than shouting
    /// with a full-width row highlight.
    /// </summary>
    private static void HighlightUnmatchedTransfers(IXLWorksheet ws, int lastRow)
    {
        ws.Range(2, ColTransfer, lastRow, ColTransfer)
            .AddConditionalFormat()
            .WhenIsTrue($"=${L(ColTransfer)}2=\"{TransferMatcher.Unmatched}\"")
            .Fill.SetBackgroundColor(XLColor.FromHtml("#DDEBF7"));
    }

    // ------------------------------------------------------------------- Summary

    /// <summary>Absolute A1 ranges over one transaction sheet's columns.</summary>
    private sealed record SheetRanges(string Amount, string Section, string Category, string Sub,
        string Month, string Tag, string Transfer, string Date, string Currency);

    private static SheetRanges RangesFor(string sheet, int rowCount)
    {
        // Absolute ranges (not table refs) so hand-added rows anywhere in the
        // block are counted without touching these formulas.
        var last = rowCount + SpareRows + 1;
        string R(int col) => $"{sheet}!${L(col)}$2:${L(col)}${last}";
        return new SheetRanges(R(ColAmount), R(ColSection), R(ColCategory), R(ColSubcategory),
            R(ColMonth), R(ColTag), R(ColTransfer), R(ColDate), R(ColCurrency));
    }

    private void WriteSummary(IXLWorksheet ws, int mainRows, int transferRows,
        IReadOnlyList<Transaction> transactions)
    {
        var months = transactions.Select(t => t.Date.ToString("yyyy-MM"))
            .Distinct().OrderBy(m => m).ToList();
        if (months.Count == 0)
            months.Add(DateTime.Today.ToString("yyyy-MM"));

        // Every aggregate here is a sum over BOTH transaction sheets, so a row
        // re-categorised across the Transactions/Transfers boundary keeps
        // counting no matter which sheet it sits on. Never add a formula to this
        // sheet that reads only one of the two.
        SheetRanges[] sheets = [RangesFor(TxSheetName, mainRows), RangesFor(TransferSheetName, transferRows)];
        string Across(Func<SheetRanges, string> term) => "=" + string.Join("+", sheets.Select(term));

        ws.Cell(1, 1).Value = "Finance summary";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = "Live formulas over the Transactions and Transfers sheets - re-assign a "
            + "category or tag, or add rows, and everything here updates.";
        ws.Cell(2, 1).Style.Font.Italic = true;
        ws.Cell(2, 1).Style.Font.FontColor = XLColor.Gray;

        if (_countedAs is not null)
        {
            ws.Cell(3, 1).Value = $"Counted as: {_countedAs}";
            ws.Cell(3, 1).Style.Font.Bold = true;
        }

        // --- Checks first, pinned at the top: they are the to-do list and the
        // "can these numbers be trusted" signal, so they must be seen before the
        // numbers, not discovered below 60 rows of detail.
        var checkRow = 4;
        WriteCheckRow(ws, checkRow++, "Still uncategorized",
            Across(x => $"COUNTIF({x.Category},\"{Categorizer.UncategorizedCategory}\")"),
            Across(x => $"SUMIF({x.Category},\"{Categorizer.UncategorizedCategory}\",{x.Amount})"),
            "#FFF2CC", _isFromApp ? "assign by hand, or add a rule in Offworld Budget"
                : "assign by hand, or add a rule to config/rules.json");

        WriteCheckRow(ws, checkRow++, "Still untagged",
            Across(x => $"COUNTIFS({x.Tag},\"{Tagger.Untagged}\",{x.Section},\"<>{Categorizer.TransfersSection}\")"),
            Across(x => $"SUMIFS({x.Amount},{x.Tag},\"{Tagger.Untagged}\",{x.Section},\"<>{Categorizer.TransfersSection}\")"),
            "#FCE4D6", "transfers ignored here - they are excluded from Net anyway");

        WriteCheckRow(ws, checkRow++, "One-sided transfers",
            Across(x => $"COUNTIF({x.Transfer},\"{TransferMatcher.Unmatched}\")"),
            Across(x => $"SUMIF({x.Transfer},\"{TransferMatcher.Unmatched}\",{x.Amount})"),
            "#DDEBF7", "equals the Transfers total below; matched transfers cancel to zero");

        // A category that is not in the tree resolves to no section, so it would
        // be missing from all four blocks while still counting in Net.
        WriteCheckRow(ws, checkRow++, "Rows outside a section",
            Across(x => $"COUNTIFS({x.Date},\"<>\",{x.Section},\"\")"),
            Across(x => $"SUMIFS({x.Amount},{x.Date},\"<>\",{x.Section},\"\")"),
            "#F8CBAD", "category not in the tree - fix it on the Categories sheet");

        // The SUMIFS on this sheet add amounts regardless of currency, which is
        // only honest while everything is in one currency. The moment a USD row
        // appears this count leaves zero - those rows need converting before any
        // total can be trusted. The base currency is whatever dominates the data.
        var baseCurrency = BaseCurrency ?? (transactions.Count == 0 ? "EUR"
            : transactions.GroupBy(t => t.Currency).OrderByDescending(g => g.Count()).First().Key);
        WriteCheckRow(ws, checkRow, $"Non-{baseCurrency} rows",
            Across(x => $"COUNTIFS({x.Currency},\"<>{baseCurrency}\",{x.Currency},\"<>\")"),
            Across(x => $"SUMIFS({x.Amount},{x.Currency},\"<>{baseCurrency}\",{x.Currency},\"<>\")"),
            "#E7E6E6", BaseCurrency is null ? $"amounts in other currencies are summed as-is - convert them to {baseCurrency} first"
                : $"payments without an exchange rate have the amount 0 and aren't in the totals - enter it in {baseCurrency}, and change their currency");

        const int headerRow = 10;
        ws.Cell(headerRow, 1).Value = "Category";
        ws.Cell(headerRow, 2).Value = "Subcategory";
        for (var i = 0; i < months.Count; i++)
            ws.Cell(headerRow, 3 + i).Value = months[i];
        var totalCol = 3 + months.Count;
        ws.Cell(headerRow, totalCol).Value = "Total";

        // One column per tag, to the right of Total. The header cell holds the tag
        // name and the SUMIFS below reads its criterion from it, so adding a tag to
        // config/tags.json adds a working column with no formula changes.
        var firstTagCol = totalCol + 1;
        for (var i = 0; i < _tags.Count; i++)
            ws.Cell(headerRow, firstTagCol + i).Value = _tags[i];
        var lastCol = totalCol + _tags.Count;

        var headerRange = ws.Range(headerRow, 1, headerRow, lastCol);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F3864");
        headerRange.Style.Font.FontColor = XLColor.White;
        ws.Range(headerRow, firstTagCol, headerRow, lastCol).Style.Fill.BackgroundColor =
            XLColor.FromHtml("#375623");

        string MonthCol(int i) => ws.Cell(headerRow, 3 + i).Address.ColumnLetter;
        string TagCol(int i) => ws.Cell(headerRow, firstTagCol + i).Address.ColumnLetter;

        // --- Overview: the four sections and the bottom line, before the detail.
        var row = headerRow + 1;
        foreach (var s in _tree.Sections)
        {
            var r = row;
            ws.Cell(r, 1).Value = s;
            ws.Cell(r, 2).Value = s;   // criterion cell for this row's SUMIFS
            ws.Cell(r, 2).Style.Font.FontColor = XLColor.LightGray;
            for (var i = 0; i < months.Count; i++)
                ws.Cell(r, 3 + i).FormulaA1 =
                    Across(x => $"SUMIFS({x.Amount},{x.Section},$B{r},{x.Month},{MonthCol(i)}${headerRow})");
            ws.Cell(r, totalCol).FormulaA1 = Across(x => $"SUMIFS({x.Amount},{x.Section},$B{r})");
            for (var i = 0; i < _tags.Count; i++)
                ws.Cell(r, firstTagCol + i).FormulaA1 =
                    Across(x => $"SUMIFS({x.Amount},{x.Section},$B{r},{x.Tag},{TagCol(i)}${headerRow})");

            var style = ws.Range(r, 1, r, lastCol).Style;
            style.Font.Bold = true;
            style.Font.FontSize = 12;
            style.Fill.BackgroundColor = XLColor.FromHtml("#D9E2F3");
            row++;
        }

        // Net excludes only the Transfers section: moving your own money between
        // accounts changes nothing, while income, spending and investments all
        // move your position. Driven off the Section column rather than a list of
        // category names, so it keeps working when the tree changes.
        var netRow = row;
        ws.Cell(netRow, 1).Value = "Net (excl. Transfers)";
        if (_countedAs == WholeCost)
        {
            // The user's own income less what both of them spent would be nobody's figure.
            ws.Cell(netRow, 2).Value = "Not shown with whole costs. Export with your share for it.";
            ws.Cell(netRow, 2).Style.Font.Italic = true;
        }
        else
        {
            for (var i = 0; i < months.Count; i++)
                ws.Cell(netRow, 3 + i).FormulaA1 =
                    Across(x => $"SUMIFS({x.Amount},{x.Section},\"<>{Categorizer.TransfersSection}\",{x.Month},{MonthCol(i)}${headerRow})");
            ws.Cell(netRow, totalCol).FormulaA1 =
                Across(x => $"SUMIFS({x.Amount},{x.Section},\"<>{Categorizer.TransfersSection}\")");
        }
        var netStyle = ws.Range(netRow, 1, netRow, totalCol).Style;
        netStyle.Font.Bold = true;
        netStyle.Border.TopBorder = XLBorderStyleValues.Double;
        row += 2;

        // --- Spending by tag: the family-budget number, per month. "Spending
        // out" in the row labels because these count money OUT only, unlike the
        // per-tag columns to the right of Total, which are net - the two would
        // otherwise show different "Untagged" figures with no hint why.
        ws.Cell(row, 1).Value = "Spending by tag";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontColor = XLColor.FromHtml("#375623");
        ws.Cell(row, 4).Value = "money out of the Spending section only - investments and transfers are not spending";
        ws.Cell(row, 4).Style.Font.Italic = true;
        ws.Cell(row, 4).Style.Font.FontColor = XLColor.Gray;
        row++;

        var firstTagRow = row;
        foreach (var t in _tags)
        {
            var r = row;
            ws.Cell(r, 1).Value = $"Spending out - {t}";
            ws.Cell(r, 2).Value = t;
            ws.Cell(r, 2).Style.Font.FontColor = XLColor.LightGray;
            for (var i = 0; i < months.Count; i++)
                ws.Cell(r, 3 + i).FormulaA1 =
                    Across(x => $"SUMIFS({x.Amount},{x.Section},\"{Categorizer.SpendingSection}\",{x.Amount},\"<0\"," +
                        $"{x.Tag},$B{r},{x.Month},{MonthCol(i)}${headerRow})");
            ws.Cell(r, totalCol).FormulaA1 =
                Across(x => $"SUMIFS({x.Amount},{x.Section},\"{Categorizer.SpendingSection}\",{x.Amount},\"<0\",{x.Tag},$B{r})");
            ws.Range(r, 1, r, totalCol).Style.Font.Bold = true;
            row++;
        }
        ws.Range(firstTagRow, 1, row - 1, totalCol).Style.Fill.BackgroundColor = XLColor.FromHtml("#E2EFDA");
        var lastTagRow = row - 1;
        row += 2;

        // --- Detail: section > category > subcategory.
        ws.Cell(row, 1).Value = "Detail";
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 1).Style.Font.FontSize = 12;
        row++;

        var sectionGroups = new List<(int First, int Last)>();
        var subGroups = new List<(int First, int Last)>();
        int spendingFirst = 0, spendingLast = 0;
        foreach (var (sectionName, categories) in _tree.Categories)
        {
            ws.Cell(row, 1).Value = sectionName;
            var sectionHeader = ws.Range(row, 1, row, lastCol).Style;
            sectionHeader.Font.Bold = true;
            sectionHeader.Fill.BackgroundColor = XLColor.FromHtml("#1F3864");
            sectionHeader.Font.FontColor = XLColor.White;
            row++;
            var firstDetailRow = row;

            foreach (var (cat, subs) in categories)
            {
                var catRow = row;
                ws.Cell(catRow, 1).Value = cat;
                for (var i = 0; i < months.Count; i++)
                    ws.Cell(catRow, 3 + i).FormulaA1 =
                        Across(x => $"SUMIFS({x.Amount},{x.Category},$A{catRow},{x.Month},{MonthCol(i)}${headerRow})");
                ws.Cell(catRow, totalCol).FormulaA1 = Across(x => $"SUMIFS({x.Amount},{x.Category},$A{catRow})");
                for (var i = 0; i < _tags.Count; i++)
                    ws.Cell(catRow, firstTagCol + i).FormulaA1 =
                        Across(x => $"SUMIFS({x.Amount},{x.Category},$A{catRow},{x.Tag},{TagCol(i)}${headerRow})");
                var catStyle = ws.Range(catRow, 1, catRow, lastCol).Style;
                catStyle.Font.Bold = true;
                catStyle.Fill.BackgroundColor = XLColor.FromHtml("#D9E2F3");
                row++;

                var firstSubRow = row;
                foreach (var s in subs)
                {
                    var r = row;
                    ws.Cell(r, 1).Value = cat;
                    ws.Cell(r, 1).Style.Font.FontColor = XLColor.LightGray;
                    ws.Cell(r, 2).Value = s;
                    for (var i = 0; i < months.Count; i++)
                        ws.Cell(r, 3 + i).FormulaA1 =
                            Across(x => $"SUMIFS({x.Amount},{x.Category},$A{r},{x.Sub},$B{r},{x.Month},{MonthCol(i)}${headerRow})");
                    ws.Cell(r, totalCol).FormulaA1 =
                        Across(x => $"SUMIFS({x.Amount},{x.Category},$A{r},{x.Sub},$B{r})");
                    for (var i = 0; i < _tags.Count; i++)
                        ws.Cell(r, firstTagCol + i).FormulaA1 =
                            Across(x => $"SUMIFS({x.Amount},{x.Category},$A{r},{x.Sub},$B{r},{x.Tag},{TagCol(i)}${headerRow})");
                    row++;
                }
                if (row > firstSubRow)
                    subGroups.Add((firstSubRow, row - 1));
            }
            sectionGroups.Add((firstDetailRow, row - 1));
            if (sectionName == Categorizer.SpendingSection)
                (spendingFirst, spendingLast) = (firstDetailRow, row - 1);
        }

        var lastDetailRow = row - 1;

        ws.Range(headerRow + 1, 3, lastTagRow, lastCol).Style.NumberFormat.Format = MoneyFormatDashZero;
        ws.Range(headerRow + 1, 3, lastDetailRow, lastCol).Style.NumberFormat.Format = MoneyFormatDashZero;

        // Data bars on the Total column of the Spending detail: bar length ranks
        // where the money went without reading a single number. Category rows and
        // their leaves share one scale, so a category's bar is the sum of its
        // children's - visually consistent, if double-drawn.
        if (spendingFirst > 0)
            ws.Range(spendingFirst, totalCol, spendingLast, totalCol)
                .AddConditionalFormat().DataBar(XLColor.FromHtml("#C55A5A"))
                .LowestValue().HighestValue();

        ws.Column(1).Width = 24;
        ws.Column(2).Width = 24;
        ws.Columns(3, lastCol).Width = 14;

        // Freezing through the header row keeps the title, the checks and the
        // month header pinned while scrolling the detail.
        ws.SheetView.FreezeRows(headerRow);

        // Two outline levels: collapse level 2 to read categories only - the
        // natural monthly overview - or level 1 to fold whole sections. Summary
        // rows sit ABOVE their group, so each +/- button lands on the header row
        // it belongs to rather than on the row after the group.
        ws.Outline.SummaryVLocation = XLOutlineSummaryVLocation.Top;
        foreach (var (first, last) in sectionGroups)
            ws.Rows(first, last).Group();
        foreach (var (first, last) in subGroups)
            ws.Rows(first, last).Group();
    }

    private static void WriteCheckRow(IXLWorksheet ws, int row, string label, string countFormula,
        string sumFormula, string colour, string note)
    {
        ws.Cell(row, 1).Value = label;
        ws.Cell(row, 1).Style.Font.Bold = true;
        ws.Cell(row, 2).FormulaA1 = countFormula;
        ws.Cell(row, 3).FormulaA1 = sumFormula;
        ws.Cell(row, 3).Style.NumberFormat.Format = MoneyFormat;
        ws.Range(row, 1, row, 3).Style.Fill.BackgroundColor = XLColor.FromHtml(colour);
        ws.Cell(row, 4).Value = note;
        ws.Cell(row, 4).Style.Font.Italic = true;
        ws.Cell(row, 4).Style.Font.FontColor = XLColor.Gray;
    }
}
