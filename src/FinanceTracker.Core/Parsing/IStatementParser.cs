using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

public interface IStatementParser
{
    string Bank { get; }

    /// <summary>Which of the bank's statements this is, as shown in the list of supported banks.</summary>
    string Statement { get; }

    /// <summary>What the bank calls the file to export.</summary>
    string FileToExport { get; }

    /// <summary>Which of the user's accounts one file has.</summary>
    string Covers { get; }

    /// <summary>The kind of file, as the bank offers it.</summary>
    string FileFormat => "CSV";

    /// <summary>Sniffs the file so the user can drop any export into input/ without naming it.</summary>
    bool CanParse(string path);

    /// <summary>The rows plus everything that was wrong with the file. Never drops a row silently.</summary>
    StatementParseResult Read(string path);
}

public static class StatementParserExtensions
{
    /// <summary>Only the rows, for callers with nowhere to show a problem.</summary>
    public static IEnumerable<Transaction> Parse(this IStatementParser parser, string path) => parser.Read(path).Transactions;
}
