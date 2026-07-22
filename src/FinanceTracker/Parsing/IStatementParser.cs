using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

public interface IStatementParser
{
    string Bank { get; }

    /// <summary>Sniffs the file so the user can drop any export into input/ without naming it.</summary>
    bool CanParse(string path);

    IEnumerable<Transaction> Parse(string path);
}
