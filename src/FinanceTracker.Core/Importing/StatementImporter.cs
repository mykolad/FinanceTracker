using System.Security.Cryptography;
using FinanceTracker.Matching;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Storage;

namespace FinanceTracker.Importing;

/// <summary>An account's rows that don't add up to its statement, imported because the user said so.</summary>
/// <param name="HasUnreadRows">Rows of the account couldn't be read, whether or not the others add up.</param>
/// <param name="IsUnclear">The rows add up, but some of their balances are left out and can't be worked out.</param>
public sealed record AcceptedDifference(string Account, string Currency, decimal Amount, bool HasUnreadRows = false, bool IsUnclear = false);

/// <summary>One imported file, kept for the Summary's sanity checks.</summary>
public sealed record ImportRecord(string Id, string FileName, string Bank, string ImportedAt, string From, string To,
    int Rows, int NewRows, int SkippedRows, List<AcceptedDifference> Differences)
{
    /// <summary>
    /// The card payments that couldn't be read in it (<see cref="CardGaps"/>). Also here, and not only with its rows: two PCs can each
    /// have imported another file with the same rows, and of a row only what one of them wrote is kept.
    /// </summary>
    public List<string>? Unread { get; init; }

    /// <summary>Up to which day it has everything, by account, where the bank says so: the last days can be without a payment.</summary>
    public Dictionary<string, DateOnly>? Until { get; init; }
}

public enum ImportStatus { Imported, ImportedWithWarnings, Blocked, NeedsAccount, Unrecognised, Unreadable, Repeated }

/// <summary>A file on the Import screen: what was found in it and what became of it.</summary>
public sealed class ImportedFile
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public ImportStatus Status { get; internal set; }
    public string Bank { get; init; } = "";
    public StatementParseResult Result { get; init; } = new([], [], []);

    /// <summary>The file's rows with their ids, in file order.</summary>
    public IReadOnlyList<Transaction> Rows { get; internal set; } = [];
    public int DuplicateRows { get; internal set; }

    /// <summary>How many of its rows are second copies of others in it: SEB can list a debit card's payments under the card and under its account.</summary>
    public int RowsListedTwice { get; internal set; }
    public IReadOnlyList<string> NewRowIds { get; internal set; } = [];

    /// <summary>The app keeps in mind that card payments in it couldn't be read, also when it brought in nothing new.</summary>
    public bool HasCardGaps { get; internal set; }

    /// <summary>The rows this file brought in, also those another statement had already.</summary>
    public IReadOnlyList<string> StoredRowIds { get; internal set; } = [];

    /// <summary>For a file that doesn't say whose it is: the accounts it could be, likeliest first.</summary>
    public IReadOnlyList<string> AccountChoices { get; init; } = [];

    /// <summary>For a file nobody could read: its first line, and how many it has.</summary>
    public string FirstLine { get; init; } = "";
    public int LineCount { get; init; }

    /// <summary>Set once the rows are in: takes the import back.</summary>
    public UndoStep? Undo { get; internal set; }

    /// <summary>Says which of two imports came later. "Import anyway" can come long after the file was added.</summary>
    internal int ImportNumber { get; set; }

    /// <summary>Set when the same payments came in before from another kind of statement.</summary>
    public RepeatedStatement? Repeats { get; init; }

    /// <summary>Imported although its balances don't add up, or its payments seem to be there already.</summary>
    public bool WasForced { get; internal set; }

    public IReadOnlyList<string> Accounts => Rows.Select(r => r.Account).Distinct().ToList();

    /// <summary>The rows either side of where an account's running balance jumps, for "Show rows".</summary>
    public IReadOnlyList<(Transaction? Row, decimal? Missing)> RowsAroundGap(BalanceCheck check, int around = 3)
    {
        var rows = (check.Rows ?? Rows.Where(r => r.Account == check.Account && r.Currency == check.Currency)).ToList();
        if (BalanceGap.Find(rows, isOldestFirst: check.Rows is not null) is not { } gap)
            return rows.TakeLast(around * 2).Select(r => ((Transaction?)r, (decimal?)null)).ToList();
        var start = Math.Max(0, gap.Index - around);
        return rows[start..gap.Index].Select(r => ((Transaction?)r, (decimal?)null))
            .Append((null, gap.Missing))
            .Concat(rows.Skip(gap.Index).Take(around).Select(r => ((Transaction?)r, (decimal?)null))).ToList();
    }
}

/// <summary>
/// Reads statement files into the workspace. Nothing is dropped quietly: a row that can't be read is
/// reported with its line, and a file whose balances don't add up brings in nothing until the user says so.
/// </summary>
public sealed class StatementImporter(Workspace workspace)
{
    /// <param name="account">The user's answer to which account the file is from.</param>
    public ImportedFile Import(string path, string? account = null)
    {
        var file = Read(path, account);
        if (file.Status is ImportStatus.Imported or ImportStatus.ImportedWithWarnings)
            Store(file);
        return file;
    }

