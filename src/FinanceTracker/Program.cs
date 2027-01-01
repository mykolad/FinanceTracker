using System.Text;
using System.Text.Json;
using FinanceTracker.Categorization;
using FinanceTracker.Excel;
using FinanceTracker.Importing;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

Console.OutputEncoding = Encoding.UTF8;

var repoRoot = FindRepoRoot();
var inputDir = GetOption("--input") ?? Path.Combine(repoRoot, "input");

// Personal config lives outside the repo (it holds your name and merchants).
// A config file is resolved in this order, so a fresh clone runs on the tracked
// templates while your real config stays private:
//   1. an explicit --rules/--categories/--tags path
//   2. <config-dir>/<name>.json, if --config-dir or FINANCETRACKER_CONFIG is set
//   3. config/<name>.json  (a local personal copy; git-ignored)
//   4. config/<name>.example.json  (the tracked public template)
var configDir = GetOption("--config-dir") ?? Environment.GetEnvironmentVariable("FINANCETRACKER_CONFIG");
var rulesPath = ResolveConfig("rules", "--rules");
var categoriesPath = ResolveConfig("categories", "--categories");
var tagsPath = ResolveConfig("tags", "--tags");

Console.WriteLine("Config:");
Console.WriteLine($"  rules      {rulesPath}");
Console.WriteLine($"  categories {categoriesPath}");
Console.WriteLine($"  tags       {tagsPath}");
Console.WriteLine();

if (!Directory.Exists(inputDir))
{
    // input/ is git-ignored, so a fresh clone won't have it. Create it rather
    // than erroring, and tell the user what to do next.
    Directory.CreateDirectory(inputDir);
    Console.Error.WriteLine($"Created {inputDir}");
    Console.Error.WriteLine("Drop your bank statements (CSV or XML) there and run again.");
    return 1;
}

string[] files = [.. Directory.GetFiles(inputDir, "*.csv"), .. Directory.GetFiles(inputDir, "*.xml")];
if (files.Length == 0)
{
    Console.Error.WriteLine($"No .csv or .xml files in {inputDir}. Drop your bank statements there and re-run.");
    return 1;
}

IStatementParser[] parsers = [new SebCsvParser(), new RevolutCsvParser(), new RevolutAccountCsvParser(), new LhvCsvParser(), new WiseCsvParser(), new SpiirCsvParser(), new Camt053Parser()];

