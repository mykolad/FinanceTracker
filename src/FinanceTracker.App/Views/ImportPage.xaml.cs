using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace FinanceTracker.App.Views;

/// <summary>A row near a balance gap, or the gap itself.</summary>
public sealed class GapRow
{
    public GapRow(Transaction? row, decimal? missing, string currency)
    {
        RowStyle = Ui.Style(row is null ? "BadRowStyle" : "RowStyle");
        Date = row is null ? "?" : Ui.ShortDate(row.Date);
        Description = row?.Description ?? $"Balance jumps by {Money.Format(Math.Abs(missing!.Value), currency)} here – a row is probably missing";
        Amount = Money.Format(row?.Amount ?? missing!.Value, currency);
        Balance = row?.BalanceAfter is { } balance ? Money.Format(balance, currency) : "";
    }

    public Style RowStyle { get; }
    public string Date { get; }
    public string Description { get; }
    public string Amount { get; }
    public string Balance { get; }
}

public sealed class ProblemLine(RowProblem problem)
{
    public string Title => $"Line {problem.Line} as it appears in the file";
    public string Raw => problem.RawLine;
    public string Bad => problem.BadValue;
    public string Hint => problem.Hint;
}

/// <summary>One file on the Import screen.</summary>
public sealed partial class ImportCard : ObservableObject
{
    // A file with hundreds of bad rows is shown by its first few.
    private const int ProblemsListed = 20;

    private readonly ImportedFile _file;
    private readonly ImportPage _page;
    private bool _rowsShown;
    private bool _problemsShown;

    internal ImportCard(ImportedFile file, ImportPage page)
    {
        (_file, _page) = (file, page);
        Account = file.AccountChoices.FirstOrDefault() ?? "";
        _problemsShown = file.Result.Problems.Count is > 0 and <= 3;
        if (file.Result.FailedChecks.FirstOrDefault() is { } check)
        {
            var account = check.Account.Replace($"{file.Bank} ", "");
            string M(decimal amount) => Money.Format(amount, check.Currency);
            BlockTitle = $"Balance check failed for {account}";
            var isOnlyGaps = check.Difference == 0;
            BlockText = check.HasUnreadRows && isOnlyGaps ? "Some rows of this account could not be read, so the statement isn't complete. Nothing from this file was imported."
                : check.IsUnclear ? "Some balances are left out, and the rows could have been booked in more than one order. Without them the app can't tell which of your payments these are. Nothing from this file was imported."
                : isOnlyGaps ? "The running balance jumps, so rows are probably missing. Nothing from this file was imported."
                : $"Rows add up to {M(check.RowSum)} but the statement says {M(check.StatedChange)} ({M(Math.Abs(check.Difference))} missing). Nothing from this file was imported.";
            ForcedText = check.HasUnreadRows && isOnlyGaps ? "Imported without the rows that could not be read. Summary shows it under Sanity checks."
                : check.IsUnclear ? "Imported with balances left out. Summary shows it under Sanity checks."
                : isOnlyGaps ? "Imported with gaps in the running balance. Summary shows it under Sanity checks."
                : $"Imported with a {M(Math.Abs(check.Difference))} difference. Summary shows it under Sanity checks.";
            AroundGap = file.RowsAroundGap(check).Select(r => new GapRow(r.Row, r.Missing, check.Currency)).ToList();
        }
        var problems = file.Result.Problems;
        WarningText = problems.Count switch
        {
            0 => "",
            1 => problems[0].Message,
            _ => $"{Ui.Rows(problems.Count)} could not be read and were skipped.",
        };
        Problems = problems.Take(ProblemsListed).Select(p => new ProblemLine(p)).ToList();
    }

    public string Name => _file.Name;
    public string Mark => _file.Bank switch { "" => "?", "Revolut" => "R", { Length: <= 4 } bank => bank, var bank => bank[..1] };

