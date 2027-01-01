using System.Globalization;
using FinanceTracker.Models;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Ledger;

/// <summary>What filed a row. OwnAccount: the statement names another account of the user on the other side.</summary>
public enum RowSource { None, Rule, Learned, Suggested, You, OwnAccount }

/// <summary>One line of a split transaction.</summary>
public sealed record SplitLine(string? CategoryId, string? Tag, decimal Amount)
{
    /// <summary>The kind of shared the user chose, or null for the usual one.</summary>
    public string? Kind { get; set; }

    /// <summary>What a newer version of the app, on another PC, put in the line that this one doesn't know. Kept and written back.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }
}

/// <summary>
/// The event a row names: one for all of it, or one for each line of a split. It is one value, apart from the split itself,
/// so a change of either can be undone or come from another PC without touching the other.
/// </summary>
public sealed class EventNames(IReadOnlyList<string?> names)
{
    public static readonly EventNames None = new([]);

    public IEnumerable<string> All => names.OfType<string>();

    public int Count => names.Count;

    /// <summary>Whether lines are told apart.</summary>
    public bool IsPerLine => names.Count > 1;

    /// <summary>What one line names. Where another PC has split the row into other lines since, only what all of them named still says something.</summary>
    public string? Of(int line, int lines) => names.Count == lines ? names[line] : names.Distinct().Count() == 1 ? names[0] : null;
}

/// <summary>A category or a split that the app worked out, kept when what it goes by changes, so that a month that is done stays as it was.</summary>
/// <param name="At">When, in the store's clock. A rule saved later outranks it.</param>
public sealed record FiledAs(string? CategoryId, List<SplitLine>? Split, string At)
{
    /// <summary>A rule filed it and the user accepted that. While a rule covers the row, that one says what it is, and no past choice. So it names no category itself.</summary>
    public bool IsByRule { get; set; }

    /// <summary>It was like an earlier payment with the partner that wasn't paying back. Accepted so, it isn't either, whatever becomes of that one.</summary>
    public bool IsNotPayingBack { get; set; }

    /// <summary>What a newer version of the app, on another PC, put in it that this one doesn't know. Kept and written back.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }
}

/// <summary>What the user, or the Suggested step, has said about a row. What the rules say is not stored: they are applied afresh.</summary>
public sealed record Assignment
{
    public static readonly Assignment None = new();

    /// <summary>The category of a row the user wants Uncategorized, which is not the same as having said nothing.</summary>
    public const string Uncategorized = "-";

    public string? Category { get; init; }
    public string? Tag { get; init; }

    /// <summary>With a Shared tag: the kind the user chose, or null for the usual one.</summary>
    public string? Kind { get; init; }

    /// <summary>Whether the user said this is, or isn't, the two who share paying each other back. Null when nothing was said.</summary>
    public bool? PaysBack { get; init; }

    /// <summary>The user left the payment out of everything: the id of the row this was said of, which can be its other version.</summary>
    public string? LeftOut { get; init; }
    public bool Reviewed { get; init; }

    /// <summary>How the row was filed after past choices, when one of those changed later. It counts only while the user says nothing about the row itself.</summary>
    public FiledAs? Filed { get; init; }

    /// <summary>The <see cref="DecidedAt"/> of a decision that wasn't about the category: that was only written down as it was.</summary>
    public string KeptAt { get; init; } = "";

    /// <summary>The user answered "Not a transfer".</summary>
    public bool NotTransfer { get; init; }
    public Suggestion? Suggestion { get; init; }
    public List<SplitLine>? Split { get; init; }

    /// <summary>The event the user put the row in.</summary>
    public EventNames Events { get; init; } = EventNames.None;

    /// <summary>Whether the user said this is a payment that repeats: an interval, or <see cref="RepeatPayments.No"/>.</summary>
    public string? Repeats { get; init; }