var transactions = new List<Transaction>();
var unread = new List<string>();
var known = new Dictionary<string, Transaction>();
foreach (var file in files.OrderBy(f => f))
{
    var parser = parsers.FirstOrDefault(p => p.CanParse(file));
    if (parser is null)
    {
        Console.WriteLine($"  ?  {Path.GetFileName(file)} - unrecognised format, skipped");
        continue;
    }

    StatementParseResult result;
    try
    {
        result = parser.Read(file);
    }
    catch (System.Xml.XmlException)
    {
        Console.WriteLine($"  !  {Path.GetFileName(file)} - damaged or not complete, skipped");
        continue;
    }
    // Nothing but the running balance says whether Revolut's single-account layout is complete, so it has to
    // add up. And without its balances the other layout's rows can't be matched to it. An XML statement gives
    // the balance before and after, so it has to add up too, as does Wise's CSV.
    if (parser is RevolutAccountCsvParser or WiseCsvParser or Camt053Parser ? result.FailedChecks.Any() : result.FailedChecks.Any(c => c.HasGap))
    {
        Console.WriteLine($"  !  {Path.GetFileName(file)} - left out: {string.Join(", ", result.FailedChecks.Select(c => $"{(c.IsUnclear ? "balances are missing" : "rows are missing or unreadable")} for {c.Account}"))}");
        foreach (var problem in result.Problems)
            Console.WriteLine($"     !  {problem.Message}");
        continue;
    }

    // Of a card's statement without a row that could be read.
    unread.AddRange(CardGaps.WithMonths([], result.Unread));

    // The same row in two files, as in overlapping exports, counts once.
    var failed = result.FailedChecks.Select(c => (c.Account, c.Currency)).ToHashSet();
    var read = result.Transactions.Select(t => failed.Contains((t.Account, t.Currency)) ? t.AsDoubtful() : t).ToList();
    var ids = TransactionId.ForFile(read, known.Values);
    var parsed = read.Select((t, i) => t.WithId(ids[i])).ToList();
    // A copy from an account that adds up can have the balance that the first one was left without, or that is right where
    // the first one's can be wrong. It is what tells the row from an equal payment in the next file.
    foreach (var copy in parsed.Where(t => t is { BalanceAfter: not null, IsDoubtful: false } && known.GetValueOrDefault(t.Id) is { BalanceAfter: null } or { IsDoubtful: true }))
    {
        var first = known[copy.Id];
        transactions[transactions.IndexOf(first)] = known[copy.Id] = first.IsDoubtful ? copy : first.WithBalance(copy.BalanceAfter!.Value);
    }
    // One format can name accounts that the other doesn't, and those say what is a transfer.
    foreach (var copy in parsed)
    {
        if (known.GetValueOrDefault(copy.Id) is { } first && first.WithMissingIbans(copy) is var fuller && fuller != first)
            transactions[transactions.IndexOf(first)] = known[copy.Id] = fuller;
    }
    foreach (var copy in parsed.Where(t => t.Unread != "" && known.ContainsKey(t.Id)))
    {
        var first = known[copy.Id];
        transactions[transactions.IndexOf(first)] = known[copy.Id] = first.WithUnread(copy.Unread);
    }
    if (RepeatedStatement.Find(parsed, known.Values) is { } repeats)
    {
        Console.WriteLine($"  !  {Path.GetFileName(file)} - left out: {repeats.Rows} of its payments are in {repeats.Account} already, from another file");
        continue;
    }
    parsed = parsed.Where(t => known.TryAdd(t.Id, t)).ToList();
    transactions.AddRange(parsed);
    var repeated = result.Transactions.Count - parsed.Count;
    Console.WriteLine($"  +  {Path.GetFileName(file)} - {parsed.Count} transactions ({result.Transactions.FirstOrDefault()?.Bank ?? result.Empty?.Bank ?? parser.Bank}){(repeated > 0 ? $", {repeated} already in another file" : "")}");
    foreach (var problem in result.Problems)
        Console.WriteLine($"     !  {problem.Message}");
    foreach (var check in result.FailedChecks)
        Console.WriteLine($"     !  Balance check failed for {check.Account}: rows add up to {check.RowSum:N2} but the statement says {check.StatedChange:N2}");
}

// Revolut's two statement layouts have the same rows, and so do SEB's lists of a debit card and its account, and Spiir's export and the bank's own statement. Only once every file is in can each be matched
// to exactly one other.
var covered = StatementPairs.Find(transactions).Select(p => p.Brief.Id).ToHashSet();
if (covered.Count > 0)
{
    // What couldn't be read next to a debit card's rows can be a credit card's payment, so it outlives them.
    unread.AddRange(CardGaps.WithMonths(transactions.Where(t => covered.Contains(t.Id)).ToList(), ""));
    transactions.RemoveAll(t => covered.Contains(t.Id));
    Console.WriteLine($"  =  {covered.Count} transactions are in two statements, or twice in one, and count once");
}

// It counts for all of the cards' rows, whichever it goes with, so for one that is left.
if (unread.Count > 0 && transactions.FindIndex(t => t.IsCard) is >= 0 and var aCard)
    transactions[aCard] = transactions[aCard].WithUnread(string.Join('\n', unread));

if (transactions.Count == 0)
{
    Console.Error.WriteLine("No transactions parsed.");
    return 1;
}

var categoriesConfig = JsonSerializer.Deserialize<CategoriesConfig>(
    File.ReadAllText(categoriesPath), ConfigJson.Options)
    ?? throw new InvalidOperationException($"Could not read {categoriesPath}");

// Uncategorized must exist for the fallback and the highlight to make sense. It
// belongs to Spending: an unassigned row is money out until proven otherwise, and
// leaving it sectionless would drop it from all four blocks.
if (!categoriesConfig.FlatCategories.ContainsKey(Categorizer.UncategorizedCategory))
{
    if (!categoriesConfig.Categories.TryGetValue(Categorizer.SpendingSection, out var spendingSection))
        categoriesConfig.Categories[Categorizer.SpendingSection] = spendingSection = [];
    spendingSection[Categorizer.UncategorizedCategory] = [Categorizer.UncategorizedSubcategory];
}