    /// <summary>"Import anyway": the rows come in, and the Summary keeps showing the difference.</summary>
    public void ImportAnyway(ImportedFile file)
    {
        // Nothing to bring in, and so nothing the Summary could warn about.
        if (file.Rows.Count == 0)
            return;
        file.WasForced = true;
        file.Status = ImportStatus.ImportedWithWarnings;
        Store(file);
    }

    /// <summary>Takes an "Import anyway" back.</summary>
    /// <param name="session">The other files imported with it. What they have too stays, and is theirs from now on.</param>
    public void UndoImportAnyway(ImportedFile file, IEnumerable<ImportedFile>? session = null)
    {
        var stored = file.StoredRowIds.ToHashSet();
        var corrected = (file.Undo?.BankRows ?? []).Where(id => !stored.Contains(id)).ToHashSet();
        var kept = new HashSet<string>();
        var others = (session ?? []).Where(f => f != file && f.Undo is not null).ToList();
        foreach (var other in others)
        {
            var shared = other.Rows.Select(r => r.Id).Where(id => stored.Contains(id) && kept.Add(id)).ToList();
            other.StoredRowIds = [.. other.StoredRowIds, .. shared];
            // A balance this file put right stays right when the other one says the same.
            shared.AddRange(other.Rows.Where(r => corrected.Contains(r.Id) && !r.IsDoubtful && workspace.Transaction(r.Id)?.BalanceAfter == r.BalanceAfter)
                .Select(r => r.Id).Where(kept.Add));
            if (file.Undo is not null)
                Workspace.HandOver(file.Undo, other.Undo!, shared.ToHashSet());
        }
        if (file.Undo is { } undo)
            workspace.Undo(undo, kept, others.Select(f => f.Undo!).ToList());
        (file.Undo, file.WasForced, file.Status, file.NewRowIds, file.StoredRowIds) = (null, false, file.Repeats is null ? ImportStatus.Blocked : ImportStatus.Repeated, [], []);
    }

    /// <summary>Takes back everything these files brought in. What was there before them stays.</summary>
    public void UndoImports(IReadOnlyList<ImportedFile> files)
    {
        // From the last to the first, each back to what it found. None hands its rows on, as all of them go.
        var left = files.Where(f => f.Undo is not null).OrderBy(f => f.ImportNumber).ToList();
        while (left.Count > 0)
        {
            var file = left[^1];
            left.RemoveAt(left.Count - 1);
            workspace.Undo(file.Undo!, earlier: left.Select(f => f.Undo!).ToList());
            (file.Undo, file.WasForced, file.NewRowIds, file.StoredRowIds, file.HasCardGaps) = (null, false, [], [], false);
        }
    }

    public ImportedFile Read(string path, string? account = null)
    {
        try
        {
            // The built-in formats first: a described format must not take over a bank the app knows.
            IStatementParser[] parsers = [.. SupportedBank.BuiltIn, .. workspace.Formats.Values.Select(f => new CsvFormatParser(f, account))];
            var parser = parsers.FirstOrDefault(p => p.CanParse(path));
            if (parser is null)
                return Unrecognised(path, ImportStatus.Unrecognised);

            // All of a bank's accounts come in one layout. Guessing would merge two of them, and take
            // rows of one for duplicates of the other.
            if (account is null && parser is CsvFormatParser { Format: { AccountColumn: null } format })
            {
                return new ImportedFile
                {
                    Path = path,
                    Bank = parser.Bank,
                    Status = ImportStatus.NeedsAccount,
                    AccountChoices = workspace.Imported.Where(t => t.Bank == format.Bank).Select(t => t.Account).Prepend(format.Account).Distinct().ToList(),
                };
            }

            var result = parser.Read(path);
            var failed = result.FailedChecks.Select(c => (c.Account, c.Currency)).ToHashSet();
            var rows = WithIds(result.Transactions.Select(t => failed.Contains((t.Account, t.Currency)) ? t.AsDoubtful() : t).ToList());
            // Right bank, but not one row in it: more likely a changed layout than an empty month.
            if (rows.Count == 0 && result.Empty is null && result.Problems.Count == 0 && !result.FailedChecks.Any())
                return Unrecognised(path, ImportStatus.Unrecognised);
            var repeats = result.FailedChecks.Any() ? null : RepeatedStatement.Find(rows, workspace.Transactions);
            return new ImportedFile
            {
                Path = path,
                // A standard format is of the bank that the file names.
                Bank = rows.FirstOrDefault()?.Bank ?? result.Empty?.Bank ?? parser.Bank,
                Result = result,
                Rows = rows,
                Repeats = repeats,
                DuplicateRows = rows.Count(r => workspace.HasTransaction(r.Id)),
                Status = result.FailedChecks.Any() ? ImportStatus.Blocked
                    : repeats is not null ? ImportStatus.Repeated
                    : result.Problems.Count > 0 ? ImportStatus.ImportedWithWarnings : ImportStatus.Imported,
            };
        }
        catch (System.Xml.XmlException)
        {
            // Cut off in the middle, or changed by hand.
            return Unrecognised(path, ImportStatus.Unrecognised);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ImportedFile { Path = path, Status = ImportStatus.Unreadable };
        }
    }