    /// <summary>On the latest payment of a run: that it was the last one, or the date up to which a missing one means nothing.</summary>
    public string? RepeatEnds { get; init; }

    /// <summary>Whether the user put its run among the subscriptions or the commitments.</summary>
    public string? RepeatKind { get; init; }

    /// <summary>When the user last said something about the row, in the store's clock.</summary>
    public string DecidedAt { get; init; } = "";

    /// <summary>When the user last said the category. Another tag or a yes to the row moves <see cref="DecidedAt"/> alone.</summary>
    public string CategoryAt { get; init; } = "";
}

/// <summary>An amount under one category and tag: a whole transaction, or one line of a split one.</summary>
/// <param name="EventId">The event it belongs to, never one that is gone. Transfers have none.</param>
public sealed record LedgerPart(LedgerRow Row, string? CategoryId, string? SectionId, string? Tag, decimal Amount, string? EventId = null)
{
    /// <summary>The event it was put in, as stored. That one can be deleted or merged by now, and be back after an undo, so this is what is written on.</summary>
    public string? StoredEventId { get; init; }

    /// <summary>The kind of a shared part. Null when it isn't shared, or no ratio is set.</summary>
    public string? KindId { get; init; }

    /// <summary>All of it, also where <see cref="Amount"/> is only the user's share.</summary>
    public decimal Whole => WholeAmount ?? Amount;
    internal decimal? WholeAmount { get; init; }

    /// <summary>All of it as the bank has it, also where the amounts here are converted into the currency of the totals.</summary>
    public decimal Original => OriginalAmount ?? Whole;
    internal decimal? OriginalAmount { get; init; }

    /// <summary>What was made of the whole transaction, where its amounts here are converted. Its <see cref="Row"/> is the one that isn't.</summary>
    public Conversion? Converted { get; init; }

    /// <summary>What the amounts here are in.</summary>
    public string Currency => Converted?.Currency ?? Row.Tx.Currency;
}

/// <summary>A transaction with everything worked out about it.</summary>
public sealed class LedgerRow
{
    public required Transaction Tx { get; init; }
    public string Id => Tx.Id;

    /// <summary>The subcategory, or null for Uncategorized.</summary>
    public string? CategoryId { get; init; }
    public string? SectionId { get; init; }
    public string? Tag { get; internal set; }
    public RowSource Source { get; init; }
    public Confidence Confidence { get; init; } = Confidence.High;

    /// <summary>Which rule matched, or why this was suggested.</summary>
    public string Reason { get; init; } = "";
    public string RuleName { get; init; } = "";
    public string TagRuleName { get; init; } = "";

    /// <summary>The rule that gave the category, and when it was last saved.</summary>
    public string RuleId { get; init; } = "";
    public string RuleChangedAt { get; init; } = "";

    /// <summary>Money back, filed by the rule for the payments as no rule is about it itself.</summary>
    public bool IsRefundByRule { get; init; }
    public string DecidedAt { get; init; } = "";

    /// <summary>The user chose a tag and nothing else, so the category was only written down as it was. It teaches nothing.</summary>
    public bool IsKept { get; init; }

    public bool IsUserCategory { get; init; }
    public bool IsUserTag { get; init; }
    public bool IsReviewed { get; init; }
    public Suggestion? Suggestion { get; init; }
    public IReadOnlyList<SplitLine> Split { get; init; } = [];

    /// <summary>What the user put it in, as stored: also while the row can't be in an event, or when that one is gone.</summary>
    public EventNames Events { get; init; } = EventNames.None;

    /// <summary>What the user said about it repeating, as in <see cref="Assignment.Repeats"/>.</summary>
    public string? Repeats { get; init; }
    public string? RepeatEnds { get; init; }
    public string? RepeatKind { get; init; }

    /// <summary>The events its parts belong to: at most one, unless it is split.</summary>
    public IReadOnlyList<string> EventIds => Parts.Select(p => p.EventId).OfType<string>().Distinct().ToList();