var tagsConfig = Tagger.ReadConfig(tagsPath);

// The tag list must contain whatever the default is, or the report would ship a
// value its own dropdown rejects.
if (!tagsConfig.Tags.Contains(tagsConfig.DefaultTag, StringComparer.OrdinalIgnoreCase))
    tagsConfig.Tags.Add(tagsConfig.DefaultTag);

var categorizer = Categorizer.FromFile(rulesPath);
var ordered = transactions.OrderBy(t => t.Date).ThenBy(t => t.Bank).ThenBy(t => t.Description).ToList();

// The default report name follows the DATA's month, not the run date: June's
// report is finance-2026-06.xlsx however many times it is regenerated, so a
// yearly import over output\*.xlsx sees one file per month, not one per run.
var outputPath = GetOption("--output") ?? DefaultOutputPath();
categorizer.Apply(ordered);

// A credit card whose own statement is here too: its payments are the spending, so the repayment that is exactly their total, and
// what was put on Revolut with it, are transfers. The repayment beats the rules, which are for a card without a statement.
var repaid = new HashSet<Transaction>();
var settled = new HashSet<Transaction>();
var topUps = new List<(Transaction Out, Transaction In)>();
if (categoriesConfig.FlatCategories.TryGetValue(Categorizer.TransferCategory, out var transferKinds))
{
    var repayments = CreditCards.Repayments(ordered);
    // The second was one of the template's own before, so a file of the user's can have it, also without the other.
    var name = new[] { "Between own accounts", "Credit card payment" }.FirstOrDefault(transferKinds.Contains);
    foreach (var tx in name is null ? [] : repayments.Where(r => r.IsProven).Select(r => r.Payment))
    {
        (tx.Category, tx.Subcategory, tx.MatchedRule) = (Categorizer.TransferCategory, name!, "Credit card repayment");
        repaid.Add(tx);
    }
    // Also one that isn't proven, when a rule files it as a transfer: an equal amount elsewhere has nothing to do with it.
    settled.UnionWith(repayments.Select(r => r.Payment));
    if (transferKinds.Contains("Between own accounts"))
    {
        // Coming in, a rule for Apple would take "Apple Pay top-up" for money back from there.
        bool IsTransfer(Transaction t) => t.Category == Categorizer.TransferCategory;
        bool CanBeTopUp(Transaction t) => IsTransfer(t) || (t.HasMatchedRule
            ? t.Amount > 0 && categoriesConfig.SectionOfCategory.GetValueOrDefault(t.Category) == Categorizer.SpendingSection : t.Category == Categorizer.UncategorizedCategory);
        // Both sides or neither, or one would be left in Income or Spending on its own.
        topUps.AddRange(CreditCards.TopUps(ordered, CanBeTopUp));
        foreach (var tx in topUps.SelectMany(p => new[] { p.Out, p.In }).Where(t => !IsTransfer(t)))
            (tx.Category, tx.Subcategory, tx.MatchedRule) = (Categorizer.TransferCategory, "Between own accounts", "Top-up by card");
    }
    foreach (var open in repayments.Where(r => !repaid.Contains(r.Payment)))
        Console.WriteLine($"  !  The credit card repayment of {open.Payment.Date:yyyy-MM-dd} isn't what the card's payments of {open.Month} add up to. File it by hand, or both may count.");
}

// A payment to an account whose own statement is here too stayed with the user: the bank names the account. Rules come first.
var own = new OwnAccounts(ordered);
if (categoriesConfig.FlatCategories.TryGetValue(Categorizer.TransferCategory, out var kinds) && kinds.Contains("Between own accounts"))
{
    void File(Transaction tx)
    {
        if (tx.Category == Categorizer.UncategorizedCategory && !tx.HasMatchedRule)
            (tx.Category, tx.Subcategory, tx.MatchedRule) = (Categorizer.TransferCategory, "Between own accounts", "Own account");
    }
    foreach (var tx in ordered.Where(t => !settled.Contains(t) && own.OtherSide(t) is not null))
        File(tx);
    // And its other side, in a statement that names no accounts, where only one row can be it. A top-up by card has its own.
    var hasOther = settled.Concat(topUps.SelectMany(p => new[] { p.Out, p.In })).ToHashSet();
    foreach (var (_, other) in OtherSides.Find(ordered.Where(t => t.Category == Categorizer.TransferCategory && !hasOther.Contains(t)).ToList(), ordered.Where(t => !hasOther.Contains(t)).ToList(), own))
        File(other);
}

