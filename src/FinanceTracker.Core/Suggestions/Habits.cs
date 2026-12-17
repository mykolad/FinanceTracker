using FinanceTracker.Ledger;
using FinanceTracker.Models;

namespace FinanceTracker.Suggestions;

/// <summary>Something the user did with a merchant before: a category and tag, or a split.</summary>
public sealed record PastChoice(string? CategoryId, string? Tag, IReadOnlyList<SplitLine> Split, int Times)
{
    public bool IsSplit => Split.Count > 0;

    internal string Key => IsSplit
        ? string.Join('|', Split.Select(l => $"{l.CategoryId}/{l.Tag}/{l.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))
        : $"{CategoryId}/{Tag}";
}

/// <summary>What the user's past choices say about a row.</summary>
/// <param name="Choices">Up to three to offer, the likeliest first.</param>
/// <param name="IsCertain">Consistent enough to file the row without asking.</param>
internal sealed record Habit(IReadOnlyList<PastChoice> Choices, bool IsCertain, string Reason)
{
    public PastChoice Best => Choices[0];

    /// <summary>Shown to choose from, without filing the row that way.</summary>
    public bool IsOnlyOffered { get; init; }
}

/// <summary>
/// Learns from what the user did with each merchant, including merchants that mean different things:
/// a petrol station is fuel at 60 euros and coffee at 4. No thresholds are typed in; a row goes the way
/// of the past rows closest to it in amount, when amounts tell the choices apart at all, and the
/// most common way when they don't.
/// </summary>
internal sealed class Habits
{
    private const int ChoicesOffered = 3;

    /// <summary>How often a merchant has to have gone the same way before the app stops asking.</summary>
    private const int TimesToBeCertain = 3;

    /// <summary>Amounts up to this many times apart count as alike.</summary>
    private const decimal AlikeRatio = 1.5m;

    /// <param name="IsCorrection">The user decided otherwise than the rules.</param>
    private sealed record Observation(DateOnly Date, decimal Amount, PastChoice Choice, bool IsDecision, bool IsCorrection);

    private readonly Dictionary<(string, bool, string), List<Observation>> _byMerchant = [];

    /// <param name="rows">The rows as the user and the rules have them.</param>
    /// <param name="ruleChoice">What the rules alone say about a row and when they were saved, or null when none covers it.</param>
    public Habits(IEnumerable<LedgerRow> rows, Func<LedgerRow, (PastChoice Choice, string ChangedAt)?> ruleChoice)
    {
        var all = rows.Where(r => HasMerchant(r.Tx)).ToList();
        // A month in which the user decided nothing may never have been looked at, so what the rules
        // did there isn't evidence that it was right.
        var reviewed = all.Where(IsDecided).Select(r => r.Month).ToHashSet();
        foreach (var row in all)
        {
            var isDecided = IsDecided(row);
            if (!isDecided && !(row.Source is RowSource.Rule or RowSource.Learned && reviewed.Contains(row.Month)))
                continue;
            var choice = new PastChoice(row.IsSplit ? null : row.CategoryId, row.IsSplit ? null : row.Tag, row.Split, 1);
            var rule = isDecided ? ruleChoice(row) : null;
            var goesAgainst = rule is { } r && r.Choice.Key != choice.Key;
            // The rule came later, so it is the user's newer word on the matter.
            if (goesAgainst && string.CompareOrdinal(rule!.Value.ChangedAt, row.DecidedAt) > 0)
                continue;
            var key = Key(row.Tx);
            if (!_byMerchant.TryGetValue(key, out var list))
                _byMerchant[key] = list = [];
            list.Add(new Observation(row.Tx.Date, Math.Abs(row.Tx.Amount), choice, isDecided, goesAgainst));
        }
    }

    /// <summary>The user said what this row is, rather than leaving it to the rules.</summary>
    public static bool IsDecided(LedgerRow row) =>
        row.IsSplit || row.IsUserCategory || (row.CategoryId is not null && (row.IsReviewed || (row.IsUserTag && row.Source != RowSource.Suggested)));

    private static bool HasMerchant(Transaction tx) => !BankWording.IsGeneric(Merchant.Text(tx));

    private static (string, bool, string) Key(Transaction tx) => (Merchant.Key(tx), tx.Amount < 0, tx.Currency);

    /// <param name="byRule">What the rules say about the row, or null.</param>
    /// <param name="splitByItself">Whether a repeated split may be applied, rather than only offered.</param>
    public Habit? For(Transaction tx, PastChoice? byRule, bool splitByItself)
    {
        if (!HasMerchant(tx) || !_byMerchant.TryGetValue(Key(tx), out var all))
            return null;
        var amount = Math.Abs(tx.Amount);
        // Only what came before may file a row without asking. Otherwise a choice made today could
        // quietly refile last spring.
        var earlier = all.Where(o => o.Date <= tx.Date && (o.IsDecision || YearMonth.Of(o.Date) != YearMonth.Of(tx.Date))).ToList();

        if (SplitLikeBefore(all, earlier, amount, splitByItself) is { } split)
            return split;

        var whole = all.Where(o => !o.Choice.IsSplit && (o.IsDecision || YearMonth.Of(o.Date) != YearMonth.Of(tx.Date))).ToList();
        if (byRule is not null)
        {
            // A rule stands until the user has gone against it more than now and then.
            var corrections = whole.Count(o => o.IsCorrection);
            if (corrections < 2 || corrections * 5 < whole.Count)
                return WithSplitOffered(null, all, amount, byRule);
        }
        else if (!whole.Any(o => o.IsDecision))
        {
            return WithSplitOffered(null, all, amount, byRule);
        }

        var before = earlier.Where(o => !o.Choice.IsSplit).ToList();
        var habit = (before.Count > 0 ? Predict(before, amount, tx.Currency) : null) is { IsCertain: true } certain
            ? certain : Predict(whole, amount, tx.Currency) with { IsCertain = false };
        return WithSplitOffered(habit, all, amount, byRule);
    }

    // The same merchant and the same amount as a transaction the user split: a haircut for two.
    private static Habit? SplitLikeBefore(List<Observation> all, List<Observation> earlier, decimal amount, bool splitByItself)
    {
        var same = all.Where(o => o.Amount == amount && o.IsDecision).OrderByDescending(o => o.Date).ToList();
        if (!splitByItself || same.FirstOrDefault() is not { Choice.IsSplit: true } latest)
            return null;
        var sameEarlier = earlier.Where(o => o.Amount == amount && o.IsDecision).ToList();
        var isCertain = sameEarlier.Count > 1 && sameEarlier.All(o => o.Choice.Key == latest.Choice.Key);
        return new Habit(Ranked(same, latest.Choice), isCertain, $"You split this amount the same way before, {Times(same.Count(o => o.Choice.Key == latest.Choice.Key))}.");
    }

    // With automatic splitting off, or another choice more recent, a split of this amount is still one tap away.
    private static Habit? WithSplitOffered(Habit? habit, List<Observation> all, decimal amount, PastChoice? byRule)
    {
        var splits = all.Where(o => o.Amount == amount && o.Choice.IsSplit).OrderByDescending(o => o.Date).ToList();
        if (splits.Count == 0)
            return habit;
        var split = splits[0].Choice with { Times = splits.Count(o => o.Choice.Key == splits[0].Choice.Key) };
        if (habit is not null)
            return habit with { Choices = [.. habit.Choices.Take(ChoicesOffered - 1), split], IsCertain = false };
        return byRule is null ? new Habit([split], false, "") { IsOnlyOffered = true } : new Habit([byRule, split], false, "You have split this amount before.");
    }

    private static Habit Predict(List<Observation> seen, decimal amount, string currency)
    {
        var distinct = seen.Select(o => o.Choice.Key).Distinct().Count();
        if (distinct == 1)
        {
            return new Habit(Ranked(seen, seen[0].Choice), seen.Count(o => o.IsDecision) >= TimesToBeCertain,
                $"You chose this for the same merchant {Times(seen.Count)}.");
        }

        var common = seen.GroupBy(o => o.Choice.Key).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(o => o.Date)).First();
        // Do amounts tell the choices apart? Guess each past row from the others and see how often
        // that's right, against always giving the most common answer.
        var right = seen.Count(o => Nearest(seen.Where(x => x != o), o.Amount, 1)[0].Choice.Key == o.Choice.Key);
        if (right <= common.Count())
            return new Habit(Ranked(seen, common.First().Choice), false, $"Your most common choice for this merchant, {common.Count()} of {seen.Count} times.");

        var nearest = Nearest(seen, amount, TimesToBeCertain);
        var best = nearest[0].Choice;
        var alike = seen.Where(o => o.Choice.Key == best.Key).ToList();
        var isCertain = nearest.Count == TimesToBeCertain && right * 10 >= seen.Count * 9
            && nearest.All(o => o.Choice.Key == best.Key && Ratio(o.Amount, amount) <= AlikeRatio);
        var (from, to) = (alike.Min(o => o.Amount), alike.Max(o => o.Amount));
        return new Habit(Ranked(seen, best), isCertain,
            $"You chose this {Times(alike.Count)} for amounts {(from == to ? $"of {from:0.00}" : $"from {from:0.00} to {to:0.00}")} {currency}.");
    }

    private static List<Observation> Nearest(IEnumerable<Observation> seen, decimal amount, int count) =>
        seen.OrderBy(o => Ratio(o.Amount, amount)).ThenByDescending(o => o.Date).Take(count).ToList();

    private static decimal Ratio(decimal a, decimal b) => a == b ? 1 : Math.Min(a, b) == 0 ? decimal.MaxValue : Math.Max(a, b) / Math.Min(a, b);

    private static List<PastChoice> Ranked(List<Observation> seen, PastChoice best) =>
        seen.GroupBy(o => o.Choice.Key).OrderByDescending(g => g.Key == best.Key).ThenByDescending(g => g.Count()).ThenByDescending(g => g.Max(o => o.Date))
            .Take(ChoicesOffered).Select(g => g.First().Choice with { Times = g.Count() }).ToList();

    private static string Times(int count) => count switch { 1 => "once", 2 => "twice", _ => $"{count} times" };
}
