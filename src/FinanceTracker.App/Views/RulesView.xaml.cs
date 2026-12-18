using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace FinanceTracker.App.Views;

/// <summary>A rule in the list, as a sentence.</summary>
public sealed class RuleCard
{
    internal RuleCard(AppRule rule, int number, RuleStats? stats, bool isSelected, bool isNew)
    {
        var tree = AppServices.Workspace.Tree;
        Rule = rule;
        Number = number.ToString();
        CardStyle = Ui.Style(isSelected ? "SelectedRuleCardStyle" : "RuleCardStyle");
        Sentence = RuleText.Sentence(rule, tree, Money.Base);
        Matches = stats is null ? "" : $"Matches {Ui.Rows(stats.Applies)}";
        (Badge, BadgeStyle) = isNew ? ("New · not saved", Ui.Style("PillStyle"))
            : rule.NeedsNewerApp ? ("Update needed", Ui.Style("CautionPillStyle"))
            : stats is { NeverApplies: true } ? ("Never applies", Ui.Style("CautionPillStyle"))
            : RuleAnalysis.NeedsOwnName(rule, tree) ? ("Check wording", Ui.Style("CautionPillStyle"))
            : rule.Learned ? ("Learned", Ui.Style("PillStyle")) : ("", Ui.Style("PillStyle"));
    }

    internal AppRule Rule { get; }
    internal IReadOnlyList<SentencePart> Sentence { get; }
    public string Number { get; }
    public string Name => Rule.Name == "" ? "New rule" : Rule.Name;
    public string Matches { get; }
    public string Badge { get; }
    public Style BadgeStyle { get; }
    public Visibility HasBadge => Ui.Show(Badge != "");
    public Style CardStyle { get; }

    // What Narrator reads for the card.
    public override string ToString() => $"Rule {Number}, {Name}. {string.Concat(Sentence.Select(p => p.Text))}. {Matches}. {Badge}";
}

/// <summary>A row the edited rule matches: where it is now, and where it goes.</summary>
public sealed class PreviewRow
{
    internal PreviewRow(LedgerRow before, LedgerRow after, RuleKind kind)
    {
        Date = $"{Ui.ShortDate(after.Tx.Date)} {after.Tx.Date.Year % 100:D2}";
        Description = after.Tx.Description;
        Amount = Money.Format(after.Tx.Amount, after.Tx.Currency);
        var tree = AppServices.Workspace.Tree;
        string Place(LedgerRow r) => kind == RuleKind.Tag ? r.Tag ?? "Not tagged" : r.CategoryId is { } id ? tree.ShortPath(id) : Categorizer.UncategorizedCategory;
        var (now, then) = (Place(before), Place(after));
        Now = now == then ? $"{now} · no change" : $"{now} → ";
        After = now == then ? "" : then;
        Full = Now + After;
    }

    public string Date { get; }
    public string Description { get; }
    public string Amount { get; }
    public string Now { get; }
    public string After { get; }
    public string Full { get; }
}

public sealed partial class RulesView : UserControl
{
    private const int PreviewListed = 8;
    private const string LeaveText = "Leave Uncategorized";

    private sealed record ConditionRow(Grid View, ComboBox Field, ComboBox Op, TextBox Words);

    private readonly List<ConditionRow> _conditions = [];
    private readonly ObservableCollection<RuleCard> _cards = [];
    private readonly DispatcherQueueTimer _previewTimer;
    private AppRule? _draft;
    private bool _isNew;
    private bool _isFilling;
    private bool _isDirty;

    // A new rule that hasn't been told where to file yet. Leaving rows Uncategorized has to be chosen.
    private bool _needsCategory;
    private int _previewNumber;
    private RuleStats? _draftStats;
    private UndoStep? _undo;
    private IReadOnlyDictionary<string, RuleStats> _stats = new Dictionary<string, RuleStats>();