// Tagging runs second on purpose: tag rules match on the category assigned above.
new Tagger(tagsConfig.Rules, tagsConfig.DefaultTag).Apply(ordered);

// Pair the two legs of each internal transfer. Runs last: it only considers rows
// the Categorizer marked Internal.
var transfers = new TransferMatcher(own: own).Match(ordered, settled, topUps);

WarnAboutUnknownCategories(ordered, categoriesConfig);
WarnAboutUnknownTags(ordered, tagsConfig);

try
{
    new ReportWriter(categoriesConfig, tagsConfig.Tags).Write(outputPath, ordered);
}
catch (IOException ex)
{
    // Having last month's report open while re-running is a normal thing to do,
    // and Excel holds an exclusive lock. A stack trace here helps nobody.
    Console.Error.WriteLine();
    Console.Error.WriteLine($"Could not write {outputPath}");
    Console.Error.WriteLine("It looks like the report is open in Excel. Close it and run again,");
    Console.Error.WriteLine("or write elsewhere with:  --output <file>");
    Console.Error.WriteLine();
    Console.Error.WriteLine($"({ex.Message})");
    return 1;
}

// Escape hatch for debugging/reconciliation: the same rows as a flat CSV.
if (GetOption("--dump-csv") is { } dumpPath)
{
    var lines = new List<string> { "Date;Bank;Account;Description;Counterparty;Amount;Currency;Category;Subcategory;Tag;Transfer;Rule;TagRule" };
    lines.AddRange(ordered.Select(t => string.Join(';',
        t.Date.ToString("yyyy-MM-dd"), t.Bank, t.Account, t.Description.Replace(';', ','),
        t.Counterparty.Replace(';', ','), t.Amount.ToString("0.00"), t.Currency,
        t.Category, t.Subcategory, t.Tag, t.Transfer, t.MatchedRule, t.MatchedTagRule)));
    File.WriteAllLines(dumpPath, lines);
    Console.WriteLine($"Flat CSV dump written to {dumpPath}");
}

var sectionOf = categoriesConfig.SectionOfCategory;
string SectionFor(Transaction t) => sectionOf.GetValueOrDefault(t.Category, "");

var uncategorized = ordered.Where(t => t.Category == Categorizer.UncategorizedCategory).ToList();

// Transfers are excluded from every total, so leaving them untagged costs
// nothing - reporting them would bury the rows that actually need a tag under
// 160-odd pocket transfers.
var real = ordered.Where(t => SectionFor(t) != Categorizer.TransfersSection).ToList();
var untagged = real.Where(t => t.Tag == Tagger.Untagged).ToList();
var spending = ordered.Where(t => SectionFor(t) == Categorizer.SpendingSection).ToList();

Console.WriteLine();
Console.WriteLine($"Transactions : {ordered.Count}");
Console.WriteLine($"Period       : {ordered[0].Date:yyyy-MM-dd} .. {ordered[^1].Date:yyyy-MM-dd}");
Console.WriteLine($"Uncategorized: {uncategorized.Count}");

Console.WriteLine();
foreach (var s in categoriesConfig.Sections)
    Console.WriteLine($"  {s,-21} {ordered.Where(t => SectionFor(t) == s).Sum(t => t.Amount),12:N2}");
Console.WriteLine($"  {"Net (excl. Transfers)",-21} {real.Sum(t => t.Amount),12:N2}");

Console.WriteLine();
Console.WriteLine("Spending by tag:");
foreach (var t in tagsConfig.Tags)
{
    var tagged = spending.Where(x => x.Tag == t && x.Amount < 0).ToList();
    Console.WriteLine($"  {t,-10} {tagged.Sum(x => x.Amount),12:N2}  ({tagged.Count} tx)");
}