    /// <summary>Whether any of it can be in an event. Money between the user's own accounts isn't spent on anything.</summary>
    public bool CanBeInEvent => Parts.Any(p => p.SectionId != CategoryTree.Transfers);

    /// <summary>Up to three things the user did with this merchant before, the likeliest first, to choose from.</summary>
    public IReadOnlyList<PastChoice> PastChoices { get; init; } = [];

    /// <summary>Filed by the user's past choices. Not stored, so accepting such a row has to write down what it says.</summary>
    public bool IsFromPastChoices { get; init; }
    /// <summary>Whether it counts the same in every total: category, tag and split.</summary>
    public bool IsFiledLike(LedgerRow other) => CategoryId == other.CategoryId && Tag == other.Tag && Split.SequenceEqual(other.Split);

    /// <summary>Whether nothing that the user can see of it is different, such as its category, its event or that it needs review.</summary>
    public bool LooksLike(LedgerRow other) => IsFiledLike(other) && Parts.Select(p => (p.EventId, p.KindId, p.SectionId)).SequenceEqual(other.Parts.Select(p => (p.EventId, p.KindId, p.SectionId)))
        && (IsPayingBack, IsReviewed, NeedsReview, Repeats, RepeatEnds, RepeatKind) == (other.IsPayingBack, other.IsReviewed, other.NeedsReview, other.Repeats, other.RepeatEnds, other.RepeatKind);

    public bool IsSplit => Split.Count > 0;

    /// <summary>The number of the account it is in, also where its own statement leaves it out. "" when nothing says it.</summary>
    public string AccountNumber { get; internal set; } = "";

    /// <summary>The user marked that account as being for investing, however this row is filed.</summary>
    public bool IsAccountForInvesting { get; internal set; }

    /// <summary>Filed by what the user said of an account that is for investing.</summary>
    public bool IsByInvestingAccount { get; init; }

    /// <summary>It is in the statement of such an account. What happens there was counted when the money went in, so it is in no total.</summary>
    public bool IsInsideInvesting => IsByInvestingAccount && IsTransfer;

    /// <summary>Filed as a transfer by the user's name alone, which goes when the name is changed.</summary>
    public bool IsFromOwnName { get; init; }

    /// <summary>Filed as a transfer by which other payments and names there are, which can change. Approving it writes it down.</summary>
    public bool IsByWhatIsHere { get; init; }

    /// <summary>The category the user chose no longer exists, such as one deleted on another PC.</summary>
    public bool LostCategory { get; init; }

    /// <summary>
    /// Typed in, and split into lines that don't add up to it any more: one PC changed the amount while another one split it. Neither is
    /// wrong by itself, so the user decides again.
    /// </summary>
    public bool HasLostSplit { get; init; }

    /// <summary>No rule covers it, nobody has decided, and nothing is suggested yet: what a model is for.</summary>
    public bool LacksSuggestion => this is { CategoryId: null, IsSplit: false, RuleName: "", IsReviewed: false, IsLeftOpen: false, IsPayingBack: false, Suggestion: null };

    /// <summary>The user decided about this row and it ended up Uncategorized, so no rule or suggestion may step in.</summary>
    public bool IsLeftOpen { get; init; }

    /// <summary>
    /// Money between the two who share, which is neither income nor spending. It has no parts, so it is in no total, and
    /// its category is kept for when the user takes this back.
    /// </summary>
    public bool IsPayingBack { get; private set; }

    /// <summary>From or to the partner, with the description of an earlier one that the user filed as income or spending. So it is no paying back either.</summary>
    internal bool IsPartnerLikeBefore { get; set; }

    /// <summary>It was filed the way of that one, and nothing about it is open.</summary>
    internal bool IsFiledAsPartnerBefore => IsPartnerLikeBefore && !IsPayingBack && !IsTransfer && !NeedsReview;

    /// <summary>Paid by the partner and typed in by the user. It is in no statement, and so not among <see cref="Storage.Workspace.Rows"/>.</summary>
    public PartnerPayment? Added { get; init; }

