using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using FinanceTracker.Ledger;

namespace FinanceTracker.Storage;

/// <summary>A receipt or another file the user put with a transaction. What is in it is read only when it is opened.</summary>
public sealed record RowFile(string Id, string RowId, string Name, long Size, DateOnly Added)
{
    /// <summary>A photo or a PDF is far below it. Everything of it goes through the sync folder.</summary>
    public const long MaxSize = 10 * 1024 * 1024;

    /// <summary>
    /// Kinds that are only looked at. A file can come from another PC, or from somebody who can write in the sync folder, and opening it hands it
    /// to Windows, so none that Windows would run or that can have macros, as an .odt can.
    /// </summary>
    public static readonly IReadOnlyList<string> Kinds = [".pdf", ".jpg", ".jpeg", ".png", ".heic", ".webp", ".gif", ".tif", ".tiff", ".bmp", ".txt", ".docx", ".xlsx"];

    public static bool IsKind(string name) => Kinds.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>The name for a copy on the disk, whatever is stored: no folders, and nothing Windows can't have in a name.</summary>
    public string SafeName
    {
        get
        {
            var name = string.Concat(Name.Select(c => c < ' ' || "\\/:*?\"<>|".Contains(c) ? '_' : c)).TrimEnd('.', ' ');
            var end = Path.GetExtension(name);
            var start = name[..^end.Length].Trim();
            // Some names mean a device in Windows, also with more after a dot, as in "CON.receipt.pdf". So none that short is used as it is.
            return (start.Length == 0 || start.Split('.')[0].Trim().Length is 3 or 4 ? $"file {start[..Math.Min(start.Length, 80)]}".Trim() : start[..Math.Min(start.Length, 80)]) + end;
        }
    }
}

/// <summary>Notes and files that the user put with transactions. Neither says anything about how a transaction counts.</summary>
public sealed partial class Workspace
{
    internal const string FileEntry = "file", Data = "data", Note = "note";

    /// <summary>How long a file that was taken out can still come back, by Undo on any PC.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(7);

    private readonly Dictionary<string, RowFile> _files = [];
    private ILookup<string, RowFile>? _filesByRow;

