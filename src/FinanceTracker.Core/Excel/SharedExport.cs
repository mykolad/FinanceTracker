using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ClosedXML.Excel;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Excel;

/// <param name="Amount">What was spent, above zero. Money back is below it.</param>
/// <param name="Key">The same for the same bank payment in everybody's export.</param>
public sealed record SharedPayment(DateOnly Date, string What, string Category, string Subcategory, decimal Amount, string Currency, bool IsJoint, string Key);

/// <summary>
/// The shared spending of a period, in a workbook that two people can put together: each exports their own, and one of them
/// pastes the other's payments into the empty sheet. The app itself never reads the other person's file.
/// Everything on the first sheet is a formula over the two lists of payments, so it follows what is pasted or changed there.
/// </summary>
public sealed class SharedExport
{
    public const string Together = "Together", Yours = "Your payments", Theirs = "Partner's payments";
    private const string Calc = "Calculation";

    /// <summary>The columns of both lists. The other person's file can come from another version of the app, so only add at the end.</summary>
    private static readonly string[] Columns = ["Date", "Paid for", "Category", "Subcategory", "Amount", "Currency", "Account", "Payment", "From", "To", "Missing statements", "Export"];
    private const int Date = 1, What = 2, Category = 3, Subcategory = 4, Amount = 5, Currency = 6, Account = 7, Key = 8, From = 9, To = 10, Missing = 11, Export = 12;

    private const string Joint = "Joint", Own = "Own";

    // Rows typed in by hand under the user's own, and how many categories are listed.
    private const int Spare = 500, Listed = 300;

    /// <summary>For how many rows of the other person there are formulas. They can't grow by themselves, so there are enough for a long
    /// period and for someone who pays for most things. Were it ever too few, the sheet says how many it left out.</summary>
    public int RoomForTheirs => Math.Max(Math.Max(5000, 2500 * (Last.Year - First.Year + 1)), 3 * Payments.Count);

    /// <summary>More months than this get a column for each year.</summary>
    public const int MostMonths = 24;

    private const string Money = "#,##0.00;[Red]-#,##0.00;\"–\"";

    public required DateOnly First { get; init; }
    public required DateOnly Last { get; init; }
    public required string BaseCurrency { get; init; }
    public required string Partner { get; init; }

    /// <summary>Oldest first.</summary>
    public required IReadOnlyList<SharedPayment> Payments { get; init; }

    /// <summary>How many payments were for the partner alone. They aren't in the workbook, as nobody shares them.</summary>
    public int ForPartner { get; init; }

    /// <summary>Which part of the period the user's statements don't cover, or empty.</summary>
    public required string MissingStatements { get; init; }

    // Says of each row which export it is from, to tell when some of an earlier one are still there.
    private readonly string _export = "x" + Guid.NewGuid().ToString("N")[..10];

    public decimal Total => Payments.Where(p => p.Currency == BaseCurrency).Sum(p => p.Amount);

    public string FileName => YearMonth.Of(First) is var first && YearMonth.Of(Last) is var last && first == last ? $"Shared spending {first.Label}.xlsx" : $"Shared spending {first.Label} to {last.Label}.xlsx";

