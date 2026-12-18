using System.Globalization;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// Parses a SEB "kontovv" account statement export.
/// Semicolon-delimited, dd.MM.yyyy dates, comma decimal separator, and a
/// separate D/C column that carries the sign.
/// </summary>
public sealed class SebCsvParser : IStatementParser
{
    /// <summary>SEB writes "1 234,56": comma decimal, space thousands. Spelled out
    /// rather than taken from a culture, so the tool does not depend on the
    /// machine's installed locales.</summary>
    private static readonly NumberFormatInfo SebNumbers = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = " ",
    };

    public string Bank => "SEB";
    public string Statement => "Account statement";
    public string FileToExport => "Account statement from the internet bank";
    public string Covers => "One or more accounts in one file";

    public bool CanParse(string path)
    {
        using var reader = new StreamReader(path);
        var header = reader.ReadLine() ?? "";
        return header.Contains("Document No.", StringComparison.OrdinalIgnoreCase)
            && header.Contains("Archive ID", StringComparison.OrdinalIgnoreCase);
    }

    public StatementParseResult Read(string path)
    {
        var records = DelimitedReader.ReadRecords(path, ';');
        var transactions = new List<Transaction>();
        var problems = new List<RowProblem>();
        if (records.Count == 0)
            return new StatementParseResult(transactions, problems, []);

        // Column order is fixed in the SEB export, but resolve by header name so a
        // future column insert doesn't silently shift everything.
        var header = records[0].Fields;
        int Col(string name) => Array.FindIndex(header,
            h => h.Trim().Trim('"').Equals(name, StringComparison.OrdinalIgnoreCase));

        var iAccount = Col("Account");
        var iDate = Col("Date");
        var iName = Col("Beneficiary's name");
        var iDc = Col("(D/C)");
        var iAmount = Col("Amount");
        var iArchive = Col("Archive ID");
        var iDescription = Col("Description");
        var iCurrency = Col("Currency");
        var sourceFile = Path.GetFileName(path);

        foreach (var row in records.Skip(1))
        {
            var rawDate = row.At(iDate);
            var rawAmount = row.At(iAmount);

            // Blank lines, and the opening/closing balance lines some exports carry.
            if (string.IsNullOrWhiteSpace(rawDate) && string.IsNullOrWhiteSpace(row.At(iArchive)))
                continue;

            if (!DateOnly.TryParseExact(rawDate, "dd.MM.yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                problems.Add(RowProblem.BadDate(row.Line, rawDate, row.Raw, "day.month.year"));
                continue;
            }

            if (!decimal.TryParse(rawAmount, NumberStyles.Number, SebNumbers, out var amount))
            {
                problems.Add(new RowProblem(row.Line, "amount", rawAmount, row.Raw, "Expected a number like 1 234,56."));
                continue;
            }

            // "D" = debit (money out), "C" = credit (money in). Anything else leaves the sign unknown.
            var dc = row.At(iDc).ToUpperInvariant();
            if (dc is not ("D" or "C"))
            {
                problems.Add(new RowProblem(row.Line, "debit/credit mark", row.At(iDc), row.Raw, "Expected D or C."));
                continue;
            }
            var signed = dc == "D" ? -Math.Abs(amount) : Math.Abs(amount);

            var description = row.At(iDescription);
            var counterparty = row.At(iName);

            transactions.Add(new Transaction
            {
                Date = date,
                Bank = Bank,
                Account = ShortAccount(row.At(iAccount)),
                Description = string.IsNullOrWhiteSpace(description) ? counterparty : description,
                Counterparty = counterparty,
                Amount = signed,
                Currency = string.IsNullOrWhiteSpace(row.At(iCurrency)) ? "EUR" : row.At(iCurrency),
                Reference = row.At(iArchive),
                SourceFile = sourceFile,
                SourceLine = row.Line,
                RawLine = row.Raw,
            });
        }

        // SEB exports carry no balances, so there is nothing to check the rows against.
        return new StatementParseResult(transactions, problems, []);
    }

    /// <summary>IBANs are noisy in a report; keep the tail so accounts stay distinguishable.</summary>
    private static string ShortAccount(string iban) =>
        string.IsNullOrWhiteSpace(iban) ? "SEB" :
        iban.Length <= 8 ? iban : $"SEB …{iban[^4..]}";
}
