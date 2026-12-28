using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Matching;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>What Review should open on.</summary>
/// <param name="RowIds">Only these rows, as from a sanity check or a line of the Summary.</param>
/// <param name="WithTransfers">Whether the list of transactions shows the transfers among them too.</param>
/// <param name="IsAnyMonth">Whether they can be from any month, rather than the one being looked at.</param>
/// <param name="Filter">What of these rows is meant, when they are behind a figure that counts only some lines of a split payment.</param>
/// <param name="Period">The days they are from, for rows of any month. It says that they are added up.</param>
/// <param name="EventId">The event they are of, when only their lines in it are meant.</param>
/// <param name="Note">What there is to know of these rows, such as why they add up to something else than the figure they are behind.</param>
internal sealed record ReviewRequest(IReadOnlyList<string> RowIds, string Label, bool IsAnyMonth = false, bool WithTransfers = false, string Note = "",
    RowFilter? Filter = null, GroupBy GroupBy = GroupBy.None, string? Period = null, string? EventId = null);

public sealed partial class ReviewPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private readonly ObservableCollection<ReviewRow> _shown = [];

    /// <summary>What was chosen above a merchant's rows and waits for Apply.</summary>
    private sealed record GroupPick(string? CategoryId = null, string? Tag = null, string? Kind = null)
    {
        public bool IsNothing => CategoryId is null && Tag is null;
    }

    private readonly Dictionary<string, GroupPick> _picks = [];
    private ReviewRequest? _request;

    /// <summary>What Review is opened with after an import of several months, and when they are of more than one year.</summary>
    internal const string ByMerchant = "by merchant";

    /// <inheritdoc cref="ByMerchant"/>
    internal const string EveryMonthByMerchant = "every month by merchant";

    /// <summary>The same for one month. Not as Review was left, which could hide what came in.</summary>
    internal const string WhatCameIn = "what came in";

    private const int MostInGroup = 5, ShownOfGroup = 3;

    // All rows of each group in view, and the merchants shown in full. The other groups always are: with many merchants in one,
    // an action would change rows that nobody saw.
    private Dictionary<string, List<LedgerRow>> _groups = [];
    private readonly HashSet<string> _open = [];
    private bool _isTicking;

    // After an import of more than one year, until the user picks a month or a year.
    private bool _isEveryMonth;

    // "Needs review" went off by itself, as nothing was left. It is on again for a month or a tab that has something.
    private bool _isDoneHere;
    private GroupBy _groupBy;

    public ReviewPage()
    {
        InitializeComponent();
        // The box tells of its text a moment later. On a page that was left by then, that fails.
        Unloaded += (_, _) => SearchBox.TextChanged -= OnSearchChanged;
        List.ItemsSource = _shown;
        Data.Changed += OnDataChanged;
        Data.Undone += OnUndone;
        Data.Expired += OnUndone;
        Unloaded += (_, _) =>
        {
            Data.Changed -= OnDataChanged;
            Data.Undone -= OnUndone;
            Data.Expired -= OnUndone;
        };
    }

    public ReviewLayout Layout { get; } = new();

    private static Workspace Data => AppServices.Workspace;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is EveryMonthByMerchant)
            (_isEveryMonth, _groupBy) = (true, GroupBy.Merchant);
        if (e.Parameter is ByMerchant)
            _groupBy = GroupBy.Merchant;
        StartReview();
        if (e.Parameter is ReviewRequest request)
        {
            _request = request;
            OnlyReview.IsChecked = false;
            (_filter, _groupBy) = (request.Filter ?? RowFilter.Everything, request.GroupBy);
            var rows = request.RowIds.ToHashSet();
            TransfersView.IsChecked = Data.Rows.Where(r => rows.Contains(r.Id)).All(r => r.IsTransfer);
        }
        Refresh();
    }

    /// <summary>Whether it shows only the rows that something else opened it with, and not what the user chose here.</summary>
    internal bool IsForRequest => _request is not null;

    // Also what is done and stays in the list until See summary.
    private bool HasSomethingToReview => InTab(RowsInView().ToList()).Any(r => OwesText.IsOpen(r) || Data.InReview.Contains(r.Id));

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private sealed record ViewState(ReviewRequest? Request, bool IsTransfers, bool? OnlyReview, GroupBy GroupBy, bool IsEveryMonth, string Search, List<string> Open, List<string> Ticked, bool ShowsHidden = false, List<string>? Apart = null, RowFilter? Filter = null, bool IsDoneHere = false);

    // Also for a group that the search hides just now.
    public bool HasUnsaved => IsGrouped && _picks.Where(p => !p.Value.IsNothing).Select(p => p.Key).Intersect(Listed(RowsInView()).Where(CanFile).Select(r => RowGroups.KeyOf(r, By, Data.Sharing))).Any();

    public string SaveViewState() => ViewStates.Write(
        new ViewState(_request, TransfersView.IsChecked == true, OnlyReview.IsChecked, _groupBy, _isEveryMonth, SearchBox.Text, [.. _open], [.. _shown.Where(r => r.IsTicked).Select(r => r.Id)], _showsHidden, [.. _apart], _filter, _isDoneHere));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        _request = view.Request;
        (TransfersView.IsChecked, TransactionsView.IsChecked) = (view.IsTransfers, !view.IsTransfers);
        (OnlyReview.IsChecked, _groupBy, _isEveryMonth, _isDoneHere) = (view.OnlyReview, view.GroupBy, view.IsEveryMonth, view.IsDoneHere);
        _showsHidden = view.ShowsHidden;
        _filter = view.Filter ?? RowFilter.Everything;
        _open.UnionWith(view.Open);
        _apart.UnionWith(view.Apart ?? []);
        ResumeReview();
        // Setting the text runs the search, which shows the list.
        if (SearchBox.Text != view.Search)
            SearchBox.Text = view.Search;
        Refresh();
        // Rows that were in the list already can still have a tick of what was shown before.
        Tick(_shown, false);
        var ticked = view.Ticked.ToHashSet();
        Tick(_shown.Where(r => ticked.Contains(r.Id)), true);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Layout.Fit(e.NewSize.Width);
        PlaceEdges();
    }

    private string _edges = "";

    // Between two columns that can take room from each other. Made anew only when the columns are others.
    private void PlaceEdges()
    {
        var columns = Columns.Chosen.Of(Head.ColumnDefinitions.Select(Columns.GetKey).ToList());
        var places = Enumerable.Range(1, columns.Count - 1).Select(i => (Column: i, Beside: Layout.Beside(columns, i))).Where(p => p.Beside is not null).ToList();
        var now = string.Join('|', columns) + string.Join('|', places);
        if (now == _edges)
            return;
        _edges = now;
        foreach (var old in Head.Children.OfType<ColumnEdge>().ToList())
            Head.Children.Remove(old);
        foreach (var (column, beside) in places)
        {
            var (before, after) = beside!.Value;
            var edge = new ColumnEdge();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edge, $"Width of {Columns.NameOf(before)} and {Columns.NameOf(after)}, in front of {Columns.NameOf(columns[column])}");
            edge.Started += (_, _) => Layout.StartDrag();
            edge.Moved += (_, by) => Layout.Drag((before, after), by);
            edge.Ended += (_, _) => Layout.SaveWidths();
            edge.Reset += (_, _) => Layout.ResetWidths((before, after));
            Grid.SetColumn(edge, column);
            Head.Children.Add(edge);
        }
    }

    private async void OnColumns(object sender, RoutedEventArgs e)
    {
        if (await Columns.EditAsync())
            ShowColumns();
    }

    private void ShowColumns()
    {
        Layout.Fit(ActualWidth);
        PlaceEdges();
        // The account can be under the description too.
        foreach (var row in _shown)
            row.Update(row.Row, row.Other);
    }

    public YearMonth ShownMonth { get; private set; }

    private void Refresh()
    {
        var month = ShownMonth = AppServices.Month;
        Layout.SharesCosts = Data.SharesCosts;
        (Layout.HasKinds, Layout.HasLongKinds) = (Data.Sharing.HasRatio, Data.Sharing.HasKinds || SharingText.Partner.Length > 5);
        Layout.Fit(ActualWidth);
        PlaceEdges();
        var isAnyMonth = IsAnyMonth;
        var rows = RowsInView();
        var isEmpty = rows.Count == 0;
        Empty.Visibility = Ui.Show(isEmpty);
        ListCard.Visibility = ColumnsButton.Visibility = Foot.Visibility = Filters.Visibility = Between.Visibility = Subtitle.Visibility = Ui.Show(!isEmpty);
        var isRequest = _request is { IsAnyMonth: true };
        EmptyTitle.Text = isRequest ? "Nothing left here" : isAnyMonth ? "No transactions" : $"No transactions in {Months.ShownLabel}";
        var isAllLeftOut = isAnyMonth ? Data.Months.Count > 0 : Data.Months.Any(IsShown);
        EmptyText.Text = isRequest ? "What you opened isn't in your transactions any more. Close it above to see the others."
            : !isAllLeftOut ? "Import a bank statement to start."
            : $"You left out every payment{(isAnyMonth ? "" : Months.IsYear ? " of this year" : " of this month")}. Open the list to bring one back.";
        EmptyButtons.Visibility = Ui.Show(!isRequest && !isAllLeftOut);
        LeftOutLink.Content = EmptyLeftOutLink.Content = $"{Data.LeftOut.Count:N0} left out";
        LeftOutLink.Visibility = EmptyLeftOutLink.Visibility = Ui.Show(Data.LeftOut.Count > 0);
        // What Summary shows of a year is of the year that is chosen here too.
        Months.IsAnyMonth = isAnyMonth && !(Months.IsYear && _request?.Period == Months.ShownLabel);
        RequestText.Text = _request is null ? _isEveryMonth ? "All months" : "" : _request.IsAnyMonth ? $"{_request.Label} · {_request.Period ?? "All months"}" : _request.Label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RequestChip, $"Only {RequestText.Text}. Close");
        ShowFilter([]);
        if (isEmpty)
        {
            AskPayBack(rows);
            _shown.Clear();
            return;
        }
        EmptyBar.Close();

        var openTransfers = rows.Where(r => r.IsTransfer && OwesText.IsOpen(r)).ToList();
        var (openHere, openInTransfers) = (rows.Count(r => !r.IsTransfer && OwesText.IsOpen(r)), Count(openTransfers, isTransfers: true));
        // See summary leaves those alone, so this says where they are settled.
        var there = $"to {(Approvable(openTransfers).Count == openTransfers.Count ? "approve" : "check")} under Transfers";
        var needReview = openHere + openInTransfers;
        Subtitle.Text = $"{(isAnyMonth ? _request?.Period ?? "All months" : Months.ShownLabel)} · {Count(rows.Count)} · {(needReview == 0 ? "nothing needs your review" : $"{needReview:N0} need{(needReview == 1 ? "s" : "")} your review")}{(openInTransfers == 0 ? "" : openHere == 0 ? $", {there}" : $", {openInTransfers:N0} of them {there}")}";

        var isTransfers = TransfersView.IsChecked == true;
        var view = InTab(rows).ToList();
        var hidden = isTransfers && _request is null ? Sides.HiddenOf(rows, Hidden) : [];
        var isBetween = hidden.Count > 0 && !_showsHidden;
        ShowSides(isTransfers && _request is null, hidden);
        // Without anything to review there is no button. What is done stays in the list until See summary, and the button says so.
        var (toReview, reviewed) = (Count(view.Where(OwesText.IsOpen), isTransfers), Count(view.Where(r => !OwesText.IsOpen(r) && Data.InReview.Contains(r.Id)), isTransfers));
        if (OnlyReview.IsChecked == true && toReview + reviewed == 0)
            (OnlyReview.IsChecked, _isDoneHere) = (false, true);
        OnlyReview.Visibility = Ui.Show(toReview > 0 || OnlyReview.IsChecked == true);
        OnlyReview.Content = toReview > 0 ? $"Needs review ({toReview:N0})" : $"Reviewed ({reviewed:N0})";
        ToolTipService.SetToolTip(OnlyReview, toReview > 0 ? "Show only the rows that wait for your decision" : "These are done, and stay here until See summary. Press to show all.");
        var words = RowSearch.Words(SearchBox.Text);
        Data.KeepInReview(rows.Concat(view).Where(OwesText.IsOpen).Select(r => r.Id).Distinct());
        var wanted = Listed(rows)
            .Where(r => HasWords(r, words))
            .ToList();
        if (isTransfers)
            wanted = [.. TransferSides.Once(wanted).OrderByDescending(r => r.Tx.Date)];
        var isGrouped = IsGrouped;
        Layout.IsGrouped = Ui.Show(isGrouped);
        GroupButton.Visibility = FilterButton.Visibility = Ui.Show(!isTransfers);
        ShowFilter(wanted);
        GroupButton.Content = $"Group by: {NameOf(By).ToLowerInvariant()}";
        var groups = isGrouped ? RowGroups.Of(wanted, By, Data.Tree, Data.Sharing) : [];
        _groups = groups.ToDictionary(g => g.Key, g => g.Rows);
        // A merchant can have dozens of rows, and its first few say who it is. One with an Undo or a question under it stays.
        var withInfo = _shown.Where(r => r.InfoText != "").Select(r => r.Id).ToHashSet();
        Show(isTransfers ? wanted.SelectMany(r => _apart.Contains(r.Id) && r.OtherSide is { } other ? new[] { r, other } : [r]).ToList() : !isGrouped ? wanted : groups.SelectMany(g => IsWhole(g.Key, g.Rows) ? g.Rows : g.Rows.Where((r, i) => i < ShownOfGroup || withInfo.Contains(r.Id))).ToList());
        TitleGroups(isGrouped);

        NothingLeft.Visibility = Ui.Show(wanted.Count == 0);
        NothingText.Text = words.Length > 0 ? "No row matches your search." : !Filter.IsEverything ? $"No transactions{(OnlyReview.IsChecked == true ? " that need your review" : "")} with the category and tag you chose." : isBetween ? $"No transfers{(OnlyReview.IsChecked == true ? " that need your review" : "")} between the accounts that are ticked{(isAnyMonth ? "" : $" in {Months.ShownLabel}")}." : OnlyReview.IsChecked != true && _request is null ? $"There are none{(isAnyMonth ? "" : $" in {Months.ShownLabel}")}." : $"No {(isTransfers ? "transfers" : "transactions")} need your review.";
        // The other view can still have some, and then it isn't all done.
        var elsewhere = words.Length > 0 || !Filter.IsEverything || _request is not null ? 0 : isTransfers ? openHere : openInTransfers;
        NothingMark.Visibility = Ui.Show(elsewhere == 0 && !isBetween && Filter.IsEverything && OnlyReview.IsChecked == true);
        NothingTitle.Text = isBetween || (OnlyReview.IsChecked != true && _request is null && words.Length == 0 && Filter.IsEverything) ? isTransfers ? "No transfers" : "No money in or out" : elsewhere == 0 ? "Nothing left here" : $"Nothing left under {(isTransfers ? TransfersView : TransactionsView).Content}";
        NothingOther.Content = $"Show {(isTransfers ? Count(elsewhere) : elsewhere == 1 ? "1 transfer" : $"{elsewhere:N0} transfers")} that need{(elsewhere == 1 ? "s" : "")} your review";
        NothingOther.Visibility = Ui.Show(elsewhere > 0);
        var transfers = Count(view, isTransfers);
        FootText.Text = $"{wanted.Count:N0} of {(isTransfers ? transfers == 1 ? "1 transfer" : $"{transfers:N0} transfers" : Count(view.Count))}";
        if (!isTransfers && wanted.Count > 0 && (!Filter.IsEverything || _request?.Period is not null))
            FootText.Text += TotalOf(wanted);
        var inScope = InScope(rows);
        var isReviewing = OnlyReview.IsChecked == true;
        var guesses = Guesses(inScope);
        // A transfer with one side that is still open isn't done.
        var open = inScope.Where(OwesText.IsOpen).ToList();
        var done = Count(open.Concat(Finished(inScope)), isTransfers) - Count(open, isTransfers);
        var left = Count(open, isTransfers) - guesses.Count(r => r.NeedsReview);
        if (isReviewing && done + guesses.Count > 0)
            FootText.Text += $" · {done:N0} done, {guesses.Count:N0} suggested, {left:N0} for you to decide";
        else if (guesses.Count > 0)
            FootText.Text += $" · {guesses.Count:N0} suggested";
        // The button says what it confirms, or nobody would know that this settles them.
        SummaryButton.Content = guesses.Count > 0 ? $"Confirm {guesses.Count:N0} and see summary" : "See summary";
        FootHint.Visibility = Ui.Show(guesses.Count > 0);
        ToolTipService.SetToolTip(SummaryButton, isTransfers ? "Takes the finished transfers out of Needs review. Suggested ones stay until you approve them."
            : "The suggestions in this list count as right from now on, and the app learns from them. Rows that need an answer from you stay in the list. You can undo it.");
        // See summary settles the others.
        var approvable = isTransfers ? Count(Approvable(inScope), isTransfers) : 0;
        ApproveButton.Content = approvable == 1 ? "Approve 1 suggested category" : $"Approve {approvable:N0} suggested categories";
        ApproveButton.Visibility = Ui.Show(approvable > 0);
        AskPayBack(Seen(rows).ToList());
    }

    // ------------------------------------------------------------------- paying back

    private List<LedgerRow> _askedPayBack = [];
    private string _saysPayBack = "";

    // All of them at once, the oldest first, each with an answer of its own.
    private void AskPayBack(List<LedgerRow> rows)
    {
        var only = _request?.RowIds.ToHashSet();
        var asked = rows.Where(r => (only is null || only.Contains(r.Id)) && OwesText.IsAsked(r)).OrderBy(r => r.Tx.Date).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        PayBackBar.IsOpen = asked.Count > 0;
        PayBackBar.Visibility = Ui.Show(asked.Count > 0);
        if (asked.Count == 0)
        {
            (_askedPayBack, _saysPayBack) = ([], "");
            return;
        }
        // Before the first answer, and when a bank writes the name differently, it is as this statement has it.
        var isKnown = asked.All(r => Data.Sharing.IsWithPayee(r.Tx));
        string NameOf(LedgerRow row) => Data.Sharing.IsWithPayee(row.Tx) ? Data.Sharing.Payee : OwesText.NameOn(row);
        var (partner, first) = (SharingText.Partner, asked[0]);
        var names = asked.GroupBy(r => OwnName.Key(NameOf(r))).ToList();
        if (asked.Count == 1)
        {
            var (name, sum) = (NameOf(first), Money.Format(Math.Abs(first.Tx.Amount), first.Tx.Currency));
            var isIn = first.Tx.Amount > 0;
            PayBackBar.Title = isIn ? $"{name} sent you {sum} on {Ui.ShortDate(first.Tx.Date)}." : $"You sent {name} {sum} on {Ui.ShortDate(first.Tx.Date)}.";
            var owes = Data.Sharing.Start is null ? "." : $", and {partner} owes you {sum} {(isIn ? "less" : "more")}.";
            PayBackBar.Message = (isIn ? $"Count it as {partner} paying you back? Then it isn't income" : $"Count it as you paying {partner}? Then it isn't spending") + owes;
        }
        else
        {
            PayBackBar.Title = $"{asked.Count:N0} payments between you and {partner} wait for your answer.";
            PayBackBar.Message = "Are they paying back? Then they are neither income nor spending" + (Data.Sharing.Start is null ? "." : ", and count in who owes whom.");
        }
        PayBackAlways.Content = $"Always for {NameOf(first)}";
        PayBackAlways.Visibility = Ui.Show(names.Count == 1 && (isKnown || Data.Sharing.Payee == ""));
        // Made anew only when something it says is different, or the keyboard would lose its place with every change.
        var says = string.Join('\n', asked.Select(r => $"{r.Id}|{r.Tx.Date:O}|{r.Tx.Amount}|{r.Tx.Currency}|{NameOf(r)}|{OwesText.NameOn(r)}").Append($"{partner}|{AppServices.Month.Year}"));
        var isSame = says == _saysPayBack;
        (_askedPayBack, _saysPayBack) = (asked, says);
        if (isSame)
            return;
        PayBackAlways.IsChecked = false;
        PayBackRows.Children.Clear();
        PayBackAll.Children.Clear();
        if (asked.Count == 1)
        {
            PayBackAll.Children.Add(Answers([first], first.Tx.Amount > 0 ? "Count as paying back" : $"Count as paying {partner}", "It's something else", isMain: true));
            return;
        }
        foreach (var row in asked)
        {
            var line = new Grid { ColumnSpacing = 12 };
            foreach (var width in new[] { new GridLength(64), new GridLength(100), GridLength.Auto, new GridLength(1, GridUnitType.Star) })
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            var amount = Ui.Text(Money.Signed(row.Tx.Amount, row.Tx.Currency));
            amount.HorizontalAlignment = HorizontalAlignment.Right;
            var name = Ui.Text(NameOf(row), "MutedTextStyle");
            (name.TextWrapping, name.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
            var cells = new FrameworkElement[] { Ui.Text(Ui.ShortDate(row.Tx.Date) + (row.Tx.Date.Year == AppServices.Month.Year ? "" : $" {row.Tx.Date.Year}"), "MutedTextStyle"), amount, Answers([row], "Paying back", "Something else", isMain: false), name };
            for (var i = 0; i < cells.Length; i++)
            {
                cells[i].VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(cells[i], i);
                line.Children.Add(cells[i]);
            }
            PayBackRows.Children.Add(line);
        }
        foreach (var same in names.Where(n => n.Count() > 1))
        {
            var (rowsOf, of) = (same.ToList(), names.Count == 1 ? "" : $" from {NameOf(same.First())}");
            PayBackAll.Children.Add(Answers(rowsOf, $"Count all {rowsOf.Count:N0}{of} as paying back", names.Count == 1 ? "None of them" : $"None{of}", isMain: true));
        }
    }

    private StackPanel Answers(List<LedgerRow> rows, string yes, string no, bool isMain)
    {
        Button Answer(string text, Action give)
        {
            var button = new Button { Content = text };
            if (!isMain)
            {
                (button.FontSize, button.Padding) = (12, new Thickness(8, 3, 8, 3));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{text}: {Money.Signed(rows[0].Tx.Amount, rows[0].Tx.Currency)} on {Ui.ShortDate(rows[0].Tx.Date)}");
            }
            button.Click += (_, _) => give();
            return button;
        }
        var accept = Answer(yes, () => TellPaidBack(rows, PayBackAlways is { IsChecked: true, Visibility: Visibility.Visible }));
        if (isMain)
            accept.Style = Ui.Style("AccentButtonStyle");
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { accept, Answer(no, () => TellNotPaidBack(rows)) } };
    }

    private void TellNotPaidBack(List<LedgerRow> rows)
    {
        if (rows is [var row])
            TellAbove($"{Money.Signed(row.Tx.Amount, row.Tx.Currency)} on {Ui.ShortDate(row.Tx.Date)} isn't paying back.", Data.SetPayingBack([row.Id], false));
        else
            TellPayBack(OwesText.NotPayBack(rows));
    }

    private void TellPaidBack(List<LedgerRow> rows, bool isSure = false)
    {
        var done = OwesText.PayBack(rows, isSure);
        if (Data.Sharing.Start is null)
        {
            // The setup doesn't ask about it, as there is no payment yet that it could start with.
            TellAbove(done.Text, done.Undo, ("Count who owes whom…", async () =>
            {
                if (await OwesDialogs.StartAsync() is { } set)
                    TellPayBack(set);
            }));
            return;
        }
        var before = rows.Max(OwesText.PaidForBefore);
        if (before <= 0 || Data.Sharing.Start is not { } start)
        {
            TellPayBack(done);
            return;
        }
        var day = Ui.ShortDate(start.From);
        TellAbove($"{done.Text} Was {(rows.Count == 1 ? "it" : "some of it")} for costs before {day}? Then set what {SharingText.Partner} owed you that day.", done.Undo, ($"Set what was owed on {day}…", async () =>
        {
            if (await OwesDialogs.StartAsync(before) is { } set)
                TellPayBack(set);
        }));
    }

    private void TellPayBack(EventDone done) => TellAbove(done.Text, done.Undo, Data.Sharing.Start is null ? null : ($"Open {OwesText.Page}", () => App.MainWindow.Go("owes")));

    // Transactions or Transfers, whichever is open.
    private IEnumerable<LedgerRow> InTab(List<LedgerRow> rows)
    {
        var (isTransfers, with) = (TransfersView.IsChecked == true, _request is { WithTransfers: true } request ? request.RowIds.ToHashSet() : []);
        var here = Seen(rows).Where(r => r.IsTransfer == isTransfers || (!isTransfers && with.Contains(r.Id)));
        // Both sides are one line there, and the other one can be in the next month.
        return isTransfers ? TransferSides.WithOtherSides(here) : here;
    }

    // In transfers, both sides of one are what is counted once.
    private static int Count(IEnumerable<LedgerRow> rows, bool isTransfers) => isTransfers ? TransferSides.Once(rows).Count : rows.Count();

    // What is asked of a transfer can be so of either side.
    private bool Either(LedgerRow row, Func<LedgerRow, bool> isSo) => isSo(row) || (TransfersView.IsChecked == true && row.OtherSide is { } other && isSo(other));

    private bool HasWords(LedgerRow row, string[] words) => words.Length == 0 || Either(row, r => RowSearch.HasWords(Data, r, words));

    // The transfers whose two sides are shown as lines of their own, by the side the money left.
    private readonly HashSet<string> _apart = [];

    private void ShowApart(ReviewRow row, bool isApart)
    {
        var id = TransferSides.Once([row.Row])[0].Id;
        if (isApart ? _apart.Add(id) : _apart.Remove(id))
            Refresh();
    }

    // ------------------------------------------------------- between which accounts

    private const string HiddenSetting = "hiddenTransfers";

    // Kept on this PC, and in the database, as an account's number is in it.
    private HiddenSides? _hidden;

    private HiddenSides Hidden => _hidden ??= HiddenSides.Read(Data.GetLocal(HiddenSetting));

    // For now all of them are shown, without a change to what is ticked.
    private bool _showsHidden;

    // Goes over everything that was imported, so once for each state of the data and not with every letter typed into the search.
    private (LedgerInput Of, TransferSides Sides, IReadOnlyList<TransferSide> From, IReadOnlyList<TransferSide> To)? _sides;

    private TransferSides Sides => KnownSides().Sides;

    private (LedgerInput Of, TransferSides Sides, IReadOnlyList<TransferSide> From, IReadOnlyList<TransferSide> To) KnownSides()
    {
        if (_sides is { } known && ReferenceEquals(known.Of, Data.Input))
            return known;
        var sides = new TransferSides(Data.Input);
        _sides = (Data.Input, sides, sides.AllFrom(Data.Rows), sides.AllTo(Data.Rows));
        return _sides.Value;
    }

    // Without the transfers that the user has hidden, as nothing may happen to those unseen. Only where the two lists are.
    private IEnumerable<LedgerRow> Seen(IEnumerable<LedgerRow> rows)
    {
        return IsNarrowed ? rows.Except(Sides.HiddenOf(rows, Hidden)) : rows;
    }

    private bool IsNarrowed => TransfersView.IsChecked == true && _request is null && !_showsHidden && !Hidden.IsNone;

    // Two accounts can have one name: at one bank when their numbers end the same, and at two when the user called both the same.
    private string FullNameOf(TransferSide side) => FullNameOf(side, KnownSides().From.Concat(KnownSides().To));

    private static string FullNameOf(TransferSide side, IEnumerable<TransferSide> all)
    {
        var name = NameOf(side);
        var others = all.Where(s => s != side && NameOf(s) == name).ToList();
        var full = side.Number != "" && others.Any(s => s.Bank == side.Bank) ? $"{name} ({side.Number})" : name;
        return side.Bank != "" && others.Any(s => s.Bank != side.Bank) ? $"{side.Bank}: {full}" : full;
    }

    private static string NameOf(TransferSide side) =>
        side == TransferSide.NotKnown ? "Not known" : side.IsOnlyNumber ? $"Account …{side.Number[Math.Max(0, side.Number.Length - 4)..]}" : side.Account == "" ? $"{side.Bank}, account not known" : side.Account;

    private void ShowSides(bool isShown, List<LedgerRow> hidden)
    {
        Between.Visibility = Ui.Show(isShown);
        if (!isShown)
            return;
        var known = KnownSides();
        FromButton.Flyout ??= TickList.Flyout(() => Ticks(KnownSides().From, Hidden.From), off => Hide(Hidden with { From = off }));
        ToButton.Flyout ??= TickList.Flyout(() => Ticks(KnownSides().To, Hidden.To), off => Hide(Hidden with { To = off }));
        foreach (var (button, all, off, which) in new[] { (FromButton, known.From, Hidden.From, "From"), (ToButton, known.To, Hidden.To, "To") })
        {
            var gone = known.Sides.Known(off);
            var on = all.Where(s => !gone.Contains(s)).ToList();
            var text = $"{which}: {(on.Count == all.Count ? "all accounts" : on.Count == 0 ? "none" : on.Count == 1 ? FullNameOf(on[0]) : $"{on.Count:N0} of {all.Count:N0} accounts")}";
            button.Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(button, which == "From" ? "Choose the accounts the money left" : "Choose the accounts the money went to");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        }
        HiddenLine.Visibility = Ui.Show(hidden.Count > 0);
        var (count, toReview) = (Count(hidden, isTransfers: true), Count(hidden.Where(OwesText.IsOpen), isTransfers: true));
        HiddenText.Text = _showsHidden ? $"Also shows {count:N0} that you have hidden" : $"{count:N0} hidden{(toReview == 0 ? "" : $", {toReview:N0} of them need{(toReview == 1 ? "s" : "")} your review")}";
        HiddenLink.Content = _showsHidden ? "Hide again" : "Show";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(HiddenLink, _showsHidden ? "Hide these transfers again" : "Show the hidden transfers too");
    }

    private void OnHiddenLink(object sender, RoutedEventArgs e)
    {
        _showsHidden = !_showsHidden;
        StartOver();
    }

    private void Hide(HiddenSides hidden)
    {
        (_hidden, _showsHidden) = (hidden, false);
        Data.SetLocal(HiddenSetting, hidden.Write());
        StartOver();
    }

    // Each bank with its accounts, then those that only have a number, and what isn't known on a line of its own.
    private TickList.Lines<TransferSide> Ticks(IReadOnlyList<TransferSide> all, IReadOnlyList<TransferSide> hidden) => new(
        all.GroupBy(s => s.IsOnlyNumber ? "Without a statement" : s.Bank)
            .SelectMany(g => g.Key == "" ? g.Select(s => ("", (IReadOnlyList<(string, TransferSide)>)[(FullNameOf(s), s)])) : [(g.Key, g.Select(s => (s is { Account: "", IsOnlyNumber: false } ? "Account not known" : FullNameOf(s), s)).ToList())]).ToList(),
        Sides.Known(hidden), Sides.IsForInvesting);

    // What the list shows when nothing is searched for.
    private IEnumerable<LedgerRow> Listed(List<LedgerRow> rows)
    {
        var only = _request?.RowIds.ToHashSet();
        return InTab(rows).Where(r => (only is null || Either(r, s => only.Contains(s.Id))) && (OnlyReview.IsChecked != true || Either(r, s => OwesText.IsOpen(s) || Data.InReview.Contains(s.Id))) && Filter.Has(r, Data.Tree));
    }

    // ------------------------------------------------------------- category and tag

    private RowFilter _filter = RowFilter.Everything;

    // Transfers have no tag and one category, so it waits there, as the groups do. Nobody sees tags who shares no costs.
    // The event goes with the rows that another page opened the list with, not with the filters that the user chooses here.
    private RowFilter Filter => TransfersView.IsChecked == true ? RowFilter.Everything
        : _filter with { Tag = Data.SharesCosts ? _filter.Tag : null, EventId = _request?.EventId is { } id ? Data.Events.Resolve(id) ?? id : null };

    // " · -540.20 € · Anna 180.07 €": of split payments only the lines that fit.
    private string TotalOf(List<LedgerRow> rows)
    {
        if (rows.Select(r => r.Tx.Currency).Distinct().ToList() is not [var currency])
            return "";
        var theirs = rows.SelectMany(r => Filter.PartsOf(r, Data.Tree)).Sum(Data.Sharing.Owes);
        return $" · {Money.Format(rows.Sum(r => Filter.AmountOf(r, Data.Tree)), currency)}{(theirs == 0 ? "" : $" · {SharingText.Partner} {Money.Format(theirs, currency)}")}";
    }

    private static string CategoryText(string id) => id == RowFilter.None ? Categorizer.UncategorizedCategory
        : CategoryTree.IsSection(id) ? Data.Tree.Find(id)!.Name : Data.Tree.Find(id) is not null ? Data.Tree.ShortPath(id) : "A deleted category";

    // As its group is called.
    private static string TagText(string tag) => tag switch
    {
        RowFilter.None => "No tag",
        RowFilter.Divided => "Shared costs",
        RowGroups.SharedIncome => "Shared income",
        Tags.Shared when Data.Sharing.HasRatio => "All shared",
        _ => RowGroups.KindOf(tag) is { } kind ? Data.Sharing.Find(kind)?.Name ?? Tags.Shared : tag,
    };

    private void ShowFilter(List<LedgerRow> shown)
    {
        var filter = Filter;
        RequestChip.Visibility = Ui.Show(_request is not null || _isEveryMonth);
        foreach (var (chip, text, what, value) in new[] { (CategoryChip, CategoryChipText, "Category", filter.CategoryId is { } id ? CategoryText(id) : null), (TagChip, TagChipText, "Tag", filter.Tag is { } tag ? TagText(tag) : null) })
        {
            chip.Visibility = Ui.Show(value is not null);
            text.Text = $"{what}: {value}";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, $"Only {what.ToLowerInvariant()} {value}. Close");
        }
        var isInPart = !filter.IsEverything && shown.Any(r => r.IsSplit && filter.PartsOf(r, Data.Tree).Count < r.Parts.Count);
        RequestNote.Text = string.Join(" ", new[] { _request?.Note ?? "", isInPart ? "Of split payments, only the lines that fit are added up." : "" }.Where(t => t != ""));
        RequestLine.Visibility = Ui.Show(_request is not null || _isEveryMonth || !filter.IsEverything);
    }

    private void SetFilter(RowFilter filter)
    {
        if (filter == _filter)
            return;
        Tick(_shown, false);
        _filter = filter;
        StartOver();
    }

    private void OnFilterMenuOpening(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        var category = new MenuFlyoutItem { Text = "Category…" };
        // Once the menu has closed, or it takes the list of categories with it.
        category.Click += (_, _) => DispatcherQueue.Later(() => CategoryPicker.Show(FilterButton, _filter.CategoryId, new PickerOptions(AllowUncategorized: true, Categories: true), (id, added) =>
        {
            if (added is not null)
                Data.Confirm(added);
            SetFilter(_filter with { CategoryId = id ?? RowFilter.None });
        }));
        menu.Items.Add(category);
        if (Data.SharesCosts)
        {
            var tags = new MenuFlyoutSubItem { Text = "Tag" };
            string[] kinds = !Data.Sharing.HasRatio ? [] : [.. Data.Sharing.HasKinds ? Data.Sharing.Kinds.Select(k => RowFilter.OfKind(k.Id)) : [RowFilter.Divided], RowFilter.OfKind(Sharing.ForPartner), RowGroups.SharedIncome];
            foreach (var tag in (string?[])[null, Tags.Shared, .. kinds, Tags.Private, RowFilter.None])
            {
                var item = new RadioMenuFlyoutItem { Text = tag is null ? "Any" : TagText(tag), GroupName = "tag", IsChecked = tag == _filter.Tag };
                item.Click += (_, _) => SetFilter(_filter with { Tag = tag });
                tags.Items.Add(item);
            }
            menu.Items.Add(tags);
        }
        if (_filter.IsEverything)
            return;
        var none = new MenuFlyoutItem { Text = "Clear filters" };
        none.Click += (_, _) => SetFilter(RowFilter.Everything);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(none);
    }

    private void OnCloseCategory(object sender, RoutedEventArgs e) => SetFilter(_filter with { CategoryId = null });

    private void OnCloseTag(object sender, RoutedEventArgs e) => SetFilter(_filter with { Tag = null });

    // The search box gives way to the buttons, which get longer with what is chosen.
    private void OnFiltersSized(object sender, SizeChangedEventArgs e) =>
        SearchBox.Width = Math.Clamp(Filters.ActualWidth - ViewTabs.ActualWidth - FilterButtons.ActualWidth - 24, 140, 280);

    private List<LedgerRow> RowsInView()
    {
        if (_request is { IsAnyMonth: true } request)
        {
            var only = request.RowIds.ToHashSet();
            return Data.Rows.Where(r => only.Contains(r.Id)).ToList();
        }
        return Data.Rows.Where(r => _isEveryMonth || IsShown(r.Month)).ToList();
    }

    private bool IsShown(YearMonth month) => Months.IsYear ? month.Year == AppServices.Month.Year : month == AppServices.Month;

    private bool IsAnyMonth => _request is { IsAnyMonth: true } || _isEveryMonth;

    private static string Count(int rows) => rows == 1 ? "1 transaction" : $"{rows:N0} transactions";

    private void TitleGroups(bool isGrouped)
    {
        if (!isGrouped)
        {
            foreach (var row in _shown)
                (row.IsTicked, row.Header, row.IsAskedInGroup) = (false, GroupHeader.None, false);
            return;
        }
        ShowHeaders();
    }

    // What stands above each merchant with more than one row. The buttons apply to its ticked rows when there are any.
    // Transfers have no groups, whatever the button said before.
    private bool IsGrouped => By != GroupBy.None && TransfersView.IsChecked != true;

    // Nobody sees tags who shares no costs.
    private GroupBy By => _groupBy == GroupBy.Tag && !Data.SharesCosts ? GroupBy.None : _groupBy;

    private bool IsWhole(string key, List<LedgerRow> group) => By != GroupBy.Merchant || group.Count <= MostInGroup || _open.Contains(key);

    private static string NameOf(GroupBy by) => by switch { GroupBy.Merchant => "Merchant", GroupBy.Category => "Category", GroupBy.Tag => "Tag", GroupBy.Account => "Account", _ => "None" };

    private void OnGroupMenuOpening(object sender, object e)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        foreach (var by in Enum.GetValues<GroupBy>().Where(b => b != GroupBy.Tag || Data.SharesCosts))
        {
            var item = new RadioMenuFlyoutItem { Text = NameOf(by), GroupName = "group", IsChecked = by == By };
            item.Click += (_, _) => SetGroupBy(by);
            menu.Items.Add(item);
        }
    }

    private void SetGroupBy(GroupBy by)
    {
        if (by == _groupBy)
            return;
        // A tick or a choice was made for a group that is no more.
        Tick(_shown, false);
        _groupBy = by;
        StartOver();
    }

    // "Groceries" for the group of a category, with what it is part of beside it.
    private (string Title, string Within, string Icon) TitleOf(string key, LedgerRow row) =>
        By == GroupBy.Merchant ? (NameOf(row), "", "")
        : By == GroupBy.Account ? (FullNameOf(RowGroups.AccountOf(key), _groups.Keys.Select(RowGroups.AccountOf)), row.IsAccountForInvesting ? "for investing" : "", row.IsAccountForInvesting ? InvestingAccountsDialog.Glyph : "")
        : key == RowGroups.Open ? (By == GroupBy.Category ? "No category yet" : "No tag", "", "")
        : key == RowGroups.Split ? ("Split", "", "")
        : key == RowGroups.PaysBack ? ("Paying back", "", "")
        : key == RowGroups.Transfers ? ("Transfers", "have no tag", "")
        : key == RowGroups.Invested ? ("Investments", "yours, without a tag", "")
        : By == GroupBy.Tag ? (key == Tags.Shared ? key : TagText(key), key == RowGroups.SharedIncome ? "not divided" : "", "")
        : Data.Tree.Find(key) is { } category ? (category.Name, category.ParentId is { } parent ? ReviewRow.Short(Data.Tree, parent) : "", CategoryIcons.Of(Data.Tree, key)) : (key, "", "");

    // How a sentence names some of a group's rows.
    private string RowsOf(int count, string key, LedgerRow row, string ticked = "") =>
        By == GroupBy.Merchant ? $"{count:N0} {ticked}{NameOf(row)} rows" : By == GroupBy.Account ? $"{count:N0} {ticked}rows in {TitleOf(key, row).Title}" : $"{count:N0} {ticked}rows under '{TitleOf(key, row).Title}'";

    private void ShowHeaders()
    {
        foreach (var shown in _shown.GroupBy(KeyOf))
        {
            var first = shown.First();
            var group = _groups.GetValueOrDefault(shown.Key) ?? [];
            foreach (var row in shown.Skip(1))
                row.Header = GroupHeader.None;
            // One row says itself whose it is, but not that its category has no other.
            if (group.Count < (By == GroupBy.Merchant ? 2 : 1))
            {
                (first.Header, first.IsAskedInGroup) = (GroupHeader.None, false);
                continue;
            }
            var (name, within, icon) = TitleOf(shown.Key, first.Row);
            var ticked = shown.Count(r => r.IsTicked);
            var left = group.Count(OwesText.IsOpen);
            var chosen = ticked > 0 ? shown.Where(r => r.IsTicked).Select(r => r.Row).ToList() : Untouched(group);
            var count = chosen.Count;
            var which = $"the {(ticked > 0 ? $"{(count == 1 ? "" : $"{count:N0} ")}ticked {(count == 1 ? "row" : "rows")}" : $"{(count == 1 ? "" : $"{count:N0} ")}{(count == 1 ? "row" : "rows")} of {name}{(count < group.Count ? " that " + (count == 1 ? "is" : "are") + " left" : "")}")}";
            var pick = PickOf(shown.Key);
            var sharedAs = Data.Sharing.Find(pick.Kind) is { } picked ? SharingText.Label(picked) : Tags.Shared;
            var goesTo = string.Join(", ", new[] { pick.CategoryId is null ? "" : Data.Tree.Path(pick.CategoryId), pick.Tag == Tags.Shared ? sharedAs : pick.Tag ?? "" }.Where(t => t != ""));
            var isTransfer = By == GroupBy.Merchant && group.All(r => r.LikelyTransfer is not null && r.NeedsReview);
            foreach (var row in shown)
                row.IsAskedInGroup = isTransfer;
            first.Header = new GroupHeader
            {
                Title = name,
                Icon = icon,
                Sum = (within == "" ? "" : $"{within} · ") + Ui.Rows(group.Count) + TotalOf(group) + (left == 0 ? " · all done" : left < group.Count ? $" · {left:N0} left" : ""),
                More = !IsWhole(shown.Key, group) ? $"Show all {group.Count:N0}" : "",
                IsTicked = ticked == 0 ? false : ticked == group.Count ? true : null,
                HasTicks = ticked > 0,
                Scope = ticked > 0 ? $"{ticked:N0} of {group.Count:N0} ticked:" : count < group.Count ? $"The {count:N0} left:" : "",
                IsTransfer = isTransfer,
                Confirm = ticked > 0 ? $"Confirm {ticked:N0} as {(ticked == 1 ? "a transfer" : "transfers")}" : $"Confirm all {group.Count:N0} as transfers",
                CategoryLabel = pick.CategoryId is null ? "Set category…" : Data.Tree.ShortPath(pick.CategoryId),
                SharedLabel = sharedAs,
                IsShared = pick.Tag == Tags.Shared,
                IsPrivate = pick.Tag == Tags.Private,
                CanFile = chosen.Any(CanFile),
                HasPick = !pick.IsNothing,
                CanApply = !pick.IsNothing && chosen.Any(CanFile),
                IsWithoutTag = pick.CategoryId is { } to ? !CategoryTree.HasTags(Data.Tree.SectionOf(to)) : chosen.All(r => !CategoryTree.HasTags(r.SectionId)),
                ApplyTip = pick.IsNothing ? "Choose a category, Shared or Private, or both first." : $"Files {which}: {goesTo}.",
                CategoryTip = pick.CategoryId is null ? $"Choose one category for {which}." : $"{Data.Tree.Path(pick.CategoryId)}. Nothing changes until you press Apply.",
                SharedTip = $"Mark {which} as Shared when you press Apply.",
                PrivateTip = $"Mark {which} as Private when you press Apply.",
                EventLabel = chosen.All(r => r.EventIds.Count > 0) ? "Change event…" : "Add to event…",
                EventTip = chosen.All(r => r.EventIds.Count > 0) ? $"Move {which} to another event, or take {(count == 1 ? "it" : "them")} out."
                    : $"Add {which} to an event. {(count == 1 ? "Its category and month stay" : "Their categories and months stay")} the same.",
                LeaveOutTip = $"Leave out {which}, so {(count == 1 ? "it counts" : "they count")} nowhere.",
                ConfirmTip = $"Files {which} under {Data.Tree.Path(CategoryTree.OwnAccounts)}, so {(count == 1 ? "it is" : "they are")} left out of spending.",
            };
        }
    }

    // While finished rows stay in the list, an action on the group is about those that still wait, or it would undo what
    // was chosen for one of them. Once all are finished it is about all of them again.
    private List<LedgerRow> Untouched(List<LedgerRow> group) =>
        OnlyReview.IsChecked == true && group.Any(OwesText.IsOpen) ? group.Where(OwesText.IsOpen).ToList() : group;

    private static string NameOf(LedgerRow row) => Merchant.Stem(Merchant.Text(row.Tx));

    private void OnTickGroup(object sender, RoutedEventArgs e)
    {
        var key = KeyOf(RowOf(sender));
        if (_groups.GetValueOrDefault(key) is not { } group)
            return;
        var isTicked = _shown.Count(r => r.IsTicked && KeyOf(r) == key) == group.Count;
        // All of it is ticked, so all of it is shown.
        if (!isTicked && !IsWhole(key, group) && _open.Add(key))
            Refresh();
        Tick(_shown.Where(r => KeyOf(r) == key), !isTicked);
        // The box has changed by itself on the click, perhaps to the state between the two.
        ((CheckBox)sender).IsChecked = !isTicked;
    }

    private void OnClearTicks(object sender, RoutedEventArgs e)
    {
        var key = KeyOf(RowOf(sender));
        _picks.Remove(key);
        Tick(_shown.Where(r => r.IsTicked && KeyOf(r) == key), false);
    }

    // The headers are worked out once, rather than again for each of what can be hundreds of rows.
    private void Tick(IEnumerable<ReviewRow> rows, bool isTicked)
    {
        _isTicking = true;
        foreach (var row in rows.ToList())
            row.IsTicked = isTicked;
        _isTicking = false;
        if (IsGrouped)
            ShowHeaders();
    }

    // Changes the list in place rather than refilling it, so the scroll position, the focus and the
    // info bars under rows survive an edit.
    private void Show(List<LedgerRow> wanted)
    {
        // Both sides of a transfer are one line, unless the other one has a line of its own.
        LedgerRow? OtherOf(LedgerRow row) => TransfersView.IsChecked == true && row is { Tx.Amount: < 0, OtherSide: { } other } && !_apart.Contains(row.Id) ? other : null;
        var ids = wanted.Select(r => r.Id).ToHashSet();
        for (var i = _shown.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(_shown[i].Id))
                _shown.RemoveAt(i);
        }
        var existing = _shown.ToDictionary(r => r.Id);
        for (var i = 0; i < wanted.Count; i++)
        {
            if (existing.TryGetValue(wanted[i].Id, out var row))
            {
                if (_shown[i] != row)
                    _shown.Move(_shown.IndexOf(row), i);
                if (row.Row != wanted[i] || row.Other != OtherOf(wanted[i]))
                    row.Update(wanted[i], OtherOf(wanted[i]));
            }
            else
            {
                var added = new ReviewRow(wanted[i], Layout, OtherOf(wanted[i]));
                added.TickChanged += (_, _) =>
                {
                    if (IsGrouped && !_isTicking)
                        ShowHeaders();
                };
                _shown.Insert(i, added);
            }
        }
    }

    // -------------------------------------------------------------------- filters

    private void StartOver()
    {
        _picks.Clear();
        _open.Clear();
        _apart.Clear();
        foreach (var row in _shown.Where(r => r.InfoText != ""))
            row.ClearInfo();
        BulkBar.Close();
        EmptyBar.Close();
        Refresh();
        // Not with ScrollIntoView: Windows can crash on that when rows were added since the list was laid out.
        MainWindow.Scrollers(List).FirstOrDefault()?.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        // Rows from any month stay the ones looked at until a month is picked: without them this would be another month.
        if (_request is { IsAnyMonth: false })
            _request = null;
        if (sender is RadioButton tab && (tab == TransfersView || tab == TransactionsView))
        {
            _showsHidden = false;
            ResumeReview();
        }
        else if (ReferenceEquals(sender, OnlyReview))
        {
            _isDoneHere = false;
        }
        StartOver();
    }

    // Off where there is nothing, and that isn't the user's choice either.
    private void StartReview() => (OnlyReview.IsChecked, _isDoneHere) = HasSomethingToReview ? (true, false) : (false, true);

    private void ResumeReview()
    {
        if (_isDoneHere && _request is null && HasSomethingToReview)
            (OnlyReview.IsChecked, _isDoneHere) = (true, false);
    }

    private void OnShowOther(object sender, RoutedEventArgs e)
    {
        var toTransfers = TransfersView.IsChecked != true;
        (TransfersView.IsChecked, TransactionsView.IsChecked, OnlyReview.IsChecked) = (toTransfers, !toTransfers, true);
        // Those it counted can be between any accounts.
        _showsHidden = toTransfers;
        StartOver();
    }

    // Back to what the user had chosen before something else opened Review.
    private void OnCloseRequest(object sender, RoutedEventArgs e)
    {
        if (_request is null)
        {
            _isEveryMonth = false;
            ResumeReview();
            StartOver();
            return;
        }
        (_request, _filter, _groupBy) = (null, RowFilter.Everything, GroupBy.None);
        _isEveryMonth = false;
        StartReview();
        StartOver();
        if (App.MainWindow.ReviewAsLeft is { } state)
        {
            RestoreViewState(state);
            App.MainWindow.ScrollReviewAsLeft(this);
        }
    }

    private void OnMonthChanged(object? sender, EventArgs e)
    {
        _request = null;
        _isEveryMonth = false;
        ResumeReview();
        StartOver();
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box says so a moment after the typing, when the page can have been left already.
        if (this.IsStillShown())
            Refresh();
    }

    // -------------------------------------------------------------------- changes

    private static ReviewRow RowOf(object sender) => (ReviewRow)((FrameworkElement)sender).Tag;

    private void OnCategoryClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender).Row.IsPayingBack)
        {
            Menu(RowOf(sender), (FrameworkElement)sender).ShowAt((FrameworkElement)sender);
            return;
        }
        var row = RowOf(sender);
        if (row.Row.IsSplit)
        {
            _ = SplitAsync(row);
            return;
        }
        var suggestion = row.Row.Suggestion ?? new HistorySuggester(Data.Tree, Data.Rows).Suggest(row.Row.Tx);
        // What the user did with the merchant before comes first. It is offered here and nowhere on the row.
        var before = row.Row.PastChoices.Where(c => !c.IsSplit && Data.Tree.Leaf(c.CategoryId) is not null).Select(c => (Id: c.CategoryId!, Confidence.Medium));
        var guessed = suggestion is null ? [] : suggestion.Alternatives.Select(a => (Id: a, Confidence.Low)).Prepend((Id: suggestion.CategoryId, suggestion.Confidence));
        // Money from the partner is paying back or a payment, and the partner's account isn't the user's own.
        var isPartner = Data.Sharing.IsLikelyPartner(row.Row.Tx);
        var options = new PickerOptions(before.Concat(guessed).Where(s => !isPartner || Data.Tree.Leaf(s.Id) is not { } leaf || Data.Tree.SectionOf(leaf.Id) != CategoryTree.Transfers).DistinctBy(s => s.Id).Take(3).ToList());
        CategoryPicker.Show((FrameworkElement)sender, row.Row.CategoryId, options, (id, added) => SetCategory(row, id, added));
    }

    private void SetCategory(ReviewRow row, string? categoryId, UndoStep? added = null)
    {
        if (categoryId is null)
            return;
        if (row.Other is { } arrived)
        {
            SetCategoryOfBoth(row, arrived, categoryId, added);
            return;
        }
        // Also when it's the category already shown: choosing it makes it the user's own.
        Done(row, Data.After(added, () => Data.SetCategory([row.Id], categoryId)));
    }

    // Two sides in one category that isn't a transfer would cancel out, and the payment would count nowhere. So such a category is about the side where
    // the money left, or for income about the one where it arrived.
    private void SetCategoryOfBoth(ReviewRow row, LedgerRow arrived, string categoryId, UndoStep? added)
    {
        if (IsTransferPick(categoryId))
        {
            Done(row, Data.After(added, () => Data.SetCategory([row.Id, arrived.Id], categoryId)));
            return;
        }
        var (filed, rest) = Data.Tree.SectionOf(categoryId) == CategoryTree.Income ? (arrived, row.Row) : (row.Row, arrived);
        CloseOthers(null);
        static string Name(LedgerRow side) => $"{Money.Signed(side.Tx.Amount, side.Tx.Currency)} in {side.Tx.Account}";
        var undo = Data.After(added, () => Data.SetCategory([filed.Id], categoryId));
        // It may have been a transfer only because of the side that is none any more. Then it is asked about, as it can be real income.
        var now = Data.Rows.FirstOrDefault(r => r.Id == rest.Id) ?? rest;
        var left = now.IsTransfer ? "stays under Transfers" : now.CategoryId is { } other ? $"is now {Data.Tree.Path(other)}" : $"has no category now and waits for yours under {TransactionsView.Content}";
        TellAbove($"{Name(filed)} is filed as {Data.Tree.Path(categoryId)}. {Name(rest)} {left}.", undo);
    }

    // With kinds, the word means the usual one for the row's event or category, whatever was picked before.
    private void OnSharedClick(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row.Row.Tag == Tags.Shared && Data.HasChosenKind(row.Id))
            SetKind(row, null);
        else
            SetTag(row, Tags.Shared);
    }

    private void OnKindClick(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        KindMenu(row.KindId, row.Row.Tx.Date, id => SetKind(row, id)).ShowAt((FrameworkElement)sender);
    }

    /// <summary>"Shared as": each kind, with its ratio on the day of the payment. Several payments can each have another.</summary>
    private static MenuFlyout KindMenu(string? now, DateOnly? date, Action<string> pick)
    {
        var menu = new MenuFlyout();
        foreach (var kind in Data.Sharing.Choices)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = kind.Id == Sharing.ForPartner || !Data.Sharing.HasKinds ? SharingText.Label(kind) : $"Shared as {kind.Name}", GroupName = "kind", IsChecked = kind.Id == now,
                KeyboardAcceleratorTextOverride = string.Join(" · ", new[] { kind.Id == Sharing.ForPartner ? $"{SharingText.Partner} pays all" : date is { } day ? $"You {kind.On(day).Mine}" : "", Data.Sharing.HasKinds && kind == Data.Sharing.Usual ? "usual" : "" }.Where(t => t != "")),
            };
            item.Click += (_, _) => pick(kind.Id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var settings = new MenuFlyoutItem { Text = "Kinds and ratios…" };
        settings.Click += (_, _) => App.MainWindow.Go("settings", new SharingRequest());
        menu.Items.Add(settings);
        return menu;
    }

    // A kind is about this payment. For a whole category or event it is chosen there.
    private void SetKind(ReviewRow row, string? kind)
    {
        var undo = Data.SetTag([row.Id], Tags.Shared, kind);
        // The row shows it.
        Forget(row, SharedAs(Data.Rows.FirstOrDefault(r => r.Id == row.Id)?.Parts[0].KindId) + ".", undo);
    }

    private static string SharedAs(string? kindId) => Data.Sharing.Find(kindId) is not { } kind ? Tags.Shared : kind.Id == Sharing.ForPartner || !Data.Sharing.HasKinds ? $"Tagged {SharingText.Label(kind)}" : $"Shared as {kind.Name}";

    private void SetGroupKind(ReviewRow first, string kind)
    {
        var rows = GroupRows(first).Rows;
        var ids = rows.Select(r => r.Id).ToHashSet();
        if (ids.Count == 0)
            return;
        _picks.Remove(KeyOf(first));
        Tick(_shown.Where(r => ids.Contains(r.Id)), false);
        TellAbove($"{Ui.Rows(ids.Count)}: {SharedAs(kind)}.", Data.SetTag(ids, Tags.Shared, kind));
    }

    private void OnPrivateClick(object sender, RoutedEventArgs e) => SetTag(RowOf(sender), Tags.Private);

    private void SetTag(ReviewRow row, string tag)
    {
        if (row.Row.Tag == tag)
            return;
        Done(row, Data.SetTag([row.Id], tag), isTagOnly: true);
    }

    private void OnGroupCategory(object sender, RoutedEventArgs e)
    {
        // Taken now: the AI can file the row, which puts it in another group, while a category is being picked.
        var key = KeyOf(RowOf(sender));
        CategoryPicker.Show((FrameworkElement)sender, PickOf(key).CategoryId, new PickerOptions(), (id, added) =>
        {
            // A category made here stays, whatever becomes of the group.
            if (added is not null)
                Data.Confirm(added);
            if (id is not null)
                Pick(key, p => !CategoryTree.HasTags(Data.Tree.SectionOf(id)) ? new GroupPick(id) : p with { CategoryId = id, Kind = Data.Tree.SectionOf(id) == CategoryTree.Spending ? p.Kind : null });
        });
    }

    private void OnGroupShared(object sender, RoutedEventArgs e)
    {
        var key = KeyOf(RowOf(sender));
        var pick = PickOf(key);
        // The click has turned the button already, and the menu can be closed without a choice.
        ((ToggleButton)sender).IsChecked = pick.Tag == Tags.Shared;
        // Only spending has kinds.
        if (Data.Sharing.HasRatio && (pick.CategoryId is not { } id || Data.Tree.SectionOf(id) == CategoryTree.Spending))
            KindMenu(pick.Kind, null, kind => Pick(key, p => p with { Tag = Tags.Shared, Kind = kind })).ShowAt((FrameworkElement)sender);
        else
            PickTag(key, Tags.Shared);
    }

    private void OnGroupPrivate(object sender, RoutedEventArgs e) => PickTag(KeyOf(RowOf(sender)), Tags.Private);

    // Once more takes it back.
    private void PickTag(string key, string tag) => Pick(key, p => p with { Tag = p.Tag == tag ? null : tag, Kind = null });

    private string KeyOf(ReviewRow row) => RowGroups.KeyOf(row.Row, By, Data.Sharing);

    private static bool IsTransferPick(string? categoryId) => categoryId is not null && Data.Tree.SectionOf(categoryId) == CategoryTree.Transfers;

    // The category or the kind can have been deleted since it was chosen, such as by an undo.
    private GroupPick PickOf(string key)
    {
        var pick = _picks.GetValueOrDefault(key) ?? new GroupPick();
        return pick with { CategoryId = Data.Tree.Leaf(pick.CategoryId)?.Id, Kind = Data.Sharing.Find(pick.Kind)?.Id };
    }

    private void Pick(string key, Func<GroupPick, GroupPick> change)
    {
        _picks[key] = change(PickOf(key));
        if (IsGrouped)
            ShowHeaders();
    }

    private void OnGroupApply(object sender, RoutedEventArgs e) => _ = ApplyAsync(RowOf(sender));

    private async Task ApplyAsync(ReviewRow first)
    {
        var pick = PickOf(KeyOf(first));
        if (pick.IsNothing)
            return;
        if (pick is { CategoryId: null, Kind: { } kind })
            SetGroupKind(first, kind);
        else
            await FileGroupAsync(first, pick.CategoryId, pick.Tag, pick.Kind, isAsked: false);
    }

    private void OnGroupTransfer(object sender, RoutedEventArgs e) => _ = FileGroupAsync(RowOf(sender), CategoryTree.OwnAccounts, null);

    private static bool CanFile(LedgerRow row) => !row.IsSplit && !row.IsPayingBack;

    // The ticked rows of a group, or all of it when none is ticked. A split row keeps its lines.
    // A group of many merchants is as ticked rows are: about just these. Rules for all its merchants at once are more than anybody would expect.
    private (List<LedgerRow> Rows, bool IsTicked) GroupRows(ReviewRow first)
    {
        var key = KeyOf(first);
        var ticked = _shown.Where(r => r.IsTicked && KeyOf(r) == key).Select(r => r.Row).ToList();
        // Ticks first: with only a split row ticked nothing is changed, rather than everything else.
        // The group can be gone by now: the AI goes on while a category is being picked.
        return ((ticked.Count > 0 ? ticked : Untouched(_groups.GetValueOrDefault(key) ?? [])).Where(CanFile).ToList(), ticked.Count > 0);
    }

    // Payments and refunds are in one group, and each gets a rule of its own.
    private static IEnumerable<LedgerRow> OthersOf(List<LedgerRow> rows, IReadOnlySet<string> ids, string categoryId) =>
        rows.GroupBy(r => r.Tx.Amount < 0).SelectMany(g => Teaching.Others(Data.Rows, g.First().Tx, categoryId, ids, Data.Tree)).Distinct();

    private async Task FileGroupAsync(ReviewRow first, string? categoryId, string? tag, string? kind = null, bool isAsked = true)
    {
        var (rows, isTicked) = GroupRows(first);
        if (rows.Count == 0)
            return;
        var ids = rows.Select(r => r.Id).ToHashSet();
        // All of a merchant that goes one way makes a rule; ticked rows get a choice each. The search and the
        // month can keep some of it out of sight, and a rule would change those unseen.
        var isOnlyThese = isTicked || By != GroupBy.Merchant;
        var others = isOnlyThese || categoryId is null ? 0 : OthersOf(rows, ids, categoryId).Count();
        var isTaught = !isOnlyThese && Data.WouldTeach(rows, categoryId);
        var tagged = tag is null ? "" : Data.Sharing.Find(kind)?.Name ?? tag;
        var andTag = categoryId is null || tag is null ? "" : $", {tagged}";
        if (isAsked && rows.Count > 1)
        {
            var isTransfer = categoryId == CategoryTree.OwnAccounts;
            var place = categoryId is null ? "" : Data.Tree.ShortPath(categoryId) + andTag;
            var them = $"The {RowsOf(rows.Count, KeyOf(first), first.Row, isTicked ? "ticked " : "")}{(isTicked || IsAnyMonth ? "" : $" in {Months.ShownLabel}")}";
            var what = isTransfer ? $"{them} are filed under {Data.Tree.Path(categoryId!)} and left out of spending."
                : categoryId is null ? $"{them} become {tag}." : $"{them} go to {place}.";
            var rest = isTaught ? " Future ones are filed the same way." : "";
            var isGoing = await Question.BulkChange.AskAsync(
                isTransfer ? $"Confirm {rows.Count:N0} rows as transfers?" : categoryId is null ? $"Mark {rows.Count:N0} rows as {tag}?" : $"File {rows.Count:N0} rows as {place}?",
                what + rest,
                isTransfer ? $"Confirm {rows.Count:N0} transfers" : categoryId is null ? $"Mark {rows.Count:N0} as {tag}" : $"File {rows.Count:N0} rows");
            if (!isGoing)
                return;
            // As they are now: something can have changed while the question was open.
            rows = Data.Rows.Where(r => ids.Contains(r.Id) && !r.IsSplit).ToList();
        }
        _picks.Remove(KeyOf(first));
        Tick(_shown.Where(r => ids.Contains(r.Id)), false);
        var (undo, ruleId) = Data.FileAlike(rows, categoryId, tag, isTaught);
        if (kind is not null)
            undo = Data.After(undo, () => Data.SetTag(rows.Select(r => r.Id), Tags.Shared, kind));
        TellAbove($"{Ui.Rows(rows.Count)} {(categoryId is null ? $"tagged {tag}" : $"filed as {Data.Tree.Path(categoryId)}{andTag}")}.{(ruleId is not null ? " Later ones will be too." : others > 0 ? $" {Ui.Rows(others)} of it {(others == 1 ? "isn't" : "aren't")} in this list." : "")}", undo);
    }

    private async void OnGroupNotTransfer(object sender, RoutedEventArgs e)
    {
        var first = RowOf(sender);
        var rows = GroupRows(first).Rows;
        if (rows.Count == 0 || (rows.Count > 1 && !await Question.BulkChange.AskAsync($"Treat {rows.Count:N0} rows as payments?",
                $"The {rows.Count:N0} {NameOf(first.Row)} rows are no longer offered as transfers. They stay in Needs review until you choose a category.", "Not transfers")))
            return;
        TellAbove($"{Ui.Rows(rows.Count)} of {NameOf(first.Row)} {(rows.Count == 1 ? "isn't a transfer" : "aren't transfers")}. Choose a category for {(rows.Count == 1 ? "it" : "them")}.", Data.SetNotTransfer(rows.Select(r => r.Id)));
    }

    // -------------------------------------------------------------------- leaving out

    // Only what is ticked, split rows too. All of a merchant is seldom a mistake of the bank's.
    private async void OnGroupLeaveOut(object sender, RoutedEventArgs e)
    {
        var first = RowOf(sender);
        var key = KeyOf(first);
        var ids = _shown.Where(r => r.IsTicked && KeyOf(r) == key).Select(r => r.Id).ToHashSet();
        if (ids.Count > 1 && !await Question.BulkChange.AskAsync($"Leave out {ids.Count:N0} rows?",
                $"The {RowsOf(ids.Count, key, first.Row, "ticked ")} disappear from Transactions and count in no total and no export. You can bring them back at any time.", $"Leave out {ids.Count:N0} rows"))
            return;
        // As they are now: something can have changed while the question was open.
        LeaveOut(Data.Rows.Where(r => ids.Contains(r.Id)).ToList());
    }

    private void LeaveOut(List<LedgerRow> rows)
    {
        if (rows.Count == 0)
            return;
        var undo = Data.SetLeftOut(rows.Select(r => r.Id), true);
        TellAbove(rows is [var row] ? $"Left out '{row.Tx.Description}' of {Ui.ShortDate(row.Tx.Date)}. It counts in no total and no export."
            : $"Left out {Ui.Rows(rows.Count)}{(rows.Select(r => Merchant.GroupKey(r.Tx)).Distinct().Count() == 1 ? $" of {NameOf(rows[0])}" : "")}. They count in no total and no export.", undo, ("Show left out", ShowLeftOut));
    }

    private void OnLeftOut(object sender, RoutedEventArgs e) => ShowLeftOut();

    private static void ShowLeftOut() => _ = LeftOutDialog.ShowAsync();

    private void OnShowGroup(object sender, RoutedEventArgs e)
    {
        _open.Add(KeyOf(RowOf(sender)));
        Refresh();
    }

    private void TellAbove(string text, UndoStep undo, (string, Action)? next = null, (string, Action)? also = null, (string, Action)? more = null) =>
        (RowsInView().Count == 0 ? EmptyBar : BulkBar).Say(text, undo, next, also: also, more: more);

    /// <summary>What was done to a row: under it, or above the list when the row isn't in it.</summary>
    private void Tell(ReviewRow row, string text, UndoStep undo)
    {
        if (_shown.Contains(row))
        {
            CloseOthers(row);
            row.Say(text, undo);
            return;
        }
        TellAbove(row.Named(text), undo);
    }

    /// <summary>For a change that the row itself shows. It can be undone at the top of the window.</summary>
    private void Forget(ReviewRow row, string done, UndoStep undo)
    {
        CloseOthers(null);
        Data.Describe(undo, row.Named(done));
    }

    // One message at a time: it is about the change made last.
    private void CloseOthers(ReviewRow? row)
    {
        foreach (var other in _shown.Where(r => r != row && r.HasInfo == Visibility.Visible))
            other.ClearInfo();
    }

    // -------------------------------------------------------------------- events

    private void OnOpenEvent(object sender, RoutedEventArgs e) => OpenEvent(RowOf(sender).Row.EventIds[0]);

    private static void OpenEvent(string id) => App.MainWindow.Go("event", new EventRequest(id));

    private void OnGroupEvent(object sender, RoutedEventArgs e)
    {
        var first = RowOf(sender);
        PickEvent((FrameworkElement)sender, EventRows(first), null);
    }

    // As for the other buttons, but with split rows: all their lines go along.
    private List<LedgerRow> EventRows(ReviewRow first)
    {
        var key = KeyOf(first);
        var ticked = _shown.Where(r => r.IsTicked && KeyOf(r) == key).Select(r => r.Row).ToList();
        return ticked.Count > 0 ? ticked : Untouched(_groups.GetValueOrDefault(key) ?? []);
    }

    /// <param name="row">The row itself when it is about just that one.</param>
    private void PickEvent(FrameworkElement anchor, List<LedgerRow> rows, ReviewRow? row)
    {
        var usable = rows.Where(r => r.CanBeInEvent).ToList();
        EventPicker.Show(anchor, usable, new EventChoices(
            id => _ = AddToEventAsync(rows, id, null, row),
            name =>
            {
                if (name is null)
                    App.MainWindow.Go("event.edit", new EventEditRequest(RowIds: usable.Select(r => r.Id).ToList()));
                else
                    _ = AddToEventAsync(rows, null, name, row);
            },
            id => TakeOut(usable, id, row)));
    }

    /// <param name="eventId">Null for a new one with the name.</param>
    private async Task AddToEventAsync(List<LedgerRow> rows, string? eventId, string? newName, ReviewRow? row)
    {
        // As they are now: the list of events can have been open for a while, and a sync can have changed any of it.
        var chosen = rows.Select(r => r.Id).ToHashSet();
        rows = Data.Rows.Where(r => chosen.Contains(r.Id)).ToList();
        if (eventId is not null && (eventId = Data.Events.Resolve(eventId)) is null)
            return;
        var usable = rows.Where(r => r.CanBeInEvent && !(r.EventIds is [var now] && now == eventId && r.Parts.All(p => p.EventId == now || p.SectionId == CategoryTree.Transfers))).ToList();
        if (usable.Count == 0)
            return;
        var name = Data.Events.Find(eventId)?.Name ?? newName!;
        if (EventDialogs.InOther(usable, eventId).Count > 0)
        {
            if (!await EventDialogs.MayMoveAsync(usable, eventId, name))
                return;
        }
        else if (usable.Count > 1 && !await EventDialogs.MayAddAsync(usable, rows.Count(r => !r.CanBeInEvent), eventId, name))
        {
            return;
        }
        var ids = usable.Select(r => r.Id).ToHashSet();
        // It can have been deleted, or the name taken, while the question was open.
        if (eventId is not null ? (eventId = Data.Events.Resolve(eventId)) is null : Data.Events.NameProblem(name) is not null)
            return;
        name = Data.Events.Find(eventId)?.Name ?? name;
        var (made, id) = eventId is null ? Data.AddEvent(name) : (null, eventId);
        var undo = Data.After(made, () => Data.SetEvent(ids, id));
        Tick(_shown.Where(r => ids.Contains(r.Id)), false);
        var summary = EventSummary.For(Data, id)!;
        var holds = $"It now has {EventText.Payments(summary.Payments.Count)}, {EventText.Total(summary)}.";
        var merchants = usable.Select(NameOf).Distinct().ToList();
        if (row is not null && _shown.Contains(row))
            Tell(row, $"Added to {name}. {holds}", undo);
        else
            TellAbove($"Added {(usable.Count == 1 ? usable[0].Tx.Description : merchants is [var one] ? $"{usable.Count:N0} {one} payments" : EventText.Payments(usable.Count))} to {name}. {holds}", undo, ("Open event", () => OpenEvent(id)));
    }

    private void TakeOut(List<LedgerRow> rows, string eventId, ReviewRow? row)
    {
        // The menu can have been open while a sync deleted the event or merged it.
        if (Data.Events.Find(eventId) is not { Name: var name } now)
            return;
        eventId = now.Id;
        var ids = rows.Select(r => r.Id).ToHashSet();
        var undo = Data.TakeOut(ids, eventId);
        Tick(_shown.Where(r => ids.Contains(r.Id)), false);
        var isLast = EventSummary.For(Data, eventId) is { Payments.Count: 0 };
        if (row is not null && _shown.Contains(row) && !isLast)
            Tell(row, $"Taken out of {name}. It still counts in its category and month.", undo);
        else
            TellAbove($"Took {(rows.Count == 1 ? rows[0].Tx.Description : EventText.Payments(rows.Count))} out of {name}. {(rows.Count == 1 ? "It still counts in its category and month." : "They still count in their categories and months.")}"
                + (isLast ? $" {name} has no payments now." : ""), undo, isLast ? ("Delete event", () => _ = DeleteEmptyAsync(eventId, name)) : null);
    }

    private async Task DeleteEmptyAsync(string eventId, string name)
    {
        if (await EventDialogs.DeleteEmptyAsync(eventId, name) is { } done)
            TellAbove(done.Text, done.Undo);
    }

    // The row shows it, and the merchant's later payments go the same way without a word.
    private void Done(ReviewRow row, UndoStep change, bool isTagOnly = false)
    {
        var filed = Data.Rows.FirstOrDefault(r => r.Id == row.Id) ?? row.Row;
        var place = filed.CategoryId is { } id ? Data.Tree.Path(id) : Categorizer.UncategorizedCategory;
        // It is in the other view now, as a transfer is, or no longer what was searched for. So this goes above the list.
        if (!_shown.Contains(row))
        {
            CloseOthers(null);
            TellAbove(row.Named($"'{row.Description}' is filed as {place}."), change);
        }
        else
            Forget(row, isTagOnly || filed.CategoryId is null ? $"Tagged {filed.Tag}." : $"Filed as {place}{TagText(filed)}.", change);
    }

    private static string TagText(LedgerRow row) => row.Tag is null || !Data.SharesCosts || !CategoryTree.HasTags(row.SectionId) ? "" : $", {row.Tag}";

    private void OnInfoClosed(InfoBar sender, object args)
    {
        // The bar stays open in the template; what shows it is the row having something to say.
        RowOf(sender).ClearInfo();
        sender.IsOpen = true;
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender).LastChange is { } change)
            App.MainWindow.TakeBack(change);
    }

    // By the button under the row or the one at the top of the window. Or it is too long ago now.
    private void OnUndone(UndoStep step)
    {
        foreach (var row in _shown.Where(r => r.LastChange == step))
            row.ClearInfo();
    }

    private void OnConfirmTransfer(object sender, RoutedEventArgs e) => ConfirmTransfer(RowOf(sender));

    private void ConfirmTransfer(ReviewRow row)
    {
        var undo = Data.SetCategory([row.Id], CategoryTree.OwnAccounts);
        // It moves to the Transfers view, so the note goes on the bar above the list.
        TellAbove($"'{row.Description}' is filed as a transfer.", undo);
    }

    private void OnNotTransfer(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        Tell(row, "Not a transfer. Choose a category for it.", Data.SetNotTransfer(row.Id));
    }

    private void OnSourceClick(object sender, RoutedEventArgs e) =>
        new Flyout { Content = new TextBlock { Text = RowOf(sender).Reason, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } }.ShowAt((FrameworkElement)sender);

    // ------------------------------------------------------------------- row menu

    private void OnMoreClick(object sender, RoutedEventArgs e) => Menu(RowOf(sender), (FrameworkElement)sender).ShowAt((FrameworkElement)sender);

    private void OnRowContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var options = new FlyoutShowOptions();
        var row = RowOf(sender);
        var text = row.Description;
        if (args.TryGetPosition(sender, out var at))
        {
            options.Position = at;
            var cells = ((Grid)((Border)sender).Child).Children.OfType<Grid>().First();
            args.TryGetPosition(cells, out var inCells);
            text = TextAt(row, cells, inCells, args.OriginalSource);
        }
        Menu(row, (FrameworkElement)sender, text).ShowAt(sender, options);
        args.Handled = true;
    }

    // The first of the two clicks has already pressed a button, such as the one with the category, which then has its own to show.
    private void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null && !ReferenceEquals(at, sender); at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase)
                return;
        }
        e.Handled = true;
        _ = DetailsAsync(RowOf(sender));
    }

    private async Task DetailsAsync(ReviewRow row, bool showsLine = false)
    {
        if (await DetailsDialog.ShowAsync(row, showsLine) is { } done)
            Tell(row, done.Text, done.Undo);
    }

    /// <summary>What is written where the user clicked, also the part there was no room for.</summary>
    private static string TextAt(ReviewRow row, Grid cells, Windows.Foundation.Point at, object clicked)
    {
        // What is under the row's own line, such as a past choice, is in no column.
        if (at.Y > cells.ActualHeight)
            return row.Description;
        var (column, right) = (0, cells.ColumnDefinitions[0].ActualWidth);
        while (at.X > right + cells.ColumnSpacing / 2 && column < cells.ColumnDefinitions.Count - 1)
            right += cells.ColumnSpacing + cells.ColumnDefinitions[++column].ActualWidth;
        // Several lines are in one column there, such as the event and the note.
        var key = Columns.GetKey(cells.ColumnDefinitions[column]);
        return key == ListColumns.Description && clicked is TextBlock { Text: { Length: > 0 } text } ? text : row.TextOf(key);
    }

    /// <param name="copy">The text that can be copied, when the menu is about a place in the row.</param>
    private async Task AskInvestingAsync(string number)
    {
        if (await InvestingAccountsDialog.AskAsync(number) is { } done)
            TellAbove(done.Text, done.Undo);
    }

    private MenuFlyout Menu(ReviewRow row, FrameworkElement anchor, string copy = "")
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action run, bool isEnabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = glyph == "" ? null : new FontIcon { Glyph = glyph }, IsEnabled = isEnabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        if (copy != "")
        {
            var line = copy.ReplaceLineEndings(" ");
            Add($"Copy '{(line.Length > 40 ? line[..39].TrimEnd() + "…" : line)}'", "\uE8C8", () => Ui.Copy(copy));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        Add("Details…", DetailsDialog.Glyph, () => _ = DetailsAsync(row));
        menu.Items.Add(new MenuFlyoutSeparator());
        // What is about one side only is done there: the bank's line, a split, leaving it out, or a category when the two don't belong together.
        if (row.IsPair || (TransfersView.IsChecked == true && row.Row.OtherSide is not null))
        {
            Add(row.IsPair ? "Show both sides" : "Show as one line", "\uE71B", () => ShowApart(row, row.IsPair));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (row.Row.IsPayingBack)
        {
            Add("Not paying back", OwesText.Glyph, () => TellPayBack(OwesText.NotPayBack([row.Row])));
            Add("Note and files…", NoteDialogs.Glyph, () => _ = NoteAsync(row));
            AddOrigin();
            // One typed in can be deleted instead.
            if (!row.Row.Tx.IsByHand)
                Add("Leave out", LeftOutDialog.Glyph, () => LeaveOut([row.Row]));
            return menu;
        }
        if (!row.IsPair && OwesText.CanPayBack(row.Row))
        {
            Add(OwesText.Direction(row.Row.Tx.Amount), OwesText.Glyph, () => TellPaidBack([row.Row]));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (!row.Row.CanBeInEvent)
        {
            Add(EventText.NoTransfers, EventText.Glyph, () => { }, isEnabled: false);
        }
        else
        {
            foreach (var id in row.Row.EventIds)
                Add($"Take out of {Data.Events.Find(id)!.Name}", EventText.Glyph, () => TakeOut([row.Row], id, row));
            var closest = row.Row.EventIds.Count > 0 ? null : EventSummary.Closest(EventSummary.All(Data), [row.Row]);
            if (closest is not null)
                Add($"Add to {closest.Event.Name}", EventText.Glyph, () => _ = AddToEventAsync([row.Row], closest.Event.Id, null, row));
            Add(row.Row.EventIds.Count > 0 ? "Change event…" : closest is not null ? "Add to another event…" : "Add to event…", closest is null && row.Row.EventIds.Count == 0 ? EventText.Glyph : "", () => PickEvent(anchor, [row.Row], row));
        }
        if (Data.Repeats.Of(row.Row) is { } regular && !Data.Repeats.TurnedDown.Contains(regular))
            Add("Open in Regular payments", RegularText.Glyph, () => App.MainWindow.Go("regular.one", new RegularRequest(row.Id)));
        else if (Data.Repeats.CanBeMarked(row.Row))
            Add("Mark as regular payment…", RegularText.Glyph, async () =>
            {
                if (await RegularDialogs.MarkAsync(row.Row) is { } done)
                    Tell(row, done.Text, done.Undo);
            });
        if (AccountSeen.NumberFor(row.Row, Data.Rows) is { } number)
            Add("Account for investing…", InvestingAccountsDialog.Glyph, () => _ = AskInvestingAsync(number));
        Add("Note and files…", NoteDialogs.Glyph, () => _ = NoteAsync(row));
        menu.Items.Add(new MenuFlyoutSeparator());
        if (!row.IsPair)
            Add(row.Row.IsSplit ? "Change split…" : "Split transaction…", "", () => _ = SplitAsync(row));
        if (row.Row is { NeedsReview: true, LikelyTransfer: null })
            AddPastSplits();
        if (row.IsLikely)
            Add("Confirm only this one as a transfer", "\uE8AB", () => ConfirmTransfer(row));
        Add("Mark as reviewed", "", () => Tell(row, "Marked as reviewed.", Data.MarkReviewed(row.Both.Select(r => r.Id))), row.Both.Any(r => r.NeedsReview));
        if (!row.IsPair)
            AddOrigin();
        // One typed in can be deleted instead.
        if (!row.IsPair && !row.Row.Tx.IsByHand)
            Add("Leave out", LeftOutDialog.Glyph, () => LeaveOut([row.Row]));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Make a rule from this", "", () => App.MainWindow.Go("rules", new RulesRequest(FromRow: row.Row)));
        return menu;

        // Every way the user split this merchant's payment before, other than how it is split now.
        void AddPastSplits()
        {
            var splits = row.Row.PastChoices.Where(c => c.IsSplit)
                // While tags are hidden, nothing here can say that it would change the one the user gave this row.
                .Select(c => Data.SharesCosts || !row.Row.IsUserTag ? c : c with { Tag = row.Row.Tag, Split = c.Split.Select(l => l with { Tag = row.Row.Tag }).ToList() });
            foreach (var split in splits.DistinctBy(c => Lines(c.Split, " + ", isFull: false)).Where(c => Lines(c.Split, " + ", isFull: false) != Lines(row.Row.Split, " + ", isFull: false)))
            {
                Add($"Split as before: {Lines(split.Split, " + ", isFull: false)}", "", () => Tell(row, "Split as before.", Data.Choose([row.Row], split)));
                var details = Lines(split.Split, Environment.NewLine, isFull: true);
                ToolTipService.SetToolTip(menu.Items[^1], details);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(menu.Items[^1], details);
            }

            string Lines(IEnumerable<SplitLine> lines, string between, bool isFull) => string.Join(between, lines.Select(l =>
                $"{Money.Format(row.Row.Tx.Amount < 0 ? -l.Amount : l.Amount, row.Row.Tx.Currency)} "
                + (Data.Tree.Leaf(l.CategoryId) is not { } leaf ? Categorizer.UncategorizedCategory : isFull ? Data.Tree.Path(leaf.Id) : Data.Tree.ShortPath(leaf.Id))
                + (l.Tag is null || !Data.SharesCosts ? "" : $", {(l.Tag == Tags.Shared && Data.Sharing.Find(l.Kind) is { } kind ? SharingText.Label(kind) : null) ?? l.Tag}")));
        }

        // What the bank says stays as it is. What the user typed in is theirs to change.
        void AddOrigin()
        {
            if (!row.Row.Tx.IsByHand)
            {
                Add("Show the bank's own line", "", () => _ = RowDialogs.ShowCsvLineAsync(row.Row));
                return;
            }
            Add("Change transaction…", "\uE70F", () => _ = AskByHandAsync(row.Row));
            Add("Delete transaction", "\uE74D", () => DeleteByHand(row.Row));
        }
    }

    // -------------------------------------------------------------------- typed in

    private void OnAddByHand(object sender, RoutedEventArgs e) => _ = AskByHandAsync(null);

    private async Task AskByHandAsync(LedgerRow? row)
    {
        if (await ByHandDialogs.AskAsync(row) is { } answer)
            TellByHand(answer.Done, answer.Typed);
    }

    private void TellByHand(EventDone done, TransactionByHand typed)
    {
        // It stays in view, also when it has a category and nothing is left to decide about it.
        Data.KeepInReview([typed.Id]);
        // The bar above the list isn't there in a month without rows, so that makes way for the one that has this.
        if (RowsInView().Count == 0)
        {
            _request = null;
            AppServices.Month = YearMonth.Of(typed.Date);
        }
        Refresh();
        if (_shown.FirstOrDefault(r => r.Id == typed.Id) is { } shown)
        {
            shown.Say(done.Text, done.Undo);
            // The row is new. Windows can crash when it scrolls to one before the list has made room for it (see StartOver).
            List.UpdateLayout();
            List.ScrollIntoView(shown);
            List.UpdateLayout();
        }
        else
        {
            TellAbove(done.Text, done.Undo, ("Show it", () => App.MainWindow.Go("review", new ReviewRequest([typed.Id], typed.What, IsAnyMonth: true))));
        }
    }

    private void DeleteByHand(LedgerRow row)
    {
        var done = ByHandDialogs.Delete(row);
        TellAbove(done.Text, done.Undo);
    }

    private void OnNote(object sender, RoutedEventArgs e) => _ = NoteAsync(RowOf(sender));

    private async Task NoteAsync(ReviewRow row, IReadOnlyList<string>? added = null)
    {
        if (await NoteDialogs.EditAsync(row.WithNote, added) is { } done)
            Tell(row, done.Text, done.Undo);
    }

    private async Task SplitAsync(ReviewRow row)
    {
        if (await RowDialogs.SplitAsync(row.Row) is not { } done)
            return;
        // The user has just confirmed it, and the row says so.
        if (_shown.Contains(row))
            Forget(row, done.Text, done.Undo);
        else
            TellAbove(row.Named(done.Text), done.Undo);
    }

    // -------------------------------------------------------------------- the foot

    private static List<LedgerRow> Approvable(IEnumerable<LedgerRow> rows) =>
        rows.Where(r => r is { Source: RowSource.Suggested, IsReviewed: false } && (r.Confidence == Confidence.High || r.IsFromPastChoices)).ToList();

    private void OnApprove(object sender, RoutedEventArgs e)
    {
        var rows = Approvable(InScope(RowsInView()));
        var count = Count(rows, TransfersView.IsChecked == true);
        TellAbove(count == 1 ? "1 suggested category approved." : $"{count:N0} suggested categories approved.", Data.MarkReviewed(rows.Select(r => r.Id)));
    }

    // What was settled since the user last pressed See summary, which stays in the list until then. A guess the app is sure of is still one to confirm.
    private static List<LedgerRow> Finished(IEnumerable<LedgerRow> rows) => rows.Where(r => !OwesText.IsOpen(r) && !r.IsGuessToAccept && Data.InReview.Contains(r.Id)).ToList();

    // What See summary confirms: only what the list shows, so nothing under Transfers. Not while the page asks whether it is the partner paying back.
    private List<LedgerRow> Guesses(IEnumerable<LedgerRow> rows) =>
        TransfersView.IsChecked == true ? [] : rows.Where(r => r.IsGuessToAccept && (OnlyReview.IsChecked != true || r.NeedsReview || Data.InReview.Contains(r.Id)) && !OwesText.IsAsked(r)).ToList();

    // What See summary and Approve are about: only rows of the list that is open, so none under the other tab, which nobody sees meanwhile.
    private List<LedgerRow> InScope(List<LedgerRow> rows)
    {
        var only = _request?.RowIds.ToHashSet();
        var words = RowSearch.Words(SearchBox.Text);
        return InTab(rows).Where(r => (only is null || Either(r, s => only.Contains(s.Id))) && Filter.Has(r, Data.Tree) && HasWords(r, words)).ToList();
    }

    // The user has looked the list over, so what is suggested in it is right. Nothing says so on Summary: it can be undone at the top of the window.
    private void OnSeeSummary(object sender, RoutedEventArgs e)
    {
        var inScope = InScope(RowsInView());
        var rows = Finished(inScope).Concat(Guesses(inScope)).ToList();
        if (rows.Count > 0)
        {
            Data.Describe(Data.AcceptReview(rows.Select(r => r.Id)), $"{Ui.Rows(Count(rows, TransfersView.IsChecked == true))} reviewed.");
            CloseOthers(null);
            BulkBar.Close();
        }
        App.MainWindow.Go("summary");
    }

    private void OnImport(object sender, RoutedEventArgs e) => App.MainWindow.Go("import");

    private void OnRules(object sender, RoutedEventArgs e) => App.MainWindow.Go("rules", new RulesRequest());

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        switch (step.Split(' ')[0])
        {
            case "all":
                TransactionsView.IsChecked = true;
                OnlyReview.IsChecked = false;
                StartOver();
                break;
            case "investing":
                _ = AskInvestingAsync(Data.Rows.Where(r => r.IsTransfer).Select(r => r.Tx.CounterpartyIban).First(n => n.EndsWith(step[10..], StringComparison.Ordinal)));
                break;
            case "onlycategory": SetFilter(_filter with { CategoryId = CategoryTree.SeedId([.. step[13..].Split('/')]) }); break;
            case "onlytag": SetFilter(_filter with { Tag = step.Length > 8 ? step[8..] : null }); break;
            case "filter": FilterButton.Flyout.ShowAt(FilterButton); break;
            case "between":
                // "between 1,3 0": what is hidden on each side, by number from 0, or - for nothing.
                var picked = step.Split(' ').Skip(1).Select(p => p == "-" ? [] : p.Split(',').Select(int.Parse).ToList()).ToList();
                Hide(new([.. picked[0].Select(i => KnownSides().From[i])], [.. picked[1].Select(i => KnownSides().To[i])]));
                break;
            case "ticks":
                FromButton.Flyout.Closing += (_, e) => e.Cancel = true;
                FromButton.Flyout.ShowAt(FromButton);
                break;
            case "transfers":
                TransfersView.IsChecked = true;
                OnlyReview.IsChecked = false;
                StartOver();
                break;
            case "file":
                SetCategory(_shown.First(r => r.Row.CategoryId is null), CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
                break;
            case "mark":
                _ = RegularDialogs.MarkAsync(_shown.First(r => r.Description.StartsWith(step[5..], StringComparison.Ordinal)).Row);
                break;
            case "menu":
                Menu(_shown.First(r => r.Description.StartsWith(step[5..], StringComparison.Ordinal)), SearchBox).ShowAt(SearchBox);
                break;
            case "columns":
                // "columns amount,-tag,account" as it is stored, or the window without anything.
                if (step.Contains(' '))
                {
                    Columns.Choose(ListColumns.Read(step.Split(' ')[1]));
                    ShowColumns();
                }
                else
                    OnColumns(this, new RoutedEventArgs());
                break;
            case "drag":
                // "drag account -60": how far to the right, or as a double-click without a number.
                var drag = step.Split(' ');
                Layout.StartDrag();
                var beside = drag[1] == "account" ? (ListColumns.Category, ListColumns.Account) : (ListColumns.Description, ListColumns.Category);
                if (drag.Length < 3)
                    Layout.ResetWidths(beside);
                else
                    Layout.Drag(beside, int.Parse(drag[2]));
                Layout.SaveWidths();
                break;
            case "menuat":
                // "menuat 0.3": right-clicked that far along the first row.
                var line = (Border)((StackPanel)((ListViewItem)List.ContainerFromIndex(0)).ContentTemplateRoot).Children[1];
                var cells = ((Grid)line.Child).Children.OfType<Grid>().First();
                Menu(_shown[0], line, TextAt(_shown[0], cells, new(cells.ActualWidth * double.Parse(step[7..], System.Globalization.CultureInfo.InvariantCulture), 5), cells)).ShowAt(line, new FlyoutShowOptions { Position = new(200, 20) });
                break;
            case "only":
                OnlyReview.IsChecked = true;
                StartOver();
                break;
            case "pickgroup":
                // "pickgroup QUIBBLE": what waits for Apply above that merchant's rows.
                Pick(KeyOf(_shown.First(r => r.Description.StartsWith(step[10..], StringComparison.Ordinal))), _ => new GroupPick(CategoryTree.SeedId("Spending", "Groceries", "Supermarket"), Tags.Shared, Data.Sharing.HasKinds ? Data.Sharing.Kinds[^1].Id : null));
                break;
            case var filing when filing.StartsWith("filepair", StringComparison.Ordinal):
                SetCategory(_shown.First(r => r.IsPair && (step.Length < 9 || r.Description.StartsWith(step[9..], StringComparison.Ordinal))), CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
                break;
            case "apart":
                var pair = _shown.First(r => r.Row.OtherSide is not null);
                ShowApart(pair, pair.IsPair);
                break;
            case "summary":
                OnSeeSummary(this, new RoutedEventArgs());
                break;
            case "apply":
                _ = ApplyAsync(_shown.First(r => !PickOf(KeyOf(r)).IsNothing));
                break;
            case "fileat":
                // "fileat 60": the row that many down, scrolled to first.
                SetCategory(_shown[int.Parse(step[7..])], CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
                break;
            case "scroll":
                List.ScrollIntoView(_shown[int.Parse(step[7..])], ScrollIntoViewAlignment.Leading);
                break;
            case "hint":
                Data.SetSuggestions([(_shown.First(r => r.Row.CategoryId is null).Id, new Suggestion(CategoryTree.Securities, Confidence.Medium, "An example", []))]);
                break;
            case "tag":
                // "tag QUIBBLE": the first of its rows that isn't Private becomes so.
                SetTag(_shown.First(r => r.Description.StartsWith(step[4..], StringComparison.Ordinal) && r.Row.Tag != Tags.Private), Tags.Private);
                break;
            case "months":
                _isEveryMonth = true;
                StartOver();
                break;
            case "year":
                AppServices.IsYear = true;
                OnMonthChanged(this, EventArgs.Empty);
                break;
            case "pickfirst":
                SetCategory(_shown.First(r => r.Description.StartsWith(step[10..], StringComparison.Ordinal)), CategoryTree.SeedId("Spending", "Transport", "Fuel"));
                break;
            case "next":
                BulkBar.PressNext();
                break;
            case "part":
                // "part 30": that in the last line of the open split, and "part ok" to press Split.
                var inDialog = new Queue<DependencyObject>(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Select(p => p.Child));
                var found = new List<Control>();
                while (inDialog.TryDequeue(out var at))
                {
                    if (at is TextBox { IsReadOnly: false, TextAlignment: TextAlignment.Right } or Button { Name: "PrimaryButton" })
                        found.Add((Control)at);
                    for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(at); i++)
                        inDialog.Enqueue(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(at, i));
                }
                if (step == "part ok")
                    new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(found.OfType<Button>().First()).Invoke();
                else
                    found.OfType<TextBox>().Last().Text = step[5..];
                break;
            case "halves":
                // "halves": the last two rows in halves, each with other tags, for what a third is offered.
                foreach (var (half, tag) in _shown.TakeLast(2).Zip([Tags.Shared, Tags.Private]).ToList())
                    Data.Choose([half.Row], new PastChoice(null, null, [new SplitLine(CategoryTree.SeedId("Spending", "Transport", "Fuel"), Tags.Private, half.Row.Tx.Amount / 2), new SplitLine(CategoryTree.SeedId("Spending", "Eating out", "Takeaway"), tag, half.Row.Tx.Amount / 2)], 0));
                break;
            case "private":
                // "private QUIBBLE": that merchant's first row alone.
                SetTag(_shown.First(r => r.Description.StartsWith(step[8..], StringComparison.Ordinal)), Tags.Private);
                break;
            case "pick":
                // In a dialog: a flyout closes itself when the window isn't in front.
                var (picker, _) = CategoryPicker.Content(_shown[0].Row.CategoryId,
                    new PickerOptions([(CategoryTree.SeedId("Spending", "Groceries", "Supermarket"), Confidence.High), (CategoryTree.SeedId("Spending", "Eating out", "Takeaway"), Confidence.Low)]), () => { }, (_, _) => { });
                _ = Ui.ShowAsync(Ui.Dialog("Picker", picker));
                if (step.Length > 5)
                    picker.Loaded += (_, _) => ((TextBox)((StackPanel)picker).Children[0]).Text = step[5..];
                break;
            case "shop":
                SetCategory(_shown.First(r => r.Description is "CORNER SHOP" or "SHIRT SHOP" && r.Row.Tx.Amount < 0), CategoryTree.SeedId("Spending", "Shopping", "Clothing"));
                break;
            case "search":
                SearchBox.Text = step[7..];
                break;
            case "tick":
                _shown.Skip(1).First().IsTicked = true;
                _shown.Skip(2).First().IsTicked = true;
                break;
            case "kind":
                SetKind(_shown.First(r => r.IsShared), Data.Sharing.Choices[^1].Id);
                break;
            case "payback":
                TellPaidBack(_askedPayBack);
                break;
            case "shared":
                _ = FileGroupAsync(_shown[0], null, Tags.Shared);
                break;
            case "confirm":
                _ = FileGroupAsync(_shown.First(r => r.IsAskedInGroup), CategoryTree.OwnAccounts, null);
                break;
            case "group":
                // "group category"
                SetGroupBy(step.Length > 6 ? Enum.Parse<GroupBy>(step[6..], ignoreCase: true) : GroupBy.Merchant);
                break;
            case "event":
                // In a dialog: a flyout closes itself when the window isn't in front.
                _ = Ui.ShowAsync(Ui.Dialog("Event", EventPicker.Content(EventRows(_shown[0]), new EventChoices(_ => { }, _ => { }, _ => { }), () => { }).Content));
                break;
            case "addevent":
                _ = AddToEventAsync(EventRows(_shown[0]), Data.Events.All.First(x => x.Name == step[9..]).Id, null, null);
                break;
            case "outevent":
                TakeOut(EventRows(_shown[0]), Data.Events.All.First(x => x.Name == step[9..]).Id, null);
                break;
            case "leaveout":
                LeaveOut([_shown.First(r => r.Description.StartsWith(step[9..], StringComparison.Ordinal)).Row]);
                break;
            case "leaveticked":
                OnGroupLeaveOut(new FrameworkElementTag(_shown.First(r => r.IsTicked)).Element, new RoutedEventArgs());
                break;
            case "leftout":
                ShowLeftOut();
                break;
            case "split":
                _ = SplitAsync(_shown[0]);
                break;
            case "note":
                _ = NoteAsync(_shown[0], step[4..].Trim().Split('|', StringSplitOptions.RemoveEmptyEntries));
                break;
            case "putnote":
                Data.SetNoteAndFiles(_shown[0].Id, "Warranty until 2028", [("lamp.pdf", new byte[250_000])], [], DateOnly.FromDateTime(DateTime.Today));
                Data.SetNoteAndFiles(_shown[1].Id, "Lunch with the whole team, two of them pay me back next week", [], [], DateOnly.FromDateTime(DateTime.Today));
                break;
            case "openfile":
                return FileCopies.OpenAsync(Data.FilesOf(_shown[0].Id)[0]);
            case "byhand":
                _ = AskByHandAsync(null);
                break;
            case "addbyhand":
                // "addbyhand 2026-11-20 -12.50 Flea market"
                var parts = step.Split(' ', 4);
                var typed = new TransactionByHand(AppRule.NewId(), DateOnly.ParseExact(parts[1], "yyyy-MM-dd"), parts[3], decimal.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture), Data.BaseCurrency);
                TellByHand(ByHandDialogs.Add(typed, typed.Amount < 0 ? CategoryTree.SeedId("Spending", "Gifts", "Gifts") is var gifts && Data.Tree.Leaf(gifts) is not null ? gifts : null : null), typed);
                break;
            case "changebyhand":
                _ = AskByHandAsync(_shown.First(r => r.Row.Tx.IsByHand).Row);
                break;
            case "deletebyhand":
                DeleteByHand(_shown.First(r => r.Row.Tx.IsByHand).Row);
                break;
            case "savebyhand":
                // "savebyhand 2026-11-20 -12.50 Flea market" changes the first one to that.
                var to = step.Split(' ', 4);
                var saved = new TransactionByHand(_shown.First(r => r.Row.Tx.IsByHand).Id, DateOnly.ParseExact(to[1], "yyyy-MM-dd"), to[3], decimal.Parse(to[2], System.Globalization.CultureInfo.InvariantCulture), Data.BaseCurrency);
                TellByHand(ByHandDialogs.Change(saved), saved);
                break;
            case "details":
                // "details 2 line": of the third row that has a bank's own line, with that open.
                var which = step.Split(' ');
                _ = DetailsAsync(_shown.Where(r => !which.Contains("line") || r.Row.Tx.RawLine != "").ElementAt(int.Parse(which.ElementAtOrDefault(1) ?? "0")), which.Contains("line"));
                break;
            case "csv":
                _ = RowDialogs.ShowCsvLineAsync(_shown.First(r => r.Row.Tx.RawLine != "").Row);
                break;
            case "rule":
                App.MainWindow.Go("rules", new RulesRequest(FromRow: _shown.First(r => r.Row.CategoryId is null).Row));
                break;
        }
        return Task.CompletedTask;
    }

    private sealed class FrameworkElementTag(object tag)
    {
        public FrameworkElement Element { get; } = new Border { Tag = tag };
    }
#endif
}