    /// <summary>
    /// What the user's own statements say. What they typed in that the partner paid is left out, as it is in the partner's.
    /// </summary>
    /// <param name="withNames">Whether to say what each payment was for, or only its category.</param>
    public static SharedExport For(Workspace workspace, DateOnly first, DateOnly last, bool withNames = true)
    {
        var (tree, sharing) = (workspace.Tree, workspace.Sharing);
        var keys = Keys(workspace.Rows.Select(r => r.Tx));
        // One without a category yet was shared all the same, and is listed as such.
        var shared = workspace.Rows.Where(r => r.Tx.Date >= first && r.Tx.Date <= last).SelectMany(r => r.Parts)
            .Where(p => p.Tag == Tags.Shared && p.SectionId is null or CategoryTree.Spending).ToLookup(p => p.KindId == Sharing.ForPartner);
        return new SharedExport
        {
            First = first,
            Last = last,
            BaseCurrency = workspace.BaseCurrency,
            Partner = string.IsNullOrWhiteSpace(sharing.Partner) ? "Partner" : sharing.Partner,
            MissingStatements = MissingIn(workspace, first, last),
            ForPartner = shared[true].Select(p => p.Row).Distinct().Count(),
            Payments = shared[false]
                .OrderBy(p => p.Row.Tx.Date).ThenBy(p => p.Row.Id, StringComparer.Ordinal)
                .Select(p => (Part: p, Leaf: tree.Leaf(p.CategoryId), p.Row.Tx))
                .Select(p => new SharedPayment(p.Tx.Date, withNames ? Merchant.Text(p.Tx) : "", p.Leaf is null ? Categorizer.UncategorizedCategory : tree.Find(p.Leaf.ParentId)!.Name,
                    p.Leaf?.Name ?? Categorizer.UncategorizedSubcategory, -p.Part.Whole, p.Tx.Currency, sharing.IsJoint(p.Tx), keys[p.Tx.Id])).ToList(),
        };
    }

    // The app's own id, which is the same on every PC. But it differs between Revolut's two layouts, and each of the two people can
    // import another one. Their running balance is the same, and tells equal payments apart.
    // Without the account's name: the layout for a single account doesn't say whether it is the personal or the joint one.
    private static string? AcrossLayouts(Transaction tx) => tx is not { Bank: RevolutAccounts.Bank, BalanceAfter: { } balance } || RevolutAccounts.IsPocket(tx) ? null
        : string.Create(CultureInfo.InvariantCulture, $"{tx.Bank}|{tx.Date:yyyy-MM-dd}|{tx.Amount:0.00####}|{tx.Currency}|{tx.Description}|{balance:0.00####}");

