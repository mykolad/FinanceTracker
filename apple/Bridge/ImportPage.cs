using System.Globalization;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using FinanceTracker.Rules;
using FinanceTracker.Storage;

namespace FinanceTracker.Apple;

/// <param name="Files">In the order they were added.</param>
/// <param name="New">Payments that are in the app because of these files.</param>
/// <param name="ToReview">Of those, how many wait for the user.</param>
/// <param name="Suggested">Of those that wait, how many have a suggestion.</param>
/// <param name="ReviewMonths">The months that something waits in, the newest first.</param>
/// <param name="ReviewTab">The tab of Transactions where it is, in the newest of them.</param>
/// <param name="NewestMonth">Of everything that came in, or null.</param>
public sealed record ImportAnswer(IReadOnlyList<FileLine> Files, int New, int ToReview, int Suggested, IReadOnlyList<string> ReviewMonths, string ReviewTab, string? NewestMonth);

/// <param name="State">"imported", "forced" (although something is wrong), "blocked" (doesn't add up), "repeated", "account" (whose is it), "unknown" (bank not recognised) or "unreadable".</param>
/// <param name="Reason">For "blocked" and "forced": "difference", "gap", "unclear" or "unread". For "unreadable": "open", "xml" or "table".</param>
/// <param name="Rows">In the file.</param>
/// <param name="Unread">Rows that couldn't be read and were skipped.</param>
/// <param name="FirstUnread">What was wrong with the first of them.</param>
/// <param name="OtherAccount">For "repeated": where the payments are already.</param>
/// <param name="Accounts">For "account": whose it could be, the likeliest first.</param>
/// <param name="Twice">Payments that the bank lists under a card and under its account. They count once.</param>
public sealed record FileLine(string Id, string Name, string State, string Bank, string? From, string? To, int Rows, int New, int Known, string? Reason, Difference? Difference, int Unread, string? FirstUnread,
    string? OtherAccount, IReadOnlyList<string> Accounts, int Twice);

public sealed record Difference(string Account, string Currency, string Sum, string Stated, string Missing);

/// <param name="Accounts">Those that don't add up, or all of them when everything does.</param>
/// <param name="Unread">The rows that couldn't be read, at most a hundred.</param>
public sealed record FileRows(IReadOnlyList<AccountRows> Accounts, IReadOnlyList<UnreadRow> Unread);

/// <param name="Rows">All of the account's, or only those around the place where its balance jumps.</param>
/// <param name="Count">All of the account's.</param>
/// <param name="Difference">Null when it adds up.</param>
public sealed record AccountRows(string Name, IReadOnlyList<FileRow> Rows, int Count, Difference? Difference);

/// <param name="Missing">For the gap between two rows: what is missing there. The rest is empty then.</param>
public sealed record FileRow(string Date, string Title, string Amount, string Currency, string? Missing);

public sealed record UnreadRow(string Place, string Message, string Hint, string Raw);

public sealed record KnownBank(string Name, string Export, string Covers, string Format, bool IsAdded);
public sealed record BanksAnswer(IReadOnlyList<KnownBank> Banks);

/// <summary>What the user says of an unknown bank's file. Columns are counted from 0. What is null the file doesn't have, or the app works it out.</summary>
public sealed record FormatWish(string Bank, int? Date, int? Amount, int? Description)
{
    public string? Account { get; set; }
    public string? DateFormat { get; set; }
    public string? DecimalSeparator { get; set; }
    public string? CurrencyCode { get; set; }
    public int? Counterparty { get; set; }
    public int? Currency { get; set; }
    public int? Balance { get; set; }
    public int? Reference { get; set; }
    public int? AccountColumn { get; set; }
    public int? Direction { get; set; }
    public int? MoneyIn { get; set; }
}

/// <param name="Columns">Their names. One without a name is called by its number.</param>
/// <param name="Rows">The first few.</param>
/// <param name="Wish">What the app is sure of.</param>
public sealed record FormatGuess(string Name, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, FormatWish Wish, IReadOnlyList<string> DateFormats);

/// <param name="First">The first payment as it would be imported, or null.</param>
/// <param name="Problem">What is wrong with the first row that can't be read.</param>
/// <param name="IsAllIn">No payment in the file is money going out, which is rarely right.</param>
public sealed record FormatTry(FileRow? First, int Readable, int Unread, string? Problem, bool IsAllIn, string DateFormat, string DecimalSeparator);

/// <summary>The Import page: the files that were added, what became of each, and taking that back. By the same rules as the Windows app.</summary>
public sealed class ImportPage(Workspace data)
{
    private const int RowsAroundGap = 5, UnreadListed = 100, FirstRows = 3;