    internal LedgerRow AsPayingBack()
    {
        var row = (LedgerRow)MemberwiseClone();
        (row.IsPayingBack, row.Parts) = (true, []);
        return row;
    }

    public bool IsTransfer => SectionId == CategoryTree.Transfers && !IsSplit && !IsPayingBack;

    /// <summary>"T004", when both sides of the transfer are known.</summary>
    public string? PairId { get; internal set; }
    public LedgerRow? OtherSide { get; internal set; }
    public bool IsOneSided => IsTransfer && OtherSide is null && RepaysCard is null;

    /// <summary>The other side is where no statement comes from: a pocket or fund within Revolut, or the partner's account.</summary>
    internal bool IsOtherSideElsewhere { get; set; }

    /// <summary>Its other side should be in a statement, and the user hasn't said that it is a transfer all the same.</summary>
    public bool IsSideMissing => IsOneSided && !IsOtherSideElsewhere && !IsUserCategory && !IsReviewed;

    /// <summary>The month whose credit card payments this pays for, when they were imported too. They are the other side.</summary>
    public YearMonth? RepaysCard { get; internal set; }

    /// <summary>The accounts of the cards it pays for, or of all it could be for.</summary>
    public IReadOnlySet<string> RepaidCards { get; internal set; } = new HashSet<string>();

    /// <summary>Whether it is certain that it is for all of <see cref="RepaidCards"/>, and not for one of them.</summary>
    public bool AreRepaidCardsKnown { get; internal set; }

    /// <summary>It pays for a card whose payments are here, but isn't what they add up to, and the user hasn't said what it is.</summary>
    public bool IsDoubtfulRepayment { get; internal set; }

    /// <summary>It pays for a card and is spending all the same, and so are payments made with the card that month.</summary>
    public bool CountsCardTwice { get; internal set; }

    /// <summary>The same when the payments of events are left out.</summary>
    public bool CountsCardTwiceWithoutEvents { get; internal set; }

    /// <summary>Why this looks like a transfer nobody has confirmed, or null.</summary>
    public string? LikelyTransfer { get; internal set; }

    public bool NeedsReview =>
        !IsReviewed && !IsPayingBack && (IsGuess || (IsDoubtfulRepayment && !IsUserCategory) || (IsSplit
            // A line can lose its category later, and would then be in no total.
            ? Parts.Any(p => p.CategoryId is null)
            : !IsUserCategory && (CategoryId is null || IsSideMissing)));

    /// <summary>
    /// Its category is a guess nobody has confirmed, also one the app is sure of, so accepting the list as it is shown settles it. Not where the guess would take money out
    /// of spending or income, or the row may be a transfer: those need a word about the row itself.
    /// </summary>
    public bool IsGuessToAccept => !IsReviewed && Source == RowSource.Suggested && LikelyTransfer is null && !IsDoubtfulRepayment
        && Parts.Count > 0 && Parts.All(p => p.SectionId is CategoryTree.Income or CategoryTree.Spending);

    private bool IsGuess => Source == RowSource.Suggested && Confidence != Confidence.High;

    public YearMonth Month => YearMonth.Of(Tx.Date);

    /// <summary>The amounts this row adds to the totals.</summary>
    public IReadOnlyList<LedgerPart> Parts { get; internal set; } = [];

    /// <summary>What the bank's amount was converted into for the totals, or null.</summary>
    public Conversion? Converted { get; private set; }

    /// <summary>Whether any of it counts in the totals, which leave out transfers and what the two who share pay each other.</summary>
    public bool IsInTotals => Parts.Any(p => p.SectionId != CategoryTree.Transfers);

    /// <summary>What the amounts of its parts are in, except for a split's lines that are transfers: those are never converted.</summary>
    public string Currency => Converted?.Currency ?? Tx.Currency;