    private static ImportedFile Unrecognised(string path, ImportStatus status)
    {
        var lines = File.ReadLines(path).Take(100_000).ToList();
        return new ImportedFile
        {
            Path = path,
            Status = status,
            // XML is often a single line.
            FirstLine = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) is { } first ? first[..Math.Min(first.Length, 500)] : "",
            LineCount = lines.Count,
        };
    }

    private static int _imports;

    private List<Transaction> WithIds(IReadOnlyList<Transaction> rows)
    {
        var ids = TransactionId.ForFile(rows, workspace.Transactions);
        return rows.Select((t, i) => t.WithId(ids[i])).ToList();
    }

    private void Store(ImportedFile file)
    {
        // Other files can have come in since this one was read.
        file.Rows = WithIds(file.Rows);
        var fresh = file.Rows.Where(r => !workspace.HasTransaction(r.Id)).ToList();
        // All are stored, but a row the user already has from another statement isn't new to them.
        // Nor is one of another file that is shown again, because with these rows it can't be told any more which one it is.
        file.StoredRowIds = fresh.Select(r => r.Id).ToList();
        file.NewRowIds = workspace.Added(fresh).Intersect(file.StoredRowIds).ToList();
        // Nothing to warn about: a statement of the whole year is imported again every month.
        file.RowsListedTwice = StatementPairs.Find(file.Rows).Count;
        file.DuplicateRows = file.Rows.Count - file.NewRowIds.Count - file.RowsListedTwice;
        var unread = CardGaps.WithMonths(file.Rows, file.Result.Unread);
        file.HasCardGaps = unread.Count > 0;
        // What is missing or couldn't be read may be of any day, so then the statement doesn't have everything up to its end.
        var failed = file.Result.FailedChecks.Select(c => c.Account).ToHashSet();
        var until = file.Result.Problems.Count > 0 ? [] : file.Result.Until.Where(u => !failed.Contains(u.Key)).ToDictionary();
        // A statement without payments still says that there were none up to its end.
        if (file.Rows.Count == 0 && unread.Count == 0 && until.Count == 0)
            return;
        string Day(Func<IEnumerable<DateOnly>, DateOnly> pick, string month) =>
            file.Rows.Count > 0 ? pick(file.Rows.Select(r => r.Date)).ToString("yyyy-MM-dd") : unread.Count > 0 ? month : pick(until.Values).ToString("yyyy-MM-dd");
        var record = new ImportRecord(
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.Path)))[..24].ToLowerInvariant(),
            file.Name, file.Bank, DateTimeOffset.Now.ToString("O"),
            Day(Enumerable.Min, unread.Count > 0 ? unread[0][..7] + "-01" : ""), Day(Enumerable.Max, unread.Count > 0 ? unread[^1][..7] + "-01" : ""),
            file.Rows.Count, file.NewRowIds.Count, file.Result.Problems.Count,
            file.Result.FailedChecks.Select(c => new AcceptedDifference(c.Account, c.Currency, Math.Abs(c.Difference), c.HasUnreadRows, c.IsUnclear)).ToList())
        {
            Unread = unread.Count > 0 ? unread : null,
            Until = until.Count > 0 ? until : null,
        };
        // The balance is what tells a row from others. When this file's own balances add up, one worked out since
        // the row first came in is added to it, and one that was wrong is replaced.
        var completed = file.Rows.Where(r => r is { BalanceAfter: not null, IsDoubtful: false } && workspace.Transaction(r.Id) is { } known
            && (known.BalanceAfter != r.BalanceAfter || known.IsDoubtful));
        // So are account numbers, for rows from before the app kept them, and what couldn't be read in this file of a card.
        var completedIds = (completed = completed.ToList()).Select(r => r.Id).ToHashSet();
        var numbered = file.Rows.Where(r => !completedIds.Contains(r.Id)).Select(r => (Row: r, Known: workspace.Transaction(r.Id)))
            .Select(r => (r.Row, r.Known, HasNumbers: r.Known is not null && r.Known.WithMissingIbans(r.Row) != r.Known,
                HasUnread: r.Known is not null && r.Known.WithUnread(r.Row.Unread).Unread != r.Known.Unread))
            .Where(r => r.HasNumbers || r.HasUnread)
            .Select(r => r.Known!.WithMissingIbans(r.Row).WithUnread(r.Row.Unread));
        file.ImportNumber = Interlocked.Increment(ref _imports);
        var changed = fresh.Concat(completed).Concat(numbered).ToList();
        // The same file again doesn't take the place of the day's snapshot. Any other can matter without new payments, as it says how far it goes and what couldn't be read.
        if (changed.Count > 0 || workspace.Imports.All(i => i.Id != record.Id))
            workspace.KeepBeforeImport();
        file.Undo = workspace.AddImport(record, changed);
    }
}