    private sealed record Card(string Id, ImportedFile File);

    /// <param name="After">The user's last change before it. While that is the last one still, this can be taken back.</param>
    private sealed record Step(string Text, UndoStep? After, Action TakeBack);

    private readonly List<Card> _cards = [];
    private readonly List<Step> _steps = [];
    private readonly HashSet<string> _finished = [];
    private int _next;

    private StatementImporter Importer => new(data);

    /// <summary>What Undo would take back here, or null when the last thing the user did is another change, or nothing.</summary>
    public string? LastChange => Last?.Text;

    private Step? Last => _steps.LastOrDefault() is { } last && last.After == data.LastChange ? last : null;

    public void TakeBack()
    {
        var last = Last ?? throw new RefusedException("There is nothing to undo here.");
        _steps.Remove(last);
        last.TakeBack();
    }

    private void Done(string text, Action takeBack) => _steps.Add(new(text, data.LastChange, takeBack));

    public ImportAnswer Answer()
    {
        if (_cards.Count == 0)
            return new([], 0, 0, 0, [], TransactionsPage.Money, null);
        var ids = data.AddedBy(_cards.SelectMany(c => c.File.StoredRowIds));
        var rows = data.Rows.Where(r => ids.Contains(r.Id)).ToList();
        var open = rows.Where(r => TransactionsPage.IsOpen(data, r) || r.IsGuessToAccept).ToList();
        IReadOnlyList<string> months = [.. open.Select(r => r.Month).Distinct().OrderDescending().Select(TransactionsPage.Key)];
        var isInTransfers = open.Count > 0 && open.Where(r => TransactionsPage.Key(r.Month) == months[0]).All(r => r.IsTransfer);
        var days = _cards.Where(c => IsIn(c.File)).SelectMany(c => c.File.Rows).Select(r => r.Date).ToList();
        return new([.. _cards.Select(Line)], rows.Count, open.Count, open.Count(r => r.CategoryId is not null), months, isInTransfers ? TransactionsPage.Transfers : TransactionsPage.Money,
            days.Count == 0 ? null : TransactionsPage.Key(YearMonth.Of(days.Max())));
    }

    /// <summary>Good files come in even when others don't.</summary>
    public void Add(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return;
        var before = _cards.ToList();
        // Added again, perhaps after a fix: the new reading replaces the old one, unless that changed something.
        var names = paths.Select(Path.GetFileName).ToHashSet();
        _cards.RemoveAll(c => c.File.Undo is null && names.Contains(c.File.Name));
        var added = paths.Select(p => new Card(NextId(), Importer.Import(p))).ToList();
        _cards.AddRange(added);
        Imported(added, before, []);
    }

    /// <summary>The user's answer to whose statement a file is.</summary>
    public void SetAccount(string id, string account)
    {
        if (account.Trim() is not { Length: > 0 } name)
            throw new RefusedException("Give the account a name.");
        var before = _cards.ToList();
        Imported([ReadAgain(Find(id), name)], before, []);
    }

    private Card ReadAgain(Card card, string? account)
    {
        var again = card with { File = Importer.Import(card.File.Path, account) };
        _cards[_cards.IndexOf(card)] = again;
        return again;
    }

    // One Undo for everything that came in at once. The files that were there before are put back, except those the user is done with.
    private void Imported(IReadOnlyList<Card> added, List<Card> before, IReadOnlyList<UndoStep> formats)
    {
        var files = added.Select(c => c.File).Where(f => f.Undo is not null).ToList();
        if (files.Count == 0 && formats.Count == 0)
            return;
        Done(files.Count == 1 ? $"Imported {files[0].Name}" : files.Count == 0 ? "Set up a bank" : $"Imported {files.Count} files", () =>
        {
            Importer.UndoImports(files);
            foreach (var format in formats)
                data.Undo(format);
            _cards.Clear();
            _cards.AddRange(before.Where(c => !_finished.Contains(c.Id)));
        });
    }

    public void ImportAnyway(string id)
    {
        var card = Find(id);
        if (card.File.Status is not (ImportStatus.Blocked or ImportStatus.Repeated) || card.File.Rows.Count == 0)
            throw new RefusedException("There is nothing in this file to import.");
        Importer.ImportAnyway(card.File);
        Done($"Imported {card.File.Name} anyway", () =>
        {
            Importer.UndoImportAnyway(card.File, _cards.Select(c => c.File));
            _finished.Remove(card.Id);
            if (!_cards.Contains(card))
                _cards.Add(card);
        });
    }