    // Of all payments and not only the shared ones: money back in between can bring two equal ones to the same balance, and each of the
    // two people can have shared another of them. By id, which is all that tells those apart.
    private static Dictionary<string, string> Keys(IEnumerable<Transaction> all) => all.GroupBy(AcrossLayouts)
        .SelectMany(g => g.OrderBy(t => t.Id, StringComparer.Ordinal).Select((t, i) => (t.Id, Key: "p" + (g.Key is null ? t.Id
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(i == 0 ? g.Key : $"{g.Key}|{i + 1}")))[..24].ToLowerInvariant())))).ToDictionary(k => k.Id, k => k.Key);

    private static string MissingIn(Workspace workspace, DateOnly first, DateOnly last)
    {
        var missing = new List<string>();
        foreach (var month in HistorySummary.MonthsBetween(YearMonth.Of(first), YearMonth.Of(last)))
        {
            var end = StatementCoverage.LastDay(month) is var day && day > last ? last : day;
            if (!workspace.Coverage.Has(month))
                missing.Add(month.Label);
            else if (workspace.Coverage.KnownUntil(month) is var until && until < end)
                missing.Add($"after {until.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}");
        }
        return missing.Count > 6 ? $"{missing.Count} months" : string.Join(", ", missing);
    }

    public void Write(string path)
    {
        using var book = new XLWorkbook();
        var together = book.AddWorksheet(Together);
        var yours = book.AddWorksheet(Yours);
        var theirs = book.AddWorksheet(Theirs);
        var calc = book.AddWorksheet(Calc);
        WriteList(yours, Payments);
        WriteList(theirs, []);
        theirs.Cell(1, Columns.Length + 2).Value = $"Open the file that {Partner} exported, go to its sheet “{Yours}”, select everything there (Ctrl+A) and copy it. Then click cell A1 here and paste. If you have pasted an earlier export here, empty columns A to {L(Columns.Length)} first. The sheet “{Together}” does the rest.";
        theirs.Cell(1, Columns.Length + 2).Style.Font.Italic = true;
        WriteCalculation(calc);
        WriteTogether(together);
        calc.Hide();
        together.SetTabColor(XLColor.FromHtml("#375623"));
        yours.SetTabColor(XLColor.FromHtml("#1F3864"));
        theirs.SetTabColor(XLColor.FromHtml("#8EAADB"));
        together.SetTabActive();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        book.SaveAs(path);
    }

    private void WriteList(IXLWorksheet sheet, IReadOnlyList<SharedPayment> payments)
    {
        for (var i = 0; i < Columns.Length; i++)
            sheet.Cell(1, i + 1).Value = Columns[i];
        Head(sheet.Range(1, 1, 1, Columns.Length));
        var row = 2;
        foreach (var payment in payments)
        {
            sheet.Cell(row, Date).Value = payment.Date.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, What).Value = payment.What;
            sheet.Cell(row, Category).Value = payment.Category;
            sheet.Cell(row, Subcategory).Value = payment.Subcategory;
            sheet.Cell(row, Amount).Value = payment.Amount;
            sheet.Cell(row, Currency).Value = payment.Currency;
            sheet.Cell(row, Account).Value = payment.IsJoint ? Joint : Own;
            sheet.Cell(row, Key).Value = payment.Key;
            // On every row, so that they come along when the rows are copied.
            sheet.Cell(row, From).Value = First.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, To).Value = Last.ToDateTime(TimeOnly.MinValue);
            sheet.Cell(row, Missing).Value = MissingStatements;
            sheet.Cell(row, Export).Value = _export;
            row++;
        }
        foreach (var column in new[] { Date, From, To })
            sheet.Column(column).Style.DateFormat.Format = "yyyy-mm-dd";
        sheet.Column(Amount).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
        int[] widths = [12, 34, 20, 22, 12, 10, 10, 30, 12, 12, 24, 14];
        for (var i = 0; i < widths.Length; i++)
            sheet.Column(i + 1).Width = widths[i];
        sheet.SheetView.FreezeRows(1);
    }

    private static void Head(IXLRange range)
    {
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F3864");
        range.Style.Font.FontColor = XLColor.White;
    }

    // ---------------------------------------------------------------- the calculation

    private int RowsOfYours => Payments.Count + Spare;
    private int LastRow => 1 + RowsOfYours + RoomForTheirs;

    // Of both lists, one under the other. Only functions that every Excel has: no UNIQUE, VSTACK or SORT.
    private const int IsCounted = 1, CatName = 2, PathName = 3, CatId = 4, PathId = 5, Day = 6, Sum = 7, Payer = 8, CatTotal = 9, PathTotal = 10, CatPlace = 11, PathPlace = 12, Alike = 13;
    private const int ListPlace = 14, ListIsCategory = 15, ListId = 16, Differs = 17, Twin = 20, TwinSum = 21, Unread = 22, Payment = 23, PaymentSum = 24, IsForeign = 25;
    private const int You = 1, Them = 2, Both = 3;
    private const int PerCategory = 1_000_000;

    private static string L(int column) => XLHelper.GetColumnLetterFromNumber(column);
    private string All(int column, string sheet = "") => $"{sheet}${L(column)}$2:${L(column)}${LastRow}";

    private const string FirstDay = Calc + "!$S$1", LastDay = Calc + "!$S$2", CountedCurrency = Calc + "!$S$3";

    // By whole column and row number, so that clearing the sheet, deleting rows or pasting again breaks no reference.
    private static string Of(string sheet, int column, int row) => $"INDEX({Sheet(sheet)}${L(column)}:${L(column)},{row})";
    // As text, or an empty cell would come out as 0. And an error in one cell would end up in every total.
    private static string TextOf(string sheet, int column, int row) => $"IFERROR({Of(sheet, column, row)}&\"\",\"\")";
    private static string Sheet(string name) => $"'{name.Replace("'", "''")}'!";
    private static string Whole(string sheet, int column) => $"{Sheet(sheet)}${L(column)}:${L(column)}";

    // In what MATCH looks for, these stand for other characters.
    private static string Literal(string cell) => $"SUBSTITUTE(SUBSTITUTE(SUBSTITUTE({cell},\"~\",\"~~\"),\"*\",\"~*\"),\"?\",\"~?\")";

    private void WriteCalculation(IXLWorksheet sheet)
    {
        string[] names = ["Counts", "Category", "Category and subcategory", "Category no.", "Subcategory no.", "Date", "Amount", "Paid by", "Category total", "Subcategory total", "Category place", "Subcategory place", "Payment, or looks the same", "Place", "Is category", "No.", "Shared differently", "", "", "Left out as in both", "Amount", "Can't be read", "Payment", "All of the payment", "Another currency"];
        for (var i = 0; i < names.Length; i++)
            sheet.Cell(1, i + 1).Value = names[i];
        (sheet.Cell(1, 18).Value, sheet.Cell(1, 19).Value) = ("From", First.ToDateTime(TimeOnly.MinValue));
        (sheet.Cell(2, 18).Value, sheet.Cell(2, 19).Value) = ("To", Last.ToDateTime(TimeOnly.MinValue));
        (sheet.Cell(3, 18).Value, sheet.Cell(3, 19).Value) = ("Currency", BaseCurrency);

        for (var r = 2; r <= LastRow; r++)
        {
            var isYours = r <= RowsOfYours + 1;
            var (from, at) = isYours ? (Yours, r) : (Theirs, r - RowsOfYours);
            string C(int column) => $"{L(column)}{r}";
            void Put(int column, string formula) => sheet.Cell(r, column).FormulaA1 = formula;
var isInPeriod = $"IF(AND(ISNUMBER({Of(from, Date, at)}),ISNUMBER({Of(from, Amount, at)})),AND({Of(from, Date, at)}>={FirstDay},INT({Of(from, Date, at)})<={LastDay}),FALSE)";
            var isValid = $"AND({isInPeriod},TRIM({TextOf(from, Currency, at)})={CountedCurrency})";
            Put(IsForeign, $"AND({isInPeriod},TRIM({TextOf(from, Currency, at)})<>{CountedCurrency})");
            // Anything on a row without a date and an amount that are numbers.
            Put(Unread, $"IF(AND(ISNUMBER({Of(from, Date, at)}),ISNUMBER({Of(from, Amount, at)})),FALSE,COUNTA(INDEX({Sheet(from)}${L(Date)}:${L(Key)},{at},0))>0)");
            // A payment from a joint account is in both exports, and counts in the first.
            if (!isYours)
            {
                Put(Twin, $"IF({isValid},IF({IsInBoth(at)},{TextOf(Theirs, Key, at)},\"\"),\"\")");
                Put(TwinSum, $"IF({C(Twin)}=\"\",0,{Of(Theirs, Amount, at)})");
            }
            Put(IsCounted, isYours ? isValid : $"IF({isValid},{C(Twin)}=\"\",FALSE)");
            Put(CatName, $"IF({C(IsCounted)},IF(TRIM({TextOf(from, Category, at)})=\"\",\"{Categorizer.UncategorizedCategory}\",TRIM({TextOf(from, Category, at)})),\"\")");
            Put(PathName, $"IF({C(IsCounted)},{C(CatName)}&\" > \"&IF(TRIM({TextOf(from, Subcategory, at)})=\"\",{C(CatName)},TRIM({TextOf(from, Subcategory, at)})),\"\")");
            // A category goes by the first row it is on, whoever's that is. So two lists of categories become one.
            Put(CatId, $"IF({C(IsCounted)},MATCH({Literal(C(CatName))},{All(CatName)},0),\"\")");
            Put(PathId, $"IF({C(IsCounted)},MATCH({Literal(C(PathName))},{All(PathName)},0),\"\")");
            Put(Day, $"IF({C(IsCounted)},{Of(from, Date, at)},\"\")");
            Put(Sum, $"IF({C(IsCounted)},{Of(from, Amount, at)},0)");
            // Joint when either of them says so, or it would depend on who pastes into whose file.
            Put(Payer, $"IF({C(IsCounted)},IF({(isYours ? $"OR({TextOf(from, Account, at)}=\"{Joint}\",IF({TextOf(from, Key, at)}=\"\",FALSE,IFERROR(INDEX({Whole(Theirs, Account)},MATCH({TextOf(from, Key, at)},{Whole(Theirs, Key)},0))=\"{Joint}\",FALSE)))" : $"{TextOf(from, Account, at)}=\"{Joint}\"")},{Both},{(isYours ? You : Them)}),\"\")");
            Put(CatTotal, $"IF({C(CatId)}={r - 1},ROUND(SUMIFS({All(Sum)},{All(CatId)},{C(CatId)}),2),\"\")");
            Put(PathTotal, $"IF({C(PathId)}={r - 1},ROUND(SUMIFS({All(Sum)},{All(PathId)},{C(PathId)}),2),\"\")");
            // The largest first, each category followed by its subcategories.
            Put(CatPlace, $"IF({C(CatTotal)}=\"\",\"\",(RANK({C(CatTotal)},{All(CatTotal)})+COUNTIF(${L(CatTotal)}$2:{C(CatTotal)},{C(CatTotal)})-1)*{PerCategory})");
            Put(PathPlace, $"IF({C(PathTotal)}=\"\",\"\",INDEX({All(CatPlace)},{C(CatId)})+RANK({C(PathTotal)},{All(PathTotal)})+COUNTIF(${L(PathTotal)}$2:{C(PathTotal)},{C(PathTotal)})-1)");
            // The key of one that counts. Under those, whether it could be one of them although it counts: it has the same key and neither says
            // that it's a joint account, or one does and a bank's two kinds of statement gave them different keys.
            string Upper(int column) => $"${L(column)}$2:${L(column)}${RowsOfYours + 1}";
