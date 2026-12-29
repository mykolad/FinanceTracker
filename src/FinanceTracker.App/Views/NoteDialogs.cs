using System.Globalization;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>The note and the files of a transaction: what the user wrote about it, and the receipt.</summary>
internal static class NoteDialogs
{
    public const string Glyph = "\uE70B", FileGlyph = "\uE723";

    /// <param name="added">Files to begin with, for tests of the dialog.</param>
    public static async Task<EventDone?> EditAsync(LedgerRow row, IReadOnlyList<string>? added = null)
    {
        var editor = new NoteEditor(row) { Width = 440, Padding = new Thickness(0, 0, 12, 0) };
        editor.Children.Insert(0, Ui.Text($"{row.Tx.Description} · {Money.Signed(row.Tx.Amount, row.Tx.Currency)} · {EventText.LongDate(row.Tx.Date)}", "MutedTextStyle"));
        if (added is not null)
            await editor.AddAsync(added);
        var dialog = Ui.Dialog("Note and files", new ScrollViewer { Content = editor }, "Save");
        editor.Changed += () => dialog.IsPrimaryButtonEnabled = !editor.IsReading;
        dialog.PrimaryButtonClick += (_, e) => e.Cancel = editor.IsReading;
        return await Ui.ShowAsync(dialog) == ContentDialogResult.Primary ? editor.Save() : null;
    }
}

/// <summary>Where the note is written and files are added. Nothing is stored before <see cref="Save"/>.</summary>
internal sealed partial class NoteEditor : StackPanel
{
    private const int LongestNote = 1000;

    private static Workspace Data => AppServices.Workspace;