Console.WriteLine();
Console.WriteLine("Internal transfers:");
Console.WriteLine($"  matched      {transfers.Pairs} pairs, {transfers.MatchedTotal,10:N2} moved (both legs present, nets to 0.00)");
Console.WriteLine($"  one-sided    {transfers.Unmatched.Count} legs, {transfers.UnmatchedNet,10:N2} <- why Internal does not net to zero");

if (transfers.Unmatched.Count > 0)
{
    foreach (var group in transfers.Unmatched
                 .GroupBy(t => t.Description)
                 .OrderByDescending(g => Math.Abs(g.Sum(t => t.Amount))))
        Console.WriteLine($"    {group.Sum(t => t.Amount),10:N2}  x{group.Count(),-3} {Truncate(group.Key, 52)}");
}

if (uncategorized.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("Top uncategorized (add rules for these in config/rules.json):");
    foreach (var group in uncategorized
                 .GroupBy(t => string.IsNullOrWhiteSpace(t.Counterparty) ? t.Description : t.Counterparty)
                 .OrderByDescending(g => Math.Abs(g.Sum(t => t.Amount)))
                 .Take(15))
        Console.WriteLine($"  {group.Sum(t => t.Amount),10:N2}  x{group.Count(),-3} {Truncate(group.Key, 60)}");
}

if (untagged.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("Top untagged categories (add rules for these in config/tags.json):");
    foreach (var group in untagged
                 .GroupBy(t => $"{t.Category} / {t.Subcategory}")
                 .OrderByDescending(g => Math.Abs(g.Sum(t => t.Amount)))
                 .Take(10))
        Console.WriteLine($"  {group.Sum(t => t.Amount),10:N2}  x{group.Count(),-3} {Truncate(group.Key, 60)}");
}

Console.WriteLine();
Console.WriteLine($"Report written to {outputPath}");
return 0;

string? GetOption(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

string ResolveConfig(string name, string option)
{
    if (GetOption(option) is { } explicitPath)
        return explicitPath;
    if (!string.IsNullOrWhiteSpace(configDir))
    {
        var personal = Path.Combine(configDir, $"{name}.json");
        if (File.Exists(personal))
            return personal;
    }
    var local = Path.Combine(repoRoot, "config", $"{name}.json");
    if (File.Exists(local))
        return local;
    return Path.Combine(repoRoot, "config", $"{name}.example.json");
}

string DefaultOutputPath()
{
    var first = ordered[0].Date.ToString("yyyy-MM");
    var last = ordered[^1].Date.ToString("yyyy-MM");
    var name = first == last ? $"finance-{first}.xlsx" : $"finance-{first}-to-{last}.xlsx";
    return Path.Combine(repoRoot, "output", name);
}

static void WarnAboutUnknownTags(List<Transaction> transactions, TagsConfig config)
{
    var unknown = transactions
        .Where(t => !config.Tags.Contains(t.Tag, StringComparer.OrdinalIgnoreCase))
        .Select(t => $"{t.Tag} (tag rule: {t.MatchedTagRule})")
        .Distinct()
        .ToList();

    if (unknown.Count == 0)
        return;

    Console.WriteLine();
    Console.WriteLine("Warning: tags.json rules assign tags missing from its own \"tags\" list.");
    Console.WriteLine("The report's Tag dropdown will reject these values:");
    foreach (var u in unknown)
        Console.WriteLine($"  - {u}");
}

static void WarnAboutUnknownCategories(List<Transaction> transactions, CategoriesConfig config)
{
    var flat = config.FlatCategories;
    var unknown = transactions
        .Where(t => !flat.TryGetValue(t.Category, out var subs) || !subs.Contains(t.Subcategory))
        .Select(t => $"{t.Category} / {t.Subcategory} (rule: {t.MatchedRule})")
        .Distinct()
        .ToList();

    if (unknown.Count == 0)
        return;

    Console.WriteLine();
    Console.WriteLine("Warning: rules.json assigns categories missing from categories.json.");
    Console.WriteLine("These rows will not appear in the Summary until you add them:");
    foreach (var u in unknown)
        Console.WriteLine($"  - {u}");
}

static string Truncate(string value, int max) =>
    value.Length <= max ? value : value[..(max - 1)] + "…";

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "config")))
        dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}
