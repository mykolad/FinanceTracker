using System.Globalization;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses LHV's account statement in CSV. The customer chooses the language and both separators in the internet bank,
/// so the columns go by their place, which LHV documents (lhv.ee/en/formats-for-internet-bank), and the separators by what is there.
/// </summary>
public sealed class LhvCsvParser : IStatementParser
{
    private const int Columns = 16;
    private const int Account = 0, Date = 2, OtherAccount = 3, OtherName = 4, DebitCredit = 5, Amount = 6, ArchiveId = 8, Details = 9, Currency = 10, ServicerReference = 15;

    public string Bank => "LHV";
    public string Statement => "Account statement";
    public string FileToExport => "Account statement from the internet bank";
    public string Covers => "One account in each file";

    // Its XML is read by Camt053Parser.
    public string FileFormat => "CSV or XML";

    public bool CanParse(string path) => Delimiter(path) is not null;

    // LHV's own account number, with its bank code after the two check digits, where the layout has it.
    private static char? Delimiter(string path)
    {
        var lines = File.ReadLines(path).Take(2).ToList();
        if (lines.Count < 2)
            return null;
        foreach (var delimiter in (char[])[',', ';', '\t', '|'])
        {
            // An empty line has no fields at all.
            string[] Fields(string line) => DelimitedReader.Parse(line, delimiter) is [var fields, ..] ? fields : [];
            var row = Fields(lines[1]);
            if (Fields(lines[0]).Length == Columns && row.Length == Columns
                && AccountNumber.Iban(row[Account]) is ['E', 'E', _, _, '7', '7', ..] && row[DebitCredit] is "C" or "D")
                return delimiter;
        }
        return null;
    }

    public StatementParseResult Read(string path)
    {
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        foreach (var row in DelimitedReader.ReadRecords(path, Delimiter(path) ?? ',').Skip(1))
        {
            if (row.Fields.All(string.IsNullOrWhiteSpace))
                continue;
            if (!DateOnly.TryParseExact(row.At(Date), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                problems.Add(RowProblem.BadDate(row.Line, row.At(Date), row.Raw, "year-month-day"));
                continue;
            }
            // One separator at most, whichever was chosen: LHV doesn't group thousands.
            if (!decimal.TryParse(row.At(Amount).Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            {
                problems.Add(new RowProblem(row.Line, "amount", row.At(Amount), row.Raw, "Expected a number like -1234.56."));
                continue;
            }
            if (row.At(DebitCredit) is not ("D" or "C"))
            {
                problems.Add(new RowProblem(row.Line, "debit/credit mark", row.At(DebitCredit), row.Raw, "Expected D or C."));
                continue;
            }
            var name = row.At(OtherName);
            transactions.Add(new Transaction
            {
                Date = date,
                Bank = Bank,
                Account = AccountNumber.Label(Bank, row.At(Account)),
                AccountIban = AccountNumber.Iban(row.At(Account)),
                CounterpartyIban = AccountNumber.Iban(row.At(OtherAccount)),
                Description = row.At(Details) is { Length: > 0 } details ? details : name,
                Counterparty = name,
                Amount = row.At(DebitCredit) == "D" ? -Math.Abs(amount) : Math.Abs(amount),
                Currency = row.At(Currency) is { Length: > 0 } currency ? currency : "EUR",
                // The same one as in the XML, so a payment is one payment in whichever format it comes.
                Reference = row.At(ServicerReference) is { Length: > 0 } reference ? reference : row.At(ArchiveId),
                SourceFile = Path.GetFileName(path),
                SourceLine = row.Line,
                RawLine = row.Raw,
            });
        }
        // The CSV has no balances to check the rows against.
        return new StatementParseResult(transactions, problems, []);
    }
}
