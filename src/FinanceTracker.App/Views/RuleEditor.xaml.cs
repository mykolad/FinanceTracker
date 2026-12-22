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

namespace FinanceTracker.App.Views;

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
        if (now == then && after.NeedsReview != before.NeedsReview)
            (Now, After) = ($"{now} → ", after.NeedsReview ? "needs your review" : "no review needed");
        Full = Now + After;
    }

    public string Date { get; }
    public string Description { get; }
    public string Amount { get; }
    public string Now { get; }
    public string After { get; }
    public string Full { get; }
}

/// <summary>A rule's conditions and where it files, with what it would change. Hosted by the card of the rule's category.</summary>
public sealed partial class RuleEditor : UserControl
{
    private const int PreviewListed = 5;
    private const string LeaveText = "Leave Uncategorized";

    private sealed record ConditionRow(Grid View, ComboBox Field, ComboBox Op, TextBox Words);

    private readonly List<ConditionRow> _conditions = [];
    private readonly DispatcherQueueTimer _previewTimer;
    private AppRule? _draft;
    private bool _isNew;
    private bool _isFilling;
    private bool _isDirty;

    // A new rule that hasn't been told where to file yet. Leaving rows Uncategorized has to be chosen.
    private bool _needsCategory;
    private int _previewNumber;
    private RuleStats? _draftStats;

    public RuleEditor()
    {
        InitializeComponent();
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
        // A closed bar still takes the space between its neighbours.
        foreach (var bar in new[] { NeverBar, WordingBar })
        {
            bar.Visibility = Ui.Show(bar.IsOpen);
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => bar.Visibility = Ui.Show(bar.IsOpen));
        }
        _previewTimer = DispatcherQueue.CreateTimer();
        _previewTimer.Interval = TimeSpan.FromMilliseconds(250);
        _previewTimer.IsRepeating = false;
        _previewTimer.Tick += async (_, _) => await PreviewAsync();
    }

    /// <summary>The rule was saved or deleted: what to say, and how to take it back.</summary>
    internal event Action<AppRule, string, UndoStep>? Done;

    internal event Action? Cancelled;

    private static Workspace Data => AppServices.Workspace;

    internal AppRule? Draft => _draft;

    internal bool IsNew => _isNew;

    /// <summary>Something is written that would be lost.</summary>
    internal bool IsUnsaved => _draft is not null && (_isNew || _isDirty || HasUnreadAmount);

    // Something is typed in an amount box that isn't in the rule, as it isn't a number.
    private bool HasUnreadAmount => (FromBox.Text != "" && _draft?.AmountMin is null) || (ToBox.Text != "" && _draft?.AmountMax is null);

    internal RuleEditorState? Save() => _draft is null ? null : new(_draft, _isNew, _isDirty || HasUnreadAmount, _needsCategory, FromBox.Text, ToBox.Text);

    internal void Restore(RuleEditorState state)
    {
        Start(state.Draft, state.IsNew);
        (_isDirty, _needsCategory) = (state.IsDirty, state.NeedsCategory);
        (FromBox.Text, ToBox.Text) = (state.From, state.To);
        Advanced.IsExpanded |= state.From + state.To != "";
        FileAs.EmptyText = _needsCategory ? "Choose a category" : LeaveText;
    }

    /// <summary>The data has changed. An edit in progress stays; a rule changed elsewhere is shown as it is now.</summary>
    internal void Refresh()
    {
        // Or the next edit would write the old conditions back.
        if (_draft is { } draft && !_isDirty && !_isNew && Data.Rules.FirstOrDefault(r => r.Id == draft.Id) is { } stored && !stored.SameAs(draft))
            Start(stored, isNew: false);
        _previewTimer.Start();
    }

    /// <summary>The rule got another place in the order while it was being changed.</summary>
    internal void MoveTo(double order) => _draft = _draft is null ? null : _draft with { Order = order };

    internal void FocusName() => NameBox.Focus(FocusState.Programmatic);

    private List<AppRule> WithDraft() =>
        _draft is null ? Data.Rules.ToList() : [.. Data.Rules.Where(r => r.Id != _draft.Id), _draft];

    // ------------------------------------------------------------------ the editor

    /// <summary>Shows a rule. One that isn't new is as saved until something is changed.</summary>
    internal void Start(AppRule rule, bool isNew)
    {
        (_draft, _isNew, _isDirty, _draftStats) = (rule, isNew, false, null);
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
        _previewTimer.Start();
    }

    private string? Problem(AppRule rule)
    {
        if (rule.NeedsNewerApp)
            return "A newer version of the app made this rule. Update the app on this PC to use or change it. Until then it sorts nothing here.";
        if (AppRule.RegexProblem(rule.Regex) is { } regex)
            return regex;
        // Taken back by Undo, or deleted on another PC, while the rule was open.
        if (rule is { Kind: RuleKind.Category, CategoryId: { } target } && Data.Tree.Leaf(target) is null)
            return "The category it files into isn't there any more. Choose another one.";
        if ((FromBox.Text != "" && rule.AmountMin is null) || (ToBox.Text != "" && rule.AmountMax is null))
            return "Enter amounts as numbers.";
        return rule is { AmountMin: { } min, AmountMax: { } max } && min > max ? "The first amount is larger than the second." : null;
    }

    private async Task PreviewAsync()
    {
        if (_draft is not { } rule || App.MainWindow.IsClosed)
            return;
        var number = ++_previewNumber;
        PaneTitle.Text = _isNew ? "New rule" : "Edit rule";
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
            return;
        }

        var (input, rows, rules) = (Data.Input, Data.Rows, WithDraft());
        var preview = await Task.Run(() => RuleAnalysis.Preview(input, rows, rules, rule.Id));
        // Overtaken by a later edit, or the app was closed meanwhile.
        if (number != _previewNumber || App.MainWindow.IsClosed)
            return;

        _draftStats = preview.Stats;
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
        if (await RowDialogs.OwnNamesAsync() is not { } names)
            return;
        AddConditionRow(RuleAnalysis.OwnNameCondition(names));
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
        var undo = Data.SaveRules([rule]);
        var changed = Data.Rows.Count(r => !before[r.Id].IsFiledLike(r));
        Done?.Invoke(rule, $"Saved. {Ui.Rows(changed)} updated.", undo);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Cancelled?.Invoke();

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_draft is not { } rule || !await Question.DeleteRule.AskAsync($"Delete the rule '{rule.Name}'?", "Payments it files go back to what other rules, or your earlier choices, say. What you filed yourself stays.", "Delete"))
            return;
        _isDirty = _isNew = false;
        Done?.Invoke(rule, $"Deleted rule '{rule.Name}'.", Data.DeleteRule(rule.Id));
    }

#if DEBUG
    internal void DebugSave() => OnSave(this, new RoutedEventArgs());
#endif
}
