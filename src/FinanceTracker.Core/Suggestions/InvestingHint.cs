using System.Text.RegularExpressions;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

/// <summary>An account that looks like one for investing. Only the user marks it.</summary>
/// <param name="CategoryId">Where money put into it probably counts.</param>
/// <param name="Example">What one of its payments says.</param>
/// <param name="Payments">How many payments say so.</param>
public sealed record InvestingHint(string Number, string Name, string CategoryId, string Example, int Payments)
{
    // What only happens in an account that holds securities, and words that name investing in general, which a payment to such an account has too.
    // In English, Estonian, Finnish, German and Swedish. No bank or its products. "Aktsiaselts" is a kind of company, and in most shops' names. A "security" alone is often what a landlord keeps.
    private static readonly Regex Trade = Words(@"securities|shares|stocks|dividends?|brokerage|stock exchange|euronext|nasdaq|xetra"
        + @"|väärtpaber\p{L}*|aktsia(?!selts)\p{L}*|dividen\p{L}*|börs\p{L}*|osaku\p{L}*|fondiosak\p{L}*|arvopaper\p{L}*|osak(?:e|kee)\p{L}*|osink\p{L}*|pörssi\p{L}*"
        + @"|wertpapier\p{L}*|aktien?|värdepapper\p{L}*|aktier|utdelning\p{L}*");
    private static readonly Regex General = Words(@"\p{L}*invest\p{L}*|sijoit\p{L}*|growth account|kasvukonto\p{L}*");

    // Money that came back from such an account says that the other one is for investing, not the one it came to.
    private static readonly Regex Back = Words(@"from (?:\p{L}+ ){0,2}(?:invest\p{L}*|growth|securities|brokerage|shares?|stocks?) account"
        + @"|(?:investeerimis|kasvu|väärtpaberi)kontolt|(?:sijoitus|arvopaperi|osake)tililtä"
        + @"|vo[nm] (?:\p{L}+ ){0,2}(?:invest|wertpapier|aktien)\p{L}*konto|från (?:\p{L}+ ){0,2}(?:invest|värdepapper|aktie)\p{L}*konto(?:t)?");
    // A payment that names such an account buys nothing where it is.
    private static readonly Regex Account = Words(@"(?:securities|brokerage|shares?|stocks?) account|(?:väärtpaberi|aktsia|wertpapier|aktien|värdepapper|aktie)\p{L}*konto\p{L}*|(?:arvopaperi|osake)\p{L}*til\p{L}*");
    private static readonly Regex ForChild = Words(@"child\p{L}*|kids?|laps\p{L}*|lapse\p{L}*|(?<!in[ -])kind|kinder\p{L}*|barn\p{L}*"), ForPension = Words(@"\p{L}*pension\p{L}*|eläke\p{L}*|rente\p{L}*");

    // Below this a few payments could be about anything.
    private const int Fewest = 3;

    /// <summary>
    /// Those that a set of payments is about and that aren't marked. An account with a statement goes by its own payments: most have to speak of investing, and either
    /// securities are bought there or the money that comes in is for investing. So an everyday account that only sends money to one isn't among them.
    /// Another account of the user's goes by what the payments to it say, all of them.
    /// </summary>
    /// <param name="shared">Numbers that several accounts have, which can't be marked.</param>
    /// <param name="isSettled">Whether the user marked an account, or said that it isn't for investing.</param>
    public static IReadOnlyList<InvestingHint> Find(IReadOnlyList<LedgerRow> rows, IReadOnlySet<string> among, CategoryTree tree, IReadOnlySet<string> shared, IReadOnlyList<string> ownNames, Func<string, bool> isSettled)
    {
        var names = ownNames.Select(n => new OwnName(n)).Where(n => n.IsUsable).ToList();
        var own = rows.Where(r => r.AccountNumber != "").ToLookup(r => r.AccountNumber);
        // One that a move of money names is probably the user's own. Then all payments to it count, however they are filed.
        // What is bought and paid in a marked account goes to others, and only what goes to the user's own name goes on to another account of theirs.
        var others = rows.Where(r => r.Tx.CounterpartyIban != "").GroupBy(r => r.Tx.CounterpartyIban)
            .Where(g => g.Any(r => (r.IsTransfer && (!r.IsInsideInvesting || names.Any(n => n.IsOtherSide(r.Tx)))) || r.SectionId == CategoryTree.Investments)).SelectMany(g => g).ToLookup(r => r.Tx.CounterpartyIban);
        var touched = rows.Where(r => among.Contains(r.Id)).SelectMany(r => new[] { r.AccountNumber, r.Tx.CounterpartyIban }).Where(n => n != "").Distinct();
        var found = new List<InvestingHint>();
        foreach (var number in touched.Where(n => !shared.Contains(n) && !isSettled(n)).Order(StringComparer.Ordinal))
        {
            var its = own[number].Select(r => r.Tx).ToList();
            var hasStatement = its.Count > 0;
            if (its.Any(t => t.IsCard))
                continue;
            if (!hasStatement)
                its = others[number].Select(r => r.Tx).ToList();
            var said = its.Where(t => (Trade.IsMatch(t.Description) || General.IsMatch(t.Description)) && !(t.Amount > 0 == hasStatement && Back.IsMatch(t.Description))).ToList();
            var looksSo = hasStatement ? its.Count >= Fewest && said.Count * 3 >= its.Count * 2 && said.Any(t => t.Amount > 0 || (Trade.IsMatch(t.Description) && !Account.IsMatch(t.Description)))
                : said.Count == its.Count && said.Any(t => t.Amount < 0);
            if (!looksSo)
                continue;
            // What it is for stands with the money that is put in, if anywhere. The largest, as the others can be fees.
            var putIn = said.Where(t => t.Amount > 0 == hasStatement).ToList();
            var example = (putIn.Count > 0 ? putIn : said).MaxBy(t => Math.Abs(t.Amount))!;
            var texts = said.Select(t => t.Description).ToList();
            if (Category(texts, tree) is { } category)
                found.Add(new InvestingHint(number, hasStatement ? example.Account : "", category, example.Description.Trim(), said.Count));
        }
        return found;
    }

    private static string? Category(List<string> texts, CategoryTree tree)
    {
        string Id(string name) => CategoryTree.SeedId("Investments", "Investments", name);
        var likely = texts.Any(t => ForChild.IsMatch(t)) ? Id("Child savings") : texts.Any(t => ForPension.IsMatch(t)) ? Id("Pension") : CategoryTree.Securities;
        // The user can have deleted any of them, or moved it out of Investments.
        var leaves = tree.LeavesUnder(CategoryTree.Investments).Select(l => l.Id).ToList();
        return new[] { likely, CategoryTree.Securities }.FirstOrDefault(leaves.Contains) ?? leaves.FirstOrDefault();
    }

    private static Regex Words(string words) => new($@"(?<!\p{{L}})(?:{words})(?!\p{{L}})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
