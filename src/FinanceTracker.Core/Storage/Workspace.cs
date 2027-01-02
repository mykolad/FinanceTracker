using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Suggestions;

namespace FinanceTracker.Storage;

/// <summary>What an edit replaced, so it can be taken back.</summary>
public sealed class UndoStep
{
    /// <summary>What was done, such as "24 rows filed as Groceries", for the button that takes it back.</summary>
    public string Text { get; internal set; } = "";

    internal List<(Entry Entry, string? Value)> Previous { get; } = [];

    /// <summary>Entries whose change kept their place in time, with the stamp it got. Taking it back keeps the place too.</summary>
    internal Dictionary<Entry, string> Amended { get; } = [];

    /// <summary>The stamps of the other entries that were written.</summary>
    internal Dictionary<Entry, string> Written { get; } = [];

    /// <summary>The categories there were just before.</summary>
    internal HashSet<string> Nodes { get; } = [];

    /// <summary>Of values that only mean something together, what those that weren't written said then: which event goes with which line
    /// of a split payment, and settings that belong to each other.</summary>
    internal Dictionary<Entry, string?> Beside { get; } = [];

    /// <summary>What was written, except to bank rows and to what kept its place in time.</summary>
    internal Dictionary<Entry, string?> Values { get; } = [];

    /// <summary>The bank rows it wrote, new ones and ones it put right.</summary>
    internal IEnumerable<string> BankRows => Written.Keys.Where(e => e.Kind is "tx" or "briefTx").Select(e => e.Id).Distinct();

    /// <summary>The stamps those entries had before, where they had one.</summary>
    internal Dictionary<Entry, string> Replaced { get; } = [];

    /// <summary>A step that came just before and is taken back with this one, such as adding the category a row was then filed under.</summary>
    internal UndoStep? Earlier { get; set; }

    /// <summary>The rows that left the review with it, and are in it again when it is taken back.</summary>
    internal IReadOnlyList<string> Accepted { get; set; } = [];

    /// <summary>The rows that it put in review, as they changed with it.</summary>
    internal IReadOnlyList<string> PutInReview { get; set; } = [];

    public bool IsEmpty => Previous.Count == 0 && Accepted.Count == 0;
}

