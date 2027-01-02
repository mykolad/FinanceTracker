using System.Globalization;
using FinanceTracker.Categorization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Storage;

// The edits a user can make. Each returns what it takes to undo it.
public sealed partial class Workspace
{
    // ------------------------------------------------------------------ rows

    public UndoStep SetCategory(IEnumerable<string> rowIds, string? categoryId) => Decide(rowIds, id => [Set(Assign, id, "category", categoryId)]);

    /// <param name="kind">With Shared: the kind of it, or null for the usual one of its event or category.</param>
    public UndoStep SetTag(IEnumerable<string> rowIds, string? tag, string? kind = null)
    {
        var ids = rowIds.ToHashSet();
        // Another kind for what is shared already says nothing new about the merchant, and must not outrank a rule made since.
        // Where only the category made it Shared, that has to be stored too: in a category that is Private the choice would be lost.
        var isKindOnly = tag != Tags.Shared ? [] : Rows.Where(r => ids.Contains(r.Id) && r is { Tag: Tags.Shared, IsSplit: false } && (kind is not null ? r.IsUserTag : HasChosenKind(r.Id))).Select(r => r.Id).ToHashSet();
        ids.ExceptWith(isKindOnly);
        // The user is tagging the row as it stands, so a category it only has from past choices is
        // kept too. It would otherwise fall back to what the rules say. Nobody chose it just now, so it gives way to one that was chosen on another PC
        // and hasn't arrived yet, also an earlier one.
        var learned = Rows.Where(r => ids.Contains(r.Id) && r is { IsFromPastChoices: true, IsSplit: false }).ToDictionary(r => r.Id, r => r.CategoryId);
        var now = _store.NextStamp();
        return CommitDecision(ids, [.. isKindOnly.SelectMany(id => Tagged(id, tag, kind).Skip(1)), .. ids.SelectMany(id => Tagged(id, tag, kind)),
            .. learned.Select(l => Set(Assign, l.Key, "category", l.Value)), .. Rows.Where(r => ids.Contains(r.Id)).SelectMany(r => TagOnly(r, now))], CategoriesOf(learned.Keys));
    }

    private static HashSet<Entry> CategoriesOf(IEnumerable<string> rowIds) => rowIds.Select(id => new Entry(Assign, id, "category")).ToHashSet();

    // Unless the user has said what the category is, a decision about the tag alone doesn't. Where they have, it was decided then and not now.
    private static IEnumerable<(Entry, string?)> TagOnly(LedgerRow row, string now) =>
        row.IsKept || !(row.IsUserCategory || row.IsReviewed || (row.IsSplit && !row.IsFromPastChoices)) ? [Set(Assign, row.Id, DecidedAt, now), Set(Assign, row.Id, KeptAt, now)] : [];

    // What an event or a category names can be a kind that was deleted and made private. Shared is what the user says now.
    private IEnumerable<(Entry, string?)> Tagged(string rowId, string? tag, string? kind)
    {
        if (tag == Tags.Shared && kind is null && Sharing.HasRatio && (_byId ??= Rows.ToDictionary(r => r.Id)).GetValueOrDefault(rowId) is { } row
            && Sharing.Resolve(Events.Find(row.Events.Of(0, 1))?.Kind ?? (row.CategoryId is { } category ? Tree.DefaultKind(category) : null)) == Tags.Private)
            kind = Sharing.Usual!.Id;
        return [Set(Assign, rowId, "tag", tag), Set(Assign, rowId, "kind", kind)];
    }

    public UndoStep SetCategoryAndTag(IEnumerable<string> rowIds, string? categoryId, string? tag) =>
        Decide(rowIds, id => [Set(Assign, id, "category", categoryId), Set(Assign, id, "tag", tag)]);

    private static IEnumerable<(Entry, string?)> Decided(string rowId, string now) => [Set(Assign, rowId, DecidedAt, now), Set<FiledAs>(Assign, rowId, "filed", null)];

    /// <param name="also">What is written along with it, about rows that nothing is decided about.</param>
    private UndoStep Decide(IEnumerable<string> rowIds, Func<string, IEnumerable<(Entry, string?)>> writes, params IReadOnlyList<(Entry Entry, string? Value)> also)
    {
        var now = _store.NextStamp();
        var lost = Rows.Where(r => r.HasLostSplit).ToDictionary(r => r.Id);
        var ids = rowIds.ToHashSet();
        return CommitDecision([.. ids, .. also.Select(w => w.Entry.Id)], [.. ids.SelectMany(id => (lost.TryGetValue(id, out var row) ? WithoutLostSplit(row, writes(id)) : writes(id)).Concat(Decided(id, now))), .. also]);
    }

    /// <summary>
    /// Every decision teaches, so other rows can change with it. Those that were filed after earlier choices and aren't being reviewed any more are
    /// written down as they were, so a month that is done stays as it was. Of the same merchant's others, those that do change are among the ones in
    /// review until the user accepts them, and follow until then when the user changes their mind.
    /// </summary>
    /// <param name="ids">The rows it is about.</param>
    /// <param name="alsoAbout">Payments it is about that have no row now, or will have another name.</param>
    private UndoStep CommitDecision(HashSet<string> ids, IReadOnlyList<(Entry Entry, string? Value)> writes, params IEnumerable<Transaction> alsoAbout) => CommitDecision(ids, writes, [], alsoAbout);

    /// <param name="asItWas">Those of the writes that nobody chose, and that only write down what the row shows.</param>
    private UndoStep CommitDecision(HashSet<string> ids, IReadOnlyList<(Entry Entry, string? Value)> writes, HashSet<Entry> asItWas, params IEnumerable<Transaction> alsoAbout)
    {
        var hidden = WithoutHiddenTags(writes);
        writes = [.. writes, .. hidden];
        var merchants = Rows.Where(r => ids.Contains(r.Id)).Select(r => r.Tx).Concat(alsoAbout).Where(Merchant.IsNamed).Select(Merchant.Key).ToHashSet();
        var before = Rows.Where(r => !ids.Contains(r.Id)).ToDictionary(r => r.Id);
        var rules = writes.Where(w => w.Entry.Kind == RuleEntry).Select(w => w.Entry.Id).ToHashSet();
        var now = _store.NextStamp();
        // Tried out first, so that all of it is stored and taken back as one.
        var others = RowsWith(writes).Where(r => before.TryGetValue(r.Id, out var was) && !InReview.Contains(r.Id) && (!r.IsPayingBack || was.IsPartnerLikeBefore)
            && !(IsFiledAlike(r, was) && r.Source == was.Source && r.NeedsReview == was.NeedsReview)).ToList();
        var asBefore = others.Where(r => IsToKeep(before[r.Id], r) && !rules.Contains(r.RuleId)).Select(r => before[r.Id]).ToList();
        var isAsBefore = asBefore.Select(r => r.Id).ToHashSet();
        var follow = others.Where(r => !isAsBefore.Contains(r.Id) && !(IsFiledAlike(r, before[r.Id]) && r.NeedsReview == before[r.Id].NeedsReview)
            && (r.IsFromPastChoices || before[r.Id].IsFromPastChoices || (Merchant.IsNamed(r.Tx) && merchants.Contains(Merchant.Key(r.Tx))))).Select(r => r.Id).ToList();
        // Before the pages hear of the change, or they would leave these rows out.
        KeepInReview(follow);
        var step = Commit([.. writes, .. asBefore.Select(r => AsFiled(r, now))], AsOldAsTheTag(hidden), asItWas);
        step.PutInReview = follow;
        return step;
    }

    // Investments have no tag, so one that is stored for them shows nowhere. It isn't what the user says of the category such a row goes to now,
    // whether that is by a choice, a rule, another place for the category or an account that isn't for investing any more.
    private List<(Entry Entry, string? Value)> WithoutHiddenTags(IReadOnlyList<(Entry Entry, string? Value)> writes)
    {
        var said = writes.Where(w => w is { Entry: { Kind: Assign, Field: "tag" }, Value: not null }).Select(w => w.Entry.Id).ToHashSet();
        var hidden = Rows.Where(r => r.SectionId == CategoryTree.Investments && !said.Contains(r.Id)).Select(r => r.Id)
            .Where(id => Current(new Entry(Assign, id, "tag")) is not null || Current(new Entry(Assign, id, "kind")) is not null).ToHashSet();
        if (hidden.Count == 0)
            return [];
        var written = writes.Select(w => w.Entry).ToHashSet();
        return RowsWith(writes).Where(r => hidden.Contains(r.Id) && r.SectionId != CategoryTree.Investments).Select(r => r.Id).ToList()
            .SelectMany(id => new[] { Set<string>(Assign, id, "tag", null), Set<string>(Assign, id, "kind", null) }).Where(w => !written.Contains(w.Item1)).ToList();
    }

