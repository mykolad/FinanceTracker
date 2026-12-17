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
    internal List<(Entry Entry, string? Value)> Previous { get; } = [];
    public bool IsEmpty => Previous.Count == 0;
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
        Converters = { new JsonStringEnumConverter() },
    };

    // Rows of a single-account statement have a kind of their own. A version of the app that doesn't know
    // they can stand for another row would count both.
    private const string BriefTx = "briefTx";
    private const string Tx = "tx", Assign = "assign", Node = "node", RuleEntry = "rule", Import = "import", Format = "format", Setting = "setting", Export = "export";
    private const string Doc = "doc", Deleted = "deleted";

    // When the user last decided about a row or saved a rule. Values of their own rather than the
    // store's stamps, so undoing an edit also puts back when the earlier one was made.
    private const string DecidedAt = "decidedAt", ChangedAt = "changedAt";

    private readonly StateStore _store;
    private readonly Dictionary<string, Transaction> _transactions = [];
    private readonly Dictionary<string, Assignment> _assignments = [];
    private readonly Dictionary<string, CategoryNode> _nodes = [];
    private readonly Dictionary<string, AppRule> _rules = [];
    private readonly Dictionary<string, ImportRecord> _imports = [];
    private readonly Dictionary<string, CsvFormat> _formats = [];
    private CategoryTree? _tree;
    private List<LedgerRow>? _rows;
    private LedgerInput? _input;
    private List<StatementPair>? _pairs;
    private Dictionary<string, string>? _covered;

    /// <summary>Raised after any change, from this PC or another.</summary>
    public event EventHandler? Changed;

    public SyncFolder Sync { get; }

    public Workspace(StateStore store)
    {
        _store = store;
        Sync = new SyncFolder(store);
        _store.Seed(StarterData.Values());
        DateOlderData();
        foreach (var kind in _store.Kinds)
            foreach (var id in _store.Ids(kind))
                Reload(kind, id);
    }

    public CategoryTree Tree => _tree ??= new CategoryTree(_nodes.Values);

    public IReadOnlyCollection<AppRule> Rules => _rules.Values;

    public IReadOnlyCollection<ImportRecord> Imports => _imports.Values;

    public IReadOnlyDictionary<string, CsvFormat> Formats => _formats;

    public LedgerInput Input => _input ??= new LedgerInput(
        Shown().OrderByDescending(t => t.Date).ThenBy(t => t.Account, StringComparer.Ordinal).ThenBy(t => t.SourceLine).ToList(),
        Tree, _rules.Values.ToList(), Assignments(), SplitsLikeBefore);

    /// <summary>Every transaction, newest first.</summary>
    public IReadOnlyList<LedgerRow> Rows => _rows ??= LedgerBuilder.Build(Input);

    public bool HasTransaction(string id) => _transactions.ContainsKey(id);

    /// <summary>Of rows about to come in, the ones the user already has from a statement in another layout.</summary>
    public IReadOnlySet<string> AlsoInOtherStatements(IReadOnlyList<Transaction> incoming)
    {
        var ids = incoming.Select(t => t.Id).ToHashSet();
        return RevolutAccounts.Pair(_transactions.Values.Concat(incoming))
            .SelectMany(p => new[] { p.Brief.Id, p.Full.Id }).Where(ids.Contains).ToHashSet();
    }

    /// <summary>The ids these rows are shown under, now that a fuller statement may have come in since.</summary>
    public IReadOnlySet<string> ShownIds(IEnumerable<string> ids)
    {
        var shownAs = Pairs.ToDictionary(p => p.Brief.Id, p => p.Full.Id);
        return ids.Select(id => shownAs.GetValueOrDefault(id, id)).ToHashSet();
    }

    // Rows that came in from two statement layouts. Both stay stored, so it doesn't matter which came
    // first or on which PC.
    private List<StatementPair> Pairs => _pairs ??= RevolutAccounts.Pair(_transactions.Values);

    // Where it is certain which two are the same: the id of the row shown, and of the one it stands for.
    private Dictionary<string, string> Covered =>
        _covered ??= Pairs.Where(p => p.IsSure).ToDictionary(p => p.Full.Id, p => p.Brief.Id);

    private IEnumerable<Transaction> Shown()
    {
        var covered = Pairs.Select(p => p.Brief.Id).ToHashSet();
        return _transactions.Values.Where(t => !covered.Contains(t.Id));
    }

    // What the user said about either of the two counts for the one shown.
    private Dictionary<string, Assignment> Assignments()
    {
        var assignments = new Dictionary<string, Assignment>(_assignments);
        foreach (var (shown, covered) in Covered)
            if (assignments.Remove(covered) || assignments.ContainsKey(shown))
                assignments[shown] = ReadAssignment(shown, Current);
        return assignments;
    }

    // The value an entry has for the user. A row that stands for another takes the later of the two.
    private string? Current(Entry entry)
    {
        if (entry.Kind == Assign && Covered.TryGetValue(entry.Id, out var covered) && entry with { Id = covered } is var other
            && string.CompareOrdinal(_store.StampOf(other), _store.StampOf(entry)) > 0)
            return _store.Get(other);
        return _store.Get(entry);
    }

    public IReadOnlyList<YearMonth> Months => Rows.Select(r => r.Month).Distinct().OrderDescending().ToList();

    /// <summary>The currency totals are in: the one most rows have.</summary>
    public string BaseCurrency =>
        Shown().GroupBy(t => t.Currency).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key ?? "EUR";

    public string? GetSetting(string name) => Read<string>(Setting, name, "value");

    public void SetSetting(string name, string? value) => Commit([Set(Setting, name, "value", value)]);

    /// <summary>The user's name as the bank writes it, which is what tells their own transfers from payments.</summary>
    public string? OwnName
    {
        get => GetSetting("ownName");
        set => SetSetting("ownName", string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    /// <summary>Whether a transaction is split by itself when the user split the same merchant and amount before.</summary>
    public bool SplitsLikeBefore
    {
        get => GetSetting("splitLikeBefore") != "off";
        set => SetSetting("splitLikeBefore", value ? null : "off");
    }

    /// <summary>The month each PC exported first in the trial, by when it did.</summary>
    public IEnumerable<(YearMonth Month, string Stamp)> FirstExports =>
        _store.Ids(Export).Select(id => (Month: Read<string>(Export, id, "month"), Stamp: _store.StampOf(new Entry(Export, id, "month"))!))
            .Where(e => e.Month is not null).Select(e => (YearMonth.Parse(e.Month!), e.Stamp));

    public void RecordFirstExport(YearMonth month)
    {
        if (Read<string>(Export, _store.DeviceId, "month") is null)
            Commit([Set(Export, _store.DeviceId, "month", month.ToString())]);
    }

    /// <summary>Takes in what a finished sync brought from other PCs.</summary>
    public SyncResult FinishSync(SyncJob job)
    {
        var result = Sync.Finish(job);
        Refresh([.. result.Received, .. DateOlderData()]);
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

    internal static (Entry, string?) Set<T>(string kind, string id, string field, T? value) =>
        (new Entry(kind, id, field), value is null ? null : JsonSerializer.Serialize(value, Json));

    internal UndoStep Commit(IEnumerable<(Entry Entry, string? Value)> writes)
    {
        // The last write to an entry is the one that counts.
        var final = writes.GroupBy(w => w.Entry).Select(g => g.Last()).ToList();
        var undo = new UndoStep();
        var entries = final.Select(w => w.Entry).ToHashSet();
        // A value written to the version of a row that isn't shown would be the later one, so the one shown
        // is written again after it even when it stays the same.
        bool IsChange((Entry Entry, string? Value) w) => Current(w.Entry) != w.Value
            || (w.Entry.Kind == Assign && Covered.TryGetValue(w.Entry.Id, out var covered) && entries.Contains(w.Entry with { Id = covered }));
        var changes = final.Where(IsChange).ToList();
        undo.Previous.AddRange(changes.Select(w => (w.Entry, Current(w.Entry))));
        Refresh(_store.Write(changes));
        return undo;
    }

    public void Undo(UndoStep step) => Commit(step.Previous);

    private void Refresh(IReadOnlyList<Change> changes)
    {
        if (changes.Count == 0)
            return;
        foreach (var (kind, id) in changes.Select(c => (c.Kind, c.Id)).Distinct())
            Reload(kind, id);
        Changed?.Invoke(this, EventArgs.Empty);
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
            case Assign:
                Update(_assignments, id, ReadAssignment(id, _store.Get));
                break;
            case Node:
                Update(_nodes, id, isDeleted || Read<string>(Node, id, "name") is not { } name ? null
                    : new CategoryNode(id, Read<string>(Node, id, "parent"), name, Read<double?>(Node, id, "order") ?? 0, Read<string>(Node, id, "tag")));
                _tree = null;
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
            case Setting:
                break;
            default:
                return;
        }
        (_rows, _input) = (null, null);
    }

    private static Assignment ReadAssignment(string id, Func<Entry, string?> get)
    {
        T? Value<T>(string field) => Parse<T>(get(new Entry(Assign, id, field)));
        return new Assignment
        {
            Category = Value<string>("category"),
            Tag = Value<string>("tag"),
            Reviewed = Value<bool?>("reviewed") == true,
            NotTransfer = Value<bool?>("notTransfer") == true,
            Suggestion = Value<Suggestion>("suggestion"),
            Split = Value<List<SplitLine>>("split"),
            DecidedAt = Value<string>(DecidedAt) ?? "",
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

    /// <summary>A bank row as stored. Never edited after import.</summary>
    internal sealed record StoredTransaction(string Date, string Bank, string Account, string Description, string Counterparty,
        decimal Amount, string Currency, string? BankCategory, string? Reference, decimal? Balance, string File, int Line, string Raw)
    {
        public static StoredTransaction From(Transaction t) => new(t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.Bank, t.Account,
            t.Description, t.Counterparty, t.Amount, t.Currency, NullIfEmpty(t.BankCategory), NullIfEmpty(t.Reference), t.BalanceAfter,
            t.SourceFile, t.SourceLine, t.RawLine);

        public Transaction ToTransaction(string id, bool isBrief) => new()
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
        };

        private static string? NullIfEmpty(string value) => value == "" ? null : value;
    }
}
