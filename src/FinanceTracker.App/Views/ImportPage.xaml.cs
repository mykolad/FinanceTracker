using CommunityToolkit.Mvvm.ComponentModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Importing;
using FinanceTracker.Ledger;
using FinanceTracker.Suggestions;
using FinanceTracker.Models;
using FinanceTracker.Parsing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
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
    public string Title => $"{problem.Place} as it appears in the file";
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
                : check.IsUnclear ? "Some balances are left out or can't be read. Without them the app can't tell whether these are all of your payments, or which ones they are. Nothing from this file was imported."
                : isOnlyGaps ? "The running balance jumps, so rows are probably missing. Nothing from this file was imported."
                : $"Rows add up to {M(check.RowSum)} but the statement says {M(check.StatedChange)} ({M(Math.Abs(check.Difference))} missing). Nothing from this file was imported.";
            ForcedText = check.HasUnreadRows && isOnlyGaps ? "Imported without the rows that could not be read. Summary shows it under Sanity checks."
                : check.IsUnclear ? "Imported with balances left out. Summary shows it under Sanity checks."
                : isOnlyGaps ? "Imported with gaps in the running balance. Summary shows it under Sanity checks."
                : $"Imported with a {M(Math.Abs(check.Difference))} difference. Summary shows it under Sanity checks.";
            AroundGap = file.RowsAroundGap(check).Select(r => new GapRow(r.Row, r.Missing, check.Currency)).ToList();
        }
        if (file.Repeats is { } repeats)
        {
            BlockTitle = "You seem to have these payments already";
            BlockText = $"{(repeats.Rows == file.Rows.Count ? "All" : $"{repeats.Rows:N0} of")} {Ui.Rows(file.Rows.Count)} have the same date and amount as rows of {repeats.Account}, which came from another kind of file. Importing them would count them twice, so nothing from this file was imported.";
            ForcedText = $"Imported, although most of it seems to be in {repeats.Account} already.";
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
                return IsXml ? "Not a bank statement the app can read. XML has to be a whole CAMT.053 statement." : $"Bank not recognised · {_file.LineCount:N0} lines";
            if (_file.Rows.Count == 0)
                return _file.Result.Empty is { } empty ? $"{empty.Account} · no payments in this statement" : _file.Bank;
            var (from, to) = (_file.Rows.Min(r => r.Date), _file.Rows.Max(r => r.Date));
            var range = from.Year != to.Year ? $"{Ui.ShortDate(from)} {from.Year}–{Ui.ShortDate(to)} {to.Year}"
                : from.Month != to.Month ? $"{Ui.ShortDate(from)}–{Ui.ShortDate(to)} {to.Year}"
                : from == to ? $"{Ui.ShortDate(to)} {to.Year}" : $"{from.Day}–{Ui.ShortDate(to)} {to.Year}";
            var accounts = _file.Accounts.Select(a => a.Replace($"{_file.Bank} ", "")).ToList();
            var named = accounts.Count <= 3 ? string.Join(", ", accounts) : $"{string.Join(", ", accounts.Take(2))} and {accounts.Count - 2} more";
            // With a warning its place is taken by the pill, so it is said here.
            var fresh = _file.Status == ImportStatus.ImportedWithWarnings ? $": {Fresh}{Known}" : "";
            return $"{_file.Bank} {named} · {range} · {Ui.Rows(_file.Rows.Count)}{fresh}";
        }
    }

    /// <summary>"120 new", and ", 22 already imported", with ", 24 listed twice" where a bank lists payments under a card and under its account.</summary>
    public string Fresh => $"{_file.NewRowIds.Count:N0} new";
    public string Known => _file.Rows.Count == 0 ? "" : (_file.DuplicateRows == 0 ? ", none already imported" : $", {_file.DuplicateRows:N0} already imported")
        + (_file.RowsListedTwice == 0 ? "" : $", {_file.RowsListedTwice:N0} listed twice");

    public Visibility IsPlain => Ui.Show(_file.Status == ImportStatus.Imported);
    public Visibility HasPill => Ui.Show(_file.Status != ImportStatus.Imported);
    public string Pill => _file.Status switch
    {
        ImportStatus.Blocked or ImportStatus.Repeated => "Not imported",
        ImportStatus.ImportedWithWarnings => _file.WasForced ? "Imported with warning" : "Imported with warnings",
        ImportStatus.Unreadable => "Can't be opened",
        ImportStatus.NeedsAccount => "Which account?",
        _ => "Format not recognised",
    };
    public Style PillStyle => Ui.Style(_file.Status switch
    {
        ImportStatus.Blocked or ImportStatus.Unreadable => "BadPillStyle",
        ImportStatus.ImportedWithWarnings or ImportStatus.NeedsAccount or ImportStatus.Repeated => "CautionPillStyle",
        _ => "PillStyle",
    });

    public Visibility HasRows => Ui.Show(_file.Rows.Count > 0);
    public Visibility IsBlocked => Ui.Show(_file.Status is ImportStatus.Blocked or ImportStatus.Repeated);
    public InfoBarSeverity BlockSeverity => _file.Status == ImportStatus.Repeated ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
    public Visibility HasRowsToShow => Ui.Show(AroundGap.Count > 0);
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
        ? $"{(_problemsShown ? "Hide" : "Show")} {_file.Result.Problems[0].Place.ToLowerInvariant()}"
        : _problemsShown ? "Hide them" : "Show them";

    public Visibility IsUnrecognised => Ui.Show(_file.Status == ImportStatus.Unrecognised);
    public string FirstLine => _file.FirstLine;

    // Its columns can't be described: it has none.
    private bool IsXml => _file.FirstLine.TrimStart('\uFEFF', ' ').StartsWith('<');
    public Visibility CanDescribe => Ui.Show(!IsXml);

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
        ImportPage.RemoveReviewed();
        new StatementImporter(AppServices.Workspace).ImportAnyway(_file);
        _page.Sort();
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
    private HashSet<string> _ids = [];

    // Merchants of this import the AI had to look at when it began, for the progress.
    private int _merchants;

    public ImportPage()
    {
        InitializeComponent();
        Banks.SetUp += (_, _) => _ = AddFormatAsync();
        InvestingCard.Filed += ShowProgress;
        Refresh();
        ShowDownload();
        AppServices.Sorting.Changed += OnSortingChanged;
        AppServices.Model.DownloadChanged += OnDownloadChanged;
        AppServices.Model.ModelsChanged += OnDownloadChanged;
        Unloaded += (_, _) =>
        {
            AppServices.Sorting.Changed -= OnSortingChanged;
            AppServices.Model.DownloadChanged -= OnDownloadChanged;
            AppServices.Model.ModelsChanged -= OnDownloadChanged;
        };
    }

    /// <summary>Opens the page with the question for a file of a bank to set up. Only once: going back to the page brings the same request again.</summary>
    internal sealed class SetUpRequest
    {
        public bool IsDone { get; set; }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not SetUpRequest { IsDone: false } request)
            return;
        request.IsDone = true;
        DispatcherQueue.Later(async () => await AddFormatAsync(), Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
    }

    private void OnDownloadChanged(object? sender, EventArgs e) => ShowDownload();

    private void ShowDownload()
    {
        var model = AppServices.Model;
        var problem = model is not { IsDownloading: false, IsWanted: true } ? null
            : model.CannotRun ? ModelService.CannotRunText
            : model.IsInstalled ? null
            : model.DownloadProblem ?? (model.HasOnlyGraphicsVersion ? $"{model.Warning} It needs another download, {model.SizeOf(model.Chosen)}." : null);
        DownloadCard.Visibility = Ui.Show(model.IsDownloading || problem is not null);
        DownloadBar.Visibility = Ui.Show(model.IsDownloading);
        // Cancel always works. Trying again has to wait until models are deleted.
        DownloadButton.IsEnabled = model.IsDownloading || !model.IsBusy;
        DownloadButton.Visibility = Ui.Show(!model.CannotRun);
        if (!model.IsDownloading)
        {
            (DownloadTitle.Text, DownloadButton.Content) = model.CannotRun ? ("AI suggestions are off", "")
                : model.DownloadProblem is null ? ("The AI model needs its slower version", "Download") : ("The AI model isn't downloaded", "Try again");
            SharingDialogs.Say(DownloadText, problem ?? "");
            return;
        }
        // Nothing has come in yet while the version for this PC is looked up.
        DownloadBar.IsIndeterminate = model.DownloadPercent <= 0 || model.IsTryingOut;
        DownloadBar.Value = model.DownloadPercent;
        DownloadTitle.Text = model.IsTryingOut ? "Trying out the AI model on this PC…" : model.DownloadPercent <= 0 ? "Starting the AI model download…" : $"Downloading the AI model: {model.DownloadPercent:0}% of {model.SizeOf(model.Chosen)}";
        SharingDialogs.Say(DownloadText, "You can import and keep working. Your rules sort payments already, and the AI looks at the rest once it is here.");
        DownloadButton.Content = "Cancel";
    }

    private void OnDownload(object sender, RoutedEventArgs e)
    {
        if (AppServices.Model.IsDownloading)
            AppServices.Model.CancelDownload();
        else
            _ = AppServices.Model.DownloadAsync();
        ShowDownload();
    }

    // Asked with the first files, as only then there is something it changes. Also when setup got a first name alone, which isn't used.
    private void ShowName(bool hasRows)
    {
        var names = AppServices.Workspace.OwnNames;
        NameCard.Visibility = Ui.Show(hasRows && !names.Any(n => new Matching.OwnName(n).IsUsable) && AppServices.Workspace.GetLocal("ownNameAsked") is null);
        if (NameBox.Text == "")
            NameBox.Text = names.FirstOrDefault() ?? "";
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => NameButton.IsEnabled = new Matching.OwnName(NameBox.Text).IsUsable;

    private void OnSaveName(object sender, RoutedEventArgs e)
    {
        static HashSet<string> Own() => AppServices.Workspace.Rows.Where(r => r.Source == RowSource.OwnAccount).Select(r => r.Id).ToHashSet();
        var before = Own();
        // In place of what can't be used, such as a first name alone.
        AppServices.Workspace.ChangeOwnNames(AppServices.Workspace.OwnNames.Where(n => !new Matching.OwnName(n).IsUsable).ToList(), [NameBox.Text]);
        var found = Own().Except(before).Count();
        NameBar.Title = "Name saved.";
        NameBar.Message = found == 0 ? "No payment here needed it. It is used for the next files too."
            : $"{(found == 1 ? "1 payment is" : $"{found:N0} payments are")} now sorted as between your own accounts.";
        NameBar.IsOpen = true;
        // More of them can be known as the user's own now.
        InvestingCard.Look();
        ShowProgress();
    }

    private void OnNoName(object sender, RoutedEventArgs e)
    {
        AppServices.Workspace.SetLocal("ownNameAsked", "no");
        ShowProgress();
    }

    internal void Refresh()
    {
        var session = AppServices.ImportSession;
        Files.ItemsSource = session.Select(f => new ImportCard(f, this)).ToList();
        DropLarge.Visibility = Ui.Show(session.Count == 0);
        DropSmall.Visibility = SessionPanel.Visibility = Ui.Show(session.Count > 0);
        SessionTitle.Text = $"This import · {(session.Count == 1 ? "1 file" : $"{session.Count} files")}";
        Banks.Refresh();
        var ids = NewInSession().ToHashSet();
        if (!ids.SetEquals(_ids))
            (_ids, _merchants) = (ids, 0);
        ShowProgress();
    }

    // The rows the user has because of these files. Looking back, as a file that was taken back or came later
    // changes what the others added.
    private static IReadOnlySet<string> NewInSession() => AppServices.Workspace.AddedBy(AppServices.ImportSession.SelectMany(f => f.StoredRowIds));

    // Sorting starts by itself: the rules have filed what they can already, and the AI looks at the rest.
    internal void Sort()
    {
        Refresh();
        if (_ids.Count > 0)
            AppServices.Sorting.Start(_ids);
        ShowProgress();
    }

    // Before anything else comes in, or "Clear list" could take out payments that were reviewed long ago along with the new ones.
    internal static void RemoveReviewed()
    {
        if (AppServices.IsImportReviewed)
            AppServices.ImportSession.RemoveAll(f => f.Status is ImportStatus.Imported or ImportStatus.ImportedWithWarnings);
        AppServices.IsImportReviewed = false;
    }

    internal void ReadAgain(ImportedFile file, string account)
    {
        RemoveReviewed();
        var index = AppServices.ImportSession.IndexOf(file);
        AppServices.ImportSession[index] = new StatementImporter(AppServices.Workspace).Import(file.Path, account);
        ShowNewestMonth();
        Sort();
    }

    private void Add(IEnumerable<string> chosen, string? account = null)
    {
        // Cancelled: nothing came in, and an AI that was stopped stays stopped.
        if (chosen.ToList() is not { Count: > 0 } paths)
            return;
        RemoveReviewed();
        var importer = new StatementImporter(AppServices.Workspace);
        foreach (var path in paths)
        {
            // Dropped again, perhaps after a fix: the new reading replaces the old card. Not one that changed something, even if only
            // rows of another file: without it they can't be taken out any more.
            AppServices.ImportSession.RemoveAll(f => f.Path == path && f.Undo is null);
            AppServices.ImportSession.Add(importer.Import(path, account));
        }
        ShowNewestMonth();
        Sort();
    }

    // Review and Summary open on what just came in.
    private static void ShowNewestMonth()
    {
        if (AppServices.ImportSession.SelectMany(f => f.Rows).Select(r => (DateOnly?)r.Date).Max() is { } newest)
            AppServices.Month = YearMonth.Of(newest);
    }

    private async void OnBrowse(object sender, RoutedEventArgs e) => Add(await Pickers.OpenFilesAsync(".csv", ".xml", ".txt"));

    private async Task AddFormatAsync()
    {
        if ((await Pickers.OpenFilesAsync(".csv", ".xml", ".txt")).FirstOrDefault() is not { } path)
            return;
        // A bank the app knows already needs no format.
        if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase) || new StatementImporter(AppServices.Workspace).Read(path).Status != ImportStatus.Unrecognised)
            Add([path]);
        else if (await FormatDialog.ShowAsync(path) is { } account)
            Add([path], account);
    }

    // A file's payments are in as soon as it is added, and once the list is empty nothing here can take them out.
    private async void OnClear(object sender, RoutedEventArgs e)
    {
        if (_ids.Count > 0)
        {
            var payments = _ids.Count == 1 ? "1 new payment" : $"{_ids.Count:N0} new payments";
            var dialog = Ui.Dialog($"Keep the {payments}?", Ui.Text($"{(_ids.Count == 1 ? "It is" : "They are")} in the app already. Clearing the list doesn't take {(_ids.Count == 1 ? "it" : "them")} out."), "Keep and clear list");
            dialog.SecondaryButtonText = "Take out and clear list";
            var answer = await Ui.ShowAsync(dialog);
            if (answer == ContentDialogResult.None)
                return;
            if (answer == ContentDialogResult.Secondary)
                new StatementImporter(AppServices.Workspace).UndoImports(AppServices.ImportSession);
        }
        else if (AppServices.ImportSession.Any(f => f.HasCardGaps))
        {
            var dialog = Ui.Dialog("Keep in mind what couldn't be read?", Ui.Text("Some card payments couldn't be read, so the app leaves the card repayments of those months for you to file. Clearing the list doesn't change that."), "Keep and clear list");
            dialog.SecondaryButtonText = "Forget and clear list";
            var answer = await Ui.ShowAsync(dialog);
            if (answer == ContentDialogResult.None)
                return;
            if (answer == ContentDialogResult.Secondary)
                new StatementImporter(AppServices.Workspace).UndoImports(AppServices.ImportSession.Where(f => f.HasCardGaps).ToList());
        }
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
        var generation = AppServices.Workspace.Generation;
        var items = await e.DataView.GetStorageItemsAsync();
        // All the data was replaced meanwhile, as by a reset on another device.
        if (generation != AppServices.Workspace.Generation)
            return;
        Add(items.OfType<StorageFile>().Select(f => f.Path).Where(p => p != ""));
    }

    private void OnRawLineLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBlock { Tag: ProblemLine line } block)
            Ui.MarkBad(block, line.Raw, line.Bad);
    }

    private void OnAccountFocus(object sender, RoutedEventArgs e) => ((AutoSuggestBox)sender).IsSuggestionListOpen = true;

    private void ShowProgress()
    {
        if (AppServices.ImportSession.Count == 0)
        {
            ShowOtherSorting();
            return;
        }
        var sorting = AppServices.Sorting;
        var rows = AppServices.Workspace.Rows.Where(r => _ids.Contains(r.Id)).ToList();
        var byRules = rows.Count(r => r.Source is RowSource.Rule or RowSource.Learned or RowSource.OwnAccount);
        // Only this import: the AI can also be busy with rows from before.
        var left = sorting.LeftOf(_ids);
        _merchants = Math.Max(_merchants, left);
        var isRunning = left > 0;
        if (isRunning)
            ShowSorting($"Sorting {rows.Count:N0} new {(rows.Count == 1 ? "row" : "rows")}.", $" Your rules and past choices sorted {byRules:N0}; AI is looking at the other {rows.Count - byRules:N0}.", _merchants, left);
        else
            ShowOtherSorting();

        // Not while a file waits for an answer and nothing else came in: its card says what to do.
        var hasAnswer = AppServices.ImportSession.Any(f => f.Status is ImportStatus.Imported or ImportStatus.ImportedWithWarnings);
        ShowName(hasAnswer);
        InvestingCard.Show(hasAnswer ? _ids : []);
        ResultBar.IsOpen = hasAnswer && !isRunning;
        ResultBar.Visibility = Ui.Show(ResultBar.IsOpen);
        var review = rows.Count(OwesText.IsOpen);
        var others = rows.Count - review;
        ResultBar.Severity = sorting.Problem is not null && review > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        ResultBar.Title = rows.Count == 0 ? "No new rows." : review == 0 ? "Nothing needs your review." : $"{Ui.Rows(review)} need{(review == 1 ? "s" : "")} your review.";
        ResultBar.Message = rows.Count == 0 ? AppServices.ImportSession.All(f => f is { Status: ImportStatus.Imported, DuplicateRows: > 0 }) ? "Everything in these files was imported before." : ""
            : (review == 0 ? $"All {Ui.Rows(rows.Count)} are sorted." : others == 0 ? "" : $"The other {(others == 1 ? "one is" : $"{others:N0} are")} sorted.")
                + (sorting.Problem is { } problem && review > 0 ? $" The AI model couldn't run ({problem}), so the rest is left for you." : "");
    }

    // The AI can be busy with nothing of this list: after its download it looks at everything that is open, and the list can be empty by then.
    private void ShowOtherSorting()
    {
        var left = AppServices.Sorting.LeftOfAll;
        ShowSorting("Sorting your payments.", " AI is looking at those that your rules and past choices don't cover.", AppServices.Sorting.Done + left, left);
    }

    private void ShowSorting(string title, string text, int merchants, int left)
    {
        var isNew = left > 0 && SortingCard.Visibility == Visibility.Collapsed;
        SortingCard.Visibility = Ui.Show(left > 0);
        (SortingTitle.Text, SortingText.Text) = (title, text);
        // Read out as it appears, and not again after every merchant.
        if (isNew)
            FrameworkElementAutomationPeer.FromElement(SortingStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        SortingBar.Maximum = Math.Max(1, merchants);
        SortingBar.Value = merchants - left;
        SortingCount.Text = $"{merchants - left:N0} of {(merchants == 1 ? "1 merchant" : $"{merchants:N0} merchants")} · you can keep working";
    }

    private void OnStop(object sender, RoutedEventArgs e) => AppServices.Sorting.Stop();

    private void OnSortingChanged(object? sender, EventArgs e) => ShowProgress();

    private void OnOpenReview(object sender, RoutedEventArgs e)
    {
        // This import is done with; the next one starts with an empty list. Not while the AI model is still on its way to
        // look at these payments: the user comes back to see how that goes.
        AppServices.IsImportReviewed = true;
        if (!AppServices.Model.IsDownloading || Sorter.Open(_ids).Count == 0)
            RemoveReviewed();
        // After a whole year the quickest way is a merchant at a time, over all of it.
        var months = AppServices.Workspace.Rows.Where(r => _ids.Contains(r.Id) && OwesText.IsOpen(r)).Select(r => r.Month).Distinct().ToList();
        // What is left to review can all be in an earlier month than the newest one.
        var isOneYear = months.Select(m => m.Year).Distinct().Count() == 1;
        AppServices.IsYear = months.Count > 1 && isOneYear;
        if (isOneYear)
            AppServices.Month = months.Max();
        // Otherwise the newest that came in, as the month looked at before can be any.
        else if (AppServices.Workspace.Rows.Where(r => _ids.Contains(r.Id)).Select(r => (YearMonth?)r.Month).Max() is { } newest)
            AppServices.Month = newest;
        App.MainWindow.Go("review", months.Count <= 1 ? ReviewPage.WhatCameIn : isOneYear ? ReviewPage.ByMerchant : ReviewPage.EveryMonthByMerchant);
    }

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        if (step.StartsWith("add ", StringComparison.Ordinal))
            Add(Directory.GetFiles(step[4..]).Order());
        else if (step.StartsWith("name ", StringComparison.Ordinal))
        {
            NameBox.Text = step[5..];
            OnSaveName(this, new RoutedEventArgs());
        }
        else if (step is "invest" or "notinvest")
            InvestingCard.DebugPress(step == "invest");
        else if (step == "download")
            OnDownload(this, new RoutedEventArgs());
        else if (step == "bank")
        {
            AppServices.Workspace.SaveFormat("debug", new Parsing.CsvFormat { Bank = "Quibble Bank", Account = "Everyday", Header = "a;b;c", DateColumn = 0, AmountColumn = 1, DescriptionColumn = 2 });
            Banks.Refresh();
        }
        else if (step == "downloading")
            (DownloadCard.Visibility, DownloadTitle.Text, DownloadBar.Value, DownloadText.Text, DownloadButton.Content) = (Visibility.Visible, "Downloading the AI model: 51% of 2.2 GB", 51,
                "You can import and keep working. Your rules sort payments already, and the AI looks at the rest once it is here.", "Cancel");
        else if (step == "rows")
            foreach (var card in (IEnumerable<ImportCard>)Files.ItemsSource)
                card.ToggleRows();
        else if (step == "bottom")
            FilesView.ChangeView(null, 10000, null, true);
        else if (step == "format")
            _ = FormatDialog.ShowAsync(AppServices.ImportSession.First(f => f.Status == ImportStatus.Unrecognised).Path);
        else if (step == "clear")
            OnClear(this, new RoutedEventArgs());
        else if (step == "open")
            OnOpenReview(this, new RoutedEventArgs());
        return Task.CompletedTask;
    }
#endif
}