    // Nobody chose to take such a tag away, so that keeps the tag's place in time: one that was given on another PC since, and hasn't arrived yet,
    // still counts. Not where the tag comes from the row's other version, as it would go on coming from there.
    private Func<Entry, bool> AsOldAsTheTag(IEnumerable<(Entry Entry, string? Value)> hidden) => hidden.Select(w => w.Entry).Where(e => !IsInherited(e)).ToHashSet().Contains;

    // The same for the lines of a split, where a category that they name moves or gives way to another one. Nothing else changes a line's category
    // without the user seeing its tag. As stored, so also for a version of a row that isn't shown. They come instead of what is written of the same row.
    private Dictionary<Entry, string?> LinesWithoutHiddenTags(List<(Entry Entry, string? Value)> writes)
    {
        var (before, after) = (Tree, With(writes, () => Tree));
        var written = writes.GroupBy(w => w.Entry).ToDictionary(g => g.Key, g => g.Last().Value);
        var changes = new Dictionary<Entry, string?>();
        foreach (var (id, a) in _assignments)
        {
            var (split, filed) = (new Entry(Assign, id, "split"), new Entry(Assign, id, "filed"));
            if (Changed(a.Split, written.TryGetValue(split, out var lines) ? Parse<List<SplitLine>>(lines) : a.Split) is { } now)
                changes[split] = Set(Assign, id, "split", now).Item2;
            var filedNow = written.TryGetValue(filed, out var other) ? Parse<FiledAs>(other) : a.Filed;
            if (Changed(a.Filed?.Split, filedNow?.Split) is { } filedLines)
                changes[filed] = Set(Assign, id, "filed", filedNow! with { Split = filedLines }).Item2;
            // One that was left out isn't among the rows, and would bring its tag back with it.
            if (a is { LeftOut: not null, Category: { } category } && (a.Tag is not null || a.Kind is not null) && IsInvestment(before, category)
                && !IsInvestment(after, written.TryGetValue(new Entry(Assign, id, "category"), out var next) ? Parse<string>(next) : category))
                (changes[new Entry(Assign, id, "tag")], changes[new Entry(Assign, id, "kind")]) = (null, null);
        }
        return changes;

        List<SplitLine>? Changed(List<SplitLine>? was, List<SplitLine>? now)
        {
            if (was is null || now is null || was.Count != now.Count || !was.Where((l, i) => HasNewTag(l, now[i])).Any())
                return null;
            return now.Select((l, i) => !HasNewTag(was[i], l) ? l : l with { Tag = after.Leaf(l.CategoryId) is { } leaf ? after.DefaultTag(leaf.Id) : null, Kind = null }).ToList();
        }

        bool HasNewTag(SplitLine was, SplitLine now) => IsInvestment(before, was.CategoryId) && !IsInvestment(after, now.CategoryId);

        static bool IsInvestment(CategoryTree tree, string? id) => tree.Leaf(id) is { } leaf && tree.SectionOf(leaf.Id) == CategoryTree.Investments;
    }

    private static bool IsFiledAlike(LedgerRow a, LedgerRow b) => a.IsPayingBack == b.IsPayingBack && a.CategoryId == b.CategoryId && a.Split.SequenceEqual(b.Split);

    // A transfer has the bank's word or a rule's, except for one by the user's name: that gives way to a past choice.
    private static bool IsToKeep(LedgerRow was, LedgerRow now) => was is { IsFromPastChoices: true, NeedsReview: false } && !now.IsPayingBack && !now.IsByInvestingAccount && (!now.IsTransfer || now.IsFromOwnName)
        && !(IsFiledAlike(was, now) && was.Source == now.Source);

    private static (Entry, string?) AsFiled(LedgerRow row, string now) => Set(Assign, row.Id, "filed", new FiledAs(row.CategoryId, row.IsSplit ? row.Split.ToList() : null, now) { IsNotPayingBack = row.IsFiledAsPartnerBefore });

    // Without a tag of the user's own it goes on having the one of its category.
    private static IEnumerable<(Entry, string?)> AsItIs(LedgerRow row) => Writes(row, new PastChoice(row.CategoryId, null, row.Split, 1))
        // One the user gave it is stored already, as they said it. What it comes to now, such as with a kind of shared that is gone, can be another one.
        .Where(w => !(row.IsUserTag && w.Item1.Field == "tag"));

    // Whatever the user decides about it settles that its lines don't add up. Marked as reviewed it stays without a category, as it was shown.
    private static IEnumerable<(Entry, string?)> WithoutLostSplit(LedgerRow row, IEnumerable<(Entry Entry, string? Value)> writes)
    {
        var all = writes.ToList();
        bool Has(string field) => all.Any(w => w.Entry.Field == field);
        return Has("split") ? all : [.. all, Set<List<SplitLine>>(Assign, row.Id, "split", null), .. KeptEvent(row),
            .. Has("category") ? [] : new[] { Set(Assign, row.Id, "category", Assignment.Uncategorized) }];
    }

    public UndoStep MarkReviewed(IEnumerable<string> rowIds) => MarkReviewed(rowIds, []);

    /// <param name="byRule">Rows that go on as their rule has them, for as long as it covers them.</param>
    private UndoStep MarkReviewed(IEnumerable<string> rowIds, IReadOnlyList<LedgerRow> byRule)
    {
        var now = _store.NextStamp();
        var ids = rowIds.ToHashSet();
        // What past choices say about a row changes as the user makes new ones, and what their name says goes with the name.
        // A suggestion for one typed in goes once that is changed. Accepting it settles it.
        var guessed = Rows.Where(r => ids.Contains(r.Id) && (r.IsFromPastChoices || r.IsFromOwnName || r.IsByWhatIsHere || r is { Tx.IsByHand: true, Source: RowSource.Suggested }
            // Nor is what a plain word in the name says stored anywhere.
            || (r.Source == RowSource.Suggested && r.Suggestion?.CategoryId != r.CategoryId))).ToDictionary(r => r.Id);
        // A category that a tag only wrote down is what the user says yes to now, so from here it is a choice like any other.
        IEnumerable<(Entry, string?)> WrittenDown(string id) => new Entry(Assign, id, "category") is var category && _store.IsAsItWas(category) ? [(category, Current(category))] : [];
        return Decide(ids, id => (guessed.TryGetValue(id, out var r) ? AsItIs(r) : WrittenDown(id))
            .Append(Set<bool?>(Assign, id, "reviewed", true)), byRule.Select(r => Set(Assign, r.Id, "filed", new FiledAs(null, null, now) { IsByRule = true, IsNotPayingBack = r.IsFiledAsPartnerBefore })).ToList());
    }

    /// <summary>Does with rows what the user did with the merchant before.</summary>
    public UndoStep Choose(IEnumerable<LedgerRow> rows, PastChoice choice)
    {
        var chosen = rows.ToDictionary(r => r.Id);
        return Decide(chosen.Keys, id => Writes(chosen[id], choice with { Tag = null }));
    }

    /// <summary>
    /// Files rows the same way. For a whole merchant that takes a learned rule, so that rows that come in later
    /// go the same way. Where no rule fits the merchant alone, each row gets a decision, which is learned from too.
    /// </summary>
    /// <param name="categoryId">Null to leave the categories as they are.</param>
    /// <param name="tag">For these rows only, never for later ones: those have the tag of their category. Null to leave it to that.</param>
    /// <param name="forLater">The rows are all of their merchants, rather than some.</param>
    /// <returns>The rule that was made, if any.</returns>
    public (UndoStep Undo, string? RuleId) FileAlike(IReadOnlyList<LedgerRow> rows, string? categoryId, string? tag, bool forLater)
    {
        var writes = new List<(Entry, string?)>();
        var now = _store.NextStamp();
        var order = TopOrder(RuleKind.Category);
        string? ruleId = null;
        var learned = new List<string>();
        var ids = rows.Select(r => r.Id).ToHashSet();
        foreach (var merchant in rows.GroupBy(r => (Merchant.GroupKey(r.Tx), r.Tx.Amount < 0)))
        {
            var of = merchant.First().Tx;
            // A rule covers every amount and every month, so there is none for a merchant the user files in more than
            // one way, for a person, or when it would change rows that weren't chosen.
            var rule = forLater ? RuleFor(of, categoryId, ids) : null;
            if (rule is not null)
            {
                writes.AddRange(Writes(rule with { CategoryId = categoryId, Order = order-- }));
                ruleId = rule.Id;
            }
            // A rule doesn't change what was said about a row itself. And where only the tag is chosen, a category from
            // past choices is written down.
            foreach (var row in merchant.Where(r => rule is null || tag is not null || r.IsUserCategory || r.IsUserTag || r.IsLeftOpen || r.IsSplit))
            {
                // The rule says what these are, so they follow when it is changed.
                if (rule is not null && row is { IsUserCategory: false, IsLeftOpen: false, IsSplit: false })
                {
                    if (tag is not null)
                        writes.AddRange(Tagged(row.Id, tag, null));
                    continue;
                }
                if (categoryId is not null)
                    writes.AddRange([Set(Assign, row.Id, "category", categoryId), Set<List<SplitLine>>(Assign, row.Id, "split", null), .. KeptEvent(row)]);
                // As in SetTag: a category from past choices would otherwise fall back to what the rules say.
                else if (row is { IsFromPastChoices: true, IsSplit: false })
                {
                    writes.Add(Set(Assign, row.Id, "category", row.CategoryId));
                    learned.Add(row.Id);
                }
                if (tag is not null)
                    writes.AddRange(Tagged(row.Id, tag, null));
                writes.AddRange(categoryId is null ? TagOnly(row, now) : Decided(row.Id, now));
            }
        }
        return (CommitDecision(ids, writes, CategoriesOf(learned)), ruleId);
    }

