using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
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
/// <param name="IsAnyMonth">Whether they can be from any month, rather than the one being looked at.</param>
internal sealed record ReviewRequest(IReadOnlyList<string> RowIds, string Label, bool IsAnyMonth = false);

public sealed partial class ReviewPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    private readonly ObservableCollection<ReviewRow> _shown = [];

    // Rows changed since the filter was last set. They stay in view although they no longer need
    // review: a row that vanished on being changed would take its Undo with it.
    private readonly HashSet<string> _changed = [];
    private ReviewRequest? _request;
    private UndoStep? _bulk;

    public ReviewPage()
    {
        InitializeComponent();
        List.ItemsSource = _shown;
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    public ReviewLayout Layout { get; } = new();

    private static Workspace Data => AppServices.Workspace;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is ReviewRequest request)
        {
            _request = request;
            OnlyReview.IsChecked = false;
            var rows = request.RowIds.ToHashSet();
            TransfersView.IsChecked = Data.Rows.Where(r => rows.Contains(r.Id)).All(r => r.IsTransfer);
        }
        Refresh();
    }

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Layout.Fit(e.NewSize.Width);

    private void Refresh()
    {
        var month = AppServices.Month;
        var only = _request?.RowIds.ToHashSet();
        var isAnyMonth = _request is { IsAnyMonth: true };
        var rows = RowsInView();
        var isEmpty = rows.Count == 0;
        Empty.Visibility = Ui.Show(isEmpty);
        ListCard.Visibility = Foot.Visibility = Filters.Visibility = Subtitle.Visibility = Ui.Show(!isEmpty);
        EmptyTitle.Text = $"Nothing to review for {month.Label}";
        if (isEmpty)
        {
            _shown.Clear();
            return;
        }

        var needReview = rows.Count(r => r.NeedsReview);
        Subtitle.Text = $"{(isAnyMonth ? "All months" : month.Label)} · {Count(rows.Count)} · {(needReview == 0 ? "nothing needs your review" : $"{needReview:N0} need{(needReview == 1 ? "s" : "")} your review")}";

        var isTransfers = TransfersView.IsChecked == true;
        var view = rows.Where(r => r.IsTransfer == isTransfers).ToList();
        OnlyReview.Content = $"Needs review ({view.Count(r => r.NeedsReview):N0})";
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var wanted = view
            .Where(r => only is null || only.Contains(r.Id))
            .Where(r => OnlyReview.IsChecked != true || r.NeedsReview || _changed.Contains(r.Id))
            .Where(r => words.Length == 0 || words.All(w => SearchText(r).Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
        if (isTransfers)
            wanted = PairsTogether(wanted);
        var isGrouped = ByMerchant.IsChecked == true && !isTransfers;
        Layout.IsGrouped = Ui.Show(isGrouped);
        if (isGrouped)
            wanted = MerchantsTogether(wanted);
        Show(wanted);
        TitleGroups(isGrouped);

        NothingLeft.Visibility = Ui.Show(wanted.Count == 0);
        NothingText.Text = words.Length > 0 ? "No row matches your search." : $"No {(isTransfers ? "transfers" : "transactions")} need your review.";
        FootText.Text = (_request is null ? "" : $"{_request.Label} · ")
            + $"{wanted.Count:N0} of {(isTransfers ? view.Count == 1 ? "1 transfer row" : $"{view.Count:N0} transfer rows" : Count(view.Count))}";
        var approvable = Approvable(rows).Count;
        ApproveButton.Content = approvable == 1 ? "Approve 1 suggested category" : $"Approve {approvable:N0} suggested categories";
        ApproveButton.Visibility = Ui.Show(approvable > 0);
    }

    private List<LedgerRow> RowsInView()
    {
        if (_request is not { IsAnyMonth: true } request)
            return Data.Rows.Where(r => r.Month == AppServices.Month).ToList();
        var only = request.RowIds.ToHashSet();
        return Data.Rows.Where(r => only.Contains(r.Id)).ToList();
    }

    private static string Count(int rows) => rows == 1 ? "1 transaction" : $"{rows:N0} transactions";

    private static string SearchText(LedgerRow row) =>
        $"{row.Tx.Description} {row.Tx.Counterparty} {row.Tx.Account} {row.Tx.Reference} {row.PairId} "
        + (row.IsSplit ? string.Join(" ", row.Split.Select(l => Data.Tree.Leaf(l.CategoryId) is { } leaf ? Data.Tree.Path(leaf.Id) : ""))
            : row.CategoryId is { } id ? Data.Tree.Path(id) : Categorizer.UncategorizedCategory);

    // The two sides of a transfer one after the other, where the newer of them would be.
    private static List<LedgerRow> PairsTogether(List<LedgerRow> rows)
    {
        var left = rows.ToHashSet();
        var result = new List<LedgerRow>(rows.Count);
        foreach (var row in rows.Where(left.Remove))
        {
            result.Add(row);
            if (row.OtherSide is { } other && left.Remove(other))
                result.Add(other);
        }
        return result;
    }

    // Merchants with the most rows first; those with one row keep their place at the end.
    private static List<LedgerRow> MerchantsTogether(List<LedgerRow> rows) =>
        rows.GroupBy(r => Merchant.GroupKey(r.Tx)).OrderByDescending(g => g.Count()).SelectMany(g => g).ToList();

    private void TitleGroups(bool isGrouped)
    {
        var groups = _shown.GroupBy(r => Merchant.GroupKey(r.Row.Tx)).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var row in _shown)
        {
            var group = groups[Merchant.GroupKey(row.Row.Tx)];
            var currencies = group.Select(r => r.Row.Tx.Currency).Distinct().ToList();
            row.GroupTitle = !isGrouped || group.Count == 1 || group[0] != row ? ""
                : $"{Merchant.Stem(Merchant.Text(row.Row.Tx))} · {Ui.Rows(group.Count)}{(currencies.Count == 1 ? $" · {Money.Format(group.Sum(r => r.Row.Tx.Amount), currencies[0])}" : "")}";
            if (!isGrouped)
                row.IsTicked = false;
        }
    }

    // Changes the list in place rather than refilling it, so the scroll position, the focus and the
    // info bars under rows survive an edit.
    private void Show(List<LedgerRow> wanted)
    {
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
                if (row.Row != wanted[i])
                    row.Update(wanted[i]);
            }
            else
            {
                _shown.Insert(i, new ReviewRow(wanted[i], Layout));
            }
        }
    }

    // -------------------------------------------------------------------- filters

    private void StartOver()
    {
        _changed.Clear();
        foreach (var row in _shown.Where(r => r.InfoText != ""))
            row.ClearInfo();
        BulkBar.IsOpen = false;
        Refresh();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        // Rows from any month stay the ones looked at until a month is picked: without them this would be another month.
        if (_request is { IsAnyMonth: false })
            _request = null;
        StartOver();
    }

    private void OnMonthChanged(object? sender, EventArgs e)
    {
        _request = null;
        StartOver();
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Refresh();

    // -------------------------------------------------------------------- changes

    private static ReviewRow RowOf(object sender) => (ReviewRow)((FrameworkElement)sender).Tag;

    private void OnCategoryClick(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row.Row.IsSplit)
        {
            _ = SplitAsync(row);
            return;
        }
        var suggestion = row.Row.Suggestion ?? new HistorySuggester(Data.Tree, Data.Rows).Suggest(row.Row.Tx);
        var options = suggestion is null ? new PickerOptions() : new PickerOptions(
        [
            (suggestion.CategoryId, suggestion.Confidence),
            .. suggestion.Alternatives.Select(a => (a, Confidence.Low)),
        ]);
        CategoryPicker.Show((FrameworkElement)sender, row.Row.CategoryId, options, id => SetCategory(row, id));
    }

    private void SetCategory(ReviewRow row, string? categoryId)
    {
        if (categoryId is null)
            return;
        _changed.Add(row.Id);
        var isMixed = row.Row.PastChoices.Count > 1;
        // Also when it's the category already shown: choosing it makes it the user's own.
        Ask(row, Data.SetCategory([row.Id], categoryId), isMixed);
    }

    private void OnSharedClick(object sender, RoutedEventArgs e) => SetTag(RowOf(sender), Tags.Shared);

    private void OnPrivateClick(object sender, RoutedEventArgs e) => SetTag(RowOf(sender), Tags.Private);

    private void SetTag(ReviewRow row, string tag)
    {
        if (row.Row.Tag == tag)
            return;
        _changed.Add(row.Id);
        var isMixed = row.Row.PastChoices.Count > 1;
        Ask(row, Data.SetTag([row.Id], tag), isMixed);
    }

    private void OnChoice(object sender, RoutedEventArgs e)
    {
        var chip = (ChoiceChip)((FrameworkElement)sender).Tag;
        _changed.Add(chip.Row.Id);
        var undo = Data.Choose([chip.Row.Row], chip.Choice);
        if (_shown.Contains(chip.Row))
            chip.Row.Say(chip.Choice.IsSplit ? "Split as before." : $"Filed as {chip.Details}.", undo);
        else
            TellAbove($"'{chip.Row.Description}' is filed as {chip.Details}.", undo);
    }

    private void OnGroupCategory(object sender, RoutedEventArgs e)
    {
        var first = RowOf(sender);
        CategoryPicker.Show((FrameworkElement)sender, null, new PickerOptions(), id =>
        {
            if (id is null)
                return;
            var rows = Chosen(first);
            if (rows.Count > 0)
                TellAbove($"{Ui.Rows(rows.Count)} filed as {Data.Tree.Path(id)}.", Data.SetCategory(rows, id));
        });
    }

    private void OnGroupShared(object sender, RoutedEventArgs e) => TagGroup(RowOf(sender), Tags.Shared);

    private void OnGroupPrivate(object sender, RoutedEventArgs e) => TagGroup(RowOf(sender), Tags.Private);

    private void TagGroup(ReviewRow first, string tag)
    {
        var rows = Chosen(first);
        if (rows.Count > 0)
            TellAbove($"{Ui.Rows(rows.Count)} tagged {tag}.", Data.SetTag(rows, tag));
    }

    // The ticked rows of a merchant's group, or all of it when none is ticked. A split row keeps its lines.
    private List<string> Chosen(ReviewRow first)
    {
        var key = Merchant.GroupKey(first.Row.Tx);
        var group = _shown.Where(r => Merchant.GroupKey(r.Row.Tx) == key).ToList();
        // Ticks first: with only a split row ticked nothing is changed, rather than everything else.
        var rows = (group.Any(r => r.IsTicked) ? group.Where(r => r.IsTicked) : group).Where(r => !r.Row.IsSplit).ToList();
        foreach (var row in rows)
        {
            _changed.Add(row.Id);
            row.IsTicked = false;
        }
        return rows.Select(r => r.Id).ToList();
    }

    private void TellAbove(string text, UndoStep undo)
    {
        _bulk = undo;
        BulkBar.Message = text;
        BulkBar.IsOpen = true;
    }

    /// <param name="isMixed">The merchant has gone different ways before, so a rule for all of it would be wrong.</param>
    private void Ask(ReviewRow row, UndoStep change, bool isMixed)
    {
        // Now a transfer, or no longer one: the row is in the other view, so its Undo goes above the list.
        if (!_shown.Contains(row))
        {
            var now = Data.Rows.First(r => r.Id == row.Id);
            TellAbove($"'{row.Description}' is filed as {(now.CategoryId is { } id ? Data.Tree.Path(id) : Categorizer.UncategorizedCategory)}.", change);
            return;
        }
        // Nothing to remember until the row has a category.
        if (row.Row.CategoryId is null)
        {
            row.Say($"Tagged {row.Row.Tag}.", change);
            return;
        }
        var learnable = !isMixed && RuleAnalysis.FromRow(row.Row, 0, learned: true) is not null;
        var similar = SimilarRows(row.Row);
        if (!learnable && similar.Count == 0)
        {
            row.Say($"Filed as {Data.Tree.Path(row.Row.CategoryId)}{TagText(row.Row)}.", change);
            return;
        }
        var name = Merchant.Text(row.Row.Tx);
        row.Ask(learnable ? $"Always file '{name}' as {Data.Tree.Path(row.Row.CategoryId)}{TagText(row.Row)}?"
            : $"Filed as {Data.Tree.Path(row.Row.CategoryId)}{TagText(row.Row)}.", learnable, similar, change);
    }

    private static string TagText(LedgerRow row) => row.Tag is null ? "" : $", {row.Tag}";

    // The same merchant this month, filed or tagged differently, and not by the user's own hand.
    private static List<string> SimilarRows(LedgerRow row)
    {
        var key = Merchant.Key(row.Tx);
        if (!Merchant.IsNamed(row.Tx))
            return [];
        return Data.Rows.Where(r => r.Month == row.Month && r.Id != row.Id && Merchant.Key(r.Tx) == key
                && r.Tx.Amount < 0 == row.Tx.Amount < 0 && r is { IsUserCategory: false, IsUserTag: false, IsSplit: false }
                && (r.CategoryId != row.CategoryId || r.Tag != row.Tag))
            .Select(r => r.Id).ToList();
    }

    private void OnAlways(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (RuleAnalysis.FromRow(row.Row, Data.TopOrder(RuleKind.Category), learned: true) is not { } rule)
            return;
        var rules = new List<AppRule> { rule };
        // A rule for the tag too, but only where the category's usual tag wouldn't give it.
        if (row.Row.IsUserTag && row.Row.Tag != Data.Tree.DefaultTag(row.Row.CategoryId!))
        {
            rules.Add(rule with
            {
                Id = AppRule.NewId(), Kind = RuleKind.Tag, Order = Data.TopOrder(RuleKind.Tag), CategoryId = null, Tag = row.Row.Tag,
            });
        }
        var undo = Data.SaveRules(rules);
        row.Say($"Rule added: '{rule.Name}' is filed as {Data.Tree.Path(rule.CategoryId!)}{TagText(row.Row)}.", undo, rule.Id);
    }

    private void OnJustOnce(object sender, RoutedEventArgs e) => RowOf(sender).ClearInfo();

    private void OnInfoClosed(InfoBar sender, object args)
    {
        // The bar stays open in the template; what shows it is the row having something to say.
        RowOf(sender).ClearInfo();
        sender.IsOpen = true;
    }

    private void OnApplySimilar(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        var similar = row.Similar;
        foreach (var id in similar)
            _changed.Add(id);
        var undo = row.Row.IsUserTag ? Data.SetCategoryAndTag(similar, row.Row.CategoryId, row.Row.Tag) : Data.SetCategory(similar, row.Row.CategoryId);
        row.Say($"{Ui.Rows(similar.Count)} changed to {Data.Tree.Path(row.Row.CategoryId!)}{TagText(row.Row)}.", undo);
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row.LastChange is not { } change)
            return;
        row.ClearInfo();
        Data.Undo(change);
    }

    private void OnOpenInRules(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("rules", new RulesRequest(RuleId: RowOf(sender).NewRuleId));

    private void OnConfirmTransfer(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        _changed.Add(row.Id);
        var undo = Data.SetCategory([row.Id], CategoryTree.OwnAccounts);
        // It moves to the Transfers view, so the note goes on the bar above the list.
        TellAbove($"'{row.Description}' is filed as a transfer.", undo);
    }

    private void OnNotTransfer(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        row.Say("Not a transfer. Choose a category for it.", Data.SetNotTransfer(row.Id));
    }

    private void OnSourceClick(object sender, RoutedEventArgs e) =>
        new Flyout { Content = new TextBlock { Text = RowOf(sender).Reason, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } }.ShowAt((FrameworkElement)sender);

    // ------------------------------------------------------------------- row menu

    private void OnMoreClick(object sender, RoutedEventArgs e) => Menu(RowOf(sender)).ShowAt((FrameworkElement)sender);

    private void OnRowContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var options = new FlyoutShowOptions();
        if (args.TryGetPosition(sender, out var at))
            options.Position = at;
        Menu(RowOf(sender)).ShowAt(sender, options);
        args.Handled = true;
    }

    private MenuFlyout Menu(ReviewRow row)
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action run, bool isEnabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = isEnabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Add(row.Row.IsSplit ? "Change split…" : "Split transaction…", "", () => _ = SplitAsync(row));
        Add("Mark as reviewed", "", () =>
        {
            _changed.Add(row.Id);
            row.Say("Marked as reviewed.", Data.MarkReviewed([row.Id]));
        }, row.Row.NeedsReview);
        Add("Show original CSV line", "", () => _ = RowDialogs.ShowCsvLineAsync(row.Row));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Make a rule from this", "", () => App.MainWindow.Go("rules", new RulesRequest(FromRow: row.Row)));
        return menu;
    }

    private async Task SplitAsync(ReviewRow row)
    {
        _changed.Add(row.Id);
        if (await RowDialogs.SplitAsync(row.Row))
            row.ClearInfo();
    }

    // -------------------------------------------------------------------- the foot

    private static List<LedgerRow> Approvable(IEnumerable<LedgerRow> rows) =>
        rows.Where(r => r is { Source: RowSource.Suggested, IsReviewed: false } && (r.Confidence == Confidence.High || r.IsFromPastChoices)).ToList();

    private void OnApprove(object sender, RoutedEventArgs e)
    {
        var rows = Approvable(RowsInView());
        _bulk = Data.MarkReviewed(rows.Select(r => r.Id));
        BulkBar.Message = rows.Count == 1 ? "1 suggested category approved." : $"{rows.Count:N0} suggested categories approved.";
        BulkBar.IsOpen = true;
    }

    private void OnUndoBulk(object sender, RoutedEventArgs e)
    {
        if (_bulk is { } undo)
            Data.Undo(undo);
        _bulk = null;
        BulkBar.IsOpen = false;
    }

    private void OnSeeSummary(object sender, RoutedEventArgs e) => App.MainWindow.Go("summary");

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
            case "transfers":
                TransfersView.IsChecked = true;
                OnlyReview.IsChecked = false;
                StartOver();
                break;
            case "file":
                SetCategory(_shown.First(r => r.Row.CategoryId is null), CategoryTree.SeedId("Spending", "Groceries", "Supermarket"));
                break;
            case "always":
                OnAlways(new FrameworkElementTag(_shown.First(r => r.InfoText != "")).Element, new RoutedEventArgs());
                break;
            case "pick":
                // In a dialog: a flyout closes itself when the window isn't in front.
                var (picker, _) = CategoryPicker.Content(_shown[0].Row.CategoryId,
                    new PickerOptions([(CategoryTree.SeedId("Spending", "Groceries", "Supermarket"), Confidence.High), (CategoryTree.SeedId("Spending", "Eating out", "Takeaway"), Confidence.Low)]), () => { }, _ => { });
                _ = Ui.ShowAsync(Ui.Dialog("Picker", picker));
                break;
            case "group":
                ByMerchant.IsChecked = true;
                StartOver();
                break;
            case "split":
                _ = SplitAsync(_shown[0]);
                break;
            case "csv":
                _ = RowDialogs.ShowCsvLineAsync(_shown[0].Row);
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