    private sealed record StoredFile(string Row, string Name, long Size, string Added)
    {
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; init; }
    }

    public string? NoteOf(string rowId) => Parse<string>(Current(new Entry(Assign, rowId, Note)));

    /// <summary>In the order they were added. Also those of the row's other version, from another statement.</summary>
    public IReadOnlyList<RowFile> FilesOf(string rowId)
    {
        if (_files.Count == 0)
            return [];
        var byRow = _filesByRow ??= _files.Values.ToLookup(f => f.RowId);
        return (Covered.TryGetValue(rowId, out var others) ? others.Prepend(rowId).SelectMany(id => byRow[id]) : byRow[rowId])
            .OrderBy(f => _store.StampOf(new Entry(FileEntry, f.Id, Doc)), StringComparer.Ordinal).ToList();
    }

    /// <summary>The notes of some rows, by id.</summary>
    public IReadOnlyDictionary<string, string> NotesOf(IEnumerable<LedgerRow> rows) =>
        rows.Select(r => (r.Id, Note: NoteOf(r.Id))).Where(n => n.Note is not null).DistinctBy(n => n.Id).ToDictionary(n => n.Id, n => n.Note!);

    /// <summary>What is in a file, or null when it hasn't arrived from the other PC yet.</summary>
    public byte[]? ReadFile(string fileId) => Parse<string>(_store.Get(new Entry(StateStore.Content, fileId, Data))) is { } text ? Base64Url.DecodeFromChars(text) : null;

    /// <summary>Whether <see cref="ReadFile"/> has anything to read.</summary>
    public bool HasFile(string fileId) => _store.HasContent(new Entry(StateStore.Content, fileId, Data));

    /// <summary>Changes the note, adds files and takes files out, as one change.</summary>
    public UndoStep SetNoteAndFiles(string rowId, string? note, IReadOnlyList<(string Name, byte[] Content)> added, IReadOnlyCollection<string> removed, DateOnly today)
    {
        if (added.Any(f => f.Content.LongLength > RowFile.MaxSize || !RowFile.IsKind(f.Name)))
            throw new ArgumentException("Not a file that can be kept.", nameof(added));
        var files = added.Select(f => (Id: Guid.NewGuid().ToString("N"), f.Name, f.Content)).ToList();
        if (files.Count > 0)
            WriteContent(files.Select(f => (f.Id, f.Content)).ToList());
        var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var step = Commit([
            // One that comes from the row's other version and wasn't changed keeps coming from there.
            .. text == NoteOf(rowId) ? [] : new[] { Set(Assign, rowId, Note, text) },
            .. files.Select(f => Set(FileEntry, f.Id, Doc, new StoredFile(rowId, f.Name, f.Content.LongLength, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))),
            .. removed.Select(id => Set<bool?>(FileEntry, id, Deleted, true)),
        ]);
        // Not those of another save, which failed: they still have to go.
        _store.SetMeta(Adding, string.Join(' ', Unfinished()) is { Length: > 0 } left ? left : null);
        return step;
    }

    // Of this PC only: another one can have what is in a file long before it hears of the rest, and mustn't take that for a file nobody has.
    private const string Adding = "addingFiles";

    /// <summary>
    /// Writes what is in new files, before the change that adds them and not as a part of it, as all of it would be in memory for as long as
    /// it can be undone. Their ids are kept until then, so that <see cref="EmptyRemovedFiles"/> finds them if the app stops in between.
    /// </summary>
    internal void WriteContent(IReadOnlyCollection<(string Id, byte[] Content)> files)
    {
        // With those of a save before this one that failed.
        _store.SetMeta(Adding, string.Join(' ', Unfinished().Concat(files.Select(f => f.Id))));
        _store.Write(files.Select(f => Set(StateStore.Content, f.Id, Data, Base64Url.EncodeToString(f.Content))));
    }

    /// <summary>Files whose adding was stopped halfway: none of them is with a transaction.</summary>
    private IEnumerable<string> Unfinished() =>
        (_store.GetMeta(Adding) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(id => _store.Get(new Entry(FileEntry, id, Doc)) is null);

    /// <summary>
    /// Empties files that were taken out a while ago, or whose adding was undone. One that nothing is known of stays: it can have
    /// arrived from another PC before the row's side of it.
    /// </summary>
    public int EmptyRemovedFiles()
    {
        var before = _store.Now - KeptFor;
        bool IsLongAgo(Entry entry) => _store.StampOf(entry) is { } stamp && DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(stamp.AsSpan(0, 15), CultureInfo.InvariantCulture)) < before;
        // Another PC can add a file to a transaction typed in that was deleted here. It is taken out later, and emptied a week after that.
        bool IsOfDeleted(RowFile file) => Read<bool?>(ByHand, file.RowId, Deleted) == true ? IsLongAgo(new Entry(ByHand, file.RowId, Deleted))
            : _store.Get(new Entry(ByHand, file.RowId, Doc)) is null && IsLongAgo(new Entry(ByHand, file.RowId, Doc));
        if (_files.Values.Where(IsOfDeleted).Select(f => f.Id).ToList() is { Count: > 0 } left)
        {
            _store.Write(left.Select(id => Set<bool?>(FileEntry, id, Deleted, true)));
            left.ForEach(id => ReloadFile(id, isDeleted: true));
        }
        var gone = _store.Ids(StateStore.Content).Where(id => !_files.ContainsKey(id)
            && (Read<bool?>(FileEntry, id, Deleted) == true ? IsLongAgo(new Entry(FileEntry, id, Deleted)) : _store.Get(new Entry(FileEntry, id, Doc)) is null && IsLongAgo(new Entry(FileEntry, id, Doc)))
            && HasFile(id)).Union(Unfinished().Where(HasFile)).ToList();
        if (gone.Count > 0)
            // Another PC may never have heard of one whose adding was stopped, and would wait for the rest of it.
            _store.Write(gone.Where(id => _store.StampOf(new Entry(FileEntry, id, Doc)) is null).Select(id => Set<bool?>(FileEntry, id, Deleted, true))
                .Concat(gone.Select(id => (new Entry(StateStore.Content, id, Data), (string?)null))));
        _store.SetMeta(Adding, null);
        return gone.Count;
    }

    private void ReloadFile(string id, bool isDeleted)
    {
        Update(_files, id, isDeleted || Read<StoredFile>(FileEntry, id, Doc) is not { Row: not null, Name: not null } f || !IsDay(f.Added ?? "") ? null
            : new RowFile(id, f.Row, f.Name, f.Size, DateOnly.ParseExact(f.Added!, "yyyy-MM-dd", CultureInfo.InvariantCulture)));
        _filesByRow = null;
    }
}