    private static IEnumerable<(Entry, string?)> Writes(LedgerRow row, PastChoice choice)
    {
        if (!choice.IsSplit)
            return [Set(Assign, row.Id, "category", choice.CategoryId), Set(Assign, row.Id, "tag", choice.Tag), Set<List<SplitLine>>(Assign, row.Id, "split", null), .. KeptEvent(row)];
        if (choice.Split.Sum(l => l.Amount) != row.Tx.Amount)
            throw new ArgumentException("The lines must add up to the transaction.", nameof(choice));
        return [Set(Assign, row.Id, "split", choice.Split.ToList()), .. KeptEvent(row)];
    }

    public UndoStep SetNotTransfer(params IEnumerable<string> rowIds) => rowIds.ToHashSet() is var ids ? CommitDecision(ids, ids.Select(id => Set<bool?>(Assign, id, "notTransfer", true)).ToList()) : new();

    /// <summary>
    /// Whether what the user says of one payment is about those with the same description only, and not about everything that goes to that name.
    /// So it is for a person, for the user's own name, which is on savings, pocket money and plain transfers alike, and for what is put aside, as that can be to it too.
    /// </summary>
    public bool GoesByText(LedgerRow row) => Merchant.IsCounterparty(row.Tx)
        && (row.SectionId is CategoryTree.Transfers or CategoryTree.Investments || Habits.GoesByText(row.Tx, OwnNames.Select(n => new Matching.OwnName(n)), Sharing));

    // The merchant's rule, where one can be made that covers these rows and changes no others. One statement can say that it is a person where another doesn't.
    private AppRule? RuleFor(Transaction of, string? categoryId, IReadOnlySet<string> ids) =>
        categoryId is null || (OwnNames.Select(n => new Matching.OwnName(n)).ToList() is var names && Rows.Any(r => Merchant.Key(r.Tx) == Merchant.Key(of) && Habits.GoesByText(r.Tx, names, Sharing))) || Teaching.IsMixed(Rows, of, categoryId, ids)
            || Teaching.Others(Rows, of, categoryId, ids, Tree).Count > 0 ? null : Teaching.ExactRule(Rows, of, Tree);

    /// <summary>Whether <see cref="FileAlike"/> would make a rule for every merchant among these rows, so that later ones go the same way.</summary>
    public bool WouldTeach(IReadOnlyList<LedgerRow> rows, string? categoryId)
    {
        var ids = rows.Select(r => r.Id).ToHashSet();
        return rows.Count > 0 && rows.GroupBy(r => (Merchant.GroupKey(r.Tx), r.Tx.Amount < 0)).Select(g => g.First().Tx)
            .All(of => RuleFor(of, categoryId, ids) is not null);
    }

    /// <param name="events">The event of each line. Null leaves the row in the one it is in.</param>
    public UndoStep Split(LedgerRow row, List<SplitLine> lines, IReadOnlyList<string?>? events = null)
    {
        if (lines.Count < 2 || lines.Sum(l => l.Amount) != row.Tx.Amount)
            throw new ArgumentException("The lines must add up to the transaction.", nameof(lines));
        if (events is not null && events.Count != lines.Count)
            throw new ArgumentException("Each line needs its event, or null.", nameof(events));
        IEnumerable<(Entry, string?)> inEvents = events is not null ? [InEvents(row, events)] : lines.Count == row.Split.Count ? [] : KeptEvent(row);
        // Another event or kind of shared for a line isn't a new decision about the merchant, and must not outrank a rule made since.
        var isSplitSame = !row.IsFromPastChoices && lines.Select(l => (l.CategoryId, l.Tag, l.Amount)).SequenceEqual(row.Split.Select(l => (l.CategoryId, l.Tag, l.Amount)));
        if (isSplitSame)
            return Commit([.. lines.Select(l => l.Kind).SequenceEqual(row.Split.Select(l => l.Kind)) ? [] : new[] { Set(Assign, row.Id, "split", lines) }, .. inEvents]);
        return Decide([row.Id], _ => [Set(Assign, row.Id, "split", lines), .. inEvents]);
    }

    /// <summary>
    /// Makes a split transaction whole again, filed as its largest line was. It has to be filed as
    /// something: with nothing said about it, an earlier split of the same amount would split it again.
    /// </summary>
    public UndoStep Join(LedgerRow row)
    {
        if (!row.IsSplit)
            throw new ArgumentException("The transaction isn't split.", nameof(row));
        return Decide([row.Id], _ => Joined(row));
    }

    private static IEnumerable<(Entry, string?)> Joined(LedgerRow row)
    {
        var line = row.Split.MaxBy(l => Math.Abs(l.Amount))!;
        return [.. Writes(row, new PastChoice(line.CategoryId ?? Assignment.Uncategorized, line.Tag, [], 1)), Set(Assign, row.Id, "kind", line.Kind)];
    }

    // ---------------------------------------------------------------- transactions typed in

    /// <summary>Adds a transaction that is in no statement, such as cash.</summary>
    /// <param name="categoryId">Null to leave it to the rules and to Review. <see cref="Assignment.Uncategorized"/> keeps the rules out.</param>
    /// <param name="tag">Null for the tag of its category. Only with a category.</param>
    /// <param name="kind">With Shared: the kind of it, or null for the usual one of its category.</param>
    public UndoStep AddByHand(TransactionByHand typed, string? categoryId = null, string? tag = null, string? kind = null) =>
        CommitDecision([typed.Id], [.. Writes(typed), .. categoryId is null ? [] : Decided(typed.Id, _store.NextStamp()).Append(Set(Assign, typed.Id, "category", categoryId)),
            .. categoryId is null || tag is null ? [] : new[] { Set(Assign, typed.Id, "tag", tag), Set(Assign, typed.Id, "kind", kind) }], typed.ToTransaction());

    /// <summary>The tag one that is typed in gets in a category while the user says nothing about it: that of a tag rule, or the category's.</summary>
    /// <returns>With the kind it is of when it is Shared, also where it usually isn't.</returns>
    public (string? Tag, string? Kind) UsualTag(TransactionByHand typed, string categoryId)
    {
        var kind = Sharing.Resolve(Tree.DefaultKind(categoryId));
        var tag = LedgerBuilder.UsualTag(typed.ToTransaction(), categoryId, Input);
        // A kind that was deleted can have made its payments private.
        return kind == Tags.Private ? (tag == Tags.Shared ? Tags.Private : tag, Sharing.Usual?.Id) : (tag, kind);
    }

    /// <summary>
    /// Changes one that was typed in. What was said about it stays, except a split: its lines don't add up to another
    /// amount, so it becomes whole again, as with <see cref="Join"/>.
    /// </summary>
    public UndoStep ChangeByHand(TransactionByHand typed)
    {
        var isSplitGone = Stored(typed.Id).Split is not null && Rows.FirstOrDefault(r => r.Id == typed.Id) is { IsSplit: true } row && row.Tx.Amount != typed.Amount ? row : null;
        var now = _store.NextStamp();
        return CommitDecision([typed.Id], [.. Writes(typed), .. isSplitGone is null ? [] : Joined(isSplitGone).Concat(Decided(typed.Id, now))], typed.ToTransaction());
    }