    /// <summary>Only from the list, and only a file that brought in nothing.</summary>
    public void Remove(string id)
    {
        var card = Find(id);
        if (card.File.Undo is not null)
            throw new RefusedException("Its payments are in the app already. Undo takes them out.");
        var at = _cards.IndexOf(card);
        _cards.RemoveAt(at);
        Done($"Removed {card.File.Name}", () => _cards.Insert(Math.Min(at, _cards.Count), card));
    }

    /// <summary>The user goes on to review what came in, so the next import starts a list of its own. What still needs an answer stays.</summary>
    public void Finish()
    {
        foreach (var card in _cards.Where(c => IsIn(c.File)))
            _finished.Add(card.Id);
        _cards.RemoveAll(c => _finished.Contains(c.Id));
    }

    public FileRows Rows(string id)
    {
        var file = Find(id).File;
        var failed = file.Result.FailedChecks.ToList();
        IEnumerable<AccountRows> accounts = failed.Count > 0 ? failed.Select(c => OfCheck(file, c)) : file.Rows.GroupBy(r => (r.Account, r.Currency)).Select(g => new AccountRows(g.Key.Account, [.. g.Select(Row)], g.Count(), null));
        return new([.. accounts], [.. file.Result.Problems.Take(UnreadListed).Select(p => new UnreadRow(p.Place, $"The {p.Field} “{p.BadValue}” can't be read.", p.Hint, p.RawLine))]);
    }

    private static AccountRows OfCheck(ImportedFile file, BalanceCheck check)
    {
        var all = (check.Rows ?? file.Rows.Where(r => r.Account == check.Account && r.Currency == check.Currency)).ToList();
        var around = file.RowsAroundGap(check, RowsAroundGap);
        // Where the balance doesn't say at which place something is missing, all of them have to be looked at.
        IEnumerable<FileRow> rows = around.Any(r => r.Row is null) ? around.Select(r => r.Row is { } row ? Row(row) : new FileRow("", "", "", check.Currency, Amount(r.Missing ?? 0))) : all.Select(Row);
        return new(check.Account, [.. rows], all.Count, Of(check));
    }

    private static FileRow Row(Transaction row) => new(TransactionsPage.Day(row.Date), row.Description != "" ? row.Description : row.Counterparty, Amount(row.Amount), row.Currency, null);

    private static Difference Of(BalanceCheck check) => new(check.Account, check.Currency, Amount(check.RowSum), Amount(check.StatedChange), Amount(check.Difference));

    private static FileLine Line(Card card)
    {
        var file = card.File;
        var check = file.Result.FailedChecks.FirstOrDefault();
        var (state, reason) = file.Status switch
        {
            ImportStatus.Imported => ("imported", null),
            ImportStatus.ImportedWithWarnings => (file.WasForced ? "forced" : "imported", check is null ? null : ReasonOf(check)),
            ImportStatus.Blocked => ("blocked", ReasonOf(check!)),
            ImportStatus.Repeated => ("repeated", null),
            ImportStatus.NeedsAccount => ("account", null),
            ImportStatus.Unreadable => ("unreadable", "open"),
            _ when file.FirstLine.TrimStart('\uFEFF', ' ').StartsWith('<') => ("unreadable", "xml"),
            _ => CanDescribe(file.Path) ? ("unknown", null) : ("unreadable", "table"),
        };
        return new(card.Id, file.Name, state, file.Bank, file.Rows.Count == 0 ? null : TransactionsPage.Day(file.Rows.Min(r => r.Date)), file.Rows.Count == 0 ? null : TransactionsPage.Day(file.Rows.Max(r => r.Date)),
            file.Rows.Count, file.NewRowIds.Count, file.DuplicateRows, reason, check is null ? null : Of(check), file.Result.Problems.Count, file.Result.Problems.FirstOrDefault()?.Message,
            file.Repeats?.Account, file.AccountChoices, file.RowsListedTwice);
    }

    private static string ReasonOf(BalanceCheck check) => check.IsUnclear ? "unclear" : check.Difference != 0 ? "difference" : check.HasUnreadRows ? "unread" : "gap";

    public BanksAnswer Banks() => new([.. SupportedBank.All(data.Formats).Select(b => new KnownBank(b.Name, b.FilesToExport, b.Covers, b.FileFormat, b.IsAdded))]);

    // MARK: A bank the app doesn't know

