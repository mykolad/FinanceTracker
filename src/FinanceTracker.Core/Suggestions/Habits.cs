using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Rules;

namespace FinanceTracker.Suggestions;

/// <summary>Something the user did with a merchant before: a category and tag, or a split.</summary>
public sealed record PastChoice(string? CategoryId, string? Tag, IReadOnlyList<SplitLine> Split, int Times)
{
    public bool IsSplit => Split.Count > 0;

    /// <summary>When the user last chose it, in the store's clock.</summary>
    internal string DecidedAt { get; init; } = "";

    internal string Key => IsSplit
        ? string.Join('|', Split.Select(l => $"{l.CategoryId}/{l.Tag}/{l.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))
        : $"{CategoryId}/{Tag}";
}

/// <summary>What the rules say about a row: the category and tag, the rule that gave the category, and when that was last saved.</summary>
internal sealed record RuleChoice(PastChoice Choice, string RuleId, string ChangedAt)
{
    /// <summary>Made from a choice in Review, rather than written.</summary>
    public bool IsLearned { get; init; }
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
/// most common way when they don't. One choice is enough for the payments after it, until the user makes another one.
/// Only the category is learned: the tag is the one the category or a tag rule gives, so another tag on a row is about that row alone.
/// </summary>
internal sealed class Habits
{
    internal const int ChoicesOffered = 3;

    /// <summary>How often amounts like this one have to have gone the same way, where the merchant goes different ways or against a rule, before the app stops asking.</summary>
    private const int TimesToBeCertain = 3;

    /// <summary>Amounts up to this many times apart count as alike.</summary>
    private const decimal AlikeRatio = 1.5m;

    /// <param name="CorrectedRule">The rule whose category the user replaced, or null.</param>
    private sealed record Observation(DateOnly Date, DateTime? At, decimal Amount, PastChoice Choice, bool IsDecision, string? CorrectedRule, bool IsSpending);

    private readonly Dictionary<(string, bool, string), List<Observation>> _byMerchant = [];

    /// <summary>Every row of a merchant, looked at or not: what corrections are a share of.</summary>
    private readonly Dictionary<(string, bool, string), List<DateOnly>> _dates;
    private readonly HashSet<((string, bool, string), decimal)> _repeatedInMonth;
    private readonly Func<Transaction, string?, string?> _tag;
    /// <summary>Those that go by the description as well. One statement can say that it is a person where another doesn't.</summary>
    private readonly HashSet<string> _byText;

    /// <param name="rows">The rows as the user and the rules have them.</param>
    /// <param name="ruleChoice">What the rules alone say about a row, or null when none covers it.</param>
    /// <param name="tag">The tag a transaction has in a category while the user says nothing of it.</param>
    public Habits(IEnumerable<LedgerRow> rows, Func<LedgerRow, RuleChoice?> ruleChoice, Func<Transaction, string?, string?> tag, IEnumerable<string> ownNames, Sharing sharing)
    {
        var names = ownNames.Select(n => new OwnName(n)).ToList();
        var all = rows.Where(r => !r.IsPayingBack && !r.IsByInvestingAccount && Merchant.IsNamed(r.Tx)).ToList();
        _byText = all.Where(r => GoesByText(r.Tx, names, sharing)).Select(r => Merchant.Key(r.Tx)).ToHashSet();
        _dates = all.GroupBy(r => Key(r.Tx)).ToDictionary(g => g.Key, g => g.Select(r => r.Tx.Date).Order().ToList());
        _repeatedInMonth = all.GroupBy(r => (Key(r.Tx), Math.Abs(r.Tx.Amount), r.Month)).Where(g => g.Count() > 1).Select(g => (g.Key.Item1, g.Key.Item2)).ToHashSet();
        _tag = tag;
        // A month in which the user decided nothing may never have been looked at, so what the rules
        // did there isn't evidence that it was right.
        var reviewed = all.Where(r => IsDecided(r) && !r.IsKept).Select(r => r.Month).ToHashSet();
        foreach (var row in all)
        {
            // The user only gave it a tag, so its category is no evidence that it was right.
            if (row.IsKept)
                continue;
            var isDecided = IsDecided(row);
            if (!isDecided && !(row.Source is RowSource.Rule or RowSource.Learned && reviewed.Contains(row.Month)))
                continue;
            // A split is remembered as it was made, and offered next to what a later tag rule makes of it.
            // The kind of shared was about that one payment. Another goes by its own event and category.
            var choice = row.IsSplit ? new PastChoice(null, null, row.Split.Select(l => l with { Kind = null }).ToList(), 1) { DecidedAt = row.DecidedAt }
                : new PastChoice(row.CategoryId, null, [], 1) { DecidedAt = row.DecidedAt };
            var rule = isDecided ? ruleChoice(row) : null;
            // The category rule came later, so it is the user's newer word on the category.
            if (rule is not null && IsOverruled(choice, rule))
                continue;
            var key = Key(row.Tx);
            if (!_byMerchant.TryGetValue(key, out var list))
                _byMerchant[key] = list = [];
            list.Add(new Observation(row.Tx.Date, row.Tx.BookedAt, Math.Abs(row.Tx.Amount), choice, isDecided,
                rule is not null && !choice.IsSplit && rule.Choice.CategoryId != choice.CategoryId ? rule.RuleId : null, !row.IsSplit && row.SectionId == CategoryTree.Spending));
        }
    }

    /// <summary>
    /// A choice with the tag a later tag rule gives it. Category and tag are decided by different rules, so
    /// a newer one of either kind overrules only its own half of what the user once chose.
    /// </summary>
    internal static PastChoice Retagged(PastChoice choice, Transaction tx, Func<Transaction, string?, AppRule?> tagRule)
    {
        return choice.IsSplit ? choice with { Split = choice.Split.Select(l => l with { Tag = TagNow(l.CategoryId, l.Tag) }).ToList() }
            : choice with { Tag = TagNow(choice.CategoryId, choice.Tag) };

        string? TagNow(string? categoryId, string? tag) =>
            tagRule(tx, categoryId) is { } rule && string.CompareOrdinal(rule.ChangedAt, choice.DecidedAt) > 0 ? rule.Tag : tag;
    }

    private static bool IsOverruled(PastChoice choice, RuleChoice rule) =>
        choice.CategoryId != rule.Choice.CategoryId && string.CompareOrdinal(rule.ChangedAt, choice.DecidedAt) > 0;

    /// <summary>The user said what this row is, rather than leaving it to the rules.</summary>
    public static bool IsDecided(LedgerRow row) =>
        !row.IsPayingBack && !row.IsByInvestingAccount && (row.IsSplit || row.IsUserCategory || (row.CategoryId is not null && (row.IsReviewed || (row.IsUserTag && row.Source != RowSource.Suggested))));

    private (string, bool, string) Key(Transaction tx) => (_byText.Contains(Merchant.Key(tx)) ? $"{Merchant.Key(tx)}\n{Merchant.Memo(tx).ToUpperInvariant()}" : Merchant.Key(tx), tx.Amount < 0, tx.Currency);

    /// <summary>
    /// Whether what the user says of a payment is about those with the same description only: to a person, the partner by whatever name, or to the user's own name, which is on
    /// savings, pocket money and plain transfers alike.
    /// </summary>
    internal static bool GoesByText(Transaction tx, IEnumerable<OwnName> ownNames, Sharing sharing) => Merchant.IsPerson(tx) || sharing.IsLikelyPartner(tx) || ownNames.Any(n => n.IsUsable && n.IsOtherSide(tx));

    // The tag comes from the category, and no words, or those that a bank writes for any payment, don't say that this one is for the same thing.
    private Habit Finished(Habit habit, Transaction tx) => habit with
    {
        Choices = habit.Choices.Select(c => c.IsSplit ? c : c with { Tag = _tag(tx, c.CategoryId) }).ToList(),
        IsCertain = habit.IsCertain && !(_byText.Contains(Merchant.Key(tx)) && Merchant.Memo(tx) == ""),
    };

    /// <param name="rule">What the rules say about the row, or null.</param>
    /// <param name="splitByItself">Whether a repeated split may be applied, rather than only offered.</param>
    public Habit? For(Transaction tx, RuleChoice? rule, bool splitByItself)
    {
        if (!Merchant.IsNamed(tx))
            return null;
        var key = Key(tx);
        var habit = _byMerchant.TryGetValue(key, out var seen) ? From(key, seen) : null;
        // Money back from a shop goes where its payments go, as with a rule. A person sends money for all kinds of reasons.
        if (habit is null && tx.Amount > 0 && rule is null && !_byText.Contains(Merchant.Key(tx)) && _byMerchant.TryGetValue(key with { Item2 = true }, out var paid)
            && paid.Where(o => o.IsSpending).ToList() is { Count: > 0 } spent)
            habit = From(key with { Item2 = true }, spent);
        return habit is null ? null : Finished(habit, tx);

        Habit? From((string, bool, string) of, List<Observation> its) => SameEveryMonth(tx, rule, its, of) ?? Learned(tx, rule, splitByItself, its);
    }

    /// <summary>What a row was filed as before the choices behind it changed.</summary>
    public Habit AsFiled(Transaction tx, FiledAs filed, Habit? now)
    {
        var choice = filed.Split is { } lines ? new PastChoice(null, null, lines, 1) { DecidedAt = filed.At } : new PastChoice(filed.CategoryId, _tag(tx, filed.CategoryId), [], 1) { DecidedAt = filed.At };
        return new Habit([choice, .. (now?.Choices ?? []).Where(c => c.Key != choice.Key).Take(ChoicesOffered - 1)], true, "It was filed like this before you chose something else for the merchant.");
    }

    // One insurer for the car and the home, each at its own price: where a merchant goes different ways, the very same amount goes the way it
    // went in an earlier month. Only for an amount that comes once a month at most, as coffee at one price doesn't.
    private Habit? SameEveryMonth(Transaction tx, RuleChoice? rule, List<Observation> seen, (string, bool, string) key)
    {
        // A rule somebody wrote stands against one exception. One made from a single payment only knew that one.
        if (rule is { IsLearned: false })
            return null;
        var amount = Math.Abs(tx.Amount);
        // Only what came before, as anywhere a row is filed without asking.
        var decided = seen.Where(o => o.IsDecision && IsBefore(o, tx) && (rule is null || !IsOverruled(o.Choice, rule))).ToList();
        var same = decided.Where(o => o.Amount == amount && o.Date < new DateOnly(tx.Date.Year, tx.Date.Month, 1)).ToList();
        if (same.Count == 0 || same[0].Choice.IsSplit || decided.Any(o => o.Amount == amount && o.Choice.Key != same[0].Choice.Key) || _repeatedInMonth.Contains((key, amount)))
            return null;
        var best = same[0].Choice;
        // Where the merchant has only gone one way so far, that is for the rest of what is learned to say.
        if (seen.Where(o => o.IsDecision && IsBefore(o, tx)).All(o => o.Choice.CategoryId == best.CategoryId) && (rule is null || rule.Choice.CategoryId == best.CategoryId))
            return null;
        return new Habit(Ranked(decided, best), true, $"You chose this {Times(same.Count)} for exactly {amount:0.00} {tx.Currency}.");
    }

    private Habit? Learned(Transaction tx, RuleChoice? rule, bool splitByItself, List<Observation> all)
    {
        var byRule = rule?.Choice;
        // This row's rule may be another one than those the past rows had, and newer than what was decided there.
        if (rule is not null)
            all = all.Where(o => !o.IsDecision || !IsOverruled(o.Choice, rule)).ToList();
        var amount = Math.Abs(tx.Amount);
        // Only what came before may file a row without asking. Otherwise a choice made today could
        // quietly refile last spring.
        var earlier = all.Where(o => IsBefore(o, tx) && (o.IsDecision || YearMonth.Of(o.Date) != YearMonth.Of(tx.Date))).ToList();

        if (SplitLikeBefore(all, earlier, amount, splitByItself) is { } split)
            return split;

        var whole = all.Where(o => !o.Choice.IsSplit && (o.IsDecision || YearMonth.Of(o.Date) != YearMonth.Of(tx.Date))).ToList();
        var before = earlier.Where(o => !o.Choice.IsSplit).ToList();
        if (byRule is null && !whole.Any(o => o.IsDecision))
            return WithSplitOffered(null, all, amount, byRule);

        // What came later may raise the question, but not settle it.
        var mayFile = byRule is null ? before.Any(o => o.IsDecision) : GoesAgainst(before, IsCorrection, tx, tx.Date);
        if (byRule is not null && !mayFile && !GoesAgainst(whole, IsCorrection, tx, DateOnly.MaxValue))
            return WithSplitOffered(null, all, amount, byRule);
        // Corrections of some other rule, for other amounts say, are no argument against this one.
        bool IsCorrection(Observation o) => o.CorrectedRule is { } id && id == rule!.RuleId;

        var habit = (mayFile && before.Count > 0 ? Predict(before, amount, tx.Currency) : null) is { IsCertain: true } certain
            ? certain : Predict(whole, amount, tx.Currency) with { IsCertain = false };
        // Going against a rule takes amounts like this one: three coffees say nothing about 60 euros.
        if (byRule is not null && habit.Best.Key != byRule.Key)
        {
            bool IsLikeThis(Observation o) => o.IsDecision && o.Choice.Key == habit.Best.Key && Ratio(o.Amount, amount) <= AlikeRatio;
            if (!whole.Any(IsLikeThis))
                return WithSplitOffered(null, all, amount, byRule);
            if (before.Count(IsLikeThis) < TimesToBeCertain)
                habit = habit with { IsCertain = false };
        }
        return WithSplitOffered(habit, all, amount, byRule);
    }

    // Of the same day only what is known to have been before it.
    private static bool IsBefore(Observation o, Transaction tx) => IsBefore(o.Date, o.At, tx);

    internal static bool IsBefore(Transaction earlier, Transaction tx) => IsBefore(earlier.Date, earlier.BookedAt, tx);

    private static bool IsBefore(DateOnly date, DateTime? at, Transaction tx) => date < tx.Date || (date == tx.Date && at < tx.BookedAt);

    // A rule stands until the user has gone against it more than now and then.
    private bool GoesAgainst(List<Observation> seen, Func<Observation, bool> isCorrection, Transaction tx, DateOnly until)
    {
        var dates = _dates[Key(tx)];
        var corrections = seen.Count(isCorrection);
        return corrections >= 2 && corrections * 5 >= (until == DateOnly.MaxValue ? dates.Count : dates.Count(d => d <= until));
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
            return new Habit(Ranked(seen, seen[0].Choice), seen.Any(o => o.IsDecision),
                $"You chose this for the same merchant {Times(seen.Count)}.");
        }

        var common = seen.GroupBy(o => o.Choice.Key).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(o => o.Date)).First();
        // Do amounts tell the choices apart? Guess each past row from the others and see how often
        // that's right, against always giving the most common answer.
        var right = CountPredictable(seen);
        if (right <= common.Count())
            return new Habit(Ranked(seen, common.First().Choice), false, $"Your most common choice for this merchant, {common.Count()} of {seen.Count} times.");

        var nearest = Nearest(seen, amount, TimesToBeCertain);
        var best = nearest[0].Choice;
        var alike = seen.Where(o => o.Choice.Key == best.Key).ToList();
        var isCertain = nearest.Count == TimesToBeCertain && right * 10 >= seen.Count * 9
            && nearest.All(o => o.Choice.Key == best.Key && Ratio(o.Amount, amount) <= AlikeRatio)
            // A new price of one thing can be close to that of another, so then it takes an amount that was there before.
            && (nearest[0].Amount == amount || seen.All(o => o.Choice.CategoryId == best.CategoryId || Ratio(o.Amount, amount) > AlikeRatio))
            // Nor may another choice be just as close as the last of them.
            && seen.All(o => o.Choice.Key == best.Key || Ratio(o.Amount, amount) > Ratio(nearest[^1].Amount, amount));
        var (from, to) = (alike.Min(o => o.Amount), alike.Max(o => o.Amount));
        return new Habit(Ranked(seen, best), isCertain,
            $"You chose this {Times(alike.Count)} for amounts {(from == to ? $"of {from:0.00}" : $"from {from:0.00} to {to:0.00}")} {currency}.");
    }

    // How many past rows the closest other amount would have got right. In order of amount the closest is
    // always a neighbour, which keeps this quick for a merchant with years of rows. The same amount filed
    // different ways counts for a choice only when most of the others there agree with it.
    private static int CountPredictable(List<Observation> seen)
    {
        var groups = seen.GroupBy(o => o.Amount).OrderBy(g => g.Key)
            .Select(g => (Amount: g.Key, Counts: g.GroupBy(o => o.Choice.Key).ToDictionary(c => c.Key, c => c.Count()))).ToList();
        bool AllAre(int at, string choice) => groups[at].Counts.Count == 1 && groups[at].Counts.ContainsKey(choice);

        var right = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            var (amount, counts) = groups[i];
            if (counts.Values.Sum() > 1)
            {
                right += counts.Where(c => counts.All(o => o.Key == c.Key || o.Value < c.Value - 1)).Sum(c => c.Value > 1 ? c.Value : 0);
                continue;
            }
            var choice = counts.Keys.First();
            var below = i > 0 ? Ratio(groups[i - 1].Amount, amount) : decimal.MaxValue;
            var above = i < groups.Count - 1 ? Ratio(groups[i + 1].Amount, amount) : decimal.MaxValue;
            if ((i == 0 || below > above || AllAre(i - 1, choice)) && (i == groups.Count - 1 || above > below || AllAre(i + 1, choice)))
                right++;
        }
        return right;
    }

    private static List<Observation> Nearest(IEnumerable<Observation> seen, decimal amount, int count) =>
        seen.OrderBy(o => Ratio(o.Amount, amount)).ThenByDescending(o => o.Date).Take(count).ToList();

    private static decimal Ratio(decimal a, decimal b) => a == b ? 1 : Math.Min(a, b) == 0 ? decimal.MaxValue : Math.Max(a, b) / Math.Min(a, b);

    private static List<PastChoice> Ranked(List<Observation> seen, PastChoice best) =>
        seen.GroupBy(o => o.Choice.Key).OrderByDescending(g => g.Key == best.Key).ThenByDescending(g => g.Count()).ThenByDescending(g => g.Max(o => o.Date))
            .Take(ChoicesOffered).Select(g => g.MaxBy(o => o.Choice.DecidedAt, StringComparer.Ordinal)!.Choice with { Times = g.Count() }).ToList();

    private static string Times(int count) => count switch { 1 => "once", 2 => "twice", _ => $"{count} times" };
}
