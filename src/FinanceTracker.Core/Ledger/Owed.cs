namespace FinanceTracker.Ledger;

/// <summary>Where the count of who owes whom begins.</summary>
/// <param name="Owed">What was owed already: above zero the partner owes the user, below it the other way round.</param>
/// <param name="Currency">What is counted, from then on. The one most statements are in can become another, and these amounts can't.</param>
public sealed record OweStart(DateOnly From, decimal Owed, string Currency = "EUR");

/// <summary>Something the partner paid that is shared, or for the user alone, typed in by the user as it is in no statement of theirs.</summary>
/// <param name="Amount">Above zero.</param>
/// <param name="Currency">The one it was typed in. It counts only while that is the currency of the totals.</param>
public sealed record PartnerPayment(string Id, DateOnly Date, string What, decimal Amount, string? KindId, string? CategoryId, string Currency = "EUR");

/// <summary>The two agreed that they are even. A marker, not a payment: it changes the balance and no other figure.</summary>
/// <param name="Amount">What was owed then, signed as the balance is.</param>
/// <param name="LetGo">How much of it nobody paid. The rest was paid in cash.</param>
public sealed record SettleMark(string Id, DateOnly Date, decimal Amount, decimal LetGo, string Currency = "EUR")
{
    public decimal InCash => Amount - LetGo;
}

public enum OwedMoveKind { Start, Added, PaidBack, PaidPartner, Settled }

/// <summary>Something between the two, other than the shared costs in the user's own statements.</summary>
/// <param name="Effect">What it does to the balance.</param>
public sealed record OwedMove(OwedMoveKind Kind, DateOnly Date, decimal Effect, LedgerRow? Row = null, PartnerPayment? Added = null, SettleMark? Mark = null);

/// <param name="Paid">Shared costs the user paid from their own accounts, in full.</param>
/// <param name="Theirs">The partner's share of them.</param>
/// <param name="AddedMine">The user's share of what the partner paid.</param>
/// <param name="PaidBack">What the partner paid back, less what the user paid them.</param>
/// <param name="End">The balance after the month.</param>
public sealed record OwedMonth(YearMonth Month, int Payments, decimal Paid, decimal Theirs, int AddedCount, decimal Added, decimal AddedMine, decimal PaidBack, decimal Settled, decimal End, IReadOnlyList<SharedKind> ChangedKinds);

/// <param name="Theirs">The partner's share of what the user paid.</param>
/// <param name="Mine">The user's share of what the partner paid.</param>
public sealed record OwedKind(SharedKind Kind, decimal Theirs, decimal Mine);

/// <summary>
/// Who owes whom. Worked out each time from the payments, the ratio of each one's own date and what the user added, and never
/// stored, so removing a wrong ratio or a payment sets it right by itself.
/// </summary>
public sealed class Owed
{
    public required OweStart Start { get; init; }
    public required string Currency { get; init; }

    /// <summary>Above zero the partner owes the user.</summary>
    public required decimal Total { get; init; }

    public required int Payments { get; init; }
    public required decimal Paid { get; init; }
    public required decimal Theirs { get; init; }
    public required IReadOnlyList<string> Accounts { get; init; }

    /// <summary>What <see cref="Paid"/> is made of: payments, and of split ones the lines that are shared.</summary>
    public required IReadOnlyList<LedgerPart> Shared { get; init; }

    /// <summary>The partner's share of what the user paid, by category. The whole cost is in <see cref="SpendingLine.WholeShared"/>.</summary>
    /// <param name="kind">Of one kind of shared only.</param>
    public SpendingLine ByCategory(CategoryTree tree, Sharing sharing, string? kind = null) =>
        MonthSummary.ByCategory(tree, Shared.Where(p => kind is null || p.KindId == kind).Select(p => p with { Amount = -sharing.Owes(p), WholeAmount = p.Whole }).ToList());

    /// <summary>Shared costs paid from joint accounts. Nobody owes anything for them.</summary>
    public required decimal Joint { get; init; }

    public required IReadOnlyList<OwedMonth> Months { get; init; }
    public required IReadOnlyList<OwedKind> Kinds { get; init; }

    /// <summary>Newest first, with where it starts at the end.</summary>
    public required IReadOnlyList<OwedMove> Moves { get; init; }