string Same(int column) => isYours ? Upper(column) : $"${L(column)}${RowsOfYours + 2}:${L(column)}${LastRow}";
            Put(Payment, $"IF({C(IsCounted)},{TextOf(from, Key, at)}&\"\",\"\")");
            // All lines of it together: one of the two can have split it and the other not.
            Put(PaymentSum, $"IF({C(IsCounted)},IF({C(Payment)}=\"\",{C(Sum)},ROUND(SUMIFS({Same(Sum)},{Same(Payment)},{C(Payment)}),2)),\"\")");
            if (isYours)
                Put(Alike, C(Payment));
            else
                Put(Alike, $"IF({C(IsCounted)},IF(IF({C(Payment)}=\"\",TRUE,MATCH({C(Payment)},{Same(Payment)},0)={at - 1}),IF(IF({C(Payment)}=\"\",FALSE,ISNUMBER(MATCH({C(Payment)},{Upper(Alike)},0))),TRUE,COUNTIFS({Upper(Day)},{C(Day)},{Upper(PaymentSum)},{C(PaymentSum)},{Upper(Payer)},IF({C(Payer)}={Both},\">0\",{Both}))>0),FALSE),FALSE)");
            // Once for each payment that both have, when they don't share the same part of it.
            if (!isYours)
            {
                string Block(int column) => $"${L(column)}${RowsOfYours + 2}:${L(column)}${LastRow}";
                Put(Differs, $"IF({C(Twin)}=\"\",FALSE,IF(MATCH({C(Twin)},{Block(Twin)},0)={at - 1},ROUND(SUMIFS({Block(TwinSum)},{Block(Twin)},{C(Twin)})-SUMIFS(${L(Sum)}$2:${L(Sum)}${RowsOfYours + 1},${L(Alike)}$2:${L(Alike)}${RowsOfYours + 1},{C(Twin)}),2)<>0,FALSE))");
            }
        }
        var places = $"${L(CatPlace)}$2:${L(PathPlace)}${LastRow}";
        for (var n = 1; n <= Listed; n++)
        {
            var r = n + 1;
            sheet.Cell(r, ListPlace).FormulaA1 = $"IF({n}>COUNT({places}),\"\",SMALL({places},{n}))";
            sheet.Cell(r, ListIsCategory).FormulaA1 = $"IF({L(ListPlace)}{r}=\"\",\"\",MOD({L(ListPlace)}{r},{PerCategory})=0)";
            sheet.Cell(r, ListId).FormulaA1 = $"IF({L(ListPlace)}{r}=\"\",\"\",IF({L(ListIsCategory)}{r},MATCH({L(ListPlace)}{r},{All(CatPlace)},0),MATCH({L(ListPlace)}{r},{All(PathPlace)},0)))";
        }
        sheet.Range(1, 19, 2, 19).Style.DateFormat.Format = "yyyy-mm-dd";
    }

    // Not by the key alone: two people can each buy the same ticket on the same day, at banks that give a payment no number of its own.
    // Only next to one of the user's own that counts, or the payment would be in neither.
    private string IsInBoth(int row)
    {
        string Own(int column) => $"${L(column)}$2:${L(column)}${RowsOfYours + 1}";
        var match = $"MATCH({TextOf(Theirs, Key, row)},{Own(Alike)},0)";
        return $"IF({TextOf(Theirs, Key, row)}=\"\",FALSE,IF(ISNUMBER({match}),OR({TextOf(Theirs, Account, row)}=\"{Joint}\",INDEX({Own(Payer)},{match})={Both}),FALSE))";
    }

    // ------------------------------------------------------------- what comes of it

    private void WriteTogether(IXLWorksheet sheet)
    {
        const int head = 19, firstBucket = 8;
        // As it stands in a formula's text.
        var partner = Partner.Replace("\"", "\"\"");
        string Long(DateOnly date) => date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        sheet.Cell(1, 1).Value = "Shared spending";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;
        sheet.Cell(2, 1).Value = $"{Long(First)} to {Long(Last)}, in {BaseCurrency}. Shared costs in full, whoever paid.";

        var hasTheirs = $"COUNTA({Whole(Theirs, Date)})>1";
        var columnsAreRight = string.Join("&", Enumerable.Range(1, Columns.Length).Select(c => $"{Of(Theirs, c, 1)}&\"|\"")) + $"=\"{string.Concat(Columns.Select(c => c + "|"))}\"";
        var theirFrom = Of(Theirs, From, 2);
        var theirTo = Of(Theirs, To, 2);
        var theirMissing = Of(Theirs, Missing, 2);
        var counted = $"COUNTIFS({All(IsCounted, Calc + "!")},TRUE)";
        string Count(string sheetName) => $"COUNTIFS({Whole(sheetName, Date)},\">0\")";
        string InPeriod(string sheetName) => $"COUNTIFS({Whole(sheetName, Date)},\">=\"&{FirstDay},{Whole(sheetName, Date)},\"<\"&{LastDay}+1)";
        var alike = $"COUNTIFS({All(Alike, Calc + "!")},TRUE)";

        // By where they are and not by how many there are, as rows can be empty in between.
        string Beyond(string sheetName, int room) => $"COUNTA({Of(sheetName, Date, room + 2)}:{Of(sheetName, Date, 1_048_576)})";

        (string Label, string Value, string Remark)[] checks =
        [
            ("Your payments", Count(Yours), "\"\""),
            ($"{Partner}'s payments", Count(Theirs), $"IF(NOT({hasTheirs}),\"None yet. The sheet “{Theirs.Replace("\"", "\"\"")}” says how to add them.\",IF(NOT({columnsAreRight}),\"These aren't the columns of “{Yours}”. Copy that whole sheet, with its first row, and paste it into cell A1.\",\"\"))"),
            ("Too many to count", $"{Beyond(Yours, RowsOfYours)}+{Beyond(Theirs, RoomForTheirs)}", $"IF({{0}}>0,\"The totals are too low: there is only room for {RowsOfYours.ToString("N0", CultureInfo.InvariantCulture)} rows of yours and {RoomForTheirs.ToString("N0", CultureInfo.InvariantCulture)} of {partner}'s, empty ones included. Both of you can export a shorter period.\",\"\")"),
            ("Joint payments in both files", $"COUNTIFS({Calc}!${L(Twin)}${RowsOfYours + 2}:${L(Twin)}${LastRow},\"?*\")", "IF({0}>0,\"Counted once, in the category it has in “Your payments”.\",\"\")"),
            ("Joint payments shared differently", $"COUNTIFS({All(Differs, Calc + "!")},TRUE)", $"IF({{0}}>0,\"You and {partner} share different parts of the same payment, so the total depends on whose file this is. Here yours counts. Agree on one and export again.\",\"\")"),
            ("Payments that look the same", alike, $"IF({{0}}>0,\"Same day and amount in both files, and counted twice. If it's one payment, mark the account as joint in the app, and both import the same kind of statement.\",\"\")"),
            ("Can't be read", $"COUNTIFS({All(Unread, Calc + "!")},TRUE)", "IF({0}>0,\"Left out, as the date or the amount isn't a number. Paste the rows as they are, without going through another program.\",\"\")"),
            ("Outside these dates", $"{Count(Yours)}-{InPeriod(Yours)}+{Count(Theirs)}-{InPeriod(Theirs)}", "IF({0}>0,\"Left out.\",\"\")"),
            ("In another currency", $"COUNTIFS({All(IsForeign, Calc + "!")},TRUE)", "IF({0}>0,\"Left out, as amounts in different currencies can't be added up.\",\"\")"),
            ("Dates of the two files", $"IF(NOT({hasTheirs}),0,IF(AND(ISNUMBER({theirFrom}),ISNUMBER({theirTo})),IF(AND({theirFrom}<={FirstDay},{theirTo}>={LastDay}),0,1),1))",
                $"IF({{0}}=0,\"\",IF(AND(ISNUMBER({theirFrom}),ISNUMBER({theirTo})),\"{partner}'s file only has \"&DAY({theirFrom})&\".\"&MONTH({theirFrom})&\".\"&YEAR({theirFrom})&\" to \"&DAY({theirTo})&\".\"&MONTH({theirTo})&\".\"&YEAR({theirTo})&\", so the rest of the period is missing on that side.\",\"{partner}'s file doesn't say which dates it covers.\"))"),
            ("Missing statements", $"IF({Of(Yours, Missing, 2)}=\"\",0,1)+IF({theirMissing}=\"\",0,1)", $"IF({Of(Yours, Missing, 2)}=\"\",\"\",\"You: \"&{Of(Yours, Missing, 2)}&\". \")&IF({theirMissing}=\"\",\"\",\"{partner}: \"&{theirMissing}&\".\")"),
            ("From an earlier export", $"IF({Of(Theirs, Export, 2)}=\"\",0,COUNTIFS({Whole(Theirs, Export)},\"?*\")-1-COUNTIFS({Whole(Theirs, Export)},{Of(Theirs, Export, 2)}))",
                $"IF({{0}}>0,\"These rows of {partner}'s are still there under the new ones and count too. Empty the sheet and paste again.\",\"\")"),
            ("Not in the list below", $"MAX(0,COUNT({Calc}!${L(CatPlace)}$2:${L(PathPlace)}${LastRow})-{Listed})", $"IF({{0}}>0,\"Categories and subcategories. Only the {Listed} largest are listed, and the total has all of them.\",\"\")"),
        ];
        for (var i = 0; i < checks.Length; i++)
        {
            var row = 4 + i;
            sheet.Cell(row, 1).Value = checks[i].Label;
            sheet.Cell(row, 3).FormulaA1 = checks[i].Value;
            sheet.Cell(row, 4).FormulaA1 = checks[i].Remark.Replace("{0}", $"$C{row}");
            sheet.Cell(row, 4).Style.Font.Italic = true;
            // The first two are counts. Anything in the others is worth a look.
            if (i is 2 or > 3)
                sheet.Range(row, 1, row, 4).AddConditionalFormat().WhenIsTrue($"$C{row}<>0").Font.SetFontColor(XLColor.FromHtml("#9C5700"));
        }
        sheet.Cell(4 + checks.Length, 1).Value = "Payments counted";
        sheet.Cell(4 + checks.Length, 3).FormulaA1 = counted;
        sheet.Range(4, 3, 4 + checks.Length, 3).Style.NumberFormat.Format = "#,##0";
        sheet.Range(4, 1, 4 + checks.Length, 4).Style.Font.FontSize = 10;

        string[] titles = ["Category", "Subcategory", "You", Partner, "Joint account", "Total", "Share"];
        for (var i = 0; i < titles.Length; i++)
            sheet.Cell(head, i + 1).Value = titles[i];
        var months = HistorySummary.MonthsBetween(YearMonth.Of(First), YearMonth.Of(Last)).ToList();
        var isByYear = months.Count > MostMonths;
        var starts = isByYear ? months.Select(m => m.Year).Distinct().Select(y => new DateOnly(y, 1, 1)).ToList() : months.Select(m => new DateOnly(m.Year, m.Month, 1)).ToList();
        for (var i = 0; i < starts.Count; i++)
        {
            sheet.Cell(head, firstBucket + i).Value = starts[i].ToDateTime(TimeOnly.MinValue);
            sheet.Cell(head, firstBucket + i).Style.DateFormat.Format = isByYear ? "yyyy" : "mmm yyyy";
        }
        var lastColumn = firstBucket + starts.Count - 1;
        Head(sheet.Range(head, 1, head, lastColumn));
        sheet.Range(head, 3, head, lastColumn).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        var data = Calc + "!";
        string InBucket(int column) => $",{All(Day, data)},\">=\"&{L(column)}${head},{All(Day, data)},\"<\"&EDATE({L(column)}${head},{(isByYear ? 12 : 1)})";
        string By(int payer) => $",{All(Payer, data)},{payer}";
        IEnumerable<(int Column, string Which)> figures = [(3, By(You)), (4, By(Them)), (5, By(Both)), .. Enumerable.Range(0, starts.Count).Select(i => (firstBucket + i, InBucket(firstBucket + i)))];
        foreach (var (column, which) in figures)
            sheet.Cell(head + 1, column).FormulaA1 = $"SUMIFS({All(Sum, data)}{which})";
        sheet.Cell(head + 1, 1).Value = "All shared spending";
        sheet.Cell(head + 1, 6).FormulaA1 = $"SUM(C{head + 1}:E{head + 1})";
        sheet.Cell(head + 1, 7).FormulaA1 = $"IF(F{head + 1}=0,\"\",1)";
        sheet.Range(head + 1, 1, head + 1, lastColumn).Style.Font.Bold = true;
        sheet.Range(head + 1, 1, head + 1, lastColumn).Style.Border.BottomBorder = XLBorderStyleValues.Thin;

        for (var n = 1; n <= Listed; n++)
        {
            var (row, c) = (head + 1 + n, n + 1);
            var (id, isCategory) = ($"{data}${L(ListId)}${c}", $"{data}${L(ListIsCategory)}${c}");
            void Put(int column, string formula) => sheet.Cell(row, column).FormulaA1 = $"IF({id}=\"\",\"\",{formula})";
            Put(1, $"INDEX({All(CatName, data)},{id})");
            Put(2, $"IF({isCategory},\"\",MID(INDEX({All(PathName, data)},{id}),LEN(A{row})+4,200))");
            foreach (var (column, which) in figures)
                Put(column, $"IF({isCategory},SUMIFS({All(Sum, data)},{All(CatId, data)},{id}{which}),SUMIFS({All(Sum, data)},{All(PathId, data)},{id}{which}))");
            Put(6, $"SUM(C{row}:E{row})");
            Put(7, $"IF($F${head + 1}=0,\"\",F{row}/$F${head + 1})");
        }
        var list = sheet.Range(head + 2, 1, head + 1 + Listed, lastColumn);
        var category = list.AddConditionalFormat().WhenIsTrue($"AND($A{head + 2}<>\"\",$B{head + 2}=\"\")");
        category.Font.SetBold();
        category.Fill.SetBackgroundColor(XLColor.FromHtml("#E9EEF7"));
        // Said once, on the category's own row.
        sheet.Range(head + 2, 1, head + 1 + Listed, 1).AddConditionalFormat().WhenIsTrue($"$B{head + 2}<>\"\"").Font.SetFontColor(XLColor.FromHtml("#A6A6A6"));
        sheet.Range(head + 1, 3, head + 1 + Listed, lastColumn).Style.NumberFormat.Format = Money;
        sheet.Range(head + 1, 7, head + 1 + Listed, 7).Style.NumberFormat.Format = "0.0%";
        sheet.Column(1).Width = 27;
        sheet.Column(2).Width = 24;
        for (var column = 3; column <= lastColumn; column++)
            sheet.Column(column).Width = column == 7 ? 8 : 13;
        sheet.SheetView.Freeze(head + 1, 2);
    }
}
