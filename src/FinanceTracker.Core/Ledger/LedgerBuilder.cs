using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Rules;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

public sealed record LedgerInput(
    IReadOnlyList<Transaction> Transactions,
    CategoryTree Tree,
    IReadOnlyList<AppRule> Rules,
    IReadOnlyDictionary<string, Assignment> Assignments,
    bool SplitLikeBefore = true)
{
    public EventBook Events { get; init; } = EventBook.Empty;
    public Sharing Sharing { get; init; } = Sharing.None;

    /// <summary>The user's names as the banks write them.</summary>
    public IReadOnlyList<string> OwnNames { get; init; } = [];

    /// <summary>The accounts the user marked as being for investing, by number.</summary>
    public IReadOnlyDictionary<string, InvestingAccount> Investing { get; init; } = new Dictionary<string, InvestingAccount>();

    /// <summary>What the user left out. It gets no row, but its account is still the user's own.</summary>
    public IReadOnlyList<Transaction> LeftOut { get; init; } = [];
}

/// <summary>
/// Works out every row from the bank's data, the rules and what the user has said. Nothing it
/// decides is stored, which is what keeps the order of precedence safe: the user's own choice,
/// then the rules, then what the user did with the merchant before, then a suggestion. Re-running the rules can't overwrite a choice, and a
/// rule can be tried out by building the ledger with it.
/// </summary>
public static class LedgerBuilder
{
    public static List<LedgerRow> Build(LedgerInput input)
    {
        // A number that turned out to belong to several accounts would take all of them out of the totals.
        var shared = input.Investing.Count == 0 ? [] : AccountSeen.SharedNumbers(input.Transactions.Concat(input.LeftOut));
        if (input.Investing.Keys.Any(shared.Contains))
            input = input with { Investing = input.Investing.Where(a => !shared.Contains(a.Key)).ToDictionary() };
        var matcher = new RuleMatcher();
        var categoryRules = Compile(input.Rules, RuleKind.Category);
        var tagRules = Compile(input.Rules, RuleKind.Tag);
        var own = new OwnAccounts(input.Transactions.Concat(input.LeftOut));
        var repayments = CreditCards.Repayments(input.Transactions);
        var repaid = repayments.Select(r => r.Payment).ToHashSet();
        var rows = input.Transactions
            .Select(tx => Classify(tx, input, matcher, categoryRules, tagRules, own, repaid))
            .ToList();
        // First, as paying back is never a side of a transfer, and what the two pay each other says nothing about how else money from that name is filed.
        var likeBefore = MarkPayingBack(rows, input);
        LedgerRow File(Transaction tx, Filed filed) => Classify(tx, input, matcher, categoryRules, tagRules, own, repaid, filed);
        var (topUps, invested) = FileCards(rows, input, repayments, own, File);
        FileOtherSides(rows, input, own, [.. topUps, .. invested], File);
        ApplyPastChoices(rows, input, tx => Classify(tx, input with { Assignments = NoAssignments }, matcher, categoryRules, tagRules, own, repaid),
            (tx, categoryId) => TagFor(tx, Assignment.None, input.Tree, matcher, tagRules, categoryId, categoryId is null ? null : input.Tree.SectionOf(categoryId)).Rule,
            (tx, categoryId) => TagFor(tx, Assignment.None, input.Tree, matcher, tagRules, categoryId, categoryId is null ? null : input.Tree.SectionOf(categoryId)).Tag);
        var moved = FileMovesForSaving(rows, input, own, tx => Classify(tx, input with { Assignments = NoAssignments }, matcher, categoryRules, tagRules, own, repaid));
        FileInvestmentAccount(rows, input, File);
        FileOwnName(rows, input);
        PairTransfers(rows, input, own, [.. topUps, .. moved, .. Conversions(rows)]);
        var currency = CurrencyOwed(rows, input.Sharing);
        var uncounted = FromMissingStatements(rows, input, own, invested.Select(p => p.In).ToHashSet());
        foreach (var row in rows.Where(r => r.IsOneSided))
            row.IsOtherSideElsewhere = IsWithinRevolut(row.Tx) || (row.IsInsideInvesting && !uncounted.Contains(row))
                || (input.Sharing.IsLikelyPartner(row.Tx) && (input.Sharing.IsWithPayee(row.Tx) || row.Tx.Currency == currency) && input.Assignments.GetValueOrDefault(row.Id, Assignment.None).PaysBack != false);
        FindLikelyTransfers(rows, input, own);
        FindCardsCountedTwice(rows);
        // Last, as a row that is filed anew on the way is another object.
        foreach (var row in rows)
            (row.AccountNumber, row.IsAccountForInvesting, row.IsPartnerLikeBefore) = (own.NumberOf(row.Tx), input.Investing.ContainsKey(own.NumberOf(row.Tx)), likeBefore.Contains(row.Id));
        return rows;
    }

    // What came into an account for investing, or left it, was never counted when the payment isn't in the statement of the user's account on
    // the other side. That can also be missing for one month only.
    private static HashSet<LedgerRow> FromMissingStatements(List<LedgerRow> rows, LedgerInput input, OwnAccounts own, HashSet<Transaction> byCard)
    {
        var inside = rows.Where(r => r.IsInsideInvesting && !byCard.Contains(r.Tx) && !input.Investing.ContainsKey(r.Tx.CounterpartyIban)).ToList();
        if (inside.Count == 0)
            return [];
        var names = input.OwnNames.Select(n => new OwnName(n)).Where(n => n.IsUsable).ToList();
        var matcher = new TransferMatcher(own: own);
        var all = input.Transactions.Concat(input.LeftOut).ToList();
        var others = all.ToLookup(t => (own.NumberOf(t), t.Amount, t.Currency));
        // A statement that names nobody can still be named by the other one.
        var naming = all.Where(t => t.CounterpartyIban != "").ToLookup(t => (t.CounterpartyIban, t.Amount, t.Currency));
        var used = new Dictionary<Transaction, LedgerRow>();
        var missing = new HashSet<LedgerRow>();
        // Which goes with which can be open, so one that has a payment already takes another where that leaves one for this row.
        bool Finds(LedgerRow row, HashSet<Transaction> tried)
        {
            foreach (var other in (own.OtherSide(row.Tx) is not null ? others[(row.Tx.CounterpartyIban, -row.Tx.Amount, row.Tx.Currency)] : naming[(own.NumberOf(row.Tx), -row.Tx.Amount, row.Tx.Currency)]).Where(t => matcher.IsOtherSide(row.Tx, t)).OrderBy(t => t.Date))
            {
                if (tried.Add(other) && (!used.TryGetValue(other, out var holder) || Finds(holder, tried)))
                {
                    used[other] = row;
                    return true;
                }
            }
            return false;
        }
        foreach (var row in inside.OrderBy(r => r.Tx.Date))
        {
            if (!Finds(row, []) && (own.OtherSide(row.Tx) is not null || names.Any(n => n.IsOtherSide(row.Tx))))
                missing.Add(row);
        }
        return missing;
    }