    public string Details
    {
        get
        {
            if (_file.Status == ImportStatus.Unreadable)
                return "The file can't be opened. Is it open in another program?";
            if (_file.Status == ImportStatus.Unrecognised)
                return $"Bank not recognised · {_file.LineCount:N0} lines";
            if (_file.Rows.Count == 0)
                return _file.Bank;
            var (from, to) = (_file.Rows.Min(r => r.Date), _file.Rows.Max(r => r.Date));
            var range = from.Year != to.Year ? $"{Ui.ShortDate(from)} {from.Year}–{Ui.ShortDate(to)} {to.Year}"
                : from.Month != to.Month ? $"{Ui.ShortDate(from)}–{Ui.ShortDate(to)} {to.Year}"
                : from == to ? $"{Ui.ShortDate(to)} {to.Year}" : $"{from.Day}–{Ui.ShortDate(to)} {to.Year}";
            var accounts = _file.Accounts.Select(a => a.Replace($"{_file.Bank} ", "")).ToList();
            var named = accounts.Count <= 3 ? string.Join(", ", accounts) : $"{string.Join(", ", accounts.Take(2))} and {accounts.Count - 2} more";
            var isImported = _file.Status is ImportStatus.Imported or ImportStatus.ImportedWithWarnings;
            var fresh = !isImported || _file.DuplicateRows == 0 ? ""
                : _file.NewRowIds.Count == 0 ? ", all already imported"
                : $": {_file.NewRowIds.Count:N0} new, {_file.DuplicateRows:N0} already imported";
            return $"{_file.Bank} {named} · {range} · {Ui.Rows(_file.Rows.Count)}{fresh}";
        }
    }

    public Visibility IsPlain => Ui.Show(_file.Status == ImportStatus.Imported);
    public Visibility HasPill => Ui.Show(_file.Status != ImportStatus.Imported);
    public string Pill => _file.Status switch
    {
        ImportStatus.Blocked => "Not imported",
        ImportStatus.ImportedWithWarnings => _file.WasForced ? "Imported with warning" : "Imported with warnings",
        ImportStatus.Unreadable => "Can't be opened",
        ImportStatus.NeedsAccount => "Which account?",
        _ => "Format not recognised",
    };
    public Style PillStyle => Ui.Style(_file.Status switch
    {
        ImportStatus.Blocked or ImportStatus.Unreadable => "BadPillStyle",
        ImportStatus.ImportedWithWarnings or ImportStatus.NeedsAccount => "CautionPillStyle",
        _ => "PillStyle",
    });

    public Visibility HasRows => Ui.Show(_file.Rows.Count > 0);
    public Visibility IsBlocked => Ui.Show(_file.Status == ImportStatus.Blocked);
    public string BlockTitle { get; } = "";
    public string BlockText { get; } = "";
    public IReadOnlyList<GapRow> AroundGap { get; } = [];
    public string RowsLabel => _rowsShown ? "Hide rows" : "Show rows";
    public Visibility RowsShown => Ui.Show(_rowsShown && _file.Status == ImportStatus.Blocked);

    public Visibility WasForced => Ui.Show(_file.WasForced);
    public string ForcedText { get; } = "";

    public Visibility HasWarning => Ui.Show(WarningText != "");
    public string WarningText { get; }
    public IReadOnlyList<ProblemLine> Problems { get; }
    public Visibility HasProblems => Ui.Show(Problems.Count > 0);
    public Visibility ProblemsShown => Ui.Show(_problemsShown && Problems.Count > 0);
    public string ProblemsLabel => Problems.Count == 1
        ? $"{(_problemsShown ? "Hide" : "Show")} line {_file.Result.Problems[0].Line}"
        : _problemsShown ? "Hide lines" : "Show lines";

    public Visibility IsUnrecognised => Ui.Show(_file.Status == ImportStatus.Unrecognised);
    public string FirstLine => _file.FirstLine;

    public void ToggleRows()
    {
        _rowsShown = !_rowsShown;
        OnPropertyChanged(nameof(RowsLabel));
        OnPropertyChanged(nameof(RowsShown));
    }

    public void ToggleProblems()
    {
        _problemsShown = !_problemsShown;
        OnPropertyChanged(nameof(ProblemsLabel));
        OnPropertyChanged(nameof(ProblemsShown));
    }

    public void ImportAnyway()
    {
        new StatementImporter(AppServices.Workspace).ImportAnyway(_file);
        _page.Refresh();
    }

    public void UndoImportAnyway()
    {
        new StatementImporter(AppServices.Workspace).UndoImportAnyway(_file, AppServices.ImportSession);
        _page.Refresh();
    }

    public void Remove()
    {
        AppServices.ImportSession.Remove(_file);
        _page.Refresh();
    }

    public async void Describe()
    {
        if (await FormatDialog.ShowAsync(_file.Path) is { } account)
            _page.ReadAgain(_file, account);
    }

    public Visibility NeedsAccount => Ui.Show(_file.Status == ImportStatus.NeedsAccount);
    public IReadOnlyList<string> AccountChoices => _file.AccountChoices;
    public string Account { get; set; }

    public void ImportIntoAccount()
    {
        if (!string.IsNullOrWhiteSpace(Account))
            _page.ReadAgain(_file, Account.Trim());
    }
}