    private IEnumerable<(Entry, string?)> Writes(TransactionByHand typed)
    {
        if (typed.Amount == 0)
            throw new ArgumentException("The amount can't be zero.", nameof(typed));
        return [Set(ByHand, typed.Id, Doc, new StoredByHand(Day(typed.Date), typed.What.Trim(), typed.Amount, typed.Currency) { Unknown = Read<StoredByHand>(ByHand, typed.Id, Doc)?.Unknown }),
            // It can have been deleted on another PC while it was open here.
            Set<bool?>(ByHand, typed.Id, Deleted, null)];
    }

    /// <summary>
    /// Deletes one that was typed in. What was said about it stays stored, so undoing this brings that back too. Its files are
    /// taken out with it, or they would stay for good with nothing that shows them.
    /// </summary>
    public UndoStep DeleteByHand(string id) => CommitDecision([id], [Delete(ByHand, id), .. FilesOf(id).Select(f => Set<bool?>(FileEntry, f.Id, Deleted, true))]);

    // When the lines of a split go, or make way for others, the row stays in the event the largest of them was in.
    private static IEnumerable<(Entry, string?)> KeptEvent(LedgerRow row) => !row.Events.IsPerLine ? []
        // Not by its parts: one that is paying back has none, also when another PC has split it.
        : [Set(Assign, row.Id, "event", row.IsSplit ? row.Events.Of(Enumerable.Range(0, row.Split.Count).MaxBy(i => Math.Abs(row.Split[i].Amount)), row.Split.Count) : row.Events.Of(0, 1))];

    // One name when it is the same for every line.
    private static (Entry, string?) InEvents(LedgerRow row, IReadOnlyList<string?> events) =>
        events.Distinct().Count() == 1 ? Set(Assign, row.Id, "event", events[0]) : Set(Assign, row.Id, "event", events.ToList());

    // ---------------------------------------------------------------- events

    public (UndoStep Undo, string Id) AddEvent(string name)
    {
        var id = AppRule.NewId();
        return (Commit([Set(Event, id, "name", name.Trim()), Set(Event, id, "createdAt", _store.NextStamp())]), id);
    }

    public UndoStep RenameEvent(string id, string name) => Commit([Set(Event, id, "name", name.Trim())]);

    /// <summary>Deletes an event. Its payments still name it, which comes to none, so undoing this puts them all back.</summary>
    public UndoStep DeleteEvent(string id) => Commit([Delete(Event, id)]);

    /// <summary>Makes one event of two. Payments that another PC adds to the first one later count for the second too.</summary>
    public UndoStep MergeEvent(string id, string targetId) => Commit([Set(Event, id, "into", targetId)]);

    /// <summary>
    /// Puts rows in an event, all lines of a split one. Never transfers, which are left out. It isn't a decision about the
    /// category or tag, so nothing is learned from it.
    /// </summary>
    public UndoStep SetEvent(IEnumerable<string> rowIds, string eventId)
    {
        var ids = rowIds.ToHashSet();
        return Commit(Rows.Where(r => ids.Contains(r.Id) && r.CanBeInEvent).Select(r => Set(Assign, r.Id, "event", eventId)).ToList());
    }

    /// <summary>Takes rows out of an event. A line of a split row that is in another one stays there.</summary>
    public UndoStep TakeOut(IEnumerable<string> rowIds, string eventId)
    {
        var ids = rowIds.ToHashSet();
        return Commit(Rows.Where(r => ids.Contains(r.Id) && r.Parts.Any(p => Events.Resolve(p.StoredEventId) == eventId))
            .Select(r => InEvents(r, r.Parts.Select(p => Events.Resolve(p.StoredEventId) == eventId ? null : p.StoredEventId).ToList())).ToList());
    }

    // ---------------------------------------------------------------- sharing in proportions

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Sets who costs are shared with and the first ratio, and turns Shared and Private on. Two PCs that each do it set the same one.</summary>
    /// <param name="start">Where to count who owes whom from, or null not to.</param>
    public UndoStep StartSharing(string partner, Ratio mine, OweStart? start = null) => Commit([.. start is null ? [] : StartWrites(start), Set(Setting, "sharesCosts", "value", "yes"), Set(Setting, "partner", "value", partner.Trim()),
        Set(Kind, Sharing.FirstKind, "name", Sharing.FirstName), .. NewStep(Sharing.FirstKind, null, mine, Sharing.FirstKind)]);

    // Half each, as the setup shows it. Nothing is stored or sent before the user has seen it.
    private bool _isHalfSuggested;

    private static readonly SharedKind Half = new(Sharing.FirstKind, Sharing.FirstName, [new RatioStep(Sharing.FirstKind, null, Ratio.Half)]);

    /// <summary>
    /// Half each, for the setup to show where costs are shared and no ratio is set yet. Not once there are payments: their totals would change unasked.
    /// The name stays open.
    /// </summary>
    public void SuggestSharing() => Suggest(_isHalfSuggested || (SharesCosts && !Sharing.HasRatio && HasNoPayments));

    private bool HasNoPayments => Imported.Count == 0 && StoredPartnerPayments().Count == 0;

    /// <summary>Takes the suggestion away again, as costs aren't shared after all.</summary>
    public void DropSuggestedSharing() => Suggest(false);

    private void Suggest(bool isHalf)
    {
        if (isHalf == _isHalfSuggested)
            return;
        _isHalfSuggested = isHalf;
        ForgetWorkedOut();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Stores what was suggested, once the user goes on from it or changes something about it. Not the user's own change, so Undo doesn't name it. It is as old
    /// as a default, though it goes to the other PCs: a ratio chosen on one of them wins whenever it arrives.
    /// </summary>
    public void ConfirmSuggestedSharing()
    {
        if (!_isHalfSuggested)
            return;
        _isHalfSuggested = false;
        ForgetWorkedOut();
        // A ratio or payments can have come from another PC meanwhile.
        if (StoredSharing().HasRatio || !HasNoPayments)
            return;
        List<(Entry Entry, string? Value)> writes = [Set(Kind, Sharing.FirstKind, "name", Sharing.FirstName), .. NewStep(Sharing.FirstKind, null, Ratio.Half, Sharing.FirstKind)];
        _store.Seed(writes.Select(w => (w.Entry, (string?)null)));
        Commit(writes, _ => true, isQuiet: true);
    }

    public UndoStep SetPartner(string name) => Commit([Set(Setting, "partner", "value", name.Trim())]);

    private static IEnumerable<(Entry, string?)> NewStep(string kindId, DateOnly? from, Ratio mine, string? id = null)
    {
        id ??= AppRule.NewId();
        return [Set(Step, id, "kind", kindId), Set(Step, id, "from", from is { } date ? Day(date) : null), Set(Step, id, "mine", mine.ToString()), Set<bool?>(Step, id, Deleted, null)];
    }

    /// <summary>A new ratio from a day on. One that began on that very day makes way for it.</summary>
    public UndoStep SetRatio(string kindId, DateOnly from, Ratio mine) =>
        Commit([.. StepsOn(kindId, from), .. NewStep(kindId, from, mine)]);

    // All there are for a day. Another PC can have saved one for the same day, which would come up again once the later one is gone.
    private IEnumerable<(Entry, string?)> StepsOn(string kindId, DateOnly? from, string? except = null) => _store.Ids(Step)
        .Where(id => id != except && Read<bool?>(Step, id, Deleted) != true && Read<string>(Step, id, "kind") == kindId && Read<string>(Step, id, "from") == (from is { } day ? Day(day) : null)).Select(id => Delete(Step, id));

    /// <summary>Corrects a ratio without a new step, such as the first one.</summary>
    public UndoStep CorrectRatio(RatioStep step, Ratio mine) => Commit([Set(Step, step.Id, "mine", mine.ToString())]);

    /// <summary>Corrects the latest ratio of a kind and the day it started. Without a day it holds for all payments, and the earlier ones go.</summary>
    public UndoStep CorrectRatio(SharedKind kind, DateOnly? from, Ratio mine)
    {
        var step = kind.Now;
        if (from is { } day && step.From is not null)
            return Commit([.. StepsOn(kind.Id, step.From, step.Id), Set(Step, step.Id, "from", Day(day)), Set(Step, step.Id, "mine", mine.ToString())]);
        // The first one stays, whatever another PC does meanwhile: a kind without any ratio would be gone.
        return Commit([Set(Step, kind.Steps[0].Id, "mine", mine.ToString()), .. kind.Steps.Skip(1).SelectMany(s => StepsOn(kind.Id, s.From))]);
    }

    public UndoStep MoveRatio(RatioStep step, DateOnly from) => Commit([.. StepsOn(Read<string>(Step, step.Id, "kind")!, step.From, step.Id), Set(Step, step.Id, "from", Day(from))]);

    /// <summary>Takes a ratio out of the history. The one before it holds again.</summary>
    public UndoStep RemoveRatio(RatioStep step) => Commit([.. StepsOn(Read<string>(Step, step.Id, "kind")!, step.From)]);

    public (UndoStep Undo, string Id) AddKind(string name, Ratio mine)
    {
        var id = AppRule.NewId();
        return (Commit([Set(Kind, id, "name", name.Trim()), .. NewStep(id, null, mine)]), id);
    }

    public UndoStep RenameKind(string id, string name) => Commit([Set(Kind, id, "name", name.Trim())]);

    public UndoStep SetUsualKind(string id) => Commit([Set(Setting, "usualKind", "value", id)]);

    /// <summary>Deletes a kind. Its payments still name it and come to another kind, or become private, so undoing this puts them back.</summary>
    public UndoStep DeleteKind(string id, string into) => Commit([Delete(Kind, id), Set(Kind, id, "into", into)]);

    /// <summary>The kind the shared payments of a category, with its subcategories, usually are. Null for the usual one.</summary>
    public UndoStep SetCategoryKind(string nodeId, string? kind)
    {
        // Back to usual has to be said where the category above says otherwise.
        kind ??= Tree.Find(nodeId)?.ParentId is { } parent && Tree.DefaultKind(parent) is not (null or Sharing.AsUsual) ? Sharing.AsUsual : null;
        return Commit([.. Tree.LeavesUnder(nodeId).Where(l => l.Id != nodeId).Select(l => Set(Node, l.Id, "kind", kind)), Set(Node, nodeId, "kind", kind)]);
    }

    public UndoStep SetEventKind(string eventId, string? kind) => Commit([Set(Event, eventId, "kind", kind)]);

    // ---------------------------------------------------------------- searches

    private const string Search = "search:";

    internal sealed record StoredSearch(string Name, RowSearch Search)
    {
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }
    }

