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
    private const int LongestNote = 1000;

    /// <param name="added">Files to begin with, for tests of the dialog.</param>
    public static async Task<EventDone?> EditAsync(LedgerRow row, IReadOnlyList<string>? added = null)
    {
        var data = AppServices.Workspace;
        var stored = data.NoteOf(row.Id) ?? "";
        var note = new TextBox { Text = stored, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 88, MaxHeight = 180, MaxLength = LongestNote, PlaceholderText = "Such as who came along, or when the warranty ends" };
        AutomationProperties.SetName(note, "Note");
        var list = new StackPanel { Spacing = 4 };
        var files = Ui.Labelled("Files", list);
        var problem = Ui.Text("", "BadTextStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Assertive);
        var fresh = new List<(string Name, byte[] Content)>();
        var removed = new HashSet<string>();
        ContentDialog? dialog = null;
        // Save waits for them, or they would be left out.
        var isReading = false;
        var add = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = FileGlyph, FontSize = 14 }, new TextBlock { Text = "Add a receipt or another file…" } } } };

        void Line(string name, long size, Action? open, Action remove)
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
                Show();
                // The button that had the focus is gone.
                add.Focus(FocusState.Programmatic);
            };
            Grid.SetColumn(much, 1);
            Grid.SetColumn(out_, 2);
            line.Children.Add(what);
            line.Children.Add(much);
            line.Children.Add(out_);
            list.Children.Add(line);
        }

        void Show()
        {
            list.Children.Clear();
            foreach (var file in data.FilesOf(row.Id).Where(f => !removed.Contains(f.Id)))
                Line(file.Name, file.Size, async () => SharingDialogs.Say(problem, await FileCopies.OpenAsync(file) ?? ""), () => removed.Add(file.Id));
            foreach (var file in fresh.ToList())
                Line(file.Name, file.Content.LongLength, null, () => fresh.Remove(file));
            files.Visibility = Ui.Show(list.Children.Count > 0);
        }

        void Reading(bool isNow)
        {
            (isReading, add.IsEnabled) = (isNow, !isNow);
            if (dialog is not null)
                dialog.IsPrimaryButtonEnabled = !isNow;
        }

        async Task AddAsync(IReadOnlyList<string> paths)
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
                        fresh.Add((name, await File.ReadAllBytesAsync(path)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{name} couldn't be read.");
                }
            }
            Reading(false);
            SharingDialogs.Say(problem, string.Join(" ", problems));
            Show();
        }

        add.Click += async (_, _) => await AddAsync(await Pickers.OpenFilesAsync([.. RowFile.Kinds]));
        Show();
        if (added is not null)
            await AddAsync(added);
        var where = data.Sync.Path is null ? "The app keeps a copy with your data on this PC." : "The app keeps a copy with your data, and in your sync folder for your other PCs.";
        dialog = Ui.Dialog("Note and files", new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 12, Width = 440, Padding = new Thickness(0, 0, 12, 0),
                Children =
                {
                    Ui.Text($"{row.Tx.Description} · {Money.Signed(row.Tx.Amount, row.Tx.Currency)} · {EventText.LongDate(row.Tx.Date)}", "MutedTextStyle"),
                    Ui.Labelled("Note", note), files, add, problem,
                    Ui.Text($"{where} The file you add stays where it is. Up to {Size(RowFile.MaxSize)} each.", "MutedCaptionStyle"),
                },
            },
        }, "Save");
        dialog.PrimaryButtonClick += (_, e) => e.Cancel = isReading;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return null;
        var text = note.Text.ReplaceLineEndings("\n").Trim();
        // One from another PC meanwhile stays, unless the user changed the note here.
        var step = data.SetNoteAndFiles(row.Id, text == stored ? data.NoteOf(row.Id) : text, fresh, removed, DateOnly.FromDateTime(DateTime.Today));
        if (step.IsEmpty)
            return null;
        var did = new[]
        {
            text == stored ? "" : text == "" ? "Note removed" : stored == "" ? "Note added" : "Note changed",
            fresh.Count == 0 ? "" : fresh.Count == 1 ? "1 file added" : $"{fresh.Count} files added",
            removed.Count == 0 ? "" : removed.Count == 1 ? "1 file removed" : $"{removed.Count} files removed",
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
