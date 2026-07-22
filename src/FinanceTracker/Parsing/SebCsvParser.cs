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

    public bool CanParse(string path)
    {
        using var reader = new StreamReader(path);
        var header = reader.ReadLine() ?? "";
        return header.Contains("Document No.", StringComparison.OrdinalIgnoreCase)
            && header.Contains("Archive ID", StringComparison.OrdinalIgnoreCase);
    }

    public IEnumerable<Transaction> Parse(string path)
    {
        var rows = DelimitedReader.ReadFile(path, ';');
        if (rows.Count == 0)
            yield break;

        // Column order is fixed in the SEB export, but resolve by header name so a
        // future column insert doesn't silently shift everything.
        var header = rows[0];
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

        foreach (var row in rows.Skip(1))
        {
            var rawDate = row.At(iDate);
            var rawAmount = row.At(iAmount);
            if (string.IsNullOrWhiteSpace(rawDate) || string.IsNullOrWhiteSpace(rawAmount))
                continue;

            if (!DateOnly.TryParseExact(rawDate, "dd.MM.yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
                continue;

            if (!decimal.TryParse(rawAmount, NumberStyles.Number, SebNumbers, out var amount))
                continue;

            // "D" = debit (money out), "C" = credit (money in).
            var isDebit = row.At(iDc).Equals("D", StringComparison.OrdinalIgnoreCase);
            var signed = isDebit ? -Math.Abs(amount) : Math.Abs(amount);

            var description = row.At(iDescription);
            var counterparty = row.At(iName);

            yield return new Transaction
            {
                Date = date,
                Bank = Bank,
                Account = ShortAccount(row.At(iAccount)),
                Description = string.IsNullOrWhiteSpace(description) ? counterparty : description,
                Counterparty = counterparty,
                Amount = signed,
                Currency = string.IsNullOrWhiteSpace(row.At(iCurrency)) ? "EUR" : row.At(iCurrency),
                Reference = row.At(iArchive),
            };
        }
    }

    /// <summary>IBANs are noisy in a report; keep the tail so accounts stay distinguishable.</summary>
    private static string ShortAccount(string iban) =>
        string.IsNullOrWhiteSpace(iban) ? "SEB" :
        iban.Length <= 8 ? iban : $"SEB …{iban[^4..]}";
}