    /// <summary>The same row with its parts in the currency of the totals. The transaction stays as the bank has it.</summary>
    /// <param name="factor">What one of its currency comes to, not rounded: the whole can be a cent, or nothing, while its lines are not.</param>
    internal LedgerRow As(Conversion conversion, decimal factor)
    {
        var row = (LedgerRow)MemberwiseClone();
        row.Converted = conversion;
        // Twice, as the factor was rounded itself, and half a cent has to stay half a cent.
        decimal In(decimal amount) => Math.Round(Math.Round(amount * factor, 12), 2);
        var amounts = Parts.Select(p => In(p.Amount)).ToList();
        var counted = Enumerable.Range(0, amounts.Count).Where(i => Parts[i].SectionId != CategoryTree.Transfers).ToList();
        // Rounded one by one, the lines of a split can miss the whole by a cent. So can a single amount, as the factor was rounded too.
        if (counted.Count > 0)
            amounts[counted.MaxBy(i => Math.Abs(amounts[i]))] += (counted.Count == Parts.Count ? conversion.Amount : In(counted.Sum(i => Parts[i].Amount))) - counted.Sum(i => amounts[i]);
        // A line that is a transfer stays as it is, like a whole transfer.
        row.Parts = Parts.Select((p, i) => p.SectionId == CategoryTree.Transfers ? p : p with { Amount = amounts[i], OriginalAmount = p.Amount, Converted = conversion }).ToList();
        return row;
    }

    /// <summary>The same row with only some of its lines, such as those that are in an event.</summary>
    public LedgerRow With(Func<LedgerPart, bool> isKept)
    {
        if (Parts.All(isKept))
            return this;
        var row = (LedgerRow)MemberwiseClone();
        row.Parts = Parts.Where(isKept).ToList();
        return row;
    }

    /// <summary>The same row with only the user's share of what is shared in it.</summary>
    internal LedgerRow AsMine(Sharing sharing)
    {
        if (!Parts.Any(p => p.KindId is not null))
            return this;
        var mine = (LedgerRow)MemberwiseClone();
        mine.Parts = Parts.Select(p => p.KindId is null ? p : p with { Amount = sharing.Mine(p.Amount, p.KindId, Tx.Date), WholeAmount = p.Amount }).ToList();
        return mine;
    }
}

public readonly record struct YearMonth(int Year, int Month) : IComparable<YearMonth>
{
    public static YearMonth Of(DateOnly date) => new(date.Year, date.Month);

    public static YearMonth Parse(string value) =>
        new(int.Parse(value.AsSpan(0, 4), CultureInfo.InvariantCulture), int.Parse(value.AsSpan(5, 2), CultureInfo.InvariantCulture));

    public YearMonth Add(int months) => Of(new DateOnly(Year, Month, 1).AddMonths(months));

    /// <summary>"November 2026", in the app's language rather than Windows'.</summary>
    public string Label => $"{Name} {Year}";

    public string Name => CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(Month);

    /// <summary>"January–March, May 2026" for some months of one year, or "2026" for all of them.</summary>
    public static string Listed(IEnumerable<YearMonth> monthsOfYear)
    {
        var months = monthsOfYear.Distinct().Order().ToList();
        if (months.Count is 0 or 12)
            return months.Count == 0 ? "" : $"{months[0].Year}";
        List<(YearMonth From, YearMonth To)> runs = [];
        foreach (var month in months)
        {
            if (runs is [.., var last] && last.To.Add(1) == month)
                runs[^1] = (last.From, month);
            else
                runs.Add((month, month));
        }
        return $"{string.Join(", ", runs.Select(r => r.From == r.To ? r.From.Name : $"{r.From.Name}–{r.To.Name}"))} {months[0].Year}";
    }

    public int CompareTo(YearMonth other) => (Year * 12 + Month).CompareTo(other.Year * 12 + other.Month);

    public override string ToString() => $"{Year:D4}-{Month:D2}";
}