    // Pockets and cash funds are in no statement of a single account.
    private static bool IsWithinRevolut(Transaction tx) => tx.Bank == "Revolut" && tx.Description.Trim().ToLowerInvariant() is var text
        && (text.StartsWith("to ", StringComparison.Ordinal) || text.StartsWith("from ", StringComparison.Ordinal) ? TransferMatcher.IsCashFund(tx) || text.StartsWith("to pocket", StringComparison.Ordinal) || text.StartsWith("from pocket", StringComparison.Ordinal) : text.StartsWith("pocket withdrawal", StringComparison.Ordinal));

    // Above every rule and choice of a category: the user said it of this very row, or of everything from this name.
    // Only a payment with the same description as one the user filed under a category goes the way of that one, and those are returned.
    private static HashSet<string> MarkPayingBack(List<LedgerRow> rows, LedgerInput input)
    {
        var sharing = input.Sharing;
        if (!sharing.HasRatio)
            return [];
        var likeBefore = PartnerLikeBefore(rows, input);
        // Only the main currency and the user's own accounts are in the balance. Anything else would leave the income without being counted anywhere.
        var currency = CurrencyOwed(rows, sharing);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Tx.Currency == currency && !sharing.IsJoint(row.Tx)
                && (input.Assignments.GetValueOrDefault(row.Id, Assignment.None).PaysBack ?? (sharing.IsPayeeSure && !likeBefore.Contains(row.Id) && !row.IsUserCategory && !row.IsLeftOpen && !row.IsSplit && sharing.IsWithPayee(row.Tx))))
                rows[i] = row.AsPayingBack();
        }
        return likeBefore;
    }

    /// <summary>
    /// The payments from and to the partner that are like an earlier one the user filed as income or spending: the same name, description, direction and
    /// currency. What the user said last counts, so not after one that was paying back.
    /// </summary>
    private static HashSet<string> PartnerLikeBefore(List<LedgerRow> rows, LedgerInput input)
    {
        bool? PaysBack(LedgerRow row) => input.Assignments.GetValueOrDefault(row.Id, Assignment.None).PaysBack;
        // Null while the user said nothing of the row that tells what later ones are.
        bool? IsFiled(LedgerRow row) => PaysBack(row) == true ? false
            // One that was left open before it was split still says so.
            : row.IsSplit || (row is { IsUserCategory: true, IsKept: false }) ? row.Parts.All(p => p.SectionId is CategoryTree.Income or CategoryTree.Spending)
            : row.IsLeftOpen ? false : null;

        // What was accepted stays, also when the one it was like is said to be paying back later.
        var found = rows.Where(r => PaysBack(r) is null && input.Assignments.GetValueOrDefault(r.Id)?.Filed is { IsNotPayingBack: true }).Select(r => r.Id).ToHashSet();
        foreach (var alike in rows.Where(r => input.Sharing.IsLikelyPartner(r.Tx) && Merchant.IsNamed(r.Tx) && Merchant.Memo(r.Tx) != "")
            .GroupBy(r => (Merchant.Key(r.Tx), Merchant.Memo(r.Tx).ToUpperInvariant(), r.Tx.Amount < 0, r.Tx.Currency)))
        {
            var said = alike.Select(r => (r.Tx, IsFiled: IsFiled(r))).Where(r => r.IsFiled is not null)
                .OrderByDescending(r => r.Tx.Date).ThenByDescending(r => r.Tx.BookedAt).ThenByDescending(r => r.Tx.Id, StringComparer.Ordinal).ToList();
            found.UnionWith(alike.Where(r => PaysBack(r) is null && said.FirstOrDefault(s => Habits.IsBefore(s.Tx, r.Tx)).IsFiled == true).Select(r => r.Id));
        }
        return found;
    }

    private static string? CurrencyOwed(List<LedgerRow> rows, Sharing sharing) =>
        sharing.Start?.Currency ?? rows.GroupBy(r => r.Tx.Currency).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;

    private static readonly Dictionary<string, Assignment> NoAssignments = [];

    /// <summary>
    /// Files rows the way the user filed the same merchant before. That reaches rows no rule covers,
    /// and rows of a merchant whose rule the user keeps correcting. What isn't consistent is only a
    /// guess, for the user to confirm.
    /// </summary>
    private static void ApplyPastChoices(List<LedgerRow> rows, LedgerInput input,
        Func<Transaction, LedgerRow> byRules, Func<Transaction, string?, AppRule?> tagRule, Func<Transaction, string?, string?> tag)
    {
        var learned = input.Rules.Where(r => r.Learned).Select(r => r.Id).ToHashSet();
        RuleChoice? Choice(LedgerRow row) => row.Source is RowSource.Rule or RowSource.Learned
            ? new RuleChoice(new PastChoice(row.CategoryId, null, [], 0), row.RuleId, row.RuleChangedAt) { IsLearned = learned.Contains(row.RuleId) } : null;

        var habits = new Habits(rows, row => Choice(byRules(row.Tx)), tag, input.OwnNames, input.Sharing);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            // A rule that leaves rows Uncategorized asks for a decision each time, so there a past choice is only offered.
            var rule = Choice(row);
            // One that a rule filed stays as it was when that rule was changed for later payments only, also when it was reviewed or has a tag of the user's.
            var isBeforeRule = rule is not null && !row.IsSplit && input.Assignments.GetValueOrDefault(row.Id)?.Filed is { IsByRule: false } then && string.CompareOrdinal(rule.ChangedAt, then.At) <= 0;
            if ((!isBeforeRule && (Habits.IsDecided(row) || row.IsReviewed)) || row.IsPayingBack || row.IsLeftOpen || row.IsTransfer || row.IsByInvestingAccount)
                continue;
            var habit = habits.For(row.Tx, rule, input.SplitLikeBefore);
            var filed = input.Assignments.GetValueOrDefault(row.Id)?.Filed;
            // The user accepted it as the rules have it, so what covers it now says what it is, and not the choices for the merchant.
            if (filed is { IsByRule: true } && rule is not null)
                continue;
            // Without a rule, what was chosen for the merchant is another answer than the one that was accepted, so the user is asked.
            if (filed is { IsByRule: true } && habit is not null)
                habit = habit with { IsCertain = false };
            var isKept = filed is { IsByRule: false } && (filed.Split ?? []).Select(l => l.CategoryId).Append(filed.CategoryId).All(c => c is null || input.Tree.Leaf(c) is not null)
                && (filed.Split is null || filed.Split.Sum(l => l.Amount) == row.Tx.Amount) && (rule is null || string.CompareOrdinal(rule.ChangedAt, filed.At) <= 0);
            if (isKept)
                habit = habits.AsFiled(row.Tx, filed!, habit);
            if (habit is not null)
                rows[i] = Refile(row, habit, input, tagRule, isKept);
        }
    }

    private static LedgerRow Refile(LedgerRow row, Habit habit, LedgerInput input, Func<Transaction, string?, AppRule?> tagRule, bool isKept)
    {
        var tree = input.Tree;
        var best = Habits.Retagged(habit.Best, row.Tx, tagRule);
        // The rule may have been meant for the merchant's other payments, so the user confirms it once.
        if (best.IsSplit && best.Key != habit.Best.Key)
            habit = habit with { IsCertain = false, Choices = [best, .. habit.Choices.Take(Habits.ChoicesOffered - 1)] };
        var section = best.CategoryId is null ? null : tree.SectionOf(best.CategoryId);
        // Never out of spending without a rule or the user's word for this very row. One that is kept as it was is there only when the user moved its category.
        var isOnlyOffered = habit.IsOnlyOffered || (!isKept && (section is CategoryTree.Transfers or CategoryTree.Investments
            || best.Split.Any(l => tree.Leaf(l.CategoryId) is { } leaf && tree.SectionOf(leaf.Id) is CategoryTree.Transfers or CategoryTree.Investments)))
            || (row.CategoryId is null && row.RuleName != "")
            // A split has tags of its own, which would set aside the one the user gave this row.
            || (row.IsUserTag && best.Split.Any(l => l.Tag != row.Tag));
        var isAsTheRuleSays = row.Source is RowSource.Rule or RowSource.Learned && !best.IsSplit && best.CategoryId == row.CategoryId && best.Tag == row.Tag;
        var keepsRow = isOnlyOffered || (isAsTheRuleSays && habit.IsCertain);
        // One that is kept as it was can be an investment by now, where its category moved, and those have no tag.
        var hasTags = CategoryTree.HasTags(keepsRow ? row.SectionId : section);
        var filed = new LedgerRow
        {
            Tx = row.Tx,
            CategoryId = keepsRow ? row.CategoryId : best.CategoryId,
            SectionId = keepsRow ? row.SectionId : section,
            Tag = keepsRow || (row.IsUserTag && hasTags) ? row.Tag : best.Tag,
            Source = keepsRow ? row.Source : habit.IsCertain ? RowSource.Learned : RowSource.Suggested,
            Confidence = keepsRow ? row.Confidence : habit.IsCertain ? Confidence.High : Confidence.Medium,
            Reason = keepsRow ? row.Reason : habit.Reason,
            RuleName = keepsRow ? row.RuleName : "",
            RuleId = keepsRow ? row.RuleId : "",
            RuleChangedAt = keepsRow ? row.RuleChangedAt : "",
            IsRefundByRule = row.IsRefundByRule,
            TagRuleName = keepsRow ? row.TagRuleName : "",
            IsUserTag = row.IsUserTag && hasTags,
            Suggestion = row.Suggestion,
            Split = keepsRow ? [] : best.Split,
            Events = row.Events,
            Repeats = row.Repeats,
            RepeatEnds = row.RepeatEnds,
            RepeatKind = row.RepeatKind,
            RepaysCard = row.RepaysCard,
            RepaidCards = row.RepaidCards,
            AreRepaidCardsKnown = row.AreRepaidCardsKnown,
            IsDoubtfulRepayment = row.IsDoubtfulRepayment,
            PastChoices = [best, .. habit.Choices.Skip(1).Where(c => c.Key != best.Key)],
            IsFromPastChoices = !keepsRow,
        };
        Fill(filed, input);
        return filed;
    }

    internal static List<CompiledRule> Compile(IEnumerable<AppRule> rules, RuleKind kind) =>
        InOrder(rules, kind).Select(r => new CompiledRule(r)).ToList();

    public static IEnumerable<AppRule> InOrder(IEnumerable<AppRule> rules, RuleKind kind) =>
        rules.Where(r => r.Kind == kind).OrderBy(r => r.Order).ThenBy(r => r.Id, StringComparer.Ordinal);

    private static LedgerRow Classify(Transaction tx, LedgerInput input, RuleMatcher matcher,
        List<CompiledRule> categoryRules, List<CompiledRule> tagRules, OwnAccounts own, HashSet<Transaction> repaid, Filed? filed = null)
    {
        var tree = input.Tree;
        var assignment = input.Assignments.GetValueOrDefault(tx.Id, Assignment.None);
        var hasLostSplit = tx.IsByHand && assignment.Split is { Count: > 1 } apart && apart.Sum(l => l.Amount) != tx.Amount;
        var categoryId = hasLostSplit ? null : tree.Leaf(assignment.Category)?.Id;
        filed ??= hasLostSplit || assignment.Split is { Count: > 1 } ? null : InvestingAccount(tx, assignment, input, own);
        if (filed is not null)
            categoryId = null;
        var userChose = categoryId is not null;
        // A choice still stands when its category is gone, or when it was to leave the row
        // Uncategorized: a rule filling in would replace the user's decision without a word.
        var isLeftOpen = hasLostSplit || (assignment.Category is not null && !userChose && filed is null);
        var isLost = isLeftOpen && !hasLostSplit && assignment.Category != Assignment.Uncategorized;
        var source = userChose ? RowSource.You : RowSource.None;
        var reason = userChose ? "You chose this category." : hasLostSplit ? "It was split on one PC while its amount was changed on another. Split it again or choose a category." : isLost ? "The category you chose was deleted." : "";
        var ruleName = "";
        var (ruleId, ruleChangedAt) = ("", "");
        var isRefundByRule = false;
        var confidence = Confidence.High;

        if (filed is not null)
        {
            (categoryId, source, reason) = (filed.CategoryId, RowSource.OwnAccount, filed.Reason);
        }
        else if (!userChose && !isLeftOpen)
        {
            var matched = categoryRules.FirstOrDefault(r => r.Matches(matcher, tx, tree, null))?.Rule;
            // Money back from a shop goes where the shop's payments go, when nothing is said about it.
            var refunded = matched is null ? categoryRules.FirstOrDefault(r => r.MatchesRefund(matcher, tx, tree, null))?.Rule : null;
            if ((matched ?? refunded) is { } rule)
            {
                // A rule with no category leaves the row Uncategorized on purpose, so that also
                // keeps a suggestion out: the user asked to decide these by hand.
                categoryId = tree.Leaf(rule.CategoryId)?.Id;
                ruleName = rule.Name;
                (ruleId, ruleChangedAt) = (rule.Id, rule.ChangedAt);
                isRefundByRule = refunded is not null;
                reason = $"{(rule.Learned ? "Learned rule" : "Rule")} '{rule.Name}'{(refunded is null ? "" : ", as money back")}";
                if (categoryId is not null)
                    source = rule.Learned ? RowSource.Learned : RowSource.Rule;
            }
            // The bank says whose account it is. Rules come first all the same: a move to savings can be an investment.
            // A card's repayment has more to prove (FileCards).
            else if (!assignment.NotTransfer && !repaid.Contains(tx) && own.OtherSide(tx) is { } account && HasOwnAccounts(tree))
            {
                (categoryId, source, reason) = (CategoryTree.OwnAccounts, RowSource.OwnAccount, $"The statement names {account} on the other side, which is your account too.");
            }
            else if (Suggested(tx, assignment, tree) is { } suggestion && !suggestion.IsOnlyAHint(tree))
            {
                (categoryId, source, confidence, reason) =
                    // Its rule is gone, and the user accepted what that said and not this.
                    (suggestion.CategoryId, RowSource.Suggested, assignment.Filed is { IsByRule: true } ? Confidence.Medium : suggestion.Confidence, suggestion.Reason);
            }
            // The category it was kept in is gone. As with one the user chose, nothing else fills in.
            if (assignment is { Split: null, Filed: { Split: null, IsByRule: false } was } && tree.Leaf(was.CategoryId) is null && (ruleId == "" || string.CompareOrdinal(ruleChangedAt, was.At) <= 0))
            {
                (isLeftOpen, isLost) = (true, was.CategoryId != Assignment.Uncategorized);
                (categoryId, source, confidence, ruleName, ruleId, ruleChangedAt, isRefundByRule) = (null, RowSource.None, Confidence.High, "", "", "", false);
                reason = isLost ? "The category it had was deleted." : "";
            }
        }

        var sectionId = categoryId is null ? null : tree.SectionOf(categoryId);
        var split = assignment.Split is { Count: > 1 } lines && lines.Sum(l => l.Amount) is var sum && sum == tx.Amount ? lines
            // Split when money back on a card was still read as a payment.
            : assignment.Split is { Count: > 1 } old && tx is { IsCard: true, Amount: > 0 } && old.Sum(l => l.Amount) == -tx.Amount ? old.Select(l => l with { Amount = -l.Amount }).ToList() : [];
        var (tag, tagRule) = TagFor(tx, assignment, tree, matcher, tagRules, categoryId, sectionId);

        var row = new LedgerRow
        {
            Tx = tx,
            CategoryId = categoryId,
            SectionId = sectionId,
            Tag = tag,
            Source = split.Count > 0 ? RowSource.You : source,
            Confidence = confidence,
            Reason = split.Count > 0 ? "You split this transaction." : reason,
            RuleName = ruleName,
            TagRuleName = tagRule?.Name ?? "",
            RuleId = ruleId,
            RuleChangedAt = ruleChangedAt,
            IsRefundByRule = isRefundByRule,
            DecidedAt = assignment.DecidedAt,
            IsKept = assignment.KeptAt != "" && assignment.KeptAt == assignment.DecidedAt,
            IsUserCategory = userChose,
            IsUserTag = assignment.Tag is not null && CategoryTree.HasTags(sectionId),
            IsReviewed = assignment.Reviewed && !hasLostSplit,
            // One that files nothing by itself is offered in the list of categories.
            Suggestion = Suggested(tx, assignment, tree) is { } hint && hint.IsOnlyAHint(tree) ? hint : assignment.Suggestion,
            Split = split,
            Events = assignment.Events,
            Repeats = assignment.Repeats,
            RepeatEnds = assignment.RepeatEnds,
            RepeatKind = assignment.RepeatKind,
            LostCategory = split.Count > 0 ? split.Any(l => l.CategoryId is not null && tree.Leaf(l.CategoryId) is null) : isLost,
            IsLeftOpen = isLeftOpen,
            HasLostSplit = hasLostSplit,
            IsByInvestingAccount = filed is { IsByMark: true },
        };
        Fill(row, input);
        return row;
    }

    /// <summary>Where a row belongs for a reason that beats the rules.</summary>
    private sealed record Filed(string? CategoryId, string Reason, bool IsByMark);

    /// <summary>
    /// An account the user marked as being for investing. What goes there from another account counts as invested, and what comes back
    /// takes from that. Everything in the account's own statement is left out of the totals, so they are the same with that statement and
    /// without it. Above the rules, as the user said it of this very account, but not above what they said of the row itself.
    /// </summary>
    private static Filed? InvestingAccount(Transaction tx, Assignment assignment, LedgerInput input, OwnAccounts own)
    {
        if (input.Investing.Count == 0)
            return null;
        var number = own.NumberOf(tx);
        var here = number == "" ? null : input.Investing.GetValueOrDefault(number);
        var there = tx.CounterpartyIban == number ? null : input.Investing.GetValueOrDefault(tx.CounterpartyIban);
        if ((here ?? there) is not { } marked || assignment.Category is not null && !IsTransferFrom(marked))
            return null;
        if (here is null)
            return Invested(marked, input.Tree) is { } category ? new(category, tx.Amount < 0 ? "It went to an account you marked as being for investing." : "It came back from an account you marked as being for investing.", true) : null;
        // Without any category for transfers it has none, and is in no total all the same.
        return assignment.NotTransfer ? null : new(Inside(input.Tree), "It is in the statement of an account you marked as being for investing. The money was counted when it went in.", true);

        // Accepted as a transfer before the user said what the account is for.
        bool IsTransferFrom(InvestingAccount account) => input.Tree.Leaf(assignment.Category) is { } leaf && input.Tree.SectionOf(leaf.Id) == CategoryTree.Transfers
            && string.CompareOrdinal(assignment.CategoryAt, account.MarkedAt) < 0;
    }

    // Its category can have been deleted on another PC. The money is still invested.
    private static string? Invested(InvestingAccount account, CategoryTree tree) =>
        (tree.Leaf(account.CategoryId) ?? tree.Leaf(CategoryTree.Securities) ?? tree.LeavesUnder(CategoryTree.Investments).FirstOrDefault())?.Id;

    private static string? Inside(CategoryTree tree) => HasOwnAccounts(tree) ? CategoryTree.OwnAccounts : tree.LeavesUnder(CategoryTree.Transfers).FirstOrDefault()?.Id;

    // The model's guess gives way to where the payment was in Spiir, and to a plain word in the name. What the user's own rows say doesn't, nor what was approved.
    private static Suggestion? Suggested(Transaction tx, Assignment assignment, CategoryTree tree) =>
        assignment.Suggestion is { } stored && (assignment.Reviewed || !ModelPrompt.IsGuess(stored)) ? stored : SpiirCategories.Suggest(tx, tree) ?? PlainWords.Suggest(tx, tree) ?? assignment.Suggestion;

    // A kind that was deleted can have made its payments private, and then the row says so too.
    private static void Fill(LedgerRow row, LedgerInput input)
    {
        row.Parts = PartsOf(row, input);
        if (!row.IsSplit)
            row.Tag = row.Parts[0].Tag;
    }

    private static List<LedgerPart> PartsOf(LedgerRow row, LedgerInput input) => row.IsSplit ? row.Split.Select((l, i) => Part(row, l, row.Events.Of(i, row.Split.Count), input)).ToList()
        : [Shared(new LedgerPart(row, row.CategoryId, row.SectionId, row.Tag, row.Tx.Amount, EventOf(row.SectionId, row.Events.Of(0, 1), input)) { StoredEventId = row.Events.Of(0, 1) },
            input.Assignments.GetValueOrDefault(row.Id, Assignment.None).Kind, input)];

    private static string? EventOf(string? sectionId, string? stored, LedgerInput input) => sectionId == CategoryTree.Transfers ? null : input.Events.Resolve(stored);

    private static LedgerPart Part(LedgerRow row, SplitLine line, string? stored, LedgerInput input)
    {
        var tree = input.Tree;
        var leaf = tree.Leaf(line.CategoryId)?.Id;
        var section = leaf is null ? null : tree.SectionOf(leaf);
        return Shared(new LedgerPart(row, leaf, section, section switch { CategoryTree.Transfers => null, CategoryTree.Investments => Tags.Private, _ => line.Tag }, line.Amount, EventOf(section, stored, input)) { StoredEventId = stored }, line.Kind, input);
    }

    /// <summary>
    /// The kind of what is shared: what the user chose, then the event's, then the category's, then the usual one. Only
    /// spending is divided. Income and what is put aside belong to the user.
    /// </summary>
    private static LedgerPart Shared(LedgerPart part, string? chosen, LedgerInput input)
    {
        if (part.Tag != Tags.Shared || part.SectionId is not (CategoryTree.Spending or null) || !input.Sharing.HasRatio)
            return part;
        var kind = input.Sharing.Resolve(chosen ?? input.Events.Find(part.EventId)?.Kind ?? (part.CategoryId is { } id ? input.Tree.DefaultKind(id) : null));
        return kind == Tags.Private ? part with { Tag = Tags.Private } : part with { KindId = kind };
    }

    /// <summary>The tag of a payment in a category that the user says nothing more about.</summary>
    internal static string? UsualTag(Transaction tx, string categoryId, LedgerInput input) =>
        TagFor(tx, Assignment.None, input.Tree, new RuleMatcher(), Compile(input.Rules, RuleKind.Tag), categoryId, input.Tree.SectionOf(categoryId)).Tag;

    /// <summary>The user's tag, then the tag rules, then the category's usual tag. Transfers have none, and investments are the user's own whatever was said.</summary>
    private static (string? Tag, AppRule? Rule) TagFor(Transaction tx, Assignment assignment, CategoryTree tree,
        RuleMatcher matcher, List<CompiledRule> tagRules, string? categoryId, string? sectionId)
    {
        if (sectionId == CategoryTree.Transfers)
            return (null, null);
        if (sectionId == CategoryTree.Investments)
            return (Tags.Private, null);
        if (assignment.Tag is { } chosen)
            return (chosen, null);
        if (tagRules.FirstOrDefault(r => r.Matches(matcher, tx, tree, categoryId))?.Rule is { } rule)
            return (rule.Tag, rule);
        if (sectionId == CategoryTree.Spending && tagRules.FirstOrDefault(r => r.MatchesRefund(matcher, tx, tree, categoryId))?.Rule is { } refund)
            return (refund.Tag, refund);
        return (categoryId is null ? null : tree.DefaultTag(categoryId), null);
    }

    /// <summary>
    /// What goes to and from a credit card whose statement was imported. A repayment that is exactly what the card's payments add up
    /// to beats the rules: they were written for a card whose own payments aren't there, and would count it all twice. What the
    /// user said of the row stays, and Summary warns when that counts twice.
    /// </summary>
    /// <returns>What was put on Revolut with a card, with its other side.</returns>
    /// <returns>The two sides of each top-up by card. Apart from them those that went into an account for investing, which are no transfers.</returns>
    private static (List<(Transaction Out, Transaction In)> TopUps, List<(Transaction Out, Transaction In)> Invested) FileCards(List<LedgerRow> rows, LedgerInput input,
        IReadOnlyList<CardRepayment> repayments, OwnAccounts own, Func<Transaction, Filed, LedgerRow> file)
    {
        var index = rows.Select((r, i) => (r.Tx, i)).ToDictionary(r => r.Tx, r => r.i);
        bool IsRuledOut(LedgerRow row) => input.Assignments.GetValueOrDefault(row.Id, Assignment.None).NotTransfer || row.IsPayingBack || row.IsLeftOpen || row.IsSplit || (row.IsUserCategory && !row.IsTransfer);
        var category = HasOwnAccounts(input.Tree) ? CategoryTree.OwnAccounts : null;
        foreach (var repayment in repayments)
        {
            var row = rows[index[repayment.Payment]];
            // A rule that has it among the transfers may have a place of its own for it.
            if (repayment.IsProven && category is not null && !row.IsTransfer && !IsRuledOut(row) && !(row.IsReviewed && row.CategoryId is not null))
                rows[index[repayment.Payment]] = row = AsTransfer(row, $"It is exactly what you paid with your credit card in {repayment.Month.Label}, and those payments are here themselves.", input, category);
            // Also as a transfer that doesn't add up: its other side is the card's payments all the same, and not an equal amount elsewhere.
            (row.RepaysCard, row.RepaidCards, row.AreRepaidCardsKnown) = (repayment.Month, repayment.Cards, repayment.AreCardsKnown);
            // A rule can have filed it, such as one for loans or transfers, and nobody would look at it again.
            row.IsDoubtfulRepayment = !repayment.IsProven && !row.IsUserCategory && !IsRuledOut(row);
        }
        var (topUps, invested) = (new List<(Transaction Out, Transaction In)>(), new List<(Transaction Out, Transaction In)>());
        // The card names no account, but the money is in one for investing. That beats the rules, as where a payment names the account. A transfer
        // the user made of it since the mark stays one.
        foreach (var (card, arrived) in input.Investing.Count == 0 ? [] : CreditCards.TopUps(input.Transactions, t => rows[index[t]] is var row && !IsRuledOut(row)
                     && (CanBeTopUp(row) || row.IsByInvestingAccount || (t.Amount < 0 && !row.IsUserCategory))))
        {
            if (rows[index[arrived]].IsByInvestingAccount && input.Investing.GetValueOrDefault(own.NumberOf(arrived)) is { } marked && Invested(marked, input.Tree) is { } investedIn
                && !(rows[index[card]].IsUserCategory && string.CompareOrdinal(input.Assignments.GetValueOrDefault(card.Id, Assignment.None).CategoryAt, marked.MarkedAt) >= 0))
            {
                rows[index[card]] = file(card, new(investedIn, string.Create(CultureInfo.InvariantCulture, $"The same amount arrived by card on {arrived.Date:d MMM} in {arrived.Account}, which you marked as being for investing."), true));
                invested.Add((card, arrived));
            }
        }
        if (!HasOwnAccounts(input.Tree))
            return (topUps, invested);
        var settled = invested.SelectMany(p => new[] { p.Out, p.In }).ToHashSet();
        // Both or neither: with one side left in Income, the other wouldn't be spending any more.
        foreach (var (card, arrived) in CreditCards.TopUps(input.Transactions, t => settled.Contains(t) || (rows[index[t]] is var row && !IsRuledOut(row) && CanBeTopUp(row))))
        {
            if (settled.Contains(card) || settled.Contains(arrived))
                continue;
            foreach (var (leg, other) in new[] { (card, arrived), (arrived, card) })
                if (!rows[index[leg]].IsTransfer)
                    rows[index[leg]] = AsTransfer(rows[index[leg]], string.Create(CultureInfo.InvariantCulture, $"The same amount {(other == arrived ? "arrived in" : "left")} {other.Account} on {other.Date:d MMM}, by card."), input);
            topUps.Add((card, arrived));
        }
        return (topUps, invested);
    }

    // A rule for Apple would take "Apple Pay top-up" coming in for money back from there.
    private static bool CanBeTopUp(LedgerRow row) => row.IsTransfer || (row is { Source: RowSource.None or RowSource.Suggested, RuleId: "" } && !(row.IsReviewed && row.CategoryId is not null))
        || row is { Tx.Amount: > 0, SectionId: CategoryTree.Spending, IsUserCategory: false, IsReviewed: false };

    /// <summary>Last, as it goes by what every row ended up as: a card's payments that nobody has filed yet are in no total.</summary>
    private static void FindCardsCountedTwice(List<LedgerRow> rows)
    {
        Find(p => p.SectionId == CategoryTree.Spending, (row, isTwice) => row.CountsCardTwice = isTwice);
        Find(p => p.SectionId == CategoryTree.Spending && p.EventId is null, (row, isTwice) => row.CountsCardTwiceWithoutEvents = isTwice);

        void Find(Func<LedgerPart, bool> counts, Action<LedgerRow, bool> set)
        {
            var spent = rows.Where(r => r.Tx.IsCard && r.Parts.Any(counts)).Select(r => (r.Month, r.Tx.Currency, r.Tx.Account)).ToHashSet();
            foreach (var row in rows)
                set(row, row.RepaysCard is { } month && row.Parts.Any(counts) && row.RepaidCards.Any(c => spent.Contains((month, row.Tx.Currency, c))));
        }
    }

    private static void FileOtherSides(List<LedgerRow> rows, LedgerInput input, OwnAccounts own, List<(Transaction Out, Transaction In)> topUps, Func<Transaction, Filed, LedgerRow> file)
    {
        if (!HasOwnAccounts(input.Tree))
            return;
        // Those have their other side already.
        var settled = topUps.SelectMany(p => new[] { p.Out, p.In }).ToHashSet();
        bool IsRuledOut(LedgerRow row) => input.Assignments.GetValueOrDefault(row.Id, Assignment.None).NotTransfer || row.IsPayingBack || (row.IsUserCategory && !row.IsTransfer);
        var index = rows.Select((r, i) => (r.Tx, i)).ToDictionary(r => r.Tx, r => r.i);
        var legs = rows.Where(r => r.IsTransfer && r.RepaysCard is null && !settled.Contains(r.Tx)).Select(r => r.Tx).ToList();
        var matcher = new TransferMatcher(own: own);
        InvestingAccount? MarkOf(Transaction tx) => input.Investing.Count == 0 ? null : input.Investing.GetValueOrDefault(own.NumberOf(tx));
        foreach (var (leg, other) in OtherSides.Find(legs, rows.Where(r => !IsRuledOut(r) && r.RepaysCard is null && !settled.Contains(r.Tx)).Select(r => r.Tx).ToList(), own))
        {
            var row = rows[index[other]];
            // An account for investing beats the rules here as well, and a transfer accepted before it was marked.
            var marked = MarkOf(leg);
            if (row.IsLeftOpen || row.IsSplit || (row is not { Source: RowSource.None or RowSource.Suggested, RuleId: "" }
                && (marked is null || row.IsByInvestingAccount || (row.IsUserCategory && string.CompareOrdinal(input.Assignments.GetValueOrDefault(row.Id, Assignment.None).CategoryAt, marked.MarkedAt) >= 0))))
                continue;
            if (input.Investing.Count > 0)
            {
                // Which of two equal ones it is with can be open. Then it has to come to the same thing.
                var could = legs.Where(l => l.CounterpartyIban == leg.CounterpartyIban && l.Amount == leg.Amount && matcher.IsOtherSide(l, other)).Select(l => MarkOf(l) is { } m ? Invested(m, input.Tree) : null).Distinct();
                if (could.Count() > 1)
                    continue;
            }
            // The statement of an account for investing can be the one that names the other.
            rows[index[other]] = marked is not null && Invested(marked, input.Tree) is { } category
                ? file(other, new(category, string.Create(CultureInfo.InvariantCulture, $"{leg.Account}, which you marked as being for investing, sent or got the same amount on {leg.Date:d MMM}."), true))
                : AsTransfer(row, string.Create(CultureInfo.InvariantCulture, $"{leg.Account} sent or got the same amount on {leg.Date:d MMM}, and names this account."), input);
        }
    }

    /// <summary>
    /// A rule for words such as "for child savings" fits both sides of a move between the user's own accounts, and the money is only on its way.
    /// With both sides here they cancel out as savings and as a transfer alike, so they are shown as what they are. What arrives without the
    /// other side would take from the savings, unless it comes back from where the user saved before.
    /// </summary>
    /// <returns>The two sides of each move.</returns>
    private static List<(Transaction Out, Transaction In)> FileMovesForSaving(List<LedgerRow> rows, LedgerInput input, OwnAccounts own, Func<Transaction, LedgerRow> byRules)
    {
        var moved = new List<(Transaction Out, Transaction In)>();
        if (!HasOwnAccounts(input.Tree))
            return moved;
        var index = rows.Select((r, i) => (r.Tx, i)).ToDictionary(r => r.Tx, r => r.i);
        bool IsSaved(LedgerRow row) => row is { Source: RowSource.Rule or RowSource.Learned, SectionId: CategoryTree.Investments } && row.RuleId != "";
        // What the user said of a row, or of an account, stands.
        var saved = rows.Where(r => r is { IsUserCategory: false, IsLeftOpen: false, IsSplit: false, IsPayingBack: false, IsByInvestingAccount: false, RepaysCard: null }
            && IsSaved(r) && !input.Assignments.GetValueOrDefault(r.Id, Assignment.None).NotTransfer).ToList();
        if (saved.Count == 0)
            return moved;
        var matcher = new TransferMatcher(own: own);
        // One of them names the other's account, and neither names a third one: that is a payment of its own.
        bool AreSides(Transaction a, Transaction b) => matcher.IsOtherSide(a, b) && (own.Names(a, b) || own.Names(b, a))
            && (a.CounterpartyIban == "" || own.Names(a, b)) && (b.CounterpartyIban == "" || own.Names(b, a));
        // One side approved or filed as a transfer by the user takes the other along, or that would count as saved.
        var settled = rows.Where(r => r is { IsUserCategory: true, IsTransfer: true, RepaysCard: null }).Select(r => byRules(r.Tx)).Where(IsSaved);
        foreach (var alike in saved.Concat(settled).GroupBy(r => (r.CategoryId, Amount: Math.Abs(r.Tx.Amount), r.Tx.Currency)))
        {
            var arrivals = alike.Where(r => r.Tx.Amount > 0).Select(r => r.Tx).ToList();
            var used = new Dictionary<Transaction, Transaction>();
            // One that has an arrival already takes another where that leaves one for this payment.
            bool Finds(Transaction left, HashSet<Transaction> tried)
            {
                foreach (var arrived in arrivals.Where(t => AreSides(left, t)).OrderBy(t => own.Names(t, left) ? 0 : 1).ThenBy(t => Math.Abs(t.Date.DayNumber - left.Date.DayNumber)))
                {
                    if (tried.Add(arrived) && (!used.TryGetValue(arrived, out var holder) || Finds(holder, tried)))
                    {
                        used[arrived] = left;
                        return true;
                    }
                }
                return false;
            }
            foreach (var left in alike.Where(r => r.Tx.Amount < 0).Select(r => r.Tx).OrderBy(t => t.Date))
                Finds(left, []);
            foreach (var (arrived, left) in used)
            {
                moved.Add((left, arrived));
                if (!rows[index[left]].IsUserCategory)
                    rows[index[left]] = AsTransfer(rows[index[left]], $"It went to {arrived.Account}, which is your account too, and a rule files both sides alike.", input);
                if (!rows[index[arrived]].IsUserCategory)
                    rows[index[arrived]] = AsTransfer(rows[index[arrived]], $"It came from {left.Account}, which is your account too, and a rule files both sides alike.", input);
            }
        }
        var names = input.OwnNames.Select(n => new OwnName(n)).Where(n => n.IsUsable).ToList();
        var alone = saved.Where(r => r.Tx.Amount > 0 && rows[index[r.Tx]] == r).ToList();
        if (alone.Count == 0)
            return moved;
        var byAmount = rows.ToLookup(r => (r.Tx.Amount, r.Tx.Currency));
        var spentBefore = rows.Where(r => r.Tx.CounterpartyIban != "").SelectMany(r => r.Parts.Where(p => p.Amount < 0).Select(p => (r.Tx, p.CategoryId))).ToLookup(p => (p.Tx.CounterpartyIban, p.CategoryId), p => p.Tx.Date);
        // The payment it is the other side of, when that is certain, or else those that it could be.
        bool IsOtherSideInvested(LedgerRow row)
        {
            var could = byAmount[(-row.Tx.Amount, row.Tx.Currency)].Where(r => matcher.IsOtherSide(row.Tx, r.Tx)).ToList();
            var sides = could.Where(r => AreSides(row.Tx, r.Tx)).ToList();
            return (sides.Count > 0 ? sides : could).Any(r => r.Parts.Any(p => p.SectionId == CategoryTree.Investments));
        }
        // Without a number there is no telling that it is the same account.
        bool IsBack(LedgerRow row) => spentBefore[(row.Tx.CounterpartyIban, row.CategoryId)].Any(d => d <= row.Tx.Date);
        foreach (var row in alone)
        {
            if ((own.OtherSide(row.Tx) is not null || names.Any(n => n.IsOtherSide(row.Tx)))
                // Accepted as the rule has it, or filed so by hand before.
                && !row.IsReviewed && input.Assignments.GetValueOrDefault(row.Id)?.Filed is not { IsByRule: true } && row.PastChoices.All(c => c.CategoryId == CategoryTree.OwnAccounts)
                && !IsOtherSideInvested(row) && !IsBack(row))
                rows[index[row.Tx]] = AsTransfer(row, "It came from an account of your own, so it isn't money back from savings.", input, isByWhatIsHere: true);
        }
        return moved;
    }

    // Revolut's own words for the account it has for shares, whose statement isn't imported, so the money counts once. Only the
    // whole text, as a payment can mention one. What the user did with such rows before is offered instead when it was something else.
    private static void FileInvestmentAccount(List<LedgerRow> rows, LedgerInput input, Func<Transaction, Filed, LedgerRow> file)
    {
        if (input.Tree.Leaf(CategoryTree.Securities) is not { } securities)
            return;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is { Source: RowSource.None or RowSource.Suggested, RuleId: "", IsLeftOpen: false, IsSplit: false, IsPayingBack: false, RepaysCard: null } row
                && !(row.IsReviewed && row.CategoryId is not null) && !HasLostRule(row, input) && row.PastChoices.All(c => c.CategoryId == CategoryTree.Securities)
                && row.Tx.Description.Trim().ToLowerInvariant() is "to investment account" or "from investment account"
                // To somebody who is named, it is a payment whatever the text says.
                && (row.Tx.Counterparty.Trim() == "" || row.Tx.Counterparty.Trim().Equals(row.Tx.Description.Trim(), StringComparison.OrdinalIgnoreCase)))
                rows[i] = file(row.Tx, new(securities.Id, $"{row.Tx.Bank} says it is your investment account.", false));
        }
    }

    // Accepted as a rule had it that is gone. It may not leave spending before the user has seen it.
    private static bool HasLostRule(LedgerRow row, LedgerInput input) => row.RuleId == "" && input.Assignments.GetValueOrDefault(row.Id)?.Filed is { IsByRule: true };

    // Only what nothing else files. A rule or an earlier choice can say that money to the user's own name is an investment.
    // What the user has approved stays as it was: MarkReviewed writes down what the name said.
    private static void FileOwnName(List<LedgerRow> rows, LedgerInput input)
    {
        var names = input.OwnNames.Select(n => new OwnName(n)).Where(n => n.IsUsable).ToList();
        if (names.Count == 0 || !HasOwnAccounts(input.Tree))
            return;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is { Source: RowSource.None or RowSource.Suggested, RuleId: "", IsReviewed: false, IsLeftOpen: false, IsSplit: false, IsPayingBack: false, RepaysCard: null } row
                && !input.Assignments.GetValueOrDefault(row.Id, Assignment.None).NotTransfer && !HasLostRule(row, input) && names.Any(n => n.IsOtherSide(row.Tx))
                && row.PastChoices.All(c => c.CategoryId == CategoryTree.OwnAccounts))
                rows[i] = AsTransfer(row, "The statement has your own name on the other side.", input, isFromOwnName: true);
        }
    }

    // The user can delete that category, or move it to another section, where it is no longer about transfers.
    private static bool HasOwnAccounts(CategoryTree tree) => IsTransferLeaf(tree, CategoryTree.OwnAccounts);

    internal static bool IsTransferLeaf(CategoryTree tree, string id) => tree.Leaf(id) is { } leaf && tree.SectionOf(leaf.Id) == CategoryTree.Transfers;

    private static LedgerRow AsTransfer(LedgerRow row, string reason, LedgerInput input, string? categoryId = null, bool isFromOwnName = false, bool isByWhatIsHere = false)
    {
        var filed = new LedgerRow
        {
            Tx = row.Tx, CategoryId = categoryId ?? CategoryTree.OwnAccounts, SectionId = CategoryTree.Transfers, Source = RowSource.OwnAccount, Reason = reason,
            DecidedAt = row.DecidedAt, IsReviewed = row.IsReviewed, Suggestion = row.Suggestion, Events = row.Events,
            IsFromOwnName = isFromOwnName,
            IsByWhatIsHere = isByWhatIsHere,
        };
        Fill(filed, input);
        return filed;
    }

    /// <summary>
    /// Money the user changed from one currency into another at Wise. The amounts differ, so what tells is Wise's number for it, which is
    /// the same on both sides. Other banks can number the payments of each account from one.
    /// </summary>
    private static IEnumerable<(Transaction Out, Transaction In)> Conversions(List<LedgerRow> rows) =>
        rows.Where(r => r.IsTransfer && r.RepaysCard is null && r.Tx is { Bank: Parsing.WiseStatement.Name, Reference: not "" }).Select(r => r.Tx).GroupBy(t => (t.Reference, t.Date)).Select(g => g.OrderBy(t => t.Amount).ToList())
            .Where(g => g is [{ Amount: < 0 } left, { Amount: > 0 } arrived] && left.Currency != arrived.Currency && left.Account != arrived.Account).Select(g => (g[0], g[1]));

    // Only rows filed as transfers may pair: two unrelated payments of the same round amount are
    // common in a month, and they would match each other.
    private static void PairTransfers(List<LedgerRow> rows, LedgerInput input, OwnAccounts own, List<(Transaction Out, Transaction In)> known)
    {
        // The other side of what went into an account for investing is no transfer, so another of the same amount must not take its place.
        var transfers = rows.Where(r => r.IsTransfer && r.RepaysCard is null && (!r.IsInsideInvesting || input.Investing.ContainsKey(r.Tx.CounterpartyIban))).ToDictionary(r => r.Tx);
        var number = 0;
        foreach (var (left, right) in new TransferMatcher(own: own).Pair(transfers.Keys.ToList(), known).OrderBy(p => p.Out.Date))
        {
            var (a, b) = (transfers[left], transfers[right]);
            a.PairId = b.PairId = $"T{++number:D3}";
            (a.OtherSide, b.OtherSide) = (b, a);
        }
    }

    // A row nobody has filed whose exact amount arrived in, or left, another account is only ever
    // offered as a transfer. Filing it would silently take a real payment out of spending.
    private static void FindLikelyTransfers(List<LedgerRow> rows, LedgerInput input, OwnAccounts own)
    {
        // The partner's account isn't the user's own, and Review asks about that money in another way.
        var open = rows.Where(r => r is { CategoryId: null, IsSplit: false, IsPayingBack: false } && !input.Sharing.IsLikelyPartner(r.Tx)
            && !input.Assignments.GetValueOrDefault(r.Id, Assignment.None).NotTransfer).ToList();
        if (open.Count == 0)
            return;
        var matcher = new TransferMatcher(own: own);
        // What was paid for a card has the card's payments as its other side, also when they don't add up.
        var candidates = rows.Where(r => (r.IsOneSided && !r.IsInsideInvesting) || (CreditCards.IsArrived(r.Tx) && r is { IsTransfer: false, CategoryId: not null, IsUserCategory: false })).Concat(open).Where(r => r.RepaysCard is null).ToLookup(r => Math.Abs(r.Tx.Amount));
        foreach (var row in open)
        {
            var other = row.RepaysCard is not null ? null : candidates[Math.Abs(row.Tx.Amount)].Where(r => matcher.IsOtherSide(row.Tx, r.Tx) && (r.CategoryId is null || r.IsOneSided || CreditCards.CanBeTopUp(row.Tx, r.Tx)))
                .MinBy(r => Math.Abs(r.Tx.Date.DayNumber - row.Tx.Date.DayNumber));
            if (other is not null)
            {
                row.LikelyTransfer = string.Create(CultureInfo.InvariantCulture,
                    $"The same amount {(other.Tx.Amount > 0 ? "arrived in" : "left")} {other.Tx.Account} on {other.Tx.Date:d MMM}.");
            }
            else if (row.Suggestion is { } s && input.Tree.Leaf(s.CategoryId) is { } leaf && input.Tree.SectionOf(leaf.Id) == CategoryTree.Transfers)
            {
                row.LikelyTransfer = s.Reason;
            }
        }
    }
}
