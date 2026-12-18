using FinanceTracker.Parsing;

namespace FinanceTracker.Importing;

/// <summary>A bank whose statements can be imported, with the kinds of statement that work.</summary>
/// <param name="IsAdded">The user described its format.</param>
public sealed record SupportedBank(string Name, string Statements, bool IsAdded)
{
    /// <summary>The formats the app comes with.</summary>
    internal static IStatementParser[] BuiltIn => [new SebCsvParser(), new RevolutCsvParser(), new RevolutAccountCsvParser()];

    /// <summary>One entry per bank, by name.</summary>
    public static IReadOnlyList<SupportedBank> All(IEnumerable<CsvFormat> added) =>
        BuiltIn.Select(p => (Parser: p, IsAdded: false)).Concat(added.Select(f => (Parser: (IStatementParser)new CsvFormatParser(f, null), IsAdded: true)))
            .GroupBy(p => p.Parser.Bank, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new SupportedBank(g.First().Parser.Bank, Join(g.Select(p => p.Parser.Statement).Distinct().ToList()), g.All(p => p.IsAdded)))
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    // "All accounts in one file, or one account".
    private static string Join(List<string> statements) =>
        string.Join(", or ", statements.Select((s, i) => i == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..]));
}
