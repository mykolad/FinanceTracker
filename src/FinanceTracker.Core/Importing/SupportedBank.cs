using FinanceTracker.Parsing;

namespace FinanceTracker.Importing;

/// <summary>A bank whose statements can be imported, with the kinds of statement that work.</summary>
/// <param name="Statements">The kinds in a few words: "All accounts in one file, or one account".</param>
/// <param name="FilesToExport">What the bank calls them.</param>
/// <param name="Covers">Which accounts a file has.</param>
/// <param name="FileFormat">"CSV", or what else works.</param>
/// <param name="HelpUrl">The bank's own page about exporting, where there is one.</param>
/// <param name="FormatIds">The formats the user described for it: none, one, or one for each layout.</param>
public sealed record SupportedBank(string Name, string Statements, string FilesToExport, string Covers, string FileFormat, string? HelpUrl, IReadOnlyList<string> FormatIds)
{
    // Pages of the banks themselves, opened in the browser. A bank without one that says how to get the CSV has no link.
    private static readonly Dictionary<string, string> HelpPages = new()
    {
        [RevolutAccounts.Bank] = "https://help.revolut.com/en-GB/help/profile-and-plan/managing-my-account/account-statement-per-chosen-currency/",
    };

    /// <summary>The formats the app comes with.</summary>
    internal static IStatementParser[] BuiltIn => [new SebCsvParser(), new RevolutCsvParser(), new RevolutAccountCsvParser(), new LhvCsvParser(), new WiseCsvParser(), new SpiirCsvParser(), AnyBank];

    /// <summary>Reads a standard rather than one bank's files, so it isn't in the list of banks.</summary>
    private static readonly Camt053Parser AnyBank = new();

    /// <summary>The app knows it only because the user described its format.</summary>
    public bool IsAdded => FormatIds.Count > 0 && BuiltIn.All(p => !p.Bank.Equals(Name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>One entry per bank, by name.</summary>
    /// <param name="added">The formats the user described, by id.</param>
    public static IReadOnlyList<SupportedBank> All(IEnumerable<KeyValuePair<string, CsvFormat>> added) =>
        BuiltIn.Where(p => p != AnyBank).Select(p => (Parser: p, Id: (string?)null)).Concat(added.Select(f => (Parser: (IStatementParser)new CsvFormatParser(f.Value), Id: (string?)f.Key)))
            .GroupBy(p => p.Parser.Bank, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new SupportedBank(g.First().Parser.Bank, Join(g.Select(p => p.Parser.Statement)), Join(g.Select(p => p.Parser.FileToExport)), Join(g.Select(p => p.Parser.Covers)), g.First().Parser.FileFormat,
                HelpPages.GetValueOrDefault(g.First().Parser.Bank), g.Select(p => p.Id).OfType<string>().ToList()))
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The banks a short list has room for: those the user has statements from, then those they set up, then the others. In the order they were in.</summary>
    /// <param name="used">The names of the banks that have statements.</param>
    public static IReadOnlyList<SupportedBank> Few(IReadOnlyList<SupportedBank> all, IEnumerable<string> used, int count)
    {
        var names = used.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var few = all.OrderBy(b => names.Contains(b.Name) ? 0 : b.IsAdded ? 1 : 2).Take(count).ToHashSet();
        return all.Where(few.Contains).ToList();
    }

    // "All accounts in one file, or one account". A name the user gave an account keeps its capital.
    private static string Join(IEnumerable<string> parts) =>
        string.Join(", or ", parts.Distinct().Select((s, i) => i == 0 || s.Length < 2 || char.IsUpper(s[1]) ? s : char.ToLowerInvariant(s[0]) + s[1..]));
}