public sealed partial class ImportPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    private CancellationTokenSource? _sorting;

    public ImportPage()
    {
        InitializeComponent();
        Refresh();
        // Leaving the page stops the model; what it had done so far is kept.
        Unloaded += (_, _) => _sorting?.Cancel();
    }

    internal void Refresh()
    {
        var session = AppServices.ImportSession;
        var banks = new[] { "SEB", "Revolut" }.Concat(AppServices.Workspace.Formats.Values.Select(f => f.Bank)).Distinct();
        SupportedText.Text = $"Supported: {string.Join(" · ", banks)} ·";
        Files.ItemsSource = session.Select(f => new ImportCard(f, this)).ToList();
        SessionPanel.Visibility = Ui.Show(session.Count > 0);
        SessionTitle.Text = $"This import · {(session.Count == 1 ? "1 file" : $"{session.Count} files")}";

        var (added, sources) = NewInSession();
        var (fresh, from) = (added.Count, sources.Count);
        var blocked = session.Where(f => f.Status is ImportStatus.Blocked or ImportStatus.NeedsAccount).Select(f => f.Name).ToList();
        Foot.Visibility = Ui.Show(session.Count > 0);
        FootText.Text = (fresh == 0 ? "No new rows." : $"{fresh:N0} new {(fresh == 1 ? "row" : "rows")} from {(from == 1 ? "1 file" : $"{from} files")}.")
            + (blocked.Count > 0 ? $" {string.Join(", ", blocked)} {(blocked.Count == 1 ? "is" : "are")} not imported." : "");
        SortButton.Content = fresh == 0 ? "See Review" : $"Categorise {fresh:N0} new {(fresh == 1 ? "row" : "rows")}";
    }

    // The rows the user has because of these files, and which of them brought them in. Looking back, as a file that
    // was taken back or came later changes what the others added.
    private static (IReadOnlySet<string> Ids, List<ImportedFile> From) NewInSession()
    {
        var session = AppServices.ImportSession;
        var ids = AppServices.Workspace.AddedBy(session.SelectMany(f => f.StoredRowIds));
        // A file can also add a row by taking the place of one that was there, which then shows on its own.
        var stored = session.SelectMany(f => f.StoredRowIds).ToHashSet();
        var hasOthers = !ids.All(stored.Contains);
        return (ids, session.Where(f => f.StoredRowIds.Any(ids.Contains) || (hasOthers && f.NewRowIds.Count > 0)).ToList());
    }

    internal void ReadAgain(ImportedFile file, string account)
    {
        var index = AppServices.ImportSession.IndexOf(file);
        AppServices.ImportSession[index] = new StatementImporter(AppServices.Workspace).Import(file.Path, account);
        ShowNewestMonth();
        Refresh();
    }

    private void Add(IEnumerable<string> paths, string? account = null)
    {
        var importer = new StatementImporter(AppServices.Workspace);
        foreach (var path in paths)
        {
            // Dropped again, perhaps after a fix: the new reading replaces the old card.
            AppServices.ImportSession.RemoveAll(f => f.Path == path && f.StoredRowIds.Count == 0);
            AppServices.ImportSession.Add(importer.Import(path, account));
        }
        ShowNewestMonth();
        Refresh();
    }

    // Review and Summary open on what just came in.
    private static void ShowNewestMonth()
    {
        if (AppServices.ImportSession.SelectMany(f => f.Rows).Select(r => (DateOnly?)r.Date).Max() is { } newest)
            AppServices.Month = YearMonth.Of(newest);
    }

    private async void OnBrowse(object sender, RoutedEventArgs e) => Add(await Pickers.OpenFilesAsync(".csv", ".txt"));

    private async void OnAddFormat(object sender, RoutedEventArgs e)
    {
        if ((await Pickers.OpenFilesAsync(".csv", ".txt")).FirstOrDefault() is not { } path)
            return;
        // A bank the app knows already needs no format.
        if (new StatementImporter(AppServices.Workspace).Read(path).Status != ImportStatus.Unrecognised)
            Add([path]);
        else if (await FormatDialog.ShowAsync(path) is { } account)
            Add([path], account);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        AppServices.ImportSession.Clear();
        Refresh();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Import";
        DropOutline.StrokeThickness = 3;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOutline.StrokeThickness = 1.5;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOutline.StrokeThickness = 1.5;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        var items = await e.DataView.GetStorageItemsAsync();
        Add(items.OfType<StorageFile>().Select(f => f.Path).Where(p => p != ""));
    }

    private void OnRawLineLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBlock { Tag: ProblemLine line } block)
            Ui.MarkBad(block, line.Raw, line.Bad);
    }

    private void OnAccountFocus(object sender, RoutedEventArgs e) => ((AutoSuggestBox)sender).IsSuggestionListOpen = true;

    private async void OnSort(object sender, RoutedEventArgs e) => await SortAsync();

    private async Task SortAsync()
    {
        var (ids, sources) = NewInSession();
        if (ids.Count == 0)
        {
            App.MainWindow.Go("review");
            return;
        }
        var workspace = AppServices.Workspace;
        var open = AppServices.Model.IsOn ? Sorter.Open(ids) : [];
        var sorted = workspace.Rows.Count(r => ids.Contains(r.Id) && r.Source is RowSource.Rule or RowSource.Learned);
        var byChoices = workspace.Rows.Any(r => ids.Contains(r.Id) && r is { IsFromPastChoices: true, Source: RowSource.Learned });

        FilesView.Visibility = Foot.Visibility = Visibility.Collapsed;
        ProgressView.Visibility = Visibility.Visible;
        ProgressFiles.Text = $"{ids.Count:N0} new rows from {string.Join(" and ", sources.Select(f => f.Name))}";
        RulesLine.Text = $"Your rules{(byChoices ? " and past choices" : "")} sorted {Ui.Rows(sorted)}";
        ModelStep.Visibility = Ui.Show(open.Count > 0);
        ShowRunning(true);
        ResultBar.Visibility = Visibility.Collapsed;

        var problem = "";
        if (open.Count > 0)
        {
            ModelBar.Maximum = open.Count;
            ModelBar.Value = 0;
            ModelLine.Text = $"AI is sorting the remaining {open.Count:N0}…";
            ModelCount.Text = $"0 of {Ui.Rows(open.Count)}";
            _sorting = new CancellationTokenSource();
            var progress = new Progress<SortProgress>(p =>
            {
                ModelBar.Value = p.Done;
                ModelCount.Text = $"{p.Done:N0} of {Ui.Rows(p.Total)}";
            });
            try
            {
                await Sorter.RunAsync(open, progress, _sorting.Token);
                ModelLine.Text = $"AI sorted the remaining {Ui.Rows(open.Count)}";
            }
            catch (OperationCanceledException)
            {
                ShowFiles();
                return;
            }
            catch (Exception ex)
            {
                // The model not starting must never stand between the user and their rows.
                problem = $"The AI model couldn't run ({ex.Message}). The rest is left for you to review.";
                ModelLine.Text = "AI sorting stopped";
            }
            finally
            {
                _sorting = null;
            }
        }

        ShowRunning(false);
        ProgressHeading.Text = $"All {ids.Count:N0} rows sorted";
        var review = workspace.Rows.Count(r => ids.Contains(r.Id) && r.NeedsReview);
        ResultBar.Visibility = Visibility.Visible;
        ResultBar.Severity = problem == "" ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
        ResultBar.Message = (problem == "" ? "" : problem + " ")
            + (review == 0 ? "Nothing needs your review." : $"{Ui.Rows(review)} need{(review == 1 ? "s" : "")} your review.");
        OpenReviewButton.Focus(FocusState.Programmatic);

        void ShowRunning(bool isRunning)
        {
            if (isRunning)
                ProgressHeading.Text = $"Categorising {ids.Count:N0} new rows…";
            ModelRing.Visibility = Ui.Show(isRunning);
            ModelTick.Visibility = Ui.Show(!isRunning);
            BackButton.Content = isRunning ? "Cancel" : "Back to Import";
            OpenReviewButton.IsEnabled = !isRunning;
        }
    }

    private void ShowFiles()
    {
        ProgressView.Visibility = Visibility.Collapsed;
        FilesView.Visibility = Visibility.Visible;
        Refresh();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_sorting is { } sorting)
            sorting.Cancel();
        else
            ShowFiles();
    }

    private void OnOpenReview(object sender, RoutedEventArgs e)
    {
        // This import is done with; the next one starts with an empty list.
        AppServices.ImportSession.RemoveAll(f => f.Status is ImportStatus.Imported or ImportStatus.ImportedWithWarnings);
        App.MainWindow.Go("review");
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step.StartsWith("add ", StringComparison.Ordinal))
            Add(Directory.GetFiles(step[4..], "*.csv").Order());
        else if (step == "sort")
            await SortAsync();
        else if (step == "rows")
            foreach (var card in (IEnumerable<ImportCard>)Files.ItemsSource)
                card.ToggleRows();
        else if (step == "bottom")
            FilesView.ChangeView(null, 10000, null, true);
        else if (step == "format")
            _ = FormatDialog.ShowAsync(AppServices.ImportSession.First(f => f.Status == ImportStatus.Unrecognised).Path);
        else if (step == "open")
            OnOpenReview(this, new RoutedEventArgs());
    }
#endif
}
