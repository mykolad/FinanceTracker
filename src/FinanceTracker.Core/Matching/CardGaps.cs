using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;

namespace FinanceTracker.Matching;

/// <summary>
/// Months of credit cards with a payment that is known to be missing, because the app couldn't read it. Nothing says that it is
/// there now: that is worked out from the bank's reference, whichever file it comes in with. Another file without it changes nothing.
/// </summary>
public sealed class CardGaps
{
    private readonly HashSet<YearMonth> _months = [];

    public CardGaps(IReadOnlyCollection<Transaction> transactions)
    {
        var cards = transactions.Where(t => t.IsCard).ToList();
        // Also under an account: a debit card's row makes way for the one there, which has the same reference.
        var references = transactions.Where(t => t.Bank == SebCsvParser.Name).Select(t => t.Reference).Where(r => r != "").ToHashSet();
        foreach (var card in cards.Where(t => t.Unread != ""))
            foreach (var line in card.Unread.Split('\n'))
            {
                var cut = line.IndexOf('|');
                if (cut < 0 || references.Contains(line[(cut + 1)..]))
                    continue;
                // Without a date it can be of any month the statement had.
                _months.Add(cut == 0 ? YearMonth.Of(card.Date) : YearMonth.Parse(line[..cut]));
            }
    }

    /// <summary>How a payment that couldn't be read is written down.</summary>
    /// <param name="reference">Empty when it has none that tells it from others. Then it stays missing.</param>
    public static string Line(YearMonth? month, string reference) => $"{month}|{reference}";

    /// <summary>The same lines for a place where the rows aren't at hand to tell which months the statement had.</summary>
    /// <param name="alone">Those of a statement without a single row that could be read. One without a date is of no month then.</param>
    public static List<string> WithMonths(IReadOnlyCollection<Transaction> file, string alone)
    {
        var cards = file.Where(t => t.IsCard).ToList();
        return alone.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l[0] != '|').Concat(cards.SelectMany(t => t.Unread.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[0] == '|' ? YearMonth.Of(t.Date) + l : l))).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    public bool Contains(YearMonth month) => _months.Contains(month);
}