    // A PDF or an Excel file has no columns to show. Text has zeros too where each letter is two bytes, which the file says at its start.
    private static bool CanDescribe(string path) => (File.ReadAllBytes(path) is var bytes && bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] || !bytes.AsSpan().Contains((byte)0)) && CsvGuess.FromFile(path) is { Columns.Length: >= 3, Rows.Count: > 0 };

    public FormatGuess Guess(string id)
    {
        var file = Find(id).File;
        var guess = CsvGuess.FromFile(file.Path);
        // Only what the rows bear out. The user is asked for the rest.
        var date = CsvGuess.DateFormatOf(guess.Rows, guess.Date) is not null ? guess.Date : Only(c => CsvGuess.DateFormatOf(guess.Rows, c) is not null);
        var wish = new FormatWish("", date, guess.Amount, guess.Description)
        {
            Counterparty = guess.Counterparty, Currency = guess.Currency, Balance = guess.Balance, Reference = guess.Reference, AccountColumn = guess.Account, Direction = guess.Direction, CurrencyCode = data.BaseCurrency,
        };
        if (Try(id, wish) is { Readable: 0, Unread: > 0 })
            wish = wish with { Amount = null };
        return new(file.Name, [.. guess.Columns.Select((c, i) => c != "" ? c : $"Column {i + 1}")], [.. guess.Rows.Take(FirstRows).Select(r => (IReadOnlyList<string>)[.. Enumerable.Range(0, guess.Columns.Length).Select(c => r.At(c))])],
            wish, CsvGuess.DateFormats);

        int? Only(Func<int, bool> fits) => Enumerable.Range(0, guess.Columns.Length).Where(fits).ToList() is [var one] ? one : null;
    }

    public FormatTry Try(string id, FormatWish wish)
    {
        var path = Find(id).File.Path;
        if (Format(path, wish) is not { } format)
            return new(null, 0, 0, null, false, "", "");
        var result = new CsvFormatParser(format).Read(path);
        var rows = result.Transactions;
        return new(rows.Count == 0 ? null : Row(rows[0]), rows.Count, result.Problems.Count, result.Problems.FirstOrDefault()?.Message, rows.Count > 1 && rows.All(r => r.Amount >= 0), format.DateFormat, format.DecimalSeparator.ToString());
    }

    /// <summary>From here on the app reads this bank's files. The one it was described with comes in, and so do others of the bank that were waiting.</summary>
    public void Save(string id, FormatWish wish)
    {
        var card = Find(id);
        if (wish.Bank.Trim() == "")
            throw new RefusedException("Give the bank a name.");
        if (Format(card.File.Path, wish) is not { } format)
            throw new RefusedException("Choose three different columns for the date, the amount and the description.");
        if (Try(id, wish).Readable == 0)
            throw new RefusedException("No payment can be read with these columns.");
        var before = _cards.ToList();
        var saved = data.SaveFormat(AppRule.NewId(), format);
        var added = new List<Card> { ReadAgain(card, format.Account) };
        added.AddRange(_cards.Where(c => c.File.Status == ImportStatus.Unrecognised).ToList().Select(c => ReadAgain(c, null)));
        Imported(added, before, [saved]);
    }

    private CsvFormat? Format(string path, FormatWish wish)
    {
        if (wish is not { Date: { } date, Amount: { } amount, Description: { } description } || new[] { date, amount, description }.Distinct().Count() < 3)
            return null;
        var guess = CsvGuess.FromFile(path);
        var bank = wish.Bank.Trim();
        return new CsvFormat
        {
            Bank = bank, Account = wish.Account?.Trim() is { Length: > 0 } account ? account : bank, Header = guess.Header, Delimiter = guess.Delimiter,
            DateColumn = date, AmountColumn = amount, DescriptionColumn = description,
            DateFormat = wish.DateFormat ?? CsvGuess.DateFormatOf(guess.Rows, date) ?? guess.DateFormat,
            DecimalSeparator = (wish.DecimalSeparator ?? "") is [var separator] ? separator : CsvGuess.DecimalSeparatorOf(guess.Rows, amount),
            Currency = wish.CurrencyCode?.Trim() is { Length: 3 } code ? code.ToUpperInvariant() : data.BaseCurrency,
            CounterpartyColumn = wish.Counterparty, CurrencyColumn = wish.Currency, BalanceColumn = wish.Balance, ReferenceColumn = wish.Reference, AccountColumn = wish.AccountColumn,
            DirectionColumn = wish.Direction, MoneyInColumn = wish.MoneyIn,
        };
    }

    private static bool IsIn(ImportedFile file) => file.Status is ImportStatus.Imported or ImportStatus.ImportedWithWarnings;

    private Card Find(string id) => _cards.FirstOrDefault(c => c.Id == id) ?? throw new RefusedException("This file isn't in the list any more.");

    private string NextId() => (++_next).ToString(CultureInfo.InvariantCulture);

    private static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