    /// <summary>Payments that are neither Shared nor Private yet, and so in none of this.</summary>
    public required IReadOnlyList<LedgerPart> Unsorted { get; init; }

    /// <summary>Shared payments in another currency, which are left out.</summary>
    public required IReadOnlyList<LedgerRow> OtherCurrency { get; init; }

    private decimal Sum(OwedMoveKind kind) => Moves.Where(m => m.Kind == kind).Sum(m => m.Effect);

    public decimal AddedMine => -Sum(OwedMoveKind.Added);
    public decimal Added => Moves.Sum(m => m.Added?.Amount ?? 0);
    public decimal PaidBack => -Sum(OwedMoveKind.PaidBack);
    public decimal PaidPartner => Sum(OwedMoveKind.PaidPartner);
    public decimal Settled => Sum(OwedMoveKind.Settled);
    public int CountOf(OwedMoveKind kind) => Moves.Count(m => m.Kind == kind);

    /// <summary>One month of the count, starting with what was owed when it began. Null while nothing is counted, and for a month before the start.</summary>
    public static Owed? ForMonth(Storage.Workspace workspace, YearMonth month) =>
        Between(workspace, new(month.Year, month.Month, 1), new(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month)));

    /// <summary>The same for a year.</summary>
    public static Owed? ForYear(Storage.Workspace workspace, int year) => Between(workspace, new(year, 1, 1), new(year, 12, 31));

    private static Owed? Between(Storage.Workspace workspace, DateOnly first, DateOnly last)
    {
        if (workspace.Sharing.Start is not { } start || last < start.From)
            return null;
        if (first <= start.From)
            return For(workspace, until: last);
        return For(workspace, until: first.AddDays(-1)) is { } before ? For(workspace, start: new OweStart(first, before.Total, before.Currency), until: last) : null;
    }

    /// <summary>Null while nothing is counted: there is no ratio, or the user doesn't want it.</summary>
    /// <param name="sharing">With other ratios or kinds, to see what a change comes to before it is made.</param>
    /// <param name="added">With other payments of the partner.</param>
    /// <param name="start">From another start.</param>
    /// <param name="until">Only up to a day.</param>
    public static Owed? For(Storage.Workspace workspace, Sharing? sharing = null, IReadOnlyList<PartnerPayment>? added = null, OweStart? start = null, DateOnly? until = null)
    {
        sharing ??= workspace.Sharing;
        start ??= sharing.Start;
        if (start is null || !sharing.HasRatio)
            return null;
        var currency = start.Currency;
        bool IsCounted(DateOnly date) => date >= start.From && (until is null || date <= until);
        // A kind that isn't there any more became another one, or private.
        string? KindOf(string? id) => sharing.Resolve(id) is { } kind && kind != Tags.Private ? kind : null;

        var rows = workspace.Rows.Where(r => IsCounted(r.Tx.Date)).ToList();
        var shared = rows.Where(r => r.Tx.Currency == currency).SelectMany(r => r.Parts).Where(p => p.KindId is not null)
            .Select(p => (Part: p, Kind: KindOf(p.KindId), p.Row.Tx.Date)).Where(p => p.Kind is not null).ToList();
        var own = shared.Where(p => !sharing.IsJoint(p.Part.Row.Tx)).Select(p => (p.Part, Kind: p.Kind!, p.Date, Paid: -p.Part.Whole, Theirs: -(p.Part.Whole - sharing.Mine(p.Part.Whole, p.Kind, p.Date)))).ToList();

        var moves = new List<OwedMove>();
        var typed = (added ?? workspace.PartnerPayments).Where(p => p.Currency == currency && IsCounted(p.Date)).Select(p => (Payment: p, Kind: KindOf(p.KindId))).Where(p => p.Kind is not null).ToList();
        moves.AddRange(typed.Select(p => new OwedMove(OwedMoveKind.Added, p.Payment.Date, -sharing.Mine(p.Payment.Amount, p.Kind, p.Payment.Date), Added: p.Payment)));
        moves.AddRange(rows.Where(r => r.IsPayingBack && r.Tx.Currency == currency && !sharing.IsJoint(r.Tx))
            .Select(r => new OwedMove(r.Tx.Amount > 0 ? OwedMoveKind.PaidBack : OwedMoveKind.PaidPartner, r.Tx.Date, -r.Tx.Amount, Row: r)));
        moves.AddRange(workspace.SettleMarks.Where(m => m.Currency == currency && IsCounted(m.Date)).Select(m => new OwedMove(OwedMoveKind.Settled, m.Date, -m.Amount, Mark: m)));
        // Of one day, the mark that it was settled comes last.
        moves = [.. moves.OrderByDescending(m => m.Date).ThenByDescending(m => m.Kind), new OwedMove(OwedMoveKind.Start, start.From, start.Owed)];

        var dates = own.Select(p => p.Date).Concat(moves.Select(m => m.Date)).Concat(workspace.Rows.Take(1).Select(r => r.Tx.Date).Where(IsCounted)).ToList();
        var months = new List<OwedMonth>();
        var balance = start.Owed;
        foreach (var month in HistorySummary.MonthsBetween(YearMonth.Of(start.From), YearMonth.Of(dates.Max())))
        {
            var paid = own.Where(p => YearMonth.Of(p.Date) == month).ToList();
            var between = moves.Where(m => m.Kind != OwedMoveKind.Start && YearMonth.Of(m.Date) == month).ToList();
            var first = new DateOnly(month.Year, month.Month, 1);
            var kinds = paid.Select(p => p.Kind).Concat(typed.Where(p => YearMonth.Of(p.Payment.Date) == month).Select(p => p.Kind!)).Distinct().Select(sharing.Find).OfType<SharedKind>().ToList();
            balance += paid.Sum(p => p.Theirs) + between.Sum(m => m.Effect);
            months.Add(new OwedMonth(month, paid.Select(p => p.Part.Row).Distinct().Count(), paid.Sum(p => p.Paid), paid.Sum(p => p.Theirs), between.Count(m => m.Added is not null), between.Sum(m => m.Added?.Amount ?? 0),
                -between.Where(m => m.Kind == OwedMoveKind.Added).Sum(m => m.Effect), -between.Where(m => m.Row is not null).Sum(m => m.Effect), between.Where(m => m.Mark is not null).Sum(m => m.Effect), balance,
                kinds.Where(k => k.Between(first, first.AddMonths(1).AddDays(-1)).Count > 1).ToList()));
        }
        return new Owed
        {
            Start = start,
            Currency = currency,
            Total = balance,
            Payments = own.Select(p => p.Part.Row).Distinct().Count(),
            Paid = own.Sum(p => p.Paid),
            Theirs = own.Sum(p => p.Theirs),
            Accounts = own.Select(p => p.Part.Row.Tx.Account).Distinct().Order(StringComparer.Ordinal).ToList(),
            Shared = own.Select(p => p.Part).ToList(),
            Joint = -shared.Where(p => sharing.IsJoint(p.Part.Row.Tx)).Sum(p => p.Part.Whole),
            Months = months,
            Kinds = sharing.Choices.Where(k => k.Id != Sharing.ForPartner || own.Any(p => p.Kind == k.Id)).Concat(sharing.PartnerChoices.Where(k => k.Id == Sharing.ForUser && typed.Any(p => p.Kind == k.Id))).Select(k => new OwedKind(k, own.Where(p => p.Kind == k.Id).Sum(p => p.Theirs),
                typed.Where(p => p.Kind == k.Id).Sum(p => sharing.Mine(p.Payment.Amount, k.Id, p.Payment.Date)))).ToList(),
            Moves = moves,
            // Money to the partner is asked about in Review first. Once the user said that it is something else, it is a cost like any other.
            Unsorted = rows.Where(r => r.Tx.Currency == currency && !sharing.IsJoint(r.Tx)
                    && !(sharing.IsWithPayee(r.Tx) && !r.IsUserCategory && !r.IsFiledAsPartnerBefore && !workspace.HasSaidPayingBack(r.Id))).SelectMany(r => r.Parts)
                .Where(p => p.Tag is null && (p.SectionId == CategoryTree.Spending || (p.SectionId is null && p.Amount < 0))).ToList(),
            OtherCurrency = rows.Where(r => r.Tx.Currency != currency && r.Parts.Any(p => p.KindId is not null)).ToList(),
        };
    }
}