/// <summary>
/// Everything the app works with, read from a <see cref="StateStore"/> and kept in step with it.
/// Every edit goes through <see cref="Commit"/>, which is what makes every edit undoable and synced.
/// </summary>
public sealed partial class Workspace : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<RuleKind>(), new JsonStringEnumConverter<Confidence>() },
        TypeInfoResolver = CoreJson.Default,
    };

    // Rows of a single-account statement have a kind of their own. A version of the app that doesn't know
    // they can stand for another row would count both.
    private const string BriefTx = "briefTx";
    private const string Tx = "tx", Assign = "assign", Node = "node", RuleEntry = "rule", Import = "import", Format = "format", Setting = "setting", Export = "export", Event = "event", Kind = "sharedKind", Step = "ratio", Paid = "partnerPaid", Settled = "settled", ByHand = "byHand", Rate = "rate";
    internal const string Doc = "doc", Deleted = "deleted";

    // When the user last decided about a row or saved a rule. Values of their own rather than the
    // store's stamps, so undoing an edit also puts back when the earlier one was made.
    private const string DecidedAt = "decidedAt", CategoryAt = "categoryAt", KeptAt = "keptAt", ChangedAt = "changedAt";

    private readonly StateStore _store;
    private readonly Dictionary<string, Transaction> _transactions = [];
    private readonly Dictionary<string, Transaction> _byHand = [];
    private readonly Dictionary<string, Assignment> _assignments = [];
    private readonly Dictionary<string, CategoryNode> _nodes = [];
    private readonly Dictionary<string, AppRule> _rules = [];
    private readonly Dictionary<string, ImportRecord> _imports = [];
    private readonly Dictionary<string, CsvFormat> _formats = [];
    private readonly Dictionary<string, LedgerEvent> _events = [];
    private EventBook? _book;
    private CategoryTree? _tree;
    private List<LedgerRow>? _rows;
    private LedgerInput? _input;
    private List<Transaction>? _imported;
    private ILookup<bool, Transaction>? _byLeftOut;
    private RepeatPayments? _repeats, _repeatIncome;
    private StatementCoverage? _coverage;
    private Sharing? _sharing;
    private IReadOnlyList<LedgerRow>? _mine, _whole, _counted;
    private IReadOnlyList<PartnerPayment>? _partnerPayments;
    private Dictionary<string, LedgerRow>? _byId;
    private string? _baseCurrency;
    private List<StatementPair>? _pairs;
    private Dictionary<string, List<string>>? _covered;
    private ILookup<string, string>? _leftOutBy;

    /// <summary>Raised after any change, from this PC or another.</summary>
    public event EventHandler? Changed;

    public SyncFolder Sync { get; }

    public Workspace(StateStore store)
    {
        _store = store;
        Sync = new SyncFolder(store);
        _store.TransactionDays = () => Rows.Select(r => r.Tx.Date).ToList();
        Load();
    }

    private void Load()
    {
        foreach (var id in _store.Ids(Node))
            Reload(Node, id);
        _store.Seed(WithoutDoubles(StarterData.Values()));
        DateOlderData();
        foreach (var kind in _store.Kinds)
            foreach (var id in _store.Ids(kind))
                Reload(kind, id);
        RenameDefaults();
        SettleOweCurrency();
    }

    // A subcategory that is new in this version, where the user has added one of that name themself: theirs is the one that stays.
    // The new one is there as if deleted, so it doesn't come at a later start either, whatever becomes of theirs.
    private IEnumerable<(Entry Entry, string? Value)> WithoutDoubles(IEnumerable<(Entry Entry, string? Value)> values)
    {
        var all = values.ToList();
        var known = _store.Ids(Node).ToHashSet();
        string? Of(string id, string field) => all.FirstOrDefault(v => v.Entry == new Entry(Node, id, field)).Value is { } value ? Parse<string>(value) : null;
        var doubles = all.Where(v => v.Entry.Kind == Node).Select(v => v.Entry.Id).Distinct()
            .Where(id => !known.Contains(id) && _nodes.Values.Any(n => n.ParentId == Of(id, "parent") && n.Name.Equals(Of(id, "name"), StringComparison.OrdinalIgnoreCase))).ToHashSet();
        return [.. all, .. doubles.Select(id => (Set(Node, id, Deleted, true)))];
    }

    // A count that was started before the first statement gets the currency of the statements, once, or it would become another count when
    // another currency is the most used one later. Only at the next start, as the first of several files can be the one with the other currency.
    // It keeps the place in time of the start itself, so that one set on another PC since still wins.
    private void SettleOweCurrency()
    {
        if (GetSetting("oweFrom") is not null && GetSetting("oweCurrency") == "" && HasBaseCurrency)
            Commit([Set(Setting, "oweCurrency", "value", ImportedCurrency)], _ => true, isQuiet: true);
    }

    // Not where the user has a category of that name there: the two would look the same, also in a file of rules. A category's name counts in
    // every section.
    private void RenameDefaults()
    {
        foreach (var (id, name, parentId) in StarterData.Moved())
        {
            // What it comes to: a name or a place that the user chose stays.
            string Then(string field, string usual, string now) => string.CompareOrdinal(_store.StampOf(new Entry(Node, id, field)), StateStore.RenamedStamp) > 0 ? now : usual;
            if (!_nodes.TryGetValue(id, out var node))
                continue;
            var (thenName, thenParent) = (Then("name", name, node.Name), Then("parent", parentId, node.ParentId ?? ""));
            if ((!CategoryTree.IsSection(thenParent) && !_nodes.ContainsKey(thenParent))
                || _nodes.Values.Any(n => n.Id != id && (n.ParentId == thenParent || (CategoryTree.IsSection(thenParent) && CategoryTree.IsSection(n.ParentId ?? ""))) && n.Name.Equals(thenName, StringComparison.OrdinalIgnoreCase)))
                continue;
            _store.Seed([Set(Node, id, "name", name), Set(Node, id, "parent", parentId)], StateStore.RenamedStamp);
            Reload(Node, id);
        }
        foreach (var (entry, value) in StarterData.Changed())
        {
            _store.Seed([(entry, value)], StateStore.RenamedStamp);
            Reload(entry.Kind, entry.Id);
        }
        MergeCardPayment();
    }

    /// <summary>
    /// Like merging the one into the other, but not a change of the user's that Undo should name. Also after a sync, as another PC may still
    /// have filed something there. Not where the user moved one of the two out of Transfers: that would take payments into or out of spending.
    /// </summary>
    private void MergeCardPayment()
    {
        var isThere = _nodes.ContainsKey(CategoryTree.OldCardPayment);
        if (!LedgerBuilder.IsTransferLeaf(Tree, CategoryTree.OwnAccounts) || (isThere && !LedgerBuilder.IsTransferLeaf(Tree, CategoryTree.OldCardPayment)))
            return;
        var writes = Redirect(new() { [CategoryTree.OldCardPayment] = CategoryTree.OwnAccounts }, keepRules: true).ToList();
        if (isThere)
            writes.Add(Delete(Node, CategoryTree.OldCardPayment));
        if (writes.Count > 0)
            // Everything keeps its place in time, or this would beat what the user changed on another PC before it got there.
            Commit(writes, e => e.Kind != Node, isQuiet: true, IsDecisionTime);
    }

    public CategoryTree Tree => _tree ??= new CategoryTree(_nodes.Values);

    public EventBook Events => _book ??= new EventBook(_events.Values);

    /// <summary>
    /// The rules as they are stored, except that one for a default category that isn't there files into the user's own of that name (<see cref="WithoutDoubles"/>).
    /// That is worked out and not stored, so two PCs agree whichever of them had the category first.
    /// </summary>
    public IReadOnlyCollection<AppRule> Rules => _rules.Values.Select(AsFiled).ToList();

    private AppRule AsFiled(AppRule rule) =>
        rule.CategoryId is { } id && Tree.Leaf(id) is null && Suggestions.PlainWords.Find(id, Tree) is { } theirs ? rule with { CategoryId = theirs.Id } : rule;

    public IReadOnlyCollection<ImportRecord> Imports => _imports.Values;

    public IReadOnlyDictionary<string, CsvFormat> Formats => _formats;

    public LedgerInput Input => _input ??= BuildInput();

    private LedgerInput BuildInput()
    {
        // What the user left out gets no row at all, so nothing that goes over the rows has to know about it.
        return new LedgerInput(WithGaps(ByLeftOut[false]).ToList(), Tree, [.. Rules], Assignments(), SplitsLikeBefore) { Events = Events, Sharing = Sharing, OwnNames = OwnNames, Investing = InvestingAccounts, LeftOut = LeftOut };
    }

    /// <summary>What the user left out of everything, newest first.</summary>
    public IReadOnlyList<Transaction> LeftOut => ByLeftOut[true].ToList();

    private ILookup<bool, Transaction> ByLeftOut => _byLeftOut ??= Imported.ToLookup(t => LeftOutBy.Contains(t.Id));

    /// <summary>What the statements hold, newest first: every transaction once, those that were left out too.</summary>
    internal IReadOnlyList<Transaction> Imported => _imported ??=
        Shown().OrderByDescending(t => t.Date).ThenBy(t => t.Account, StringComparer.Ordinal).ThenBy(t => t.SourceLine).ToList();

    /// <summary>Every transaction that wasn't left out, newest first.</summary>
    public IReadOnlyList<LedgerRow> Rows => _rows ??= LedgerBuilder.Build(Input);

    /// <summary>The payments that come again and again.</summary>
    public RepeatPayments Repeats => _repeats ??= new RepeatPayments(this);

    public StatementCoverage Coverage
    {
        get
        {
            // The app can stay open into the next month, and then the last one is over.
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (_coverage is null || _coverageDay != today)
                (_coverage, _coverageDay) = (CoverageOn(today), today);
            return _coverage;
        }
    }

    private DateOnly _coverageDay;

    private StatementCoverage CoverageOn(DateOnly today) => new(Imported,
        _imports.Values.SelectMany(i => (i.Until ?? []).Select(u => (i.Bank, Account: u.Key, u.Value))).GroupBy(u => (u.Bank, u.Account)).ToDictionary(g => g.Key, g => g.Max(u => u.Value)), today);

    /// <summary>What comes in again and again, such as a salary.</summary>
    public RepeatPayments RepeatIncome => _repeatIncome ??= new RepeatPayments(this, isIncome: true);

    /// <summary>The kinds of sentences on Summary the user doesn't want. Each is a setting of its own, as with <see cref="IsAsked"/>.</summary>
    public bool IsTold(SentenceKind kind) => GetSetting("sentence:" + kind) != "off";

    public UndoStep SetTold(IEnumerable<SentenceKind> kinds, bool isTold) => Commit(kinds.Select(k => Set(Setting, "sentence:" + k, "value", isTold ? null : "off")).ToList());

    private const string SameAs = "sameService:", Apart = "apart:";

    /// <summary>Merchant names the user joined: each with the one it goes by. One can have been joined to one that was joined itself.</summary>
    public IReadOnlyDictionary<string, string> SameService => Resolved(StoredSameService());

    // Each name with the one it was joined to, as stored.
    private Dictionary<string, string> StoredSameService() =>
        _store.Ids(Setting).Where(id => id.StartsWith(SameAs, StringComparison.Ordinal)).Select(id => (Name: id[SameAs.Length..], Same: GetSetting(id)))
            .Where(n => n.Same is not null).ToDictionary(n => n.Name, n => n.Same!);

    private static Dictionary<string, string> Resolved(Dictionary<string, string> names)
    {
        // Two PCs can each have joined the two the other way round. Then every PC goes by the first of the circle.
        string End(string name)
        {
            var seen = new List<string> { name };
            while (names.TryGetValue(name, out var next))
            {
                if (seen.Contains(next))
                    return seen.Skip(seen.IndexOf(next)).Min(StringComparer.Ordinal)!;
                seen.Add(name = next);
            }
            return name;
        }
        return names.Keys.Select(n => (Name: n, Same: End(n))).Where(n => n.Name != n.Same).ToDictionary(n => n.Name, n => n.Same);
    }

    internal bool AreKeptApart(string a, string b) => GetSetting(ApartId(a, b)) is not null;

    private static string ApartId(string a, string b) => Apart + (string.CompareOrdinal(a, b) < 0 ? $"{a}|{b}" : $"{b}|{a}");

    /// <summary>How shared costs are divided. Nothing while the user budgets alone, whatever was set before.</summary>
    public Sharing Sharing => _sharing ??= SharesCosts ? StoredSharing() : Sharing.None;

    /// <summary>The name that was set, also while Shared and Private is off or no ratio is set.</summary>
    public string StoredPartner => GetSetting("partner") ?? "";

    private Sharing StoredSharing()
    {
        var steps = _store.Ids(Step).Where(id => Read<bool?>(Step, id, Deleted) != true).Select(id => (Kind: Read<string>(Step, id, "kind"), From: Read<string>(Step, id, "from"), Mine: Read<string>(Step, id, "mine"), Id: id))
            .Where(s => s.Kind is not null && Ratio.TryParse(s.Mine, out _) && (s.From is null || IsDay(s.From)))
            .ToLookup(s => s.Kind!, s => new RatioStep(s.Id, s.From is null ? null : DateOnly.ParseExact(s.From, "yyyy-MM-dd", CultureInfo.InvariantCulture), Ratio.TryParse(s.Mine, out var mine) ? mine : default)
            {
                SavedAt = new[] { "from", "mine" }.Select(f => _store.StampOf(new Entry(Step, s.Id, f)) ?? "").Max(StringComparer.Ordinal)!,
            });
        var kinds = _store.Ids(Kind).Where(id => Read<bool?>(Kind, id, Deleted) != true && steps[id].Any()).Select(id => new SharedKind(id, Read<string>(Kind, id, "name") ?? Sharing.FirstName, Sharing.InOrder(steps[id])));
        return new Sharing(StoredPartner, _isHalfSuggested && !kinds.Any() && HasNoPayments ? [Half] : kinds, GetSetting("usualKind") ?? Sharing.FirstKind, id => Read<string>(Kind, id, "into"))
        {
            Start = GetSetting("oweFrom") is { } from && IsDay(from) ? new OweStart(DateOnly.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture), Amount(GetSetting("oweStart")) ?? 0, GetSetting("oweCurrency") is { Length: > 0 } currency ? currency : ImportedCurrency) : null,
            Payee = GetSetting("payee") ?? "",
            // Said of one name: another one has to be asked about again.
            IsPayeeSure = GetSetting("payeeIsSure") is { } sure && sure == GetSetting("payee"),
            JointAccounts = _store.Ids(Setting).Where(id => id.StartsWith(Joint, StringComparison.Ordinal) && GetSetting(id) is not null).Select(id => id[Joint.Length..].Split('|', 2))
                .Where(a => a.Length == 2).SelectMany(a => CardsCalled(a[0], a[1]) is { Count: > 0 } cards ? cards.Where(c => GetSetting($"{Mine}{a[0]}|{c}") is null).Select(c => (a[0], c)) : [(a[0], a[1])]).ToHashSet(),
        };
    }

    /// <summary>Whether the user picked the kind of a payment, so that it isn't just the usual one.</summary>
    public bool HasChosenKind(string rowId) => Parse<string>(Current(new Entry(Assign, rowId, "kind"))) is not null;

    /// <summary>Whether the user said that a row is paying back, or that it isn't.</summary>
    public bool HasSaidPayingBack(string rowId) => Parse<bool?>(Current(new Entry(Assign, rowId, "paysBack"))) is not null;

    /// <summary>Whether a row can be the two paying each other back: not in another currency or on a joint account, as those aren't in the balance.</summary>
    public bool CanPayBack(LedgerRow row) => Sharing.HasRatio && !row.IsSplit && row.Added is null && row.Tx.Currency == (Sharing.Start?.Currency ?? BaseCurrency) && !Sharing.IsJoint(row.Tx);

    /// <summary>
    /// A payment from or to the partner that nobody has said anything about, nor filed an earlier one with the same description under a category. Filed as a transfer it is asked about too: the partner's account
    /// isn't the user's own. Also while who owes whom isn't counted, as it is no income either way.
    /// </summary>
    public bool AsksPayingBack(LedgerRow row) => (Sharing.Start is not { } start || row.Tx.Date >= start.From) && row is { IsPayingBack: false, IsFiledAsPartnerBefore: false, OtherSide: null }
        && (!row.IsUserCategory || row.IsTransfer) && Sharing.IsLikelyPartner(row.Tx) && CanPayBack(row) && !HasSaidPayingBack(row.Id);

    // The second is said of a card, as it can be joint by the name it had before, also when another PC tells that only later. It isn't a
    // value of the first: to an older version of the app any value there means joint.
    private const string Joint = "joint:", Mine = "mine:";

    /// <summary>
    /// The cards that a setting for an account is about, when it was made before the app knew cards and called them that. None
    /// when there is an account of that name: then it is about the account.
    /// </summary>
    private List<string> CardsCalled(string bank, string account)
    {
        var accounts = bank == SebCsvParser.Name ? _transactions.Values.Where(t => t.Bank == bank).Select(t => t.Account).Distinct().ToList() : [];
        return accounts.Contains(account) ? [] : accounts.Where(a => SebCsvParser.IsCard(a) && SebCsvParser.LabelBefore(a) == account).ToList();
    }

    private static decimal? Amount(string? text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : null;

    /// <summary>What the partner paid, as the user typed it in, newest first. Nothing while no ratio is set.</summary>
    public IReadOnlyList<PartnerPayment> PartnerPayments => _partnerPayments ??= !Sharing.HasRatio ? [] : StoredPartnerPayments();

    // Also while sharing is off, as they count again once it is on.
    private List<PartnerPayment> StoredPartnerPayments() => _store.Ids(Paid).Where(id => Read<bool?>(Paid, id, Deleted) != true)
        .Select(id => (Id: id, Date: Read<string>(Paid, id, "date"), Amount: Read<decimal?>(Paid, id, "amount"))).Where(p => p.Date is not null && IsDay(p.Date) && p.Amount is > 0)
        .Select(p => new PartnerPayment(p.Id, DateOnly.ParseExact(p.Date!, "yyyy-MM-dd", CultureInfo.InvariantCulture), Read<string>(Paid, p.Id, "what") ?? "", p.Amount!.Value, Read<string>(Paid, p.Id, "kind"), Read<string>(Paid, p.Id, "category"), Read<string>(Paid, p.Id, "currency") ?? ImportedCurrency))
        .OrderByDescending(p => p.Date).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();

    public IReadOnlyList<SettleMark> SettleMarks => _store.Ids(Settled).Where(id => Read<bool?>(Settled, id, Deleted) != true && Read<string>(Settled, id, "date") is { } date && IsDay(date))
        .Select(id => (Id: id, Amounts: (Read<string>(Settled, id, "amounts") ?? "").Split(' ')))
        .Select(m => new SettleMark(m.Id, DateOnly.ParseExact(Read<string>(Settled, m.Id, "date")!, "yyyy-MM-dd", CultureInfo.InvariantCulture), Amount(m.Amounts[0]) ?? 0, Amount(m.Amounts.ElementAtOrDefault(1)) ?? 0, Read<string>(Settled, m.Id, "currency") ?? ImportedCurrency)).ToList();

    // As rows, for the totals only. One without a category is in the balance alone, and so is one in a month without
    // statements, which would otherwise look like a month with hardly any spending.
    private IEnumerable<LedgerRow> AddedRows()
    {
        var months = Months.ToHashSet();
        foreach (var paid in PartnerPayments)
        {
            if (paid.Currency != BaseCurrency || Tree.Leaf(paid.CategoryId) is not { } leaf || Tree.SectionOf(leaf.Id) != CategoryTree.Spending || !months.Contains(YearMonth.Of(paid.Date)) || Sharing.Resolve(paid.KindId) is not { } kind || kind == Tags.Private)
                continue;
            var row = new LedgerRow
            {
                Tx = new Transaction { Date = paid.Date, Bank = "", Account = "Added by you", Description = paid.What, Amount = -paid.Amount, Currency = paid.Currency }.WithId("added:" + paid.Id),
                CategoryId = leaf.Id, SectionId = CategoryTree.Spending, Tag = Tags.Shared, Source = RowSource.You, IsUserCategory = true, IsReviewed = true, Added = paid,
            };
            row.Parts = [new LedgerPart(row, leaf.Id, CategoryTree.Spending, Tags.Shared, -paid.Amount) { KindId = kind }];
            yield return row;
        }
    }

    private static bool IsDay(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>What the totals are of: every transaction and what the partner paid, with the whole of shared costs or only the user's share.</summary>
    public IReadOnlyList<LedgerRow> RowsAs(bool mine) => !Sharing.HasRatio ? CountedRows
        : mine ? _mine ??= RowsAs(false).Select(r => r.AsMine(Sharing)).ToList()
        : _whole ??= PartnerPayments.Count == 0 ? CountedRows : [.. CountedRows, .. AddedRows()];

    /// <summary>Every transaction, with the amounts of those in another currency converted for the totals where there is a rate.</summary>
    public IReadOnlyList<LedgerRow> CountedRows => _counted ??= Rows.All(r => r.Tx.Currency == BaseCurrency) ? Rows : Rows.Select(Counted).ToList();

    /// <summary>A row as it counts in the totals.</summary>
    public LedgerRow Counted(LedgerRow row) => row.Converted is null && ConversionOf(row) is { } c ? row.As(c.Conversion, c.Factor) : row;

    // Transfers are in no total. The two sides of one can be of different days, and at two rates they wouldn't cancel out.
    private (Conversion Conversion, decimal Factor)? ConversionOf(LedgerRow row)
    {
        var tx = row.Tx;
        if (tx.Currency == BaseCurrency || !row.IsInTotals)
            return null;
        var atRates = AtRates(tx.Amount, tx.Currency, tx.Date);
        // What the bank itself says it was worth. Not where it rounded a tiny amount to nothing.
        if (tx.BankValue is not { } value || (value.Amount == 0 && tx.Amount != 0))
            return atRates;
        if ((value.Currency == BaseCurrency ? (new Conversion(BaseCurrency, value.Amount, null), 1) : AtRates(value.Amount, value.Currency, tx.Date)) is not var (worth, factor))
            return atRates;
        // The bank rounds its value to the cent, which says too little about lines of a split that are much larger than what is left of them.
        // Without a rate they are left out, which the app says.
        if (row.IsSplit && row.Parts.Max(p => Math.Abs(p.Amount)) > 2 * Math.Abs(tx.Amount))
            return atRates is { } rates ? (worth, rates.Factor) : null;
        return tx.Amount == 0 ? (worth, 0) : (worth, value.Amount * factor / tx.Amount);
    }

    private (Conversion Conversion, decimal Factor)? AtRates(decimal amount, string currency, DateOnly date) => RateOf(currency, date) is { } from && RateOf(BaseCurrency, date) is { } to
        // Divided last, so that half a cent stays half a cent.
        ? (new Conversion(BaseCurrency, Math.Round(amount * to.PerEuro / from.PerEuro, 2), from.Published < to.Published ? from.Published : to.Published), to.PerEuro / from.PerEuro) : null;

    // Kept by the day of the payment and not by the day the rate is of, so that one that is missing is never taken for a weekend.
    private static string RateId(string currency, DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"{currency} {date:yyyy-MM-dd}");

    /// <summary>The rate that is stored for payments of a day.</summary>
    public EuroRate? RateOf(string currency, DateOnly date) => currency == EcbRates.Euro ? new EuroRate(1, date) : EuroRate.Parse(Read<string>(Rate, RateId(currency, date), "value"));

    /// <summary>Rows that are left out of the totals for want of a rate.</summary>
    public IReadOnlyList<LedgerRow> WithoutRate => CountedRows.Where(r => r.Currency != BaseCurrency && r.IsInTotals).ToList();

    /// <summary>
    /// Keeps the rates that the payments in other currencies need, one for each currency and day. They sync like everything else, so every PC
    /// counts the same. It doesn't matter which PC had the newer file, as a day has the same rate in every one that reaches it.
    /// </summary>
    public void UseRates(EcbRates rates)
    {
        var needed = Shown().Where(t => t.Currency != BaseCurrency).SelectMany(t => new[] { (t.Currency, t.Date), (Currency: BaseCurrency, t.Date), (Currency: t.BankValue?.Currency ?? EcbRates.Euro, t.Date) })
            .Where(n => n.Currency != EcbRates.Euro).Distinct();
        CommitQuietly(needed.Select(n => (n.Currency, n.Date, Found: rates.Find(n.Currency, n.Date)))
            .Where(n => n.Found is not null)
            .Select(n => Set(Rate, RateId(n.Currency, n.Date), "value", n.Found!.ToString())).ToList());
    }

    public bool HasTransaction(string id) => _transactions.ContainsKey(id);

    /// <summary>Every stored bank row, also those that aren't shown because another stands for them.</summary>
    public IReadOnlyCollection<Transaction> Transactions => _transactions.Values;

    public Transaction? Transaction(string id) => _transactions.GetValueOrDefault(id);

    /// <summary>The rows the user will have more of once these come in.</summary>
    public IReadOnlyList<string> Added(IReadOnlyList<Transaction> incoming) => StatementPairs.Added(_transactions.Values, incoming);

    /// <summary>Which rows the user has because of these, looking back over several files: the ids as they are shown now.</summary>
    public IReadOnlySet<string> AddedBy(IEnumerable<string> importedIds)
    {
        var imported = importedIds.ToHashSet();
        var all = _transactions.Values.ToLookup(t => imported.Contains(t.Id));
        return StatementPairs.Added(all[false].ToList(), all[true].ToList()).ToHashSet();
    }

    // Rows that came in from two statement layouts. Both stay stored, so it doesn't matter which came
    // first or on which PC.
    private List<StatementPair> Pairs => _pairs ??= StatementPairs.Find(_transactions.Values);

    // Where it is certain which two are the same: the id of the row shown, and of those it stands for: one of Revolut's other layout, one of Spiir's
    // export, or both.
    private Dictionary<string, List<string>> Covered =>
        _covered ??= Pairs.Where(p => p.IsSure).GroupBy(p => p.Full.Id).ToDictionary(g => g.Key, g => g.Select(p => p.Brief.Id).ToList());

    private IEnumerable<Transaction> Shown()
    {
        var covered = Pairs.Select(p => p.Brief.Id).ToHashSet();
        return _transactions.Values.Where(t => !covered.Contains(t.Id)).Concat(_byHand.Values);
    }

    // What the imports say is missing goes with one of the card's rows. It counts for all of them.
    private IEnumerable<Transaction> WithGaps(IEnumerable<Transaction> shown)
    {
        var unread = string.Join('\n', _imports.Values.SelectMany(i => i.Unread ?? []));
        var transactions = shown.ToList();
        if (unread != "" && transactions.FindIndex(t => t.IsCard) is >= 0 and var at)
            transactions[at] = transactions[at].WithUnread(unread);
        return transactions;
    }

    // What the user said about either of the two counts for the one shown.
    private Dictionary<string, Assignment> Assignments()
    {
        var assignments = new Dictionary<string, Assignment>(_assignments);
        foreach (var (shown, covered) in Covered)
            if (covered.Count(assignments.Remove) > 0 || assignments.ContainsKey(shown))
                assignments[shown] = ReadAssignment(shown, Current);
        // What was suggested for one typed in says nothing about it once it is another payment, wherever that was changed or undone.
        foreach (var (id, tx) in _byHand)
            if (assignments.TryGetValue(id, out var said) && said.Suggestion?.IsFor(tx) == false)
                assignments[id] = said with { Suggestion = null };
        return assignments;
    }

    // The payment each time the user left one out takes out, by its id as it is shown. What is stored names the row it was said of, on
    // that row and on its other version, so it is known for one and the same whichever of them a later import leaves. It takes out
    // one payment, also where equal ones pair up another way since.
    private ILookup<string, string> LeftOutBy => _leftOutBy ??= FindLeftOut();

    private ILookup<string, string> FindLeftOut()
    {
        if (!_assignments.Values.Any(a => a.LeftOut is not null))
            return Array.Empty<(string Id, string Said)>().ToLookup(c => c.Id, c => c.Said);
        var briefs = Pairs.ToLookup(p => p.Full.Id, p => p.Brief.Id);
        return Shown().SelectMany(t => briefs[t.Id].Select(brief => (Said: SaidLeftOut(brief), t.Id, Rank: 2)).Prepend((Said: SaidLeftOut(t.Id), t.Id, Rank: 1)))
            .Where(c => c.Said is not null).GroupBy(c => c.Said!)
            .Select(g => (g.Key, g.OrderBy(c => c.Id == g.Key ? 0 : c.Rank).ThenBy(c => c.Id, StringComparer.Ordinal).First().Id)).ToLookup(c => c.Id, c => c.Key);
    }

    // The row it was said of, or null. A copy counts only as long as that one says so too: Undo takes back just what it was said of.
    private string? SaidLeftOut(string id) => Stored(id).LeftOut is { } said && Stored(said).LeftOut == said ? said : null;

    // What one of a pair says of being left out and the other doesn't know, for when only the other is left. Where both were left out,
    // such as on two PCs, each keeps its own word: replaced by each other's, neither would hold.
    private IEnumerable<(string From, string To, string Said)> LeftOutToPassOn() => Pairs
        .SelectMany(p => new[] { (From: p.Full.Id, To: p.Brief.Id), (From: p.Brief.Id, To: p.Full.Id) })
        .Where(c => SaidLeftOut(c.From) is not null && SaidLeftOut(c.To) is null).Select(c => (c.From, c.To, SaidLeftOut(c.From)!)).DistinctBy(c => c.To);

    // Taking an import back can bring the other layout's row into view, or an equal one. What was left out stays out: the row that
    // takes its place is told. Never one that counted before, nor one that says so of another payment.
    private List<(Entry, string?)> LeftOutToKeep(IReadOnlySet<string> gone)
    {
        var writes = new List<(Entry, string?)>();
        if (!gone.Any(id => SaidLeftOut(id) is not null))
            return writes;
        var left = _transactions.Values.Where(t => !gone.Contains(t.Id)).OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
        var fulls = StatementPairs.Find(left).ToDictionary(p => p.Brief.Id, p => p.Full.Id);
        string RowOf(string id) => fulls.GetValueOrDefault(id, id);
        var others = Pairs.SelectMany(p => new[] { (Id: p.Full.Id, Other: p.Brief.Id), (Id: p.Brief.Id, Other: p.Full.Id) }).ToLookup(p => p.Id, p => p.Other);
        var before = Shown().Select(t => t.Id).ToHashSet();
        var kept = left.Where(t => SaidLeftOut(t.Id) is not null).ToList();
        var (known, isOut) = (kept.Select(t => SaidLeftOut(t.Id)!).ToHashSet(), kept.Select(t => RowOf(t.Id)).ToHashSet());
        foreach (var id in gone.Order(StringComparer.Ordinal))
        {
            if (SaidLeftOut(id) is not { } said || others[id].FirstOrDefault(o => !gone.Contains(o)) is not { } other || !known.Add(said))
                continue;
            // Both versions say so of the same payment, such as on two PCs.
            if (SaidLeftOut(other) is { } theirs && LeftOutBy.Any(row => row.Contains(said) && row.Contains(theirs)))
                continue;
            var next = left.Where(t => t.Id == other || RevolutAccounts.AreEqual(t, _transactions[id])).OrderBy(t => t.Id == other ? 0 : 1).FirstOrDefault(t => SaidLeftOut(t.Id) is null
                && !isOut.Contains(RowOf(t.Id)) && (!before.Contains(RowOf(t.Id)) || LeftOutBy[RowOf(t.Id)].Contains(said)));
            if (next is null)
                continue;
            isOut.Add(RowOf(next.Id));
            writes.Add(Set(Assign, next.Id, "leftOut", said));
        }
        return writes;
    }

    /// <summary>What is stored for one version of a row, whatever the other says.</summary>
    public Assignment Stored(string id) => _assignments.GetValueOrDefault(id, Assignment.None);

    // Around the value of a row that stands for another, when an undo takes it back to what the other one says.
    // The value inside is the row's own from before, for when the two no longer go together.
    private const string InheritedStart = "{\"inherited\":", InheritedEnd = "}";

    private static bool IsMarked(string? stored) => stored?.StartsWith(InheritedStart, StringComparison.Ordinal) == true;

    private static string Marked(string? own) => InheritedStart + (own ?? "null") + InheritedEnd;

    /// <summary>What is stored for an entry itself, whatever the row's other version says.</summary>
    private string? Own(Entry entry) => Plain(_store.Get(entry));

    private static string? Plain(string? stored) => stored is null || !IsMarked(stored) ? stored
        : stored[InheritedStart.Length..^InheritedEnd.Length] is var own && own != "null" ? own : null;

    // Whether what counts for the user is stored with the version of the row that isn't shown: it is the later one.
    private bool IsInherited(Entry entry) => IsOfBoth(entry) && Covered.ContainsKey(entry.Id)
        && (IsMarked(_store.Get(entry)) || IsOutranked(entry, _store.StampOf(entry)));

    // Being left out isn't: it names the row it was said of, and each version keeps its own word.
    private static bool IsOfBoth(Entry entry) => entry.Kind == Assign && entry.Field != "leftOut";

    private bool IsOutranked(Entry entry, string? stamp) => IsOfBoth(entry) && Covered.TryGetValue(entry.Id, out var covered)
        && string.CompareOrdinal(_store.StampOf(entry with { Id = Latest(entry, covered) }), stamp) > 0;

    private string Latest(Entry entry, List<string> covered) => covered.MaxBy(id => _store.StampOf(entry with { Id = id }) ?? "", StringComparer.Ordinal)!;

    private string? Current(Entry entry) => Own(IsInherited(entry) ? entry with { Id = Source(entry, Covered[entry.Id]) } : entry);

    // A row that stood for another one once can itself be stood for now. Taken back to what that one said, it still says that, as of then.
    private string Source(Entry entry, List<string> covered) => Latest(entry, covered) is var latest && IsMarked(_store.Get(entry with { Id = latest }))
        && covered.Where(id => _store.StampOf(entry with { Id = id }) is not null && !IsMarked(_store.Get(entry with { Id = id }))).ToList() is { Count: > 0 } others ? Latest(entry, others) : latest;

    /// <summary>The months there are statements of, newest first, also where all of one was left out.</summary>
    public IReadOnlyList<YearMonth> Months => Imported.Select(t => YearMonth.Of(t.Date)).Distinct().OrderDescending().ToList();

    /// <summary>The currency totals are in: the one most rows have.</summary>
    public string BaseCurrency => _baseCurrency ??= MostUsed(ByLeftOut.Contains(false) ? ByLeftOut[false] : Imported);

    /// <summary>Whether a statement says so. Until then it is only assumed.</summary>
    public bool HasBaseCurrency => Imported.Any();

    // For an amount typed in before its currency was stored with it. Leaving payments out must not make other money of it.
    private string ImportedCurrency => MostUsed(Imported);

    private static string MostUsed(IEnumerable<Transaction> rows) =>
        rows.GroupBy(t => t.Currency).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key ?? "EUR";

    public string? GetSetting(string name) => Read<string>(Setting, name, "value");

    public void SetSetting(string name, string? value) => CommitQuietly([Set(Setting, name, "value", value)]);

    // Each name is a setting of its own and stays in it, so what two PCs add or take away at the same time all counts.
    // The one without a key is from when there could be only one.
    private const string OldOwnName = "ownName", OwnNameKey = OldOwnName + ":";

    /// <summary>The user's name as their banks write it, which is what tells their own transfers from payments. More than one where banks differ.</summary>
    public IReadOnlyList<string> OwnNames
    {
        get => Matching.OwnName.Distinct(StoredNames().Select(s => s.Name));
        set => ChangeOwnNames(OwnNames, value);
    }

    /// <summary>Changes only what the user changed in the names they were shown: another PC can have changed others meanwhile.</summary>
    public void ChangeOwnNames(IReadOnlyList<string> shown, IReadOnlyList<string> typed)
    {
        var names = Matching.OwnName.Distinct(typed);
        var kept = names.Select(Matching.OwnName.Key).ToHashSet();
        var gone = shown.Select(Matching.OwnName.Key).Where(k => !kept.Contains(k)).ToHashSet();
        var stored = StoredNames().ToLookup(s => Matching.OwnName.Key(s.Name), s => s.Id);
        var changes = gone.SelectMany(k => stored[k]).Select(id => (Id: id, Name: (string?)null)).ToList();
        foreach (var name in names.Except(shown))
        {
            var key = Matching.OwnName.Key(name);
            changes.AddRange(stored[key].DefaultIfEmpty(OwnNameKey + key).Select(id => (id, (string?)name)));
        }
        var writes = changes.Where(c => c.Name != GetSetting(c.Id)).Select(c => Set(Setting, c.Id, "value", c.Name)).ToList();
        // What is said of payments with the user's own name goes by their text as well, so a new name can take a choice away from finished ones.
        CommitQuietly([.. writes, .. KeptAsFiled(writes, _ => true)]);
    }

    private List<(string Id, string Name)> StoredNames() =>
        _store.Ids(Setting).Where(id => id == OldOwnName || id.StartsWith(OwnNameKey, StringComparison.Ordinal)).Order(StringComparer.Ordinal)
            .Where(id => GetSetting(id) is not null).Select(id => (id, GetSetting(id)!)).ToList();

    // Each account is a setting of its own, by number, so two PCs can each mark one.
    private const string Investing = "investing:";

    /// <summary>The accounts the user marked as being for investing, by number.</summary>
    public IReadOnlyDictionary<string, InvestingAccount> InvestingAccounts =>
        _store.Ids(Setting).Where(id => id.StartsWith(Investing, StringComparison.Ordinal)).Select(id => (Number: id[Investing.Length..], Marked: Read<InvestingAccount>(Setting, id, "value")))
            .Where(s => s.Marked is not null).ToDictionary(s => s.Number, s => s.Marked!);

    /// <param name="accounts">Those that change, by number, with where money put into them counts from now on. Null for one that isn't for investing.</param>
    public UndoStep SetInvestingAccounts(IReadOnlyDictionary<string, string?> accounts)
    {
        var known = InvestingAccounts;
        // With another category it is still marked since then, or it would go over what the user said of a row meanwhile.
        var writes = accounts.Where(a => known.GetValueOrDefault(a.Key)?.CategoryId != a.Value).Select(a => Set(Setting, Investing + a.Key, "value",
            a.Value is null ? null : known.GetValueOrDefault(a.Key) is { } marked ? marked with { CategoryId = a.Value } : new InvestingAccount(a.Value, _store.NextStamp()))).ToList();
        // One that isn't for investing any more was asked about, in a way.
        writes.AddRange(accounts.Where(a => a.Value is null && known.ContainsKey(a.Key)).Select(a => Set(Setting, NotInvesting + a.Key, "value", "yes")));
        writes.AddRange(WithoutHiddenTags(writes));
        // What goes to the account teaches nothing any more, and finished rows that learned from it stay.
        return Commit([.. writes, .. KeptAsFiled(writes, _ => true)]);
    }

    // By number as well, so every PC knows and none asks again.
    private const string NotInvesting = "notInvesting:";

    /// <summary>The accounts that some payments are about and that look like ones for investing. Not those the user marked or said no to.</summary>
    public IReadOnlyList<InvestingHint> InvestingHints(IReadOnlySet<string> rowIds)
    {
        var marked = InvestingAccounts;
        return rowIds.Count == 0 ? [] : InvestingHint.Find(Rows, rowIds, Tree, AccountSeen.SharedNumbers(Imported), OwnNames, n => marked.ContainsKey(n) || GetSetting(NotInvesting + n) is not null);
    }

    /// <summary>The user said that an account isn't for investing. It can still be marked in Settings.</summary>
    public void SayNotForInvesting(string number) => SetSetting(NotInvesting + number, "yes");

    /// <summary>Whether a transaction is split by itself when the user split the same merchant and amount before.</summary>
    public bool SplitsLikeBefore
    {
        get => GetSetting("splitLikeBefore") != "off";
        set => SetSetting("splitLikeBefore", value ? null : "off");
    }

    /// <summary>Whether spending is split into Shared and Private. Off hides both; what was tagged stays stored.</summary>
    public bool SharesCosts
    {
        get => GetSetting("sharesCosts") != "no";
        set => SetSetting("sharesCosts", value ? "yes" : "no");
    }

    /// <summary>Whether the user, on this PC or another, has said if they share costs.</summary>
    public bool HasSaidSharesCosts => GetSetting("sharesCosts") is not null;

    /// <summary>What the user wants to invest each month, or null for no goal, as it is to begin with.</summary>
    public InvestingGoal? InvestingGoal
    {
        get => Ledger.InvestingGoal.Parse(GetSetting("investingGoal"));
        set => SetSetting("investingGoal", value?.ToString());
    }

    // The first one has no month and counts for every month before the next. Each is a setting of its own.
    private const string Outside = "investedOutside", OutsideFrom = Outside + ":";

    /// <summary>What the user invests each month without it going through the imported accounts, by the month it counts from. The
    /// first has no month: it counts from the beginning.</summary>
    public IReadOnlyList<(YearMonth? From, decimal Amount, string Currency)> InvestedOutside
    {
        get
        {
            var later = _store.Ids(Setting).Where(id => id.StartsWith(OutsideFrom, StringComparison.Ordinal) && IsDay(id[OutsideFrom.Length..] + "-01"))
                .Select(id => (From: (YearMonth?)YearMonth.Parse(id[OutsideFrom.Length..]), Typed: Typed.Parse(GetSetting(id))))
                .Where(s => s.Typed is { Amount: >= 0 }).OrderBy(s => s.From).Select(s => (s.From, s.Typed!.Amount, s.Typed.Currency));
            var first = Typed.Parse(GetSetting(Outside)) is { Amount: > 0 } typed ? typed : new Typed(0, BaseCurrency);
            return [(null, first.Amount, first.Currency), .. later];
        }
    }

    /// <summary>What counts in a month. Nothing when it was typed in another currency than the totals are in.</summary>
    public decimal InvestedOutsideIn(YearMonth month) => InvestedOutsideAsTyped(month) is var typed && typed.Currency == BaseCurrency ? typed.Amount : 0;

    public Typed InvestedOutsideAsTyped(YearMonth month)
    {
        var (_, amount, currency) = InvestedOutside.Last(s => s.From is not { } from || from.CompareTo(month) <= 0);
        return new Typed(amount, currency);
    }

    /// <param name="from">The first month it counts for, with what was before left as it is. Null for every month.</param>
    /// <param name="currency">The one it was typed in, or null for that of the totals.</param>
    public UndoStep SetInvestedOutside(decimal amount, YearMonth? from, string? currency = null)
    {
        (Entry, string?) Write(string id, decimal? value) => Set(Setting, id, "value", value is { } typed ? new Typed(typed, currency ?? BaseCurrency).ToString() : null);
        // Later ones go: the user says how it is from here on.
        var replaced = InvestedOutside.Where(s => s.From is { } at && (from is not { } start || at.CompareTo(start) > 0)).Select(s => Write(OutsideFrom + s.From, null));
        return Commit([.. replaced, from is null ? Write(Outside, amount == 0 ? null : amount) : Write(OutsideFrom + from, amount)]);
    }

    /// <summary>The questions the user chose not to see again. Each is a setting of its own, so two PCs can each add one.</summary>
    public bool IsAsked(string question) => GetSetting("ask:" + question) != "off";

    public void StopAsking(string question) => SetSetting("ask:" + question, "off");

    public void AskAgain(IEnumerable<string> questions) => CommitQuietly(questions.Select(q => Set<string>(Setting, "ask:" + q, "value", null)).ToList());

    /// <summary>The month each PC exported first in the trial, by when it did.</summary>
    public IEnumerable<(YearMonth Month, string Stamp)> FirstExports =>
        _store.Ids(Export).Select(id => (Month: Read<string>(Export, id, "month"), Stamp: _store.StampOf(new Entry(Export, id, "month"))!))
            .Where(e => e.Month is not null).Select(e => (YearMonth.Parse(e.Month!), e.Stamp));

    public void RecordFirstExport(YearMonth month)
    {
        if (Read<string>(Export, _store.DeviceId, "month") is null)
            CommitQuietly([Set(Export, _store.DeviceId, "month", month.ToString())]);
    }

    /// <summary>Takes in what a finished sync brought from other PCs.</summary>
    public SyncResult FinishSync(SyncJob job)
    {
        var result = Sync.Finish(job);
        if (result.IsReplaced)
        {
            StartAnew(Edition.IsReset(job.Edition));
            DeleteOldSnapshots();
            return result;
        }
        Refresh([.. result.Received, .. DateOlderData()]);
        MergeCardPayment();
        if (result.Received.Any(c => c.Kind == Snap))
            DeleteOldSnapshots();
        return result;
    }

    // Data saved before the app kept these times gets them from when it was stored. They go in with that
    // same stamp, so every PC works out the same and no newer edit is replaced. A time that equals its own
    // stamp was worked out here (one the user's edit set is always a little older than its stamp), and moves
    // on when a later edit arrives from a PC that still runs the older version.
    private IReadOnlyList<Change> DateOlderData()
    {
        IEnumerable<Change> Dated(string kind, string field, params string[] sources) =>
            from id in _store.Ids(kind)
            let known = _store.StampOf(new Entry(kind, id, field))
            where known is null || _store.Get(new Entry(kind, id, field)) == JsonSerializer.Serialize(known, Json)
            let stamp = sources.Select(f => _store.StampOf(new Entry(kind, id, f))).Max(StringComparer.Ordinal)
            where stamp is not null && stamp != StateStore.SeedStamp
            select new Change(kind, id, field, JsonSerializer.Serialize(stamp, Json), stamp);

        return _store.Apply(Dated(RuleEntry, ChangedAt, Doc).Concat(Dated(Assign, DecidedAt, "category", "tag", "split", "reviewed")).ToList());
    }

    public string? GetLocal(string name) => _store.GetMeta("app." + name);

    public void SetLocal(string name, string? value) => _store.SetMeta("app." + name, value);

    private HashSet<string>? _inReview;

    /// <summary>
    /// The rows that have waited for review since the user last finished one with See summary. They stay among those that need it once they are filed,
    /// so the user can look over and change what they chose. Kept on this PC, as every PC shows its own list.
    /// </summary>
    public IReadOnlySet<string> InReview => _inReview ??= Parse<HashSet<string>>(GetLocal("inReview")) ?? [];

    public void KeepInReview(IEnumerable<string> rowIds)
    {
        var all = InReview.Union(rowIds).ToHashSet();
        if (all.Count != InReview.Count)
            SetInReview(all);
    }

    /// <summary>
    /// The user is done with these rows, and what is guessed about them is right (<see cref="Ledger.LedgerRow.IsGuessToAccept"/>). What was learned is written down, so later choices don't change it. One that still
    /// waits is shown all the same. Undo puts the rows back in the list.
    /// </summary>
    public UndoStep AcceptReview(IEnumerable<string> rowIds)
    {
        var ids = rowIds.ToHashSet();
        var guesses = Rows.Where(r => ids.Contains(r.Id) && (r.IsGuessToAccept || r is { IsFromPastChoices: true, NeedsReview: false }
            // Tagged while its category was only a suggestion, so now the user says yes to that too.
            || (r is { IsKept: true, IsUserCategory: true } && InReview.Contains(r.Id)))).Select(r => r.Id).ToHashSet();
        // What a rule filed is right as well. The rule still says what it is, but other choices for the merchant no longer do.
        var byRule = Rows.Where(r => ids.Contains(r.Id) && !guesses.Contains(r.Id) && InReview.Contains(r.Id)
            && r is { Source: RowSource.Rule or RowSource.Learned, CategoryId: not null, IsReviewed: false, NeedsReview: false, IsTransfer: false, IsPayingBack: false }).ToList();
        var step = guesses.Count + byRule.Count == 0 ? new UndoStep() : MarkReviewed(guesses, byRule);
        step.Accepted = InReview.Intersect(ids).ToList();
        SetInReview(InReview.Except(ids).ToHashSet());
        // With only finished rows nothing was written, but it is a change to take back all the same.
        if (step.Previous.Count == 0)
            Remember(step);
        return step;
    }

    private void SetInReview(HashSet<string> rowIds)
    {
        _inReview = rowIds;
        SetLocal("inReview", rowIds.Count == 0 ? null : JsonSerializer.Serialize(rowIds, Json));
    }

    internal static (Entry, string?) Set<T>(string kind, string id, string field, T? value) =>
        (new Entry(kind, id, field), value is null ? null : JsonSerializer.Serialize(value, Json));

    internal UndoStep Commit(IEnumerable<(Entry Entry, string? Value)> writes, Func<Entry, bool>? keepsPlace = null, IReadOnlySet<Entry>? asItWas = null)
    {
        // A decision that is about the category says so, also when that stays the same.
        var all = writes.ToList();
        var categories = all.Where(w => w.Entry is { Kind: Assign, Field: "category" }).Select(w => w.Entry.Id).ToHashSet();
        var asWas = (asItWas ?? new HashSet<Entry>()).SelectMany(e => new[] { e, e with { Field = CategoryAt } }).Where(e => !IsInherited(e)).ToHashSet();
        return Commit([.. all, .. all.Where(w => w.Entry is { Kind: Assign, Field: DecidedAt } && categories.Contains(w.Entry.Id)).Select(w => (w.Entry with { Field = CategoryAt }, w.Value))], e => asWas.Contains(e) || keepsPlace?.Invoke(e) == true, isQuiet: false, asItWas: asWas);
    }

    /// <summary>For what isn't among the <see cref="Changes"/>: what the app does by itself, imports, and settings that are as easily set back.</summary>
    private UndoStep CommitQuietly(IEnumerable<(Entry Entry, string? Value)> writes) => Commit(writes, _ => false, isQuiet: true);

    /// <summary>
    /// For changes to what is stored rather than to what the user chose, such as a category that was merged into
    /// another. What was said about a row keeps its place in time, so it doesn't outrank the row's other version,
    /// or a choice made on another PC that hasn't arrived yet.
    /// </summary>
    /// <param name="chosen">The writes among them that are a choice, and so count from now.</param>
    internal UndoStep CommitStored(IEnumerable<(Entry Entry, string? Value)> writes, IReadOnlyList<(Entry Entry, string? Value)>? chosen = null)
    {
        var all = writes.ToList();
        chosen = [.. chosen ?? [], .. WithoutHiddenTags([.. all, .. chosen ?? []])];
        var fresh = chosen.Select(w => w.Entry).ToHashSet();
        var lines = LinesWithoutHiddenTags(all);
        all.RemoveAll(w => lines.ContainsKey(w.Entry));
        all.AddRange(lines.Select(l => (l.Key, l.Value)));
        return Commit(all.Concat(chosen), e => e.Kind == Assign && !fresh.Contains(e), alsoUnchanged: IsDecisionTime);
    }

    private UndoStep Commit(IEnumerable<(Entry Entry, string? Value)> writes, Func<Entry, bool> keepsPlace, bool isQuiet = false, Func<Entry, bool>? alsoUnchanged = null, IReadOnlySet<Entry>? asItWas = null)
    {
        var all = writes.ToList();
        // What the user does about sharing builds on what they were shown.
        if (_isHalfSuggested && all.Any(w => w.Entry.Kind is Kind or Step))
            ConfirmSuggestedSharing();
        var undo = new UndoStep();
        undo.Nodes.UnionWith(_nodes.Keys.Where(id => Tree.SelfAndAncestors(id).Any(n => CategoryTree.IsSection(n.Id))));
        var changes = new List<(Entry Entry, string? Value)>();
        // The last write to an entry is the one that counts.
        foreach (var (entry, value) in all.GroupBy(w => w.Entry).Select(g => g.Last()))
        {
            var stored = _store.Get(entry);
            // A choice that says the same as the row's other version is still written: the two can come apart again.
            // So is one that says the same as what was only written down, or an earlier choice from another PC would beat it.
            if (alsoUnchanged?.Invoke(entry) == true ? false : keepsPlace(entry) ? Own(entry) == value : Current(entry) == value && !IsInherited(entry) && !_store.IsAsItWas(entry))
                continue;
            if (_store.StampOf(entry) is { } before)
                undo.Replaced[entry] = before;
            changes.Add((entry, keepsPlace(entry) && IsMarked(stored) ? Marked(value) : value));
            // A value that came from the row's other version goes back to coming from there, whatever it is by then.
            undo.Previous.Add((entry, !keepsPlace(entry) && IsInherited(entry) ? Marked(Own(entry)) : stored));
        }
        var written = _store.Write(changes, changes.Select(w => w.Entry).Where(keepsPlace).ToHashSet(), asItWas: asItWas);
        foreach (var (entry, value) in changes.Where(c => c.Entry.Kind is not (Tx or BriefTx or Import) && !keepsPlace(c.Entry)))
            undo.Values[entry] = value;
        foreach (var (entry, _) in changes.Where(c => c.Entry is { Kind: Assign, Field: "split" or "event" }))
        {
            var other = entry with { Field = entry.Field == "split" ? "event" : "split" };
            undo.Beside[other] = _store.Get(other);
        }
        foreach (var other in changes.Select(c => c.Entry).Where(IsAmountOrSplit).Select(OtherOfAmountAndSplit).ToList())
            undo.Beside[other] = _store.Get(other);
        foreach (var other in changes.SelectMany(c => Together(c.Entry)).Distinct())
            undo.Beside[other] = _store.Get(other);
        foreach (var change in written)
            (keepsPlace(change.Entry) ? undo.Amended : undo.Written)[change.Entry] = change.Stamp;
        if (!isQuiet)
            Remember(undo);
        Refresh(written);
        return undo;
    }

    /// <summary>
    /// Makes the second import the one that takes these rows away when it is undone, as it has them too and the
    /// first is about to be undone.
    /// </summary>
    internal static void HandOver(UndoStep from, UndoStep to, IReadOnlySet<string> rowIds)
    {
        // The same file imported again has one record, the latest import's. What was there before goes to the import that replaced it.
        bool IsShared(Entry entry) => entry.Kind is Tx or BriefTx ? rowIds.Contains(entry.Id)
            : entry.Kind == Import && to.Replaced.TryGetValue(entry, out var replaced) && from.Written.TryGetValue(entry, out var written) && replaced == written;
        foreach (var (entry, value) in from.Previous.Where(p => IsShared(p.Entry)))
        {
            // Where the second wrote the row as well, what was there before it was the first one's.
            to.Previous.RemoveAll(p => p.Entry == entry);
            to.Previous.Add((entry, value));
            if (from.Replaced.TryGetValue(entry, out var before))
                to.Replaced[entry] = before;
            else
                to.Replaced.Remove(entry);
            if (from.Written.TryGetValue(entry, out var stamp))
                to.Written.TryAdd(entry, stamp);
        }
    }

    /// <param name="keepRows">Bank rows to leave, as another import has them too.</param>
    /// <param name="earlier">Steps that can still be undone. One whose bank row comes back knows it by its new stamp.</param>
    public UndoResult Undo(UndoStep step, IReadOnlySet<string>? keepRows = null, IReadOnlyList<UndoStep>? earlier = null) => Undo(step, keepRows, earlier, []);

    /// <param name="staying">What a later step of the same change left as it is now. An earlier one leaves it too, also where that happens to be what it wrote.</param>
    private UndoResult Undo(UndoStep step, IReadOnlySet<string>? keepRows, IReadOnlyList<UndoStep>? earlier, HashSet<Entry> staying)
    {
        Forget(step);
        // Something said about the row since then stays.
        // So does a bank row that another import has brought in again, with a balance that was put right.
        bool IsOurs(Entry entry) => !(step.Amended.TryGetValue(entry, out var stamp) || (entry.Kind is Tx or BriefTx or Import && step.Written.TryGetValue(entry, out stamp)))
            || _store.StampOf(entry) == stamp;
        // Or a field that says something else by now, such as a tag from another PC. By value, as undoing a later edit brings
        // this one's back under a new stamp. For a rule that matters twice: without what a newer version of the app has added to
        // it, it would be a broader one, and would run.
        bool IsStillThere(Entry entry) => !staying.Contains(entry) && (!step.Values.TryGetValue(entry, out var value) || _store.Get(entry) == value);
        // Something made by the step, such as a ratio or a mark that the two settled up, stays as a whole once another PC has changed
        // anything in it. Without its date or its kind the rest of it would be there and count nowhere.
        var made = step.Previous.Where(p => p.Entry.Kind is Kind or Step or Paid or Settled or Node or Event or RuleEntry or Format or ByHand
                && (p.Entry.Field == Deleted ? p.Value is not null : p.Value is null && p.Entry.Field is "date" or "mine" or "name" or Doc))
            .Select(p => (p.Entry.Kind, p.Entry.Id)).ToHashSet();
        // For a transaction typed in, that is also what the user said about it since it was added, but not what was only suggested.
        // One that was only brought back from being deleted can have had all of that before.
        IEnumerable<Entry> PartsOf((string Kind, string Id) m) => _store.Fields(m.Kind, m.Id).Select(f => new Entry(m.Kind, m.Id, f))
            .Concat(m.Kind == ByHand && step.Previous.Contains((new Entry(ByHand, m.Id, Doc), null)) ? _store.Fields(Assign, m.Id).Where(f => f != "suggestion").Select(f => new Entry(Assign, m.Id, f)) : []);
        var changedSince = made.Where(m => PartsOf(m)
            .Any(e => _store.Get(e) is var now && (step.Values.TryGetValue(e, out var ours) ? now != ours : now is not null && !step.Previous.Any(p => p.Entry == e) && IsNewerThanStep(e)))).ToHashSet();
        // Nor does one go that has a file by now: nothing would show that any more.
        changedSince.UnionWith(made.Where(m => m.Kind == ByHand && step.Previous.Contains((new Entry(ByHand, m.Id, Doc), null)) && FilesOf(m.Id).Count > 0));
        // What a rule says goes together with when that was decided: one that another PC changed would lose to a choice it outranks.
        var rules = step.Previous.Where(p => p.Entry is { Kind: RuleEntry, Field: Doc or ChangedAt } && !IsStillThere(p.Entry)).Select(p => p.Entry.Id).ToHashSet();
        // Settings that belong together go back together or not at all.
        bool IsTogether(Entry entry) => Together(entry).All(o => !step.Beside.TryGetValue(o, out var then) || _store.Get(o) == then);
        // An event or a category that was made stays once something is in it, such as payments from another PC.
        var inUse = InUse(step, [.. changedSince.Select(c => c.Id), .. rules]);
        // A kind of shared is nothing without its ratio, nor the ratio without its kind.
        foreach (var ratio in made.Where(m => m.Kind == Step).ToList())
        {
            var (its, kind) = ((Step, ratio.Id), (Kind, Read<string>(Step, ratio.Id, "kind") ?? ""));
            if (made.Contains(kind) && (changedSince.Contains(its) || changedSince.Contains(kind) || inUse.Contains(kind.Item2)))
                changedSince.UnionWith([its, kind]);
        }
        // What was said about a transaction typed in when it was added stays with it.
        bool IsWhole(Entry entry) => !changedSince.Contains((entry.Kind == Assign ? ByHand : entry.Kind, entry.Id)) && !(entry.Kind is Event or Node or Kind && inUse.Contains(entry.Id)) && !(entry.Kind == RuleEntry && rules.Contains(entry.Id)) && IsTogether(entry);
        bool IsNewerThanStep(Entry entry) => string.CompareOrdinal(_store.StampOf(entry), step.Written.Values.Min(StringComparer.Ordinal)) > 0;
        // A choice for the version of a row that isn't shown stays behind a later one for the version that is.
        var shown = Covered.SelectMany(c => c.Value.Select(brief => (Brief: brief, Full: c.Key))).ToDictionary(c => c.Brief, c => c.Full);
        bool IsBehind(Entry entry) => entry.Kind == Assign && step.Written.TryGetValue(entry, out var at) && shown.TryGetValue(entry.Id, out var full)
            && string.CompareOrdinal(_store.StampOf(entry with { Id = full }), at) > 0;
        var writes = step.Previous.Where(p => IsOurs(p.Entry) && IsStillThere(p.Entry) && IsWhole(p.Entry) && !(p.Entry.Kind is Tx or BriefTx && keepRows?.Contains(p.Entry.Id) == true))
            .Select(p => step.Written.TryGetValue(p.Entry, out var at) && !IsMarked(p.Value) && IsOutranked(p.Entry, at) ? (p.Entry, Marked(p.Value)) : p).ToList();
        KeepWhatWouldNotFit(step, writes);
        // How a row was filed is no change of the user's own, and is gone once they said what it is.
        static bool Counts(Entry entry) => entry is not { Kind: Assign, Field: "filed" };
        var (back, all) = (writes.Count(w => Counts(w.Item1)), step.Previous.Count(p => Counts(p.Entry)));
        var result = back == all ? UndoResult.All : back == 0 ? UndoResult.Nothing : UndoResult.Part;
        // With a part of it still there, what it kept as it was has to be kept on.
        if (result != UndoResult.All)
            writes.RemoveAll(w => !Counts(w.Item1) && w.Item2 is null);
        // All in one go, so that nobody sees it count in between.
        writes.AddRange(LeftOutToKeep(writes.Where(w => w.Item1.Kind is Tx or BriefTx && w.Item2 is null).Select(w => w.Item1.Id).ToHashSet()));
        // What is put back takes the place in time of the change, not of now: something another PC said after that change still wins when
        // it only arrives later. Not where the change made something new, as half of that could come back.
        var ofStep = step.Previous.Select(p => p.Entry).ToHashSet();
        bool IsFromThen(Entry entry) => entry.Kind is not (Tx or BriefTx or Import) && !made.Contains((entry.Kind, entry.Id)) && ofStep.Contains(entry);
        var written = _store.Write(writes, step.Amended.Keys.Concat(writes.Select(w => w.Item1).Where(e => IsBehind(e) || IsFromThen(e))).ToHashSet(), isUndo: true);
        foreach (var change in written.Where(c => c.Kind is Tx or BriefTx or Import))
        {
            foreach (var other in earlier ?? [])
            {
                if (step.Replaced.TryGetValue(change.Entry, out var before) && other.Written.TryGetValue(change.Entry, out var theirs) && theirs == before)
                    other.Written[change.Entry] = change.Stamp;
            }
        }
        // The same for what kept its place in time: a step before this one still knows it as its own.
        foreach (var other in _changes.Concat(_before ?? []).SelectMany(AndEarlier).Concat(AndEarlier(step).Skip(1)))
        {
            foreach (var change in written)
            {
                if (step.Replaced.TryGetValue(change.Entry, out var before) && other.Amended.TryGetValue(change.Entry, out var theirs) && theirs == before)
                    other.Amended[change.Entry] = change.Stamp;
            }
        }
        if (step.Accepted.Count > 0)
            KeepInReview(step.Accepted);
        if (step.PutInReview.Count > 0)
            SetInReview(InReview.Except(step.PutInReview).ToHashSet());
        Refresh(written);
        // The list has rows again, though nothing about them was written.
        if (written.Count == 0 && step.Accepted.Count > 0)
            Changed?.Invoke(this, EventArgs.Empty);
        // One that made something which is needed by now stays, but not what was done before it.
        var first = step.Earlier;
        staying = [.. staying, .. step.Previous.Select(p => p.Entry).Except(writes.Select(w => w.Item1))];
        while (first is not null && InUse(first, []).Count > 0)
            (first, result) = (first.Earlier, result == UndoResult.Nothing ? result : UndoResult.Part);
        if (first is not null && Undo(first, null, null, staying) != result)
            result = UndoResult.Part;
        Undone?.Invoke(step);
        return result;
    }

    // Where the count of who owes whom starts and what was owed then. And the partner's name at the bank, with whether payments of
    // that name count as paying back without asking: that was said of this name and no other.
    private static readonly string[][] SettingsTogether = [["oweFrom", "oweStart", "oweCurrency"], ["payee", "payeeIsSure"]];

    private static IEnumerable<Entry> Together(Entry entry) => entry.Kind != Setting ? []
        : SettingsTogether.Where(g => g.Contains(entry.Id)).SelectMany(g => g).Select(id => entry with { Id = id });

    // The two values of a transaction typed in that have to add up.
    private static bool IsAmountOrSplit(Entry entry) => entry is { Kind: ByHand, Field: Doc } or { Kind: Assign, Field: "split" };

    private static Entry OtherOfAmountAndSplit(Entry entry) => entry.Kind == ByHand ? new Entry(Assign, entry.Id, "split") : new Entry(ByHand, entry.Id, Doc);

    // Takes out of an undo what can't be as it was any more next to what has changed since, so that it stays as it is now.
    private void KeepWhatWouldNotFit(UndoStep step, List<(Entry Entry, string? Value)> writes)
    {
        var after = writes.ToDictionary(w => w.Entry, w => w.Value);
        string? Value(Entry entry) => after.TryGetValue(entry, out var value) ? value : _store.Get(entry);
        string? Text(string kind, string id, string field) => Parse<string>(Value(new Entry(kind, id, field)));
        bool IsThere(string id) => CategoryTree.IsSection(id) || (Text(Node, id, "name") is not null
            && Parse<bool?>(Value(new Entry(Node, id, Deleted))) != true);
        void Drop(Func<Entry, bool> which)
        {
            foreach (var (entry, _) in writes.Where(w => which(w.Entry)))
                after.Remove(entry);
            writes.RemoveAll(w => which(w.Entry));
        }

        // A category whose name was taken meanwhile, or that would go back under one that is gone.
        for (var again = after.Keys.Any(e => e.Kind == Node); again;)
        {
            again = false;
            var nodes = _store.Ids(Node).Where(IsThere).Select(id => (Id: id, Name: Text(Node, id, "name")!, Parent: Text(Node, id, "parent") ?? "")).ToList();
            foreach (var node in nodes.Where(n => after.Keys.Any(e => e.Kind == Node && e.Id == n.Id)))
            {
                static bool IsSame(string name, string parent, string otherName, string otherParent) => name.Equals(otherName, StringComparison.OrdinalIgnoreCase)
                    && (CategoryTree.IsSection(parent) ? CategoryTree.IsSection(otherParent) : otherParent == parent);
                bool IsRival((string Id, string Name, string Parent) other) => other.Id != node.Id && IsSame(node.Name, node.Parent, other.Name, other.Parent)
                    // Two that can't be told apart already are no worse for it.
                    && !(_nodes.TryGetValue(node.Id, out var now) && _nodes.TryGetValue(other.Id, out var then) && IsSame(now.Name, now.ParentId ?? "", then.Name, then.ParentId ?? ""));
                if (IsThere(node.Parent) && !nodes.Any(IsRival))
                    continue;
                Drop(e => e.Kind == Node && e.Id == node.Id);
                again = true;
                break;
            }
        }
        // What was filed under one that won't be there goes on being where it is now. One that was missing before the change already is another matter.
        // Nor is one there whose category above it is gone.
        bool IsInTree(string id, int depth = 0) => CategoryTree.IsSection(id) || (depth < 5 && IsThere(id) && Text(Node, id, "parent") is { } above && IsInTree(above, depth + 1));
        var gone = step.Nodes.Where(id => !IsInTree(id)).ToHashSet();
        if (gone.Count > 0)
        {
            bool IsGone(string? id) => id is not null && gone.Contains(id);
            var left = writes.Where(w => w.Entry.Kind switch
            {
                Assign when w.Entry.Field == "category" => IsGone(Parse<string>(Plain(w.Value))),
                Assign when w.Entry.Field == "split" => Parse<List<SplitLine>>(Plain(w.Value))?.Any(l => IsGone(l.CategoryId)) == true,
                // By what it would say then, as the write can be the one that brings back what was deleted.
                Paid => IsGone(Text(Paid, w.Entry.Id, "category")),
                RuleEntry => Parse<AppRule>(Value(new Entry(RuleEntry, w.Entry.Id, Doc))) is { } rule && (IsGone(rule.CategoryId) || rule.Conditions.Any(c => c.Field == Categorization.RuleFields.Category && c.Values.Any(IsGone))),
                _ => false,
            }).Select(w => (w.Entry.Kind, w.Entry.Id)).ToHashSet();
            Drop(e => left.Contains((e.Kind, e.Id)));
            var suggested = writes.Where(w => w.Entry is { Kind: Assign, Field: "suggestion" } && Parse<Suggestion>(Plain(w.Value)) is { } s && s.Alternatives.Append(s.CategoryId).Any(IsGone)).Select(w => w.Entry).ToHashSet();
            Drop(suggested.Contains);
        }

        // A bank format whose files another one reads by now: an import takes the first that fits, which could be the old one.
        foreach (var id in writes.Where(w => w.Entry.Kind == Format).Select(w => w.Entry.Id).Distinct().ToList())
        {
            if (!_formats.ContainsKey(id) && Parse<bool?>(Value(new Entry(Format, id, Deleted))) != true && Parse<CsvFormat>(Value(new Entry(Format, id, Doc))) is { } format
                && _formats.Values.Any(f => CsvFormatParser.HaveSameHeader(f, format)))
                Drop(e => e.Kind == Format && e.Id == id);
        }

        // Which line is in which event is in two values. One of them doesn't go back when the other says something else since: the events
        // would end up on other lines, or on none.
        foreach (var (entry, value) in writes.Where(w => w.Entry is { Kind: Assign, Field: "split" or "event" }).ToList())
        {
            var other = entry with { Field = entry.Field == "split" ? "event" : "split" };
            if (after.ContainsKey(other) || !step.Beside.TryGetValue(other, out var then) || _store.Get(other) == then)
                continue;
            bool IsPerLine(string? events) => Plain(events) is { } text && text.StartsWith('[');
            if (entry.Field == "split" ? IsPerLine(_store.Get(other)) : IsPerLine(value))
                Drop(e => e.Kind == Assign && e.Id == entry.Id);
        }

        // The amount of a transaction typed in and the lines of its split. Where one of them has changed since, the other would no
        // longer add up to it, and a split that doesn't add up isn't used at all. Where both go back to what they were before the change, that is how it was.
        string? Before(Entry entry) => step.Previous.FirstOrDefault(p => p.Entry == entry) is { Entry.Kind: not null } was ? was.Value
            : step.Beside.TryGetValue(entry, out var then) ? then : _store.Get(entry);
        foreach (var id in writes.Where(w => IsAmountOrSplit(w.Entry)).Select(w => w.Entry.Id).Distinct().ToList())
        {
            var (doc, split) = (new Entry(ByHand, id, Doc), new Entry(Assign, id, "split"));
            static bool IsApart(string? doc, string? split) => Parse<StoredByHand>(doc) is { } typed && Parse<List<SplitLine>>(Plain(split)) is { Count: > 0 } lines && lines.Sum(l => l.Amount) != typed.Amount;
            if (IsApart(Value(doc), Value(split)) && (Value(doc), Value(split)) != (Before(doc), Before(split)))
                Drop(e => e.Kind is ByHand or Assign && e.Id == id);
        }
    }

    /// <summary>Takes an added category or event out again, unless something needs it by now.</summary>
    public UndoResult UndoUnlessUsed(UndoStep added) => InUse(added, []).Count > 0 ? UndoResult.Nothing : Undo(added);

    // The categories and events a step made that have to stay when it is undone, as something that stays is in them.
    private HashSet<string> InUse(UndoStep step, HashSet<string> staying)
    {
        HashSet<string> Made(string kind, string field) => step.Previous.Where(p => p.Entry.Kind == kind && p.Entry.Field == field && p.Value is null).Select(p => p.Entry.Id).ToHashSet();
        var (nodes, events, kinds, rules) = (Made(Node, "name"), Made(Event, "name"), Made(Kind, "name"), Made(RuleEntry, Doc));
        if (nodes.Count == 0 && events.Count == 0 && kinds.Count == 0)
            return [];
        // Rules that came in with it, from the same file, go when it goes.
        rules.ExceptWith(staying);
        IEnumerable<string?> referred =
        [
            .. _assignments.Values.SelectMany(a => (a.Split ?? []).Select(l => l.CategoryId).Append(a.Category).Append(a.Filed?.CategoryId).Concat(a.Filed?.Split?.Select(l => l.CategoryId) ?? []).Concat(a.Events.All)),
            // What the partner paid, also while sharing is off, or where a deleted one can come back.
            .. _store.Ids(Paid).Select(id => Read<string>(Paid, id, "category")),
            .. _events.Values.Where(e => !events.Contains(e.Id) || staying.Contains(e.Id)).Select(e => e.Into),
            .. _rules.Values.Where(r => !rules.Contains(r.Id)).SelectMany(r => r.Conditions.Where(c => c.Field == Categorization.RuleFields.Category).SelectMany(c => c.Values).Append(r.CategoryId)),
            .. _nodes.Values.Where(n => !nodes.Contains(n.Id) || staying.Contains(n.Id)).Select(n => n.ParentId),
            // Where money put into an account for investing counts, unless that was said along with it and goes too.
            .. InvestingAccounts.Where(a => !(new Entry(Setting, Investing + a.Key, "value") is var entry && step.Values.TryGetValue(entry, out var ours) && _store.Get(entry) == ours)).Select(a => a.Value.CategoryId),
        ];
        IEnumerable<string?> shared =
        [
            .. _assignments.Values.SelectMany(a => (a.Split ?? []).Select(l => l.Kind).Append(a.Kind)), .. _store.Ids(Paid).Select(id => Read<string>(Paid, id, "kind")),
            .. _events.Values.Where(e => !events.Contains(e.Id)).Select(e => e.Kind), .. _nodes.Values.Where(n => !nodes.Contains(n.Id)).Select(n => n.Kind), GetSetting("usualKind"),
            // Payments of a deleted kind can have become this one.
            .. _store.Ids(Kind).Where(id => Read<bool?>(Kind, id, Deleted) == true).Select(id => Read<string>(Kind, id, "into")),
            // Without its first one, a later ratio would count from the beginning.
            .. _store.Ids(Step).Where(id => !Made(Step, "mine").Contains(id) && Read<bool?>(Step, id, Deleted) != true).Select(id => Read<string>(Step, id, "kind")),
        ];
        var used = referred.OfType<string>().Where(id => nodes.Contains(id) || events.Contains(id)).Concat(shared.OfType<string>().Where(kinds.Contains)).ToHashSet();
        // A category stays with what it was made with: a subcategory needs the one above it, and that one needs something in it.
        for (var before = -1; before != used.Count;)
        {
            before = used.Count;
            foreach (var node in _nodes.Values.Where(n => nodes.Contains(n.Id) && n.ParentId is not null && nodes.Contains(n.ParentId)))
            {
                if (used.Contains(node.Id) || used.Contains(node.ParentId!))
                    used.UnionWith([node.Id, node.ParentId!]);
            }
        }
        return used;
    }

    private void Refresh(IReadOnlyList<Change> changes)
    {
        if (changes.Count == 0)
            return;
        foreach (var (kind, id) in changes.Select(c => (c.Kind, c.Id)).Distinct())
            Reload(kind, id);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // The rows as they would be with these changes.
    private IReadOnlyList<LedgerRow> RowsWith(IReadOnlyList<(Entry Entry, string? Value)> writes) => With(writes, () => Rows);

    private T With<T>(IReadOnlyList<(Entry Entry, string? Value)> writes, Func<T> look)
    {
        var changed = writes.Select(w => (w.Entry.Kind, w.Entry.Id)).Distinct().ToList();
        try
        {
            return _store.Try(writes, () =>
            {
                changed.ForEach(c => Reload(c.Kind, c.Id));
                return look();
            });
        }
        finally
        {
            changed.ForEach(c => Reload(c.Kind, c.Id));
        }
    }

    private void Reload(string kind, string id)
    {
        var isDeleted = Read<bool?>(kind, id, Deleted) == true;
        switch (kind)
        {
            case Tx or BriefTx:
                Update(_transactions, id, isDeleted ? null : Read<StoredTransaction>(kind, id, Doc)?.ToTransaction(id, isBrief: kind == BriefTx));
                (_pairs, _covered) = (null, null);
                break;
            case ByHand:
                Update(_byHand, id, isDeleted ? null : Read<StoredByHand>(ByHand, id, Doc)?.ToTransaction(id));
                break;
            case Assign:
                Update(_assignments, id, ReadAssignment(id, Own));
                break;
            case Node:
                Update(_nodes, id, isDeleted || Read<string>(Node, id, "name") is not { } name ? null
                    : new CategoryNode(id, Read<string>(Node, id, "parent"), name, Read<double?>(Node, id, "order") ?? 0, Read<string>(Node, id, "tag"), Read<string>(Node, id, "kind"), Read<string>(Node, id, "icon")));
                _tree = null;
                break;
            case Event:
                Update(_events, id, isDeleted || Read<string>(Event, id, "name") is not { } title ? null
                    : new LedgerEvent(id, title, Read<string>(Event, id, "createdAt") ?? "", Read<string>(Event, id, "into")) { Kind = Read<string>(Event, id, "kind") });
                _book = null;
                break;
            case FileEntry:
                ReloadFile(id, isDeleted);
                break;
            case RuleEntry:
                var rule = isDeleted ? null : Read<AppRule>(RuleEntry, id, Doc);
                Update(_rules, id, rule is null ? null : rule with
                {
                    Order = Read<double?>(RuleEntry, id, "order") ?? rule.Order,
                    ChangedAt = Read<string>(RuleEntry, id, ChangedAt) ?? "",
                });
                break;
            case Import:
                Update(_imports, id, isDeleted ? null : Read<ImportRecord>(Import, id, Doc));
                break;
            case Format:
                Update(_formats, id, isDeleted ? null : Read<CsvFormat>(Format, id, Doc));
                break;
            case Setting or Kind or Step or Paid or Settled or Rate:
                break;
            default:
                return;
        }
        ForgetWorkedOut();
    }

    private void ForgetWorkedOut() =>
        (_imported, _byLeftOut, _leftOutBy, _rows, _input, _repeats, _repeatIncome, _coverage, _sharing, _mine, _whole, _counted, _partnerPayments, _byId, _baseCurrency) = (null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);

    private static Assignment ReadAssignment(string id, Func<Entry, string?> get)
    {
        T? Value<T>(string field) => Parse<T>(get(new Entry(Assign, id, field)));
        return new Assignment
        {
            Category = Value<string>("category"),
            Tag = Value<string>("tag"),
            Kind = Value<string>("kind"),
            PaysBack = Value<bool?>("paysBack"),
            LeftOut = Value<string>("leftOut"),
            Reviewed = Value<bool?>("reviewed") == true,
            NotTransfer = Value<bool?>("notTransfer") == true,
            Suggestion = Value<Suggestion>("suggestion"),
            Split = Value<List<SplitLine>>("split"),
            // One for the row, or a list with one for each line.
            Events = Value<JsonElement?>("event") switch
            {
                { ValueKind: JsonValueKind.String } one => new EventNames([one.GetString()]),
                { ValueKind: JsonValueKind.Array } lines => new EventNames(lines.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList()),
                _ => EventNames.None,
            },
            Repeats = Value<string>("repeats"),
            RepeatEnds = Value<string>("repeatEnds"),
            RepeatKind = Value<string>("repeatKind"),
            DecidedAt = Value<string>(DecidedAt) ?? "",
            CategoryAt = Value<string>(CategoryAt) ?? "",
            KeptAt = Value<string>(KeptAt) ?? "",
            Filed = Value<FiledAs>("filed"),
        };
    }

    private static void Update<T>(Dictionary<string, T> values, string id, T? value) where T : class
    {
        if (value is null)
            values.Remove(id);
        else
            values[id] = value;
    }

    private T? Read<T>(string kind, string id, string field) => Parse<T>(_store.Get(new Entry(kind, id, field)));

    private static T? Parse<T>(string? json)
    {
        if (json is null)
            return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            // Written by a newer version of the app on another PC: left out here, kept in the store.
            return default;
        }
    }

    public void Dispose() => _store.Dispose();

    /// <summary>What the user typed in, as one value, so that two PCs can't each change another half of it.</summary>
    internal sealed record StoredByHand(string? Date, string? What, decimal Amount, string? Currency)
    {
        /// <summary>What a newer version of the app, on another PC, stored with it. Kept when this one writes it again.</summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; set; }

        public Transaction? ToTransaction(string id) => Date is null || !IsDay(Date) || Amount == 0 ? null
            : new TransactionByHand(id, DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), What ?? "", Amount, Currency ?? "EUR").ToTransaction();
    }

    /// <summary>A bank row as stored. Never edited after import.</summary>
    internal sealed record StoredTransaction(string Date, string Bank, string Account, string Description, string Counterparty,
        decimal Amount, string Currency, string? BankCategory, string? Reference, decimal? Balance, string File, int Line, string Raw,
        string? BookedAt = null, bool? Doubtful = null, string? Iban = null, string? OtherIban = null, decimal? BankValue = null, string? BankValueCurrency = null, string? Unread = null)
    {
        /// <summary>What a newer version of the app, on another PC, stored with the row. Kept when this one writes it again.</summary>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; set; }

        public static StoredTransaction From(Transaction t) => new(t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.Bank, t.Account,
            t.Description, t.Counterparty, t.Amount, t.Currency, NullIfEmpty(t.BankCategory), NullIfEmpty(t.Reference), t.BalanceAfter,
            t.SourceFile, t.SourceLine, t.RawLine, t.BookedAt?.ToString("s", CultureInfo.InvariantCulture), t.IsDoubtful ? true : null,
            NullIfEmpty(t.AccountIban), NullIfEmpty(t.CounterpartyIban), t.BankValue?.Amount, t.BankValue?.Currency, NullIfEmpty(t.Unread));

        public Transaction ToTransaction(string id, bool isBrief)
        {
            // Rows stored before the app kept the numbers still have the bank's own line.
            var (iban, other) = Iban is null && OtherIban is null && Bank == SebCsvParser.Name ? SebCsvParser.Ibans(Raw, Account, Reference ?? "") : (Iban ?? "", OtherIban ?? "");
            return SebCsvParser.AsCard(Plain(id, isBrief).WithIbans(iban, other));
        }

        private Transaction Plain(string id, bool isBrief) => new()
        {
            Id = id,
            Date = DateOnly.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            Bank = Bank,
            Account = Account,
            Description = Description,
            Counterparty = Counterparty,
            Amount = Amount,
            Currency = Currency,
            BankCategory = BankCategory ?? "",
            Reference = Reference ?? "",
            BalanceAfter = Balance,
            SourceFile = File,
            SourceLine = Line,
            RawLine = Raw,
            IsBrief = isBrief,
            BookedAt = BookedAt is null ? null : DateTime.ParseExact(BookedAt, "s", CultureInfo.InvariantCulture),
            IsDoubtful = Doubtful == true,
            Unread = Unread ?? "",
            // Rows stored before the app kept it still have the bank's own line.
            BankValue = BankValue is { } value && BankValueCurrency is { } currency ? (value, currency) : Bank == RevolutAccounts.Bank && !isBrief ? RevolutCsvParser.ValueInLine(Raw, Amount, Currency) : null,
        };

        private static string? NullIfEmpty(string value) => value == "" ? null : value;
    }
}