    public RulesView()
    {
        InitializeComponent();
        Cards.ItemsSource = _cards;
        Direction.ItemsSource = RuleText.Directions.Select(d => d.Label).ToList();
        FromBox.PlaceholderText = Money.ForBox(0);
        FileAs.Options = new PickerOptions(AllowUncategorized: true);
        WhenCategory.EmptyText = "Any category";
        WhenCategory.Options = new PickerOptions(Categories: true, AllowUncategorized: false);
        FileAs.Picked += (_, _) =>
        {
            _needsCategory = false;
            FileAs.EmptyText = LeaveText;
            // Choosing to leave rows Uncategorized changes nothing in the sentence, but it is an answer.
            _previewTimer!.Start();
            Edited();
        };
        WhenCategory.Picked += (_, _) => Edited();
        _previewTimer = DispatcherQueue.CreateTimer();
        _previewTimer.Interval = TimeSpan.FromMilliseconds(250);
        _previewTimer.IsRepeating = false;
        _previewTimer.Tick += async (_, _) => await PreviewAsync();
    }

    private static Workspace Data => AppServices.Workspace;

    private RuleKind Kind => TagKind.IsChecked == true ? RuleKind.Tag : RuleKind.Category;

    // Something is typed in an amount box that isn't in the rule, as it isn't a number.
    private bool HasUnreadAmount => (FromBox.Text != "" && _draft?.AmountMin is null) || (ToBox.Text != "" && _draft?.AmountMax is null);

    internal RulesViewState SaveViewState() => new(_isNew ? null : _draft?.Id, TagKind.IsChecked == true, SearchBox.Text,
        _isNew || _isDirty || HasUnreadAmount ? _draft : null, _isNew, _needsCategory, FromBox.Text, ToBox.Text);

    internal void RestoreViewState(RulesViewState view)
    {
        (view.IsTagKind ? TagKind : CategoryKind).IsChecked = true;
        SearchBox.Text = view.Search;
        Open(new RulesRequest(view.SelectedId));
        // An unfinished edit, unless its rule is gone by now.
        if (view.Draft is not { } draft || (!view.IsNew && Data.Rules.All(r => r.Id != draft.Id)))
            return;
        Start(draft, view.IsNew);
        (_isDirty, _needsCategory) = (!view.IsNew, view.NeedsCategory);
        (FromBox.Text, ToBox.Text) = (view.From, view.To);
        Advanced.IsExpanded |= view.From + view.To != "";
        FileAs.EmptyText = _needsCategory ? "Choose a category" : LeaveText;
        Refresh();
    }

    internal void Open(RulesRequest request)
    {
        FromReviewBar.IsOpen = false;
        if (request.FromRow is { } row)
        {
            CategoryKind.IsChecked = true;
            var rule = RuleAnalysis.FromRow(row, Data.TopOrder(RuleKind.Category), learned: false) ?? GenericFromRow(row);
            Start(rule, isNew: true);
            FromReviewBar.Title = $"New rule from {Merchant.Text(row.Tx)}, {Ui.ShortDate(row.Tx.Date)}";
            FromReviewBar.IsOpen = true;
        }
        else if (Data.Rules.FirstOrDefault(r => r.Id == request.RuleId) is { } rule)
        {
            (rule.Kind == RuleKind.Tag ? TagKind : CategoryKind).IsChecked = true;
            Start(rule, isNew: false);
        }
        Refresh();
        if (_draft is not null && _cards.FirstOrDefault(c => c.Rule.Id == _draft.Id) is { } card)
            DispatcherQueue.TryEnqueue(() => Cards.ScrollIntoView(card));
    }