    private readonly LedgerRow _row;
    private readonly string _stored;
    private readonly TextBox _note;
    private readonly StackPanel _list = new() { Spacing = 4 };
    private readonly StackPanel _files;
    private readonly TextBlock _problem = Ui.Text("", "BadTextStyle");
    private readonly Button _add = new() { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = NoteDialogs.FileGlyph, FontSize = 14 }, new TextBlock { Text = "Add a receipt or another file…" } } } };
    private readonly List<(string Name, byte[] Content)> _fresh = [];
    private readonly HashSet<string> _removed = [];

    public NoteEditor(LedgerRow row)
    {
        _row = row;
        _stored = Data.NoteOf(row.Id) ?? "";
        _note = new TextBox { Text = _stored, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 88, MaxHeight = 180, MaxLength = LongestNote, PlaceholderText = "Such as who came along, or when the warranty ends" };
        _note.TextChanged += (_, _) => Changed?.Invoke();
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
        _files = Ui.Labelled("Files", _list);
        _add.Click += async (_, _) =>
        {
            // From here on, so that nothing closes the editor while the user is choosing.
            Reading(true);
            try
            {
                await AddAsync(await Pickers.OpenFilesAsync([.. RowFile.Kinds]));
            }
            finally
            {
                if (IsReading)
                    Reading(false);
            }
        };
        var where = Data.Sync.Path is null ? "The app keeps a copy with your data on this PC." : "The app keeps a copy with your data, and in your sync folder for your other PCs.";
        Spacing = 12;
        foreach (var part in new FrameworkElement[] { Ui.Labelled("Note", _note), _files, _add, _problem, Ui.Text($"{where} The file you add stays where it is. Up to {Size(RowFile.MaxSize)} each.", "MutedCaptionStyle") })
            Children.Add(part);
        ShowFiles();
    }

    /// <summary>Files are being chosen or read. Save waits for them, or they would be left out.</summary>
    public bool IsReading { get; private set; }

    /// <summary>There is something to save.</summary>
    public bool HasChanges => Text != _stored || _fresh.Count > 0 || _removed.Count > 0;

    public event Action? Changed;

    private string Text => _note.Text.ReplaceLineEndings("\n").Trim();

    /// <summary>For the box of the note, in a dialog with less room.</summary>
    public double NoteHeight { set => _note.MinHeight = value; }

    private void Line(string name, long size, Action? open, Action remove)
    {
        var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
        var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        FrameworkElement what = label;
        if (open is not null)
        {
            var link = new HyperlinkButton { Content = label, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(link, $"Open {name}");
            link.Click += (_, _) => open();
            what = link;
        }
        what.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(what, name);
        var much = Ui.Text(Size(size), "MutedCaptionStyle");
        much.VerticalAlignment = VerticalAlignment.Center;
        var out_ = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 } };
        AutomationProperties.SetName(out_, $"Remove {name}");
        ToolTipService.SetToolTip(out_, "Remove");
        out_.Click += (_, _) =>
        {
            remove();
            ShowFiles();
            // The button that had the focus is gone.
            _add.Focus(FocusState.Programmatic);
        };
        Grid.SetColumn(much, 1);
        Grid.SetColumn(out_, 2);
        line.Children.Add(what);
        line.Children.Add(much);
        line.Children.Add(out_);
        _list.Children.Add(line);
    }

    private void ShowFiles()
    {
        _list.Children.Clear();
        foreach (var file in Data.FilesOf(_row.Id).Where(f => !_removed.Contains(f.Id)))
            Line(file.Name, file.Size, async () => SharingDialogs.Say(_problem, await FileCopies.OpenAsync(file) ?? ""), () => _removed.Add(file.Id));
        foreach (var file in _fresh.ToList())
            Line(file.Name, file.Content.LongLength, null, () => _fresh.Remove(file));
        _files.Visibility = Ui.Show(_list.Children.Count > 0);
        Changed?.Invoke();
    }

    private void Reading(bool isNow)
    {
        (IsReading, _add.IsEnabled) = (isNow, !isNow);
        Changed?.Invoke();
    }

    public async Task AddAsync(IReadOnlyList<string> paths)
    {
        var problems = new List<string>();
        Reading(true);
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            try
            {
                if (!RowFile.IsKind(name))
                    problems.Add($"{name} isn't a picture, a PDF or a document.");
                else if (new FileInfo(path).Length > RowFile.MaxSize)
                    problems.Add($"{name} is larger than {Size(RowFile.MaxSize)}.");
                else
                    _fresh.Add((name, await File.ReadAllBytesAsync(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{name} couldn't be read.");
            }
        }
        Reading(false);
        SharingDialogs.Say(_problem, string.Join(" ", problems));
        ShowFiles();
    }

    /// <returns>What was done, or null when nothing changed.</returns>
    public EventDone? Save()
    {
        var text = Text;
        // One from another PC meanwhile stays, unless the user changed the note here.
        var step = Data.SetNoteAndFiles(_row.Id, text == _stored ? Data.NoteOf(_row.Id) : text, _fresh, _removed, DateOnly.FromDateTime(DateTime.Today));
        if (step.IsEmpty)
            return null;
        var did = new[]
        {
            text == _stored ? "" : text == "" ? "Note removed" : _stored == "" ? "Note added" : "Note changed",
            _fresh.Count == 0 ? "" : _fresh.Count == 1 ? "1 file added" : $"{_fresh.Count} files added",
            _removed.Count == 0 ? "" : _removed.Count == 1 ? "1 file removed" : $"{_removed.Count} files removed",
        }.Where(t => t != "");
        return new EventDone(string.Join(", ", did) + ".", step);
    }

    private static string Size(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB" : string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0 / 1024.0:0.#} MB");
}

/// <summary>
/// Copies of files that the user looks at, as other programs can't read the database. They are there only until the app closes,
/// or starts again when a program still had one open.
/// </summary>
internal static class FileCopies
{
    // One for each data folder, as each can have the app open. In the Store version the app's own folder for this, as other programs don't see what it writes to the usual one.
    private static readonly Lazy<string> Folder = new(() =>
    {
        try
        {
            return Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, "Files", AppServices.FolderKey);
        }
        catch (InvalidOperationException)
        {
            return Path.Combine(Path.GetTempPath(), AppServices.Name, "Files", AppServices.FolderKey);
        }
    });

    /// <returns>Why it can't be opened, or null.</returns>
    public static async Task<string?> OpenAsync(RowFile file)
    {
        // Also one that came from another PC.
        if (!RowFile.IsKind(file.SafeName))
            return "This kind of file can't be opened here.";
        if (AppServices.Workspace.ReadFile(file.Id) is not { } content)
            return "This file hasn't arrived from your other PC yet.";
        try
        {
            var path = Path.Combine(Folder.Value, Guid.NewGuid().ToString("N"), file.SafeName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, content);
            // What is changed in the copy doesn't come back, so programs should say that it can't be saved.
            File.SetAttributes(path, FileAttributes.ReadOnly);
            Pickers.Open(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The file couldn't be opened.";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "No program on this PC opens this kind of file.";
        }
    }

    public static void Remove()
    {
        foreach (var folder in Directory.Exists(Folder.Value) ? Directory.GetDirectories(Folder.Value) : [])
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still open somewhere. The next start tries again.
            }
        }
    }
}