    /// <summary>The searches the user keeps, by name.</summary>
    public IReadOnlyList<SavedSearch> SavedSearches => _store.Ids(Setting).Where(id => id.StartsWith(Search, StringComparison.Ordinal))
        .Select(id => (Id: id, Stored: Read<StoredSearch>(Setting, id, "value"))).Where(s => s.Stored is { Name: not null, Search: not null })
        .Select(s => new SavedSearch(s.Id, s.Stored!.Name, s.Stored.Search)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();

    /// <summary>Keeps a search. One of the same name makes way for it.</summary>
    public UndoStep SaveSearch(string name, RowSearch search)
    {
        var id = SavedSearches.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))?.Id ?? Search + AppRule.NewId();
        return Commit([Set(Setting, id, "value", new StoredSearch(name.Trim(), search with { Text = search.Text.Trim() }) { Unknown = Read<StoredSearch>(Setting, id, "value")?.Unknown })]);
    }

    public UndoStep DeleteSearch(string id) => Commit([Set<string>(Setting, id, "value", null)]);

    // ---------------------------------------------------------------- who owes whom

    private static string? Money(decimal? amount) => amount?.ToString(CultureInfo.InvariantCulture);

    /// <param name="start">Null to count nothing. Without a currency, as before the first statement, it goes by the one the statements bring.</param>
    // All three are written also when they stay the same, as they belong together: or what two PCs say would be mixed, and one that only
    // settles the currency of an earlier start (SettleOweCurrency) would win.
    public UndoStep SetOweStart(OweStart? start) => Commit(StartWrites(start), _ => false, alsoUnchanged: _ => true);

    private static (Entry, string?)[] StartWrites(OweStart? start) =>
        [Set(Setting, "oweFrom", "value", start is null ? null : Day(start.From)), Set(Setting, "oweStart", "value", start is { Owed: not 0 } ? Money(start.Owed) : null), Set(Setting, "oweCurrency", "value", start?.Currency)];

    /// <summary>
    /// Takes payments out of everything, such as one the bank has twice in its export, or brings them back. They stay stored, so
    /// importing the statement again doesn't add them again.
    /// </summary>
    public UndoStep SetLeftOut(IEnumerable<string> rowIds, bool isLeftOut)
    {
        if (isLeftOut)
            // The other version can still name another payment, of before the two were paired. That one stays out as well.
            return CommitDecision(rowIds.ToHashSet(), rowIds.SelectMany(id => (Covered.GetValueOrDefault(id) ?? []).Where(brief => SaidLeftOut(brief) is null).Prepend(id).Select(row => (Id: row, Said: id)))
                .Select(c => Set(Assign, c.Id, "leftOut", c.Said)).ToList());
        // Everywhere it is stored, also with a row that isn't here now: its statement can be imported again. Nothing says "not left
        // out", as that would hold against whatever the row stands for later.
        var said = rowIds.SelectMany(id => LeftOutBy[id]).ToHashSet();
        // The other version is told first, so that Undo leaves the payment out there too when an import is taken back in between.
        var passOn = LeftOutToPassOn().Where(c => said.Contains(c.Said)).Select(c => Set(Assign, c.To, "leftOut", c.Said)).ToList();
        if (passOn.Count > 0)
            CommitQuietly(passOn);
        var back = _assignments.Where(a => a.Value.LeftOut is { } of && said.Contains(of)).Select(a => a.Key).ToHashSet();
        return CommitDecision(back, back.Select(id => Set<string>(Assign, id, "leftOut", null)).ToList(), LeftOut.Where(t => back.Contains(t.Id)));
    }

    /// <summary>Whether rows are the two paying each other back. What the user says of a row beats the name.</summary>
    /// <param name="payee">The partner's name at the bank, when this is how the app gets to know it.</param>
    /// <param name="isSure">From now on, money from and to that name is paying back without asking.</param>
    public UndoStep SetPayingBack(IEnumerable<string> rowIds, bool isPayingBack, string? payee = null, bool isSure = false) =>
        rowIds.ToHashSet() is var ids ? CommitDecision(ids, [.. ids.Select(id => Set<bool?>(Assign, id, "paysBack", isPayingBack)), .. payee is null ? [] : new[] { Set(Setting, "payee", "value", payee.Trim()) }, .. isSure ? new[] { Set(Setting, "payeeIsSure", "value", payee?.Trim() ?? Sharing.Payee) } : []]) : new();

    public UndoStep SetPayee(string? name) => CommitDecision([], [Set(Setting, "payee", "value", name?.Any(char.IsLetterOrDigit) == true ? name.Trim() : null)]);

    public UndoStep SetPayeeSure(bool isSure) => CommitDecision([], [Set(Setting, "payeeIsSure", "value", isSure ? Sharing.Payee : null)]);

    /// <remarks>What was said under the name a card had before stays, as it is about other cards too, and another PC can be changing one of those.</remarks>
    public UndoStep SetJoint(string bank, string account, bool isJoint)
    {
        var isCard = bank == SebCsvParser.Name && SebCsvParser.IsCard(account);
        var joint = Set(Setting, $"{Joint}{bank}|{account}", "value", isJoint ? "yes" : null);
        // Both are written each time, or an older choice from another PC could still come in beside this one.
        return isCard ? Commit([joint, Set(Setting, $"{Mine}{bank}|{account}", "value", isJoint ? null : "yes")], _ => false, alsoUnchanged: _ => true) : Commit([joint]);
    }

    /// <summary>What an account is for. One that was marked both ways counts both ways, and is called joint. While nothing is shared, joint isn't mentioned, but stays stored.</summary>
    public AccountRole RoleOf(string bank, string account, string? number) =>
        Sharing.JointAccounts.Contains((bank, account)) ? AccountRole.Joint : number is not null && InvestingAccounts.ContainsKey(number) ? AccountRole.Investing : AccountRole.Mine;

    /// <param name="number">The account's number, where that says which account it is. Without it, it can't be for investing.</param>
    public UndoStep SetRole(string bank, string account, string? number, AccountRole role)
    {
        var isMarked = number is not null && InvestingAccounts.ContainsKey(number);
        // Nothing changes when it can't be done, or the account would lose the role it has.
        if (role == RoleOf(bank, account, number) || (role == AccountRole.Investing && !isMarked && (number is null || InvestingLeaf is null)))
            return new UndoStep();
        var undo = Sharing.JointAccounts.Contains((bank, account)) != (role == AccountRole.Joint) ? SetJoint(bank, account, role == AccountRole.Joint) : null;
        // The category it had stays, where it is marked already.
        return number is null || isMarked == (role == AccountRole.Investing) ? undo ?? new UndoStep()
            : After(undo, () => SetInvestingAccounts(new Dictionary<string, string?> { [number] = role == AccountRole.Investing ? InvestingLeaf : null }));
    }

    /// <summary>Where money counts that goes to an account newly marked for investing: Securities, or the first under Investments where the user deleted or moved that. Null when nothing is left there.</summary>
    public string? InvestingLeaf => Tree.LeavesUnder(CategoryTree.Investments).OrderBy(l => l.Id != CategoryTree.Securities).FirstOrDefault()?.Id;

    /// <summary>Account numbers that several imported accounts have, also those whose payments are left out. None of them can be for investing.</summary>
    public IReadOnlySet<string> SharedNumbers => AccountSeen.SharedNumbers(Imported);

    /// <summary>Every account that is or could be for investing.</summary>
    public IReadOnlyList<AccountSeen> AccountsSeen => AccountSeen.All(Rows, InvestingAccounts, SharedNumbers);

    /// <summary>Adds something the partner paid, or changes it when there is one with its id.</summary>
    public UndoStep SavePartnerPayment(PartnerPayment payment)
    {
        if (payment.Amount <= 0)
            throw new ArgumentException("The amount must be above zero.", nameof(payment));
        return Commit([Set(Paid, payment.Id, "date", Day(payment.Date)), Set(Paid, payment.Id, "what", payment.What.Trim()), Set<decimal?>(Paid, payment.Id, "amount", payment.Amount),
            Set(Paid, payment.Id, "kind", payment.KindId), Set(Paid, payment.Id, "category", payment.CategoryId), Set(Paid, payment.Id, "currency", payment.Currency),
            // It can have been deleted on another PC while it was open here.
            Set<bool?>(Paid, payment.Id, Deleted, null)]);
    }

    public UndoStep DeletePartnerPayment(string id) => Commit([Delete(Paid, id)]);

    /// <summary>Marks that the two are even on a day, with what was owed at the end of it.</summary>
    public UndoStep SettleUp(DateOnly date, decimal owed, bool isLetGo)
    {
        var currency = Sharing.Start?.Currency ?? BaseCurrency;
        // One mark for a day: two PCs can each say the same of one debt before they sync, and it was settled only once.
        // What is settled later that day is added to it.
        var id = $"{Day(date)} {currency}";
        var already = SettleMarks.FirstOrDefault(m => m.Id == id);
        // All of it and the part let go are one value, or the latest of each could come from two PCs and not fit together.
        var amounts = FormattableString.Invariant($"{(already?.Amount ?? 0) + owed} {(already?.LetGo ?? 0) + (isLetGo ? owed : 0)}");
        return Commit([Set(Settled, id, "date", Day(date)), Set(Settled, id, "amounts", amounts), Set(Settled, id, "currency", currency), Set<bool?>(Settled, id, Deleted, null)]);
    }

    public UndoStep RemoveSettleMark(string id) => Commit([Delete(Settled, id)]);

    // ---------------------------------------------------------------- payments that repeat

    /// <summary>Says that a payment comes again at this interval, so it and the ones like it are listed even if the app saw no pattern.</summary>
    /// <remarks>Replaces whatever was said about the other payments of the run it is in.</remarks>
    public UndoStep MarkRepeating(LedgerRow row, RepeatInterval every, bool varies = false) => SetRepeats(row, varies ? $"{every} {RepeatPayments.Varying}" : every.ToString(), Repeats.Of(row));

    /// <summary>Says that a run isn't one. Payments that join it later are covered as well.</summary>
    public UndoStep TurnDown(RepeatPayment payment) => SetRepeats(payment.Latest.Rows[0], $"{RepeatPayments.No} {payment.Every}{(payment.Varies ? $" {RepeatPayments.Varying}" : "")}", payment);

    /// <summary>The same for one that was paid once and isn't found as a run yet.</summary>
    public UndoStep TurnDown(LedgerRow row, RepeatInterval every) => SetRepeats(row, $"{RepeatPayments.No} {every}", null);

    /// <summary>Leaves it to the app again.</summary>
    public UndoStep ForgetRepeats(RepeatPayment payment) => SetRepeats(payment.Latest.Rows[0], null, payment);

    private UndoStep SetRepeats(LedgerRow row, string? value, RepeatPayment? run) => OnRun("repeats", row, value, run);

    // One value for a run is on one of its payments. The others say nothing, or an older word could win later.
    private UndoStep OnRun(string field, LedgerRow row, string? value, RepeatPayment? run) =>
        Commit([.. (run?.Rows ?? []).Where(r => r.Id != row.Id).Select(r => Set<string>(Assign, r.Id, field, null)), Set(Assign, row.Id, field, value)]);

    /// <summary>The latest payment was the last one. Another one after it brings the run back by itself.</summary>
    public UndoStep EndRepeats(RepeatPayment payment) => OnRun("repeatEnds", payment.Latest.Rows[0], RepeatPayments.Ended, payment);

    /// <summary>It goes on, although a payment didn't come. The next one that doesn't is asked about again.</summary>
    public UndoStep KeepRepeats(RepeatPayment payment) => OnRun("repeatEnds", payment.Latest.Rows[0],
        payment.State == RepeatState.Ended ? payment.KnownUntil.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : payment.Next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), payment);

    public UndoStep SetCommitment(RepeatPayment payment, bool isCommitment) =>
        OnRun("repeatKind", payment.Latest.Rows[0], isCommitment ? RepeatPayments.CommitmentKind : RepeatPayments.SubscriptionKind, payment);

    /// <summary>Makes these the names that are one service, for regular payments only. Names that were joined before and aren't here come apart.</summary>
    public UndoStep SetSameService(string name, IEnumerable<string> others)
    {
        var now = others.Where(o => o != name).ToHashSet();
        var (stored, before) = (StoredSameService(), SameService);
        // Only what the user ticked is joined. A name that went by this one or by a ticked one stands for itself, and any
        // other stays where it was.
        string Wanted(string other) => other == name || now.Contains(other) ? name
            : before.GetValueOrDefault(other, other) is var same && (same == name || now.Contains(same)) ? other : same;
        var links = new Dictionary<string, string>(stored);
        links.Remove(name);
        foreach (var other in now)
            links[other] = name;
        // Some went by another through a name that moves now, also round in a circle. Those get a link of their own, and no
        // others are written: that would outrank what another PC said about them meanwhile.
        var after = Resolved(links);
        foreach (var other in stored.Keys.Where(o => after.GetValueOrDefault(o, o) != Wanted(o)))
        {
            links.Remove(other);
            if (Wanted(other) != other)
                links[other] = Wanted(other);
        }
        return Commit(stored.Keys.Union(links.Keys).Where(o => stored.GetValueOrDefault(o) != links.GetValueOrDefault(o))
            .Select(o => Set(Setting, SameAs + o, "value", links.GetValueOrDefault(o))).ToList());
    }

    public UndoStep KeepApart(SameServiceHint hint) => Commit([Set(Setting, ApartId(hint.Old.Key, hint.New.Key), "value", "yes")]);

    public UndoStep SetSuggestions(IEnumerable<(string RowId, Suggestion Suggestion)> suggestions) =>
        CommitQuietly(suggestions.Select(s => Set(Assign, s.RowId, "suggestion", s.Suggestion)));

    // ----------------------------------------------------------------- rules

    public UndoStep SaveRules(IEnumerable<AppRule> rules) => CommitRules(rules.SelectMany(Writes).ToList());

    /// <summary>Saves rules for later payments: one that is filed already stays as it is, with its tag. One without a category is filed all the same.</summary>
    /// <param name="deleted">Rules that go along with it, which changes nothing of those payments either.</param>
    public UndoStep SaveRulesForLater(IEnumerable<AppRule> rules, IEnumerable<string>? deleted = null)
    {
        var writes = rules.SelectMany(Writes).Concat((deleted ?? []).Select(id => Delete(RuleEntry, id))).ToList();
        var before = Rows.Where(r => !r.IsPayingBack && (r.CategoryId is not null || r.IsSplit)).ToDictionary(r => r.Id);
        // After the rules' own time, or they would beat what it says.
        var now = _store.NextStamp();
        writes.AddRange(RowsWith(writes).Where(r => before.TryGetValue(r.Id, out var was) && !was.IsUserCategory && !IsFiledAlike(was, r)).Select(r => AsFiled(before[r.Id], now)).ToList());
        // Also one that would be without a tag from now on, as its category has no usual one.
        writes.AddRange(RowsWith(writes).Where(r => !r.IsUserTag && (r.Tag is not null || (CategoryTree.HasTags(r.SectionId) && !r.IsSplit)) && before.TryGetValue(r.Id, out var was) && was.Tag is not null && was.Tag != r.Tag)
            .Select(r => Set(Assign, r.Id, "tag", before[r.Id].Tag)).ToList());
        return CommitRules(writes);
    }

    // What was filed by earlier choices stays when a rule takes those over and says nothing of the row itself.
    private UndoStep CommitRules(IReadOnlyList<(Entry Entry, string? Value)> writes, Func<Entry, bool>? keepsPlace = null, Func<Entry, bool>? alsoUnchanged = null)
    {
        var rules = writes.Select(w => w.Entry.Id).ToHashSet();
        var hidden = WithoutHiddenTags(writes);
        writes = [.. writes, .. hidden];
        var isOld = AsOldAsTheTag(hidden);
        return Commit([.. writes, .. KeptAsFiled(writes, r => !rules.Contains(r.RuleId))], e => isOld(e) || keepsPlace?.Invoke(e) == true, alsoUnchanged: alsoUnchanged);
    }

    /// <summary>
    /// Takes something out of rules: words they look for, or whole rules. What is left of one isn't a new decision of the
    /// user, so it doesn't start to outrank the choices made since.
    /// </summary>
    public UndoStep TrimRules(IEnumerable<AppRule> trimmed, IEnumerable<string> deleted) =>
        // As in Writes: what a newer version of the app has added since must not be lost.
        CommitRules(trimmed.Where(r => _rules.TryGetValue(r.Id, out var saved) && (!saved.NeedsNewerApp || r.NeedsNewerApp)).SelectMany(r => new[] { Set(RuleEntry, r.Id, Doc, r) }.Concat(SameTime(r.Id)))
            .Concat(deleted.Select(id => Delete(RuleEntry, id))).ToList(),
            // Just after the version it replaces, as the time of an older rule is worked out from that (DateOlderData).
            e => e is { Kind: RuleEntry, Field: Doc or ChangedAt }, alsoUnchanged: IsDecisionTime);

    private static bool IsDecisionTime(Entry entry) => entry is { Kind: RuleEntry, Field: ChangedAt };

    // When it was decided is written along with what is left of a rule, so an undo on another PC takes both or neither.
    private IEnumerable<(Entry, string?)> SameTime(string ruleId) => new Entry(RuleEntry, ruleId, ChangedAt) is var entry && _store.Get(entry) is { } at
        && at != System.Text.Json.JsonSerializer.Serialize(_store.StampOf(entry), Json) ? [(entry, at)] : [];

    // A rule that goes along with a change of the categories. It counts from now, or an earlier change to it that arrives late from another PC would point it
    // at a category that is gone. That is no new decision, so when it was decided stays, which for one that came with the app is before anything the user did.
    private IEnumerable<(Entry, string?)> GoesAlong(AppRule rule) =>
        [Set(RuleEntry, rule.Id, Doc, rule), new Entry(RuleEntry, rule.Id, ChangedAt) is var entry && _store.Get(entry) is { } at ? (entry, at) : Set(RuleEntry, rule.Id, ChangedAt, StateStore.SeedStamp)];

    public UndoStep DeleteRule(string id) => CommitRules([Delete(RuleEntry, id)]);

    public UndoStep ReplaceRules(RuleKind kind, IEnumerable<AppRule> rules) =>
        CommitRules(_rules.Values.Where(r => r.Kind == kind).Select(r => Delete(RuleEntry, r.Id)).Concat(rules.SelectMany(Writes)).ToList());

    /// <summary>An order that puts a rule above every other of its kind.</summary>
    public double TopOrder(RuleKind kind) => _rules.Values.Where(r => r.Kind == kind).Select(r => r.Order).DefaultIfEmpty(1).Min() - 1;

    /// <summary>Puts a kind's rules in the given order.</summary>
    public UndoStep Reorder(IReadOnlyList<string> ruleIds)
    {
        var writes = ruleIds.Select((id, i) => Set<double?>(RuleEntry, id, "order", i)).ToList();
        return Commit([.. writes, .. WithoutHiddenTags(writes)]);
    }

    // Saving a rule as it was isn't a new decision, so it leaves what was learned since alone.
    private IEnumerable<(Entry, string?)> Writes(AppRule rule) => _rules.TryGetValue(rule.Id, out var saved) && AsFiled(saved).SameAs(rule)
        || saved is { NeedsNewerApp: true } && !rule.NeedsNewerApp // Arrived while an older version of it was being edited here.
        ? [Set<bool?>(RuleEntry, rule.Id, Deleted, null)] :
        [Set(RuleEntry, rule.Id, Doc, rule), Set(RuleEntry, rule.Id, ChangedAt, _store.NextStamp()), Set<double?>(RuleEntry, rule.Id, "order", rule.Order), Set<bool?>(RuleEntry, rule.Id, Deleted, null)];

    // ------------------------------------------------------------ categories

    /// <summary>Adds a category, with a subcategory of the same name so it can be used at once, or a subcategory.</summary>
    /// <param name="isForNow">It is for something the user is still being asked about, and not among the <see cref="Changes"/> until
    /// <see cref="After"/> makes it part of that, or <see cref="Confirm"/> says that it stays.</param>
    public (UndoStep Undo, string Id) AddNode(string parentId, string name, bool isForNow = false, string? icon = null)
    {
        var id = AppRule.NewId();
        var order = Tree.Children(parentId).Select(c => c.Order).DefaultIfEmpty(-1).Max() + 1;
        var writes = NodeWrites(new CategoryNode(id, parentId, name.Trim(), order)).ToList();
        if (CategoryTree.IsSection(parentId))
            writes.AddRange(NodeWrites(new CategoryNode(AppRule.NewId(), id, name.Trim(), 0)));
        if (icon is not null)
            writes.Add(Set(Node, id, "icon", icon));
        return (isForNow ? CommitQuietly(writes) : Commit(writes), id);
    }

    /// <param name="icon">From <see cref="CategoryIcons.Library"/> or an emoji. Null for the usual one.</param>
    public UndoStep SetIcon(string id, string? icon) => Commit([Set(Node, id, "icon", icon)]);

    public UndoStep RenameNode(string id, string name) => Commit([Set(Node, id, "name", name.Trim()), .. RulesByName(id)], _ => false, alsoUnchanged: IsDecisionTime);

    // Rules that file here only because of the name and the place, which are about to change: from now on they say so themselves.
    private IEnumerable<(Entry, string?)> RulesByName(string nodeId) =>
        RulesUnder(nodeId).Where(r => _rules[r.Id].CategoryId != r.CategoryId).SelectMany(GoesAlong).ToList();

    public UndoStep SetDefaultTag(string id, string? tag) => Commit([Set(Node, id, "tag", tag)]);

    public UndoStep SetDefaultTags(IEnumerable<(string Id, string? Tag)> tags) => Commit(tags.Select(t => Set(Node, t.Id, "tag", t.Tag)));

    /// <summary>What the subcategories of a category are usually tagged: all of them, or only those added from now on.</summary>
    public UndoStep SetUsualTag(string categoryId, string tag, bool alsoExisting) =>
        Commit(UsualTag(categoryId, tag, alsoExisting).ToList());

    /// <summary>The same for several categories, with all their subcategories.</summary>
    public UndoStep SetUsualTags(IEnumerable<(string CategoryId, string Tag)> tags) =>
        Commit(tags.SelectMany(t => UsualTag(t.CategoryId, t.Tag, alsoExisting: true)).ToList());

    // A subcategory that went along with its category until now keeps what it had. Without one it stays without.
    private IEnumerable<(Entry, string?)> UsualTag(string categoryId, string tag, bool alsoExisting) =>
        Tree.Children(categoryId).Where(c => alsoExisting || c.DefaultTag is null)
            .Select(c => Set(Node, c.Id, "tag", alsoExisting ? tag : Tree.DefaultTag(c.Id) ?? Tags.Depends))
            .Append(Set(Node, categoryId, "tag", tag));

    /// <summary>Puts a node under another parent of the same level. Where it is shown there goes by its name.</summary>
    public UndoStep MoveNode(string id, string parentId)
    {
        if (Tree.Find(id)?.ParentId == parentId)
            return new UndoStep();
        (Entry, string?)[] writes = [Set(Node, id, "parent", parentId), Set<double?>(Node, id, "order", Tree.Children(parentId).Select(c => c.Order).DefaultIfEmpty(-1).Max() + 1), .. RulesByName(id)];
        return CommitStored(writes);
    }

    /// <summary>
    /// Merges a subcategory into another, or a category into another: its rows and rules follow.
    /// Subcategories both categories have are merged too; the rest move over.
    /// </summary>
    public UndoStep MergeInto(string id, string targetId)
    {
        var redirect = new Dictionary<string, string?>();
        var writes = new List<(Entry, string?)>();
        if (Tree.Leaf(id) is not null)
        {
            redirect[id] = targetId;
        }
        else
        {
            var existing = Tree.Children(targetId).ToDictionary(c => c.Name, c => c.Id, StringComparer.OrdinalIgnoreCase);
            var order = Tree.Children(targetId).Select(c => c.Order).DefaultIfEmpty(0).Max();
            redirect[id] = targetId;
            foreach (var child in Tree.Children(id))
            {
                if (existing.TryGetValue(child.Name, out var same))
                    redirect[child.Id] = same;
                else
                    writes.AddRange([Set(Node, child.Id, "parent", targetId), Set<double?>(Node, child.Id, "order", ++order), .. RulesByName(child.Id)]);
            }
        }
        writes.AddRange(Redirect(redirect, keepRules: true));
        writes.AddRange(redirect.Keys.Select(k => Delete(Node, k)));
        return CommitStored(writes);
    }

    /// <summary>
    /// Deletes a category or subcategory. Its rows go to <paramref name="targetLeafId"/>, or become
    /// Uncategorized when that is null. Its rules go there too, or are deleted.
    /// </summary>
    public UndoStep DeleteNode(string id, string? targetLeafId, bool keepRules)
    {
        var gone = Tree.LeavesUnder(id).Select(l => l.Id).Append(id).Distinct().ToList();
        var writes = Redirect(gone.ToDictionary(g => g, _ => targetLeafId), keepRules).ToList();
        writes.AddRange(gone.Select(g => Delete(Node, g)));
        // With its rules gone nothing would file their rows any more, and the user was asked where they should go.
        var refiled = keepRules ? [] : Rows.Where(r => !r.IsUserCategory && r.Source is RowSource.Rule or RowSource.Learned && r.CategoryId is not null && gone.Contains(r.CategoryId))
            .Select(r => Set(Assign, r.Id, "category", targetLeafId ?? Assignment.Uncategorized)).ToList();
        return CommitStored(writes, refiled);
    }

    public IEnumerable<LedgerRow> RowsUnder(string nodeId)
    {
        var leaves = Tree.LeavesUnder(nodeId).Select(l => l.Id).ToHashSet();
        return Rows.Where(r => r.Parts.Any(p => p.CategoryId is not null && leaves.Contains(p.CategoryId)));
    }

    /// <summary>What the partner paid for something filed here.</summary>
    public int PartnerPaymentsUnder(string nodeId)
    {
        var leaves = Tree.LeavesUnder(nodeId).Select(l => l.Id).ToHashSet();
        return StoredPartnerPayments().Count(p => p.CategoryId is not null && leaves.Contains(p.CategoryId));
    }

    public IEnumerable<AppRule> RulesUnder(string nodeId)
    {
        var leaves = Tree.LeavesUnder(nodeId).Select(l => l.Id).ToHashSet();
        return Rules.Where(r => r.Kind == RuleKind.Category && r.CategoryId is not null && leaves.Contains(r.CategoryId));
    }

    // Everything that names a category on its way out, pointed at its replacement.
    private IEnumerable<(Entry, string?)> Redirect(Dictionary<string, string?> to, bool keepRules)
    {
        string? New(string? id) => id is not null && to.TryGetValue(id, out var target) ? target : id;
        bool Goes(string? id) => id is not null && to.ContainsKey(id);

        // As stored, so also for a version of a row that isn't shown: it comes back when the other's import is undone.
        foreach (var (id, a) in _assignments)
        {
            if (Goes(a.Category))
                yield return Set(Assign, id, "category", New(a.Category) ?? Assignment.Uncategorized);
            if (a.Suggestion is { } s && Goes(s.CategoryId))
                yield return Set(Assign, id, "suggestion", New(s.CategoryId) is { } target ? s with { CategoryId = target } : null);
            if (a.Split is { } split && split.Any(l => Goes(l.CategoryId)))
                yield return Set(Assign, id, "split", split.Select(l => l with { CategoryId = New(l.CategoryId) }).ToList());
            if (a.Filed is { } filed && (Goes(filed.CategoryId) || filed.Split?.Any(l => Goes(l.CategoryId)) == true))
                yield return Set(Assign, id, "filed", filed with { CategoryId = New(filed.CategoryId) ?? (filed.Split is null ? Assignment.Uncategorized : null), Split = filed.Split?.Select(l => l with { CategoryId = New(l.CategoryId) }).ToList() });
        }

        // What the partner paid, also while sharing is off or where it was deleted and can come back.
        foreach (var id in _store.Ids(Paid))
        {
            if (Read<string>(Paid, id, "category") is { } category && Goes(category))
                yield return Set(Paid, id, "category", New(category));
        }

        // Without another place for it, what is put there counts as securities.
        foreach (var (number, account) in InvestingAccounts.Where(a => Goes(a.Value.CategoryId) && New(a.Value.CategoryId) is not null))
            yield return Set(Setting, Investing + number, "value", account with { CategoryId = New(account.CategoryId)! });

        foreach (var saved in SavedSearches.Where(s => Goes(s.Search.CategoryId)))
            yield return Set(Setting, saved.Id, "value", Read<StoredSearch>(Setting, saved.Id, "value")! with { Search = saved.Search with { CategoryId = New(saved.Search.CategoryId) ?? RowSearch.None } });

        foreach (var rule in Rules)
        {
            if (rule.Kind == RuleKind.Category && Goes(rule.CategoryId))
            {
                if (keepRules)
                {
                    foreach (var write in GoesAlong(rule with { CategoryId = New(rule.CategoryId) }))
                        yield return write;
                }
                else
                    yield return Delete(RuleEntry, rule.Id);
            }
            if (rule.Conditions.Any(c => c.Field == RuleFields.Category && c.Values.Any(Goes)))
            {
                var conditions = rule.Conditions.Select(c => c.Field != RuleFields.Category ? c
                    : c with { Values = c.Values.Select(New).OfType<string>().Distinct().ToList() }).ToList();
                if (conditions.Any(c => c.Values.Count == 0))
                {
                    yield return Delete(RuleEntry, rule.Id);
                    continue;
                }
                foreach (var write in GoesAlong(rule with { Conditions = conditions }))
                    yield return write;
            }
        }
    }

    private static IEnumerable<(Entry, string?)> NodeWrites(CategoryNode node) =>
        [Set(Node, node.Id, "name", node.Name), Set(Node, node.Id, "parent", node.ParentId), Set<double?>(Node, node.Id, "order", node.Order)];

    // --------------------------------------------------------------- imports

    public UndoStep AddImport(ImportRecord record, IEnumerable<Transaction> transactions)
    {
        var writes = transactions.SelectMany(t => new[] { Set(KindOf(t), t.Id, Doc, StoredTransaction.From(t) with { Unknown = Read<StoredTransaction>(KindOf(t), t.Id, Doc)?.Unknown }), Set<bool?>(KindOf(t), t.Id, Deleted, null) })
            .Append(Set(Import, record.Id, Doc, record)).Append(Set<bool?>(Import, record.Id, Deleted, null)).ToList();
        // More payments can make an amount one that repeats within a month. What was filed by it stays, as with a decision.
        return CommitQuietly([.. writes, .. KeptAsFiled(writes, _ => true)]);
    }

    /// <summary>What has to be written along with a change so that rows filed by earlier choices, and not in review any more, stay as they are.</summary>
    /// <param name="counts">Whether what the change makes of a row is only a side effect of it.</param>
    private List<(Entry, string?)> KeptAsFiled(IReadOnlyList<(Entry, string?)> writes, Func<LedgerRow, bool> counts)
    {
        var filed = Rows.Where(r => r is { IsFromPastChoices: true, NeedsReview: false } && !InReview.Contains(r.Id)).ToDictionary(r => r.Id);
        if (filed.Count == 0)
            return [];
        var now = _store.NextStamp();
        return RowsWith(writes).Where(r => filed.TryGetValue(r.Id, out var was) && IsToKeep(was, r) && counts(r)).Select(r => AsFiled(filed[r.Id], now)).ToList();
    }

    private static string KindOf(Transaction t) => t.IsBrief ? BriefTx : Tx;

    public UndoStep SaveFormat(string id, CsvFormat format)
    {
        (Entry, string?)[] writes = [Set(Format, id, Doc, format), Set<bool?>(Format, id, Deleted, null)];
        // A new one is part of importing the file it was made for.
        return _formats.ContainsKey(id) ? Commit(writes) : CommitQuietly(writes);
    }

    public UndoStep DeleteFormat(string id) => Commit([Delete(Format, id)]);

    private static (Entry, string?) Delete(string kind, string id) => Set<bool?>(kind, id, Deleted, true);
}