    // The bank's wording is all there is to go by: still worth a start, with the warning showing.
    private static AppRule GenericFromRow(LedgerRow row) => new()
    {
        Id = AppRule.NewId(),
        Name = row.Tx.Description,
        Order = Data.TopOrder(RuleKind.Category),
        Conditions = [new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Is, Values = [row.Tx.Description] }],
        Direction = row.Tx.Amount < 0 ? "out" : "in",
        CategoryId = row.CategoryId,
    };

    /// <summary>Shows the rules as they are now, keeping an edit in progress.</summary>
    public void Refresh()
    {
        if (_draft is null || (!_isNew && Data.Rules.All(r => r.Id != _draft.Id)) || _draft.Kind != Kind)
        {
            var first = LedgerBuilder.InOrder(Data.Rules, Kind).FirstOrDefault();
            if (first is null)
                _draft = null;
            else
                Start(first, isNew: false);
        }
        else if (!_isDirty && !_isNew)
        {
            // Changed elsewhere, such as on another PC: the boxes have to show it too, or the next
            // edit would write the old conditions back.
            var stored = Data.Rules.First(r => r.Id == _draft.Id);
            if (!stored.SameAs(_draft))
                Start(stored, isNew: false);
        }
        _stats = RuleAnalysis.Analyse(Data.Rows, Data.Tree, Data.Rules, Kind);
        CategoryKind.Content = $"Category rules ({Data.Rules.Count(r => r.Kind == RuleKind.Category)})";
        TagKind.Content = $"Shared/Private rules ({Data.Rules.Count(r => r.Kind == RuleKind.Tag)})";
        ShowCards();
        _previewTimer.Start();
    }

    private void ShowCards()
    {
        Pane.Visibility = Ui.Show(_draft is not null);
        NoRules.Visibility = Ui.Show(_draft is null);
        NoRules.Text = Kind == RuleKind.Tag ? "No rules yet. Rows get the tag their category usually has." : "No rules yet.";
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cards = LedgerBuilder.InOrder(WithDraft(), Kind)
            .Select((rule, i) => new RuleCard(rule, i + 1, rule.Id == _draft?.Id ? _draftStats ?? _stats.GetValueOrDefault(rule.Id) : _stats.GetValueOrDefault(rule.Id),
                rule.Id == _draft?.Id, _isNew && rule.Id == _draft?.Id))
            .Where(c => words.All(w => c.ToString().Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
        // In place, one by one: refilling the list would scroll it back to the top on every keystroke.
        for (var i = 0; i < cards.Count; i++)
        {
            if (i >= _cards.Count)
                _cards.Add(cards[i]);
            else if (_cards[i].ToString() != cards[i].ToString() || _cards[i].CardStyle != cards[i].CardStyle || _cards[i].Rule != cards[i].Rule)
                _cards[i] = cards[i];
        }
        while (_cards.Count > cards.Count)
            _cards.RemoveAt(_cards.Count - 1);
        // While a search hides some, an order by dragging wouldn't say where the hidden ones go.
        Cards.CanDragItems = Cards.CanReorderItems = words.Length == 0;
    }

    private List<AppRule> WithDraft() =>
        _draft is null ? Data.Rules.ToList() : [.. Data.Rules.Where(r => r.Id != _draft.Id), _draft];

    // ------------------------------------------------------------------ the editor

    private void StartNew() => Start(new AppRule
    {
        Id = AppRule.NewId(),
        Kind = Kind,
        Order = Data.TopOrder(Kind),
        Conditions = Kind == RuleKind.Category ? [new RuleCondition()] : [],
        Direction = Kind == RuleKind.Category ? "out" : null,
        Tag = Kind == RuleKind.Tag ? Tags.Shared : null,
    }, isNew: true);

    private void Start(AppRule rule, bool isNew)
    {
        (_draft, _isNew, _isDirty, _draftStats) = (rule, isNew, false, null);
        SavedBar.IsOpen = false;
        _isFilling = true;
        NameBox.Text = rule.Name;
        var isTag = rule.Kind == RuleKind.Tag;
        WhenCategoryPanel.Visibility = TagAsPanel.Visibility = Ui.Show(isTag);
        FileAsPanel.Visibility = Ui.Show(!isTag);
        WhenCategory.SelectedId = rule.Conditions.FirstOrDefault(c => c.Field == RuleFields.Category)?.Values.FirstOrDefault();
        _needsCategory = isNew && !isTag && rule.CategoryId is null;
        FileAs.EmptyText = _needsCategory ? "Choose a category" : LeaveText;
        FileAs.SelectedId = rule.CategoryId;
        TagShared.IsChecked = rule.Tag == Tags.Shared;
        TagPrivate.IsChecked = rule.Tag == Tags.Private;
        ConditionRows.Children.Clear();
        _conditions.Clear();
        foreach (var condition in rule.Conditions.Where(c => c.Field != RuleFields.Category))
            AddConditionRow(condition);
        Direction.SelectedIndex = RuleText.Directions.ToList().FindIndex(d => d.Direction == rule.Direction);
        RegexBox.Text = rule.Regex ?? "";
        FromBox.Text = rule.AmountMin is { } min ? Money.ForBox(min) : "";
        ToBox.Text = rule.AmountMax is { } max ? Money.ForBox(max) : "";
        Advanced.IsExpanded = rule.Regex is not null || rule.AmountMin is not null || rule.AmountMax is not null;
        LearnedBadge.Visibility = Ui.Show(rule.Learned);
        DeleteButton.Visibility = Ui.Show(!isNew);
        _isFilling = false;
        _previewTimer.Start();
    }

    private void AddConditionRow(RuleCondition condition)
    {
        var field = new ComboBox { ItemsSource = RuleText.Fields.Select(f => f.Label).ToList(), SelectedIndex = RuleText.Fields.ToList().FindIndex(f => f.Field == condition.Field), HorizontalAlignment = HorizontalAlignment.Stretch };
        var op = new ComboBox { ItemsSource = RuleText.Ops.Select(o => o.Label).ToList(), SelectedIndex = RuleText.Ops.ToList().FindIndex(o => o.Op == condition.Op), HorizontalAlignment = HorizontalAlignment.Stretch };
        var words = new TextBox { Text = RuleText.FormatWords(condition.Values), PlaceholderText = "Words, separated by commas" };
        var remove = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = "", FontSize = 12 } };
        AutomationProperties.SetName(field, "Field");
        AutomationProperties.SetName(op, "Condition");
        AutomationProperties.SetName(words, "Words to match, separated by commas");
        AutomationProperties.SetName(remove, "Remove condition");
        var view = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) },
                new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        FrameworkElement[] cells = [field, op, words, remove];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            view.Children.Add(cells[i]);
        }
        var row = new ConditionRow(view, field, op, words);
        _conditions.Add(row);
        ConditionRows.Children.Add(view);
        field.SelectionChanged += (_, _) => Edited();
        op.SelectionChanged += (_, _) => Edited();
        words.TextChanged += (_, _) => Edited();
        remove.Click += (_, _) =>
        {
            _conditions.Remove(row);
            ConditionRows.Children.Remove(view);
            Edited();
        };
    }

    /// <summary>The rule as the controls have it. Amounts that can't be read are left out; Check says so.</summary>
    private AppRule FromControls()
    {
        var conditions = new List<RuleCondition>();
        if (_draft!.Kind == RuleKind.Tag)
        {
            // A rule imported for several categories keeps them until another one is chosen.
            var old = _draft.Conditions.FirstOrDefault(c => c.Field == RuleFields.Category);
            if (old is not null && old.Values.FirstOrDefault() == WhenCategory.SelectedId)
                conditions.Add(old);
            else if (WhenCategory.SelectedId is { } category)
                conditions.Add(new RuleCondition { Field = RuleFields.Category, Op = RuleOps.Is, Values = [category] });
        }
        conditions.AddRange(_conditions.Where(c => c.Field.SelectedIndex >= 0 && c.Op.SelectedIndex >= 0).Select(c => new RuleCondition
        {
            Field = RuleText.Fields[c.Field.SelectedIndex].Field,
            Op = RuleText.Ops[c.Op.SelectedIndex].Op,
            Values = RuleText.ParseWords(c.Words.Text),
        }));
        return _draft with
        {
            Name = NameBox.Text.Trim(),
            Conditions = conditions,
            Direction = Direction.SelectedIndex < 0 ? null : RuleText.Directions[Direction.SelectedIndex].Direction,
            Regex = RegexBox.Text == "" ? null : RegexBox.Text,
            AmountMin = Money.TryParse(FromBox.Text, out var min) ? Math.Abs(min) : null,
            AmountMax = Money.TryParse(ToBox.Text, out var max) ? Math.Abs(max) : null,
            CategoryId = _draft.Kind == RuleKind.Category ? FileAs.SelectedId : null,
            Tag = TagShared.IsChecked == true ? Tags.Shared : TagPrivate.IsChecked == true ? Tags.Private : null,
        };
    }

    private void OnEdited(object sender, TextChangedEventArgs e) => Edited();

    private void OnChoiceEdited(object sender, SelectionChangedEventArgs e) => Edited();

    private void OnClickEdited(object sender, RoutedEventArgs e) => Edited();

    private void Edited()
    {
        if (_isFilling || _draft is null)
            return;
        // The controls can't show all of such a rule, so a draft built from them would be missing a part.
        if (_draft.NeedsNewerApp)
        {
            _previewTimer.Start();
            return;
        }
        // Filling a text box reports its change after the filling is over.
        var rule = FromControls();
        if (RuleText.Sentence(rule, Data.Tree, Money.Base).SequenceEqual(RuleText.Sentence(_draft, Data.Tree, Money.Base)) && rule.Name == _draft.Name)
        {
            // An amount that can't be read leaves the sentence as it was, and still has to be pointed out.
            _previewTimer.Start();
            return;
        }
        _draft = rule;
        _isDirty = true;
        SavedBar.IsOpen = false;
        _previewTimer.Start();
    }

    private string? Problem(AppRule rule)
    {
        if (rule.NeedsNewerApp)
            return "A newer version of the app made this rule. Update the app on this PC to use or change it. Until then it sorts nothing here.";
        if (AppRule.RegexProblem(rule.Regex) is { } regex)
            return regex;
        if ((FromBox.Text != "" && rule.AmountMin is null) || (ToBox.Text != "" && rule.AmountMax is null))
            return "Enter amounts as numbers.";
        return rule is { AmountMin: { } min, AmountMax: { } max } && min > max ? "The first amount is larger than the second." : null;
    }

    private async Task PreviewAsync()
    {
        if (_draft is not { } rule)
            return;
        var number = ++_previewNumber;
        var position = LedgerBuilder.InOrder(WithDraft(), rule.Kind).ToList().FindIndex(r => r.Id == rule.Id) + 1;
        PaneTitle.Text = _isNew ? "New rule" : $"Edit rule {position}";
        var problem = Problem(rule);
        AdvancedProblem.Text = problem ?? "";
        // A condition with no words would never hold, which nobody means.
        var hasEmptyWords = rule.Conditions.Any(c => c.Values.Count == 0);
        SaveButton.IsEnabled = problem is null && rule.HasConditions && !hasEmptyWords && !_needsCategory && rule.Name != "" && (_isNew || _isDirty);
        WordingBar.IsOpen = RuleAnalysis.NeedsOwnName(rule, Data.Tree);

        if (problem is not null || !rule.HasConditions || hasEmptyWords)
        {
            _draftStats = null;
            NeverBar.IsOpen = false;
            DiffBar.Severity = InfoBarSeverity.Informational;
            DiffBar.Message = problem ?? "Enter the words to look for to see which rows match.";
            PreviewCard.Visibility = MoreText.Visibility = Visibility.Collapsed;
            ShowCards();
            return;
        }

        var (input, rows, rules) = (Data.Input, Data.Rows, WithDraft());
        var preview = await Task.Run(() => RuleAnalysis.Preview(input, rows, rules, rule.Id));
        // Overtaken by a later edit.
        if (number != _previewNumber)
            return;

        _draftStats = preview.Stats;
        ShowCards();
        var blocker = preview.Stats.BlockedBy is { } id ? rules.FirstOrDefault(r => r.Id == id) : null;
        NeverBar.IsOpen = blocker is not null;
        if (blocker is not null)
        {
            NeverBar.Message = $"Never applies: rule '{blocker.Name}' above it already catches all these rows. Move above?";
            MoveAboveButton.Content = $"Move above '{blocker.Name}'";
        }
        DiffBar.Severity = blocker is null ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
        DiffBar.Message = DiffText(rule, preview, blocker);
        PreviewRows.ItemsSource = preview.Matches.Take(PreviewListed).Select(m => new PreviewRow(m.Before, m.After, rule.Kind)).ToList();
        PreviewCard.Visibility = Ui.Show(preview.Matches.Count > 0);
        var more = preview.Matches.Count - PreviewListed;
        MoreText.Text = more > 0 ? $"and {more:N0} more {(more == 1 ? "row" : "rows")}" : "";
        MoreText.Visibility = Ui.Show(more > 0);
    }

    private static string DiffText(AppRule rule, RulePreview preview, AppRule? blocker)
    {
        if (preview.Stats.Matches == 0)
            return "No row matches yet.";
        if (blocker is not null && preview.ChangedRows == 0)
            return $"Never applies: 0 rows change while it sits below {blocker.Name}";
        var from = string.Join(", ", preview.Changes.Take(4).Select(c => $"{c.Rows:N0} from {c.From}"));
        if (rule.Kind == RuleKind.Tag)
        {
            return $"This rule tags {Ui.Rows(preview.Stats.Applies)} {rule.Tag} · "
                + (preview.ChangedRows == 0 ? "no changes" : $"{Ui.Rows(preview.ChangedRows)} {(preview.ChangedRows == 1 ? "changes" : "change")}: {from}")
                + "\nTags you set by hand stay as they are.";
        }
        return preview.ChangedRows == 0 ? $"Matches {Ui.Rows(preview.Stats.Applies)} · no changes"
            : $"This rule changes {Ui.Rows(preview.ChangedRows)}: {from}";
    }

    // --------------------------------------------------------------------- actions

    private void OnAddCondition(object sender, RoutedEventArgs e)
    {
        AddConditionRow(new RuleCondition());
        _conditions[^1].Words.Focus(FocusState.Programmatic);
        Edited();
    }

    private async void OnAddName(object sender, RoutedEventArgs e)
    {
        if (await RowDialogs.OwnNameAsync() is not { } name)
            return;
        AddConditionRow(RuleAnalysis.OwnNameCondition(name));
        Edited();
    }

    private void OnMoveAbove(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } rule || _draftStats?.BlockedBy is not { } blockerId)
            return;
        var order = LedgerBuilder.InOrder(WithDraft(), rule.Kind).ToList();
        var blocker = order.FindIndex(r => r.Id == blockerId);
        // Halfway between the rule that takes its rows and the one above that.
        var above = blocker == 0 ? order[0].Order - 2 : order[blocker - 1].Order;
        _draft = rule with { Order = (above + order[blocker].Order) / 2 };
        _isDirty = true;
        _previewTimer.Start();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } rule || Problem(rule) is not null)
            return;
        var before = Data.Rows.ToDictionary(r => r.Id);
        (_isNew, _isDirty) = (false, false);
        _undo = Data.SaveRules([rule]);
        var changed = Data.Rows.Count(r => !before[r.Id].IsFiledLike(r));
        DeleteButton.Visibility = Visibility.Visible;
        SavedBar.Message = $"Saved. {Ui.Rows(changed)} updated.";
        SavedBar.IsOpen = true;
        Refresh();
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        SavedBar.IsOpen = false;
        if (_undo is not { } undo)
            return;
        _undo = null;
        var id = _draft?.Id;
        _draft = null;
        Data.Undo(undo);
        if (Data.Rules.FirstOrDefault(r => r.Id == id) is { } rule)
            Start(rule, isNew: false);
        Refresh();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        var id = _draft?.Id;
        _draft = null;
        _isDirty = _isNew = false;
        if (Data.Rules.FirstOrDefault(r => r.Id == id) is { } rule)
            Start(rule, isNew: false);
        Refresh();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } rule)
            return;
        _draft = null;
        _isDirty = false;
        var undo = Data.DeleteRule(rule.Id);
        Refresh();
        _undo = undo;
        SavedBar.Message = $"Deleted rule '{rule.Name}'.";
        SavedBar.IsOpen = true;
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        StartNew();
        Refresh();
        NameBox.Focus(FocusState.Programmatic);
        if (_cards.Count > 0)
            Cards.ScrollIntoView(_cards[0]);
    }

    private void OnCardClick(object sender, ItemClickEventArgs e)
    {
        var card = (RuleCard)e.ClickedItem;
        if (card.Rule.Id == _draft?.Id)
            return;
        Start(card.Rule, isNew: false);
        Refresh();
    }

    private void OnReordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        // A new rule isn't saved yet, so it keeps its place through its order alone.
        var ids = _cards.Select(c => c.Rule.Id).ToList();
        if (_isNew && _draft is not null)
            _draft = _draft with { Order = ids.IndexOf(_draft.Id) - 0.5 };
        var undo = Data.Reorder(ids);
        if (undo.IsEmpty)
            return;
        if (!_isNew && _draft is not null)
            _draft = _draft with { Order = ids.IndexOf(_draft.Id) };
        _undo = undo;
        SavedBar.Message = "Order saved.";
        SavedBar.IsOpen = true;
        Refresh();
    }

    private void OnKindChanged(object sender, RoutedEventArgs e)
    {
        _draft = null;
        _isNew = _isDirty = false;
        FromReviewBar.IsOpen = false;
        Refresh();
    }

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ShowCards();

    private void OnBackToReview(object sender, RoutedEventArgs e) => App.MainWindow.Go("review");

    // ------------------------------------------------------------------- sentences

    private void OnSentenceLoaded(object sender, RoutedEventArgs e) => ShowSentence((TextBlock)sender);

    // The list reuses its elements for other rules as it scrolls.
    private void OnSentenceContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) => ShowSentence((TextBlock)sender);

    private static void ShowSentence(TextBlock block)
    {
        if ((block.DataContext ?? block.Tag) is not RuleCard card)
            return;
        block.Inlines.Clear();
        foreach (var part in card.Sentence)
            block.Inlines.Add(new Run { Text = part.Text, FontWeight = part.IsToken ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step == "tags")
        {
            TagKind.IsChecked = true;
            OnKindChanged(this, new RoutedEventArgs());
        }
        else if (step == "save")
        {
            OnSave(this, new RoutedEventArgs());
        }
        else if (step == "never")
        {
            // A rule under a wider one that takes all its rows.
            var wide = LedgerBuilder.InOrder(Data.Rules, RuleKind.Category).First(r => r.Name == "Groceries");
            Start(new AppRule { Id = AppRule.NewId(), Name = "Lidl only", Order = wide.Order + 0.5, Direction = "out", CategoryId = wide.CategoryId, Conditions = [new RuleCondition { Field = RuleFields.Description, Values = ["LIDL"] }] }, isNew: true);
            Refresh();
        }
        else if (step == "wording")
        {
            Start(new AppRule { Id = AppRule.NewId(), Name = "Mobile payments to me", Order = Data.TopOrder(RuleKind.Category), CategoryId = CategoryTree.OwnAccounts, Conditions = [new RuleCondition { Field = RuleFields.Description, Op = RuleOps.Contains, Values = ["MOBILE PAYMENT"] }] }, isNew: true);
            Refresh();
        }
        await Task.Delay(900);
    }
#endif
}
