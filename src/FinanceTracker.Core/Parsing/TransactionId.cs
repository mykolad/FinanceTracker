using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FinanceTracker.Models;

namespace FinanceTracker.Parsing;

/// <summary>
/// A stable id per bank row, so the same row in two overlapping exports, or imported on two PCs,
/// is recognised as one.
/// </summary>
public static class TransactionId
{
    /// <summary>
    /// The ids of one file's rows, in order. Two rows that are identical in every field the id is
    /// made of (two equal coffees on one day) are told apart by their count within the file, so
    /// both survive and a second export of the same days still matches them. They are counted from the
    /// oldest, so that a newer one at the top of a file that runs newest first gets the next number.
    /// </summary>
    public static List<string> ForFile(IReadOnlyList<Transaction> rows)
    {
        var seen = new Dictionary<string, int>();
        var ids = new string[rows.Count];
        var isNewestFirst = rows.Count > 0 && rows[0].Date > rows[^1].Date;
        for (var n = 0; n < rows.Count; n++)
        {
            var at = isNewestFirst ? rows.Count - 1 - n : n;
            var row = rows[at];
            var key = string.Join('|', row.Bank, row.Account, row.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                row.Amount.ToString("0.00####", CultureInfo.InvariantCulture), row.Currency, row.Reference,
                row.Reference != "" ? "" : row.Counterparty == row.Description ? row.Description : $"{row.Description}|{row.Counterparty}");
            // An id of its own, so neither statement's version of a row ever replaces the other.
            // The moment and the balance tell equal payments of one day apart even when they come in separate files.
            if (row.IsBrief)
                key += string.Create(CultureInfo.InvariantCulture, $"|brief {row.BookedAt:s} {row.BalanceAfter:0.00####}");
            var count = seen[key] = seen.GetValueOrDefault(key) + 1;
            ids[at] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}|{count}")))[..24].ToLowerInvariant();
        }
        return [.. ids];
    }
}
