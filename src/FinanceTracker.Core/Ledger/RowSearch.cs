using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceTracker.Categorization;
using FinanceTracker.Storage;

namespace FinanceTracker.Ledger;

/// <summary>What to look for among all transactions. Everything that is set has to fit.</summary>
public sealed record RowSearch
{
    /// <summary>Instead of a category: rows without one. Instead of an event: rows in none, or in any.</summary>
    public const string None = "-", Any = "*";

    /// <summary>Words, each of which is somewhere in the row. A number also finds the amount.</summary>
    public string Text { get; init; } = "";

    /// <summary>Without a sign: 10 finds what was paid and what came in.</summary>
    public decimal? AmountFrom { get; init; }
    public decimal? AmountTo { get; init; }

    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }

    public string? Account { get; init; }

    /// <summary>A category with its subcategories, one subcategory, or <see cref="None"/>.</summary>
    public string? CategoryId { get; init; }

    /// <summary>Shared, Private, or <see cref="None"/> for spending that is neither yet.</summary>
    public string? Tag { get; init; }

    /// <summary>An event, <see cref="Any"/> or <see cref="None"/>.</summary>
    public string? EventId { get; init; }

    /// <summary>Something a newer version of the app can look for and this one can't. Without it too much would be found.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    [JsonIgnore]
    public bool NeedsNewerApp => Unknown is { Count: > 0 };

    [JsonIgnore]
    public bool IsEmpty => this with { Text = Text.Trim() } == new RowSearch();

    /// <summary>The rows that fit, newest first.</summary>
    /// <param name="among">Other rows than those of the statements, such as with what the partner paid.</param>
    /// <param name="leaveOutTransfers">Nothing between the user's own accounts, nor paying back, and of a split payment only the other lines.</param>
    public SearchResult Find(Workspace workspace, IEnumerable<LedgerRow>? among = null, bool leaveOutTransfers = false)
    {
        if (NeedsNewerApp)
            return new SearchResult([]);
        var words = Words(Text);
        var leaves = CategoryId is null or None ? null : workspace.Tree.LeavesUnder(CategoryId).Select(l => l.Id).ToHashSet();
        var anEvent = EventId is null or None or Any ? EventId : workspace.Events.Resolve(EventId) ?? EventId;
        var isOfParts = CategoryId is not null || Tag is not null || EventId is not null || leaveOutTransfers;

        bool IsPart(LedgerPart part) =>
            !(leaveOutTransfers && part.SectionId == CategoryTree.Transfers)
            && (CategoryId is null || (leaves is null ? part.CategoryId is null : part.CategoryId is { } id && leaves.Contains(id)))
            && (Tag is null || (Tag == None ? part.Tag is null && (part.SectionId == CategoryTree.Spending || (part.SectionId is null && part.Amount < 0)) : part.Tag == Tag))
            && (anEvent is null || (anEvent == Any ? part.EventId is not null : anEvent == None ? part.EventId is null && part.SectionId != CategoryTree.Transfers : part.EventId == anEvent));
        bool IsAmount(decimal amount) => (AmountFrom is not { } from || Math.Abs(amount) >= from) && (AmountTo is not { } to || Math.Abs(amount) <= to);

        var hits = new List<SearchHit>();
        foreach (var row in among ?? workspace.Rows)
        {
            if ((From is { } first && row.Tx.Date < first) || (To is { } last && row.Tx.Date > last) || (Account is not null && row.Tx.Account != Account))
                continue;
            // All that is said of a category, a tag and an event has to be true of the same line of a split payment.
            var parts = isOfParts ? row.Parts.Where(IsPart).ToList() : [];
            if (isOfParts && parts.Count == 0)
                continue;
            // Among rows that count in the totals, an amount in another currency is what it was converted into.
            var amount = isOfParts && (row.IsSplit || row.Converted is not null) ? parts.Sum(p => p.Whole) : row.Tx.Amount;
            if (!IsAmount(row.Tx.Amount) && !(row.IsSplit && (isOfParts ? parts : row.Parts).Any(p => IsAmount(p.Whole))))
                continue;
            if (words.Length > 0 && !HasWords(workspace, row, words))
                continue;
            hits.Add(new SearchHit(row, amount));
        }
        return new SearchResult(hits.OrderByDescending(h => h.Row.Tx.Date).ToList());
    }

    /// <summary>What was typed, taken apart and made alike for <see cref="HasWords"/>.</summary>
    public static string[] Words(string text) => Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether each of the words is in what is known of a row, or is its amount.</summary>
    public static bool HasWords(Workspace workspace, LedgerRow row, string[] words)
    {
        var text = Texts.GetValue(row, r => TextOf(workspace, r));
        return words.All(w => text.Contains(w, StringComparison.Ordinal) || IsAmount(w, row.Tx.Amount) || (row.IsSplit && row.Parts.Any(p => IsAmount(w, p.Whole))));
    }

    // A row is made anew whenever anything changes, also the name of a category, so what was worked out for it stays true.
    private static readonly ConditionalWeakTable<LedgerRow, string> Texts = [];

    private static string TextOf(Workspace workspace, LedgerRow row)
    {
        var (tree, tx) = (workspace.Tree, row.Tx);
        var categories = row.IsPayingBack ? ["Paying back"] : row.Parts.Select(p => p.CategoryId).Distinct().Select(id => tree.Leaf(id) is { } leaf ? tree.Path(leaf.Id) : Categorizer.UncategorizedCategory);
        return Fold(string.Join("\n", [tx.Description, tx.Counterparty, tx.Bank, tx.Account, tx.Reference, row.PairId ?? "", .. categories, .. row.EventIds.Select(id => workspace.Events.Find(id)?.Name ?? ""),
            workspace.NoteOf(row.Id) ?? "", .. workspace.FilesOf(row.Id).Select(f => f.Name)]));
    }

    // "45" finds 45.00 to 45.99, "45.2" finds 45.20 to 45.29 and "45,20" only that.
    private static bool IsAmount(string word, decimal amount)
    {
        word = word.TrimStart('-', '+', '−').Replace(',', '.');
        if (word == "" || !char.IsAsciiDigit(word[0]) || word.Any(c => !char.IsAsciiDigit(c) && c != '.'))
            return false;
        return Math.Abs(amount).ToString("0.00##", CultureInfo.InvariantCulture).StartsWith(word.Contains('.') ? word : word + ".", StringComparison.Ordinal);
    }

    // By a list and not by string.Normalize, which leaves letters as they are where the app runs without Windows' languages.
    private static readonly Dictionary<char, char> Plain = new (char Letter, string Marked)[]
    {
        ('a', "àáâãäåāăą"), ('c', "çćĉċč"), ('d', "ďđ"), ('e', "èéêëēĕėęě"), ('g', "ĝğġģ"), ('h', "ĥħ"), ('i', "ìíîïĩīĭįı"), ('j', "ĵ"), ('k', "ķ"), ('l', "ĺļľł"), ('n', "ñńņň"),
        ('o', "òóôõöøōŏő"), ('r', "ŕŗř"), ('s', "śŝşšș"), ('t', "ţťŧț"), ('u', "ùúûüũūŭůűų"), ('w', "ŵ"), ('y', "ýÿŷ"), ('z', "źżž"),
    }.SelectMany(l => l.Marked.Select(m => (m, l.Letter))).ToDictionary(p => p.m, p => p.Letter);

    /// <summary>In small letters and without marks on them, as nobody types "Rõõmu Kohvik" the way the bank writes it.</summary>
    internal static string Fold(string text)
    {
        text = text.ToLowerInvariant();
        // A mark can also be a character of its own behind the letter.
        return System.Text.Ascii.IsValid(text) ? text
            : string.Concat(text.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).Select(c => Plain.GetValueOrDefault(c, c)));
    }
}

/// <param name="Amount">What of the row fits: all of it, or the lines of a split one that do.</param>
public sealed record SearchHit(LedgerRow Row, decimal Amount)
{
    public string Currency => Row.Currency;
}

/// <param name="Hits">Newest first.</param>
public sealed record SearchResult(IReadOnlyList<SearchHit> Hits)
{
    /// <summary>What went out and came in, for each currency, the one with most rows first.</summary>
    public IReadOnlyList<(string Currency, decimal Out, decimal In)> Totals { get; } = Hits.GroupBy(h => h.Currency).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => (g.Key, g.Where(h => h.Amount < 0).Sum(h => h.Amount), g.Where(h => h.Amount > 0).Sum(h => h.Amount))).ToList();

    /// <summary>Between the user's own accounts, so neither spent nor earned although the totals have them.</summary>
    public int Transfers { get; } = Hits.Count(h => h.Row.IsTransfer);
}

/// <summary>A search the user gave a name, to run again later.</summary>
public sealed record SavedSearch(string Id, string Name, RowSearch Search);
