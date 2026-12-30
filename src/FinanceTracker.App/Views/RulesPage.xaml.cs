using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI.Text;

namespace FinanceTracker.App.Views;

/// <summary>What the Rules page should open on.</summary>
/// <param name="RuleId">A rule whose category to show.</param>
/// <param name="FromRow">A row of Review to make a new rule from.</param>
internal sealed record RulesRequest(string? RuleId = null, LedgerRow? FromRow = null);

/// <summary>A rule being made or changed, as it was left.</summary>
/// <param name="NeedsCategory">It is new, and where it files hasn't been chosen yet.</param>
/// <param name="From">The amounts as they were typed, with <paramref name="To"/>: one that can't be read isn't in the draft.</param>
internal sealed record RuleEditorState(AppRule Draft, bool IsNew, bool IsDirty, bool NeedsCategory, string From, string To);

/// <summary>A rule in the order the rules are checked.</summary>
public sealed class OrderedRule
{
    private const int NamesShown = 3;

    internal OrderedRule(AppRule rule, int number, RuleStats? stats, int? blocker)
    {
        var tree = AppServices.Workspace.Tree;
        Rule = rule;
        Number = $"{number}";
        // Enough of it to know the rule by, with room left for where it files.
        var names = RuleChip.Of(rule, tree, Money.Base).Select(c => c.Label).ToList();
        Label = string.Join(", ", names.Take(NamesShown)) + (names.Count > NamesShown ? $" and {names.Count - NamesShown} more" : "");
        Target = " → " + (rule.Kind == RuleKind.Tag ? rule.Tag : tree.Leaf(rule.CategoryId) is { } leaf ? tree.ShortPath(leaf.Id) : $"leave {Categorizer.UncategorizedCategory}");
        Sentence = string.Concat(RuleText.Sentence(rule, tree, Money.Base).Select(p => p.Text));
        Rows = Ui.Rows(stats?.Applies ?? 0);
        if (blocker is null)
            return;
        Problem = $"Never applies: rule {blocker} above already catches these payments.";
        MoveText = $"Move above rule {blocker}";
    }

    internal AppRule Rule { get; }
    public string Number { get; }
    public string Label { get; }
    public string Target { get; }
    public string Sentence { get; }
    public string Rows { get; }
    public string Problem { get; } = "";
    public string MoveText { get; } = "";
    public Visibility HasProblem => Ui.Show(Problem != "");
    public override string ToString() => $"Rule {Number}. {Sentence}. {Rows}. {Problem}";
}

public sealed partial class RulesPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private const int PreviewListed = 3;
    private const string NewRule = "new", Open = "open", TagGroup = "tag:";

    /// <summary>A change to a group that is shown before it is saved.</summary>
    private sealed record Pending(Change Change, string Title, IReadOnlyList<(LedgerRow Before, LedgerRow After)> Rows);

    /// <summary>What the user asked for, from the click until it is saved or dropped.</summary>
    /// <param name="Rules">All rules as they would be.</param>
    /// <param name="Added">How to take a category out again that was added for this.</param>
    private sealed record Change(string Group, List<AppRule> Rules, Func<IReadOnlyList<(LedgerRow Before, LedgerRow After)>, string> Title, Func<UndoStep> Save, string SavedText,
        RuleChip? Removed = null, UndoStep? Added = null, string? AddedId = null)
    {
        /// <summary>The rules it was asked for with.</summary>
        public IReadOnlyList<AppRule> From { get; } = Data.Rules.ToList();
    }

    /// <summary>The rules that file into one category, or give one tag.</summary>
    private sealed record Group(string Key, string Section, string Title, string? CategoryId, string? Tag, IReadOnlyList<AppRule> Rules);

    private readonly RuleEditor _editor = new();
    private readonly ObservableCollection<OrderedRule> _ordered = [];
    private Dictionary<string, RuleStats> _stats = [];

    // Which group shows its conditions, the rule being edited in it, where a merchant is being added, and the group that was asked for.
    private string? _openGroup, _editedId, _addingTo, _asked;
    private string _adding = "";

    // What was asked for, and what it does once that is worked out. While it is worked out again, the old answer is still shown.
    private Change? _change;
    private Pending? _pending;
    private bool _isWorking;
    private Button? _savePreview;
    private (string Group, string Text)? _saved;
    private UndoStep? _undo, _undoFiles;
    private int _previewNumber;
    private readonly HashSet<string> _shownGroups = [];

    public RulesPage()
    {
        InitializeComponent();
        // The box tells of its text a moment later. On a page that was left by then, that fails.
        Unloaded += (_, _) => SearchBox.TextChanged -= OnSearchChanged;
        Ordered.ItemsSource = _ordered;
        // A closed bar still takes the space between its neighbours.
        foreach (var bar in new[] { FromReviewBar, DoneBar, OrderBar, FilesBar })
        {
            bar.Visibility = Visibility.Collapsed;
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => bar.Visibility = Ui.Show(bar.IsOpen));
        }
        _editor.Done += (rule, text, undo) =>
        {
            (_editedId, _openGroup, _undo) = (null, null, undo);
            FromReviewBar.IsOpen = false;
            _saved = (KeyOf(rule), text);
            Data.Describe(undo, text.StartsWith("Saved", StringComparison.Ordinal) ? $"Saved the rule '{rule.Name}'" : text);
            Refresh();
            ScrollTo(KeyOf(rule));
        };
        _editor.Cancelled += () =>
        {
            (_editedId, _openGroup) = (null, null);
            FromReviewBar.IsOpen = false;
            Refresh();
        };
        Data.Changed += OnDataChanged;
        Data.Undone += OnUndone;
        Data.Expired += OnUndone;
        Unloaded += (_, _) => StopListening();
    }

    private static Workspace Data => AppServices.Workspace;

    private RuleKind OrderedKind => TagKind.IsChecked == true ? RuleKind.Tag : RuleKind.Category;

    private bool IsOrdering => OrderView.Visibility == Visibility.Visible;

    private static string KeyOf(AppRule rule) => rule.Kind == RuleKind.Tag ? TagGroup + rule.Tag : Data.Tree.Leaf(rule.CategoryId)?.Id ?? Open;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var request = e.Parameter as RulesRequest ?? new RulesRequest();
        if (request.FromRow is { } row)
        {
            var start = RuleAnalysis.FromRow(row, Data.TopOrder(RuleKind.Category), learned: false);
            Edit(start is null ? GenericFromRow(row) : Data.GoesByText(row) ? RuleAnalysis.WithDescription(start, row.Tx) : start, isNew: true);
            FromReviewBar.Title = $"New rule from {Merchant.Text(row.Tx)}, {Ui.ShortDate(row.Tx.Date)}";
            FromReviewBar.IsOpen = true;
        }
        else if (Data.Rules.FirstOrDefault(r => r.Id == request.RuleId) is { } rule)
        {
            _asked = KeyOf(rule);
        }
        Refresh();
        if (_asked is { } asked)
            Loaded += (_, _) => ScrollTo(asked);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // Unloaded comes a moment later, and until then a page that was left would be filled again out of sight, which fails.
        // Before the preview, as dropping it can take back a category.
        StopListening();
        DropPreview();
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

    // ------------------------------------------------------------------- view state

    private sealed record ViewState(string Search, bool IsOrdering, bool IsTagKind, string? Asked, string? OpenGroup, RuleEditorState? Editor, string? AddingTo, string Adding);

    public bool HasUnsaved => _change is not null || _pending is not null;

    public string SaveViewState() => ViewStates.Write(new ViewState(SearchBox.Text, IsOrdering, TagKind.IsChecked == true, _asked, _openGroup, _editedId is null ? null : _editor.Save(), _addingTo, _adding));

    public YearMonth ShownMonth => AppServices.Month;

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is not { } view)
            return;
        (SearchBox.Text, _asked, _openGroup, _addingTo, _adding) = (view.Search, view.Asked, view.OpenGroup, view.AddingTo, view.Adding);
        TagKind.IsChecked = view.IsTagKind;
        CategoryKind.IsChecked = !view.IsTagKind;
        // An unfinished edit, unless its rule is gone by now.
        if (view.Editor is { } editor && (editor.IsNew || Data.Rules.Any(r => r.Id == editor.Draft.Id)))
        {
            _editedId = editor.Draft.Id;
            if (editor.IsNew || editor.IsDirty)
            {
                _editor.Restore(editor);
            }
            else
            {
                // Only looked at: it can have been changed since, so it is shown as it is now.
                var stored = Data.Rules.First(r => r.Id == _editedId);
                _editor.Start(stored, isNew: false);
                _openGroup = KeyOf(stored);
            }
        }
        ShowOrder(view.IsOrdering);
        Refresh();
    }

    // ------------------------------------------------------------------------ list

    private void OnDataChanged(object? sender, EventArgs e)
    {
        if (_editedId is not null && !_editor.IsNew && Data.Rules.All(r => r.Id != _editedId))
        {
            // Saving it would bring back what was deleted.
            var wasUnsaved = _editor.IsUnsaved;
            (_editedId, _openGroup) = (null, null);
            Refresh();
            if (wasUnsaved)
                _ = Ui.MessageAsync("Rule deleted", "The rule you were changing was deleted, so your changes to it are gone.");
            return;
        }
        // Suggestions come in one after another while the AI works, and building the cards takes the cursor out of a box.
        if (_editedId is not null || _addingTo is not null)
        {
            // The cards are built again once that is finished.
            if (_editedId is not null)
                _editor.Refresh();
            return;
        }
        // A preview made from the old data would say the wrong rows, so it is made again. With other rules, such as
        // from another PC, the change itself may no longer be what the user meant.
        if (_change is { } change && HasSameRules(change.From))
        {
            _ = PreviewAsync(change);
            return;
        }
        DropPreview();
        Refresh();
    }

    private void Refresh()
    {
        _stats = RuleAnalysis.Analyse(Data.Rows, Data.Tree, Data.Rules, RuleKind.Category);
        foreach (var (id, stats) in RuleAnalysis.Analyse(Data.Rows, Data.Tree, Data.Rules, RuleKind.Tag))
            _stats[id] = stats;
        if (_editedId is not null && !_editor.IsNew && Data.Rules.All(r => r.Id != _editedId))
            _editedId = null;
        if (IsOrdering)
            ShowOrdered();
        else
            ShowGroups();
        ShowDone();
    }

    // Above the list when the group it is about isn't in view, so that Undo always is.
    private void ShowDone()
    {
        DoneBar.IsOpen = _saved is { } saved && (IsOrdering || !_shownGroups.Contains(saved.Group));
        DoneBar.Message = _saved?.Text ?? "";
    }

    private static List<Group> GroupsNow()
    {
        var tree = Data.Tree;
        var rules = LedgerBuilder.InOrder(Data.Rules, RuleKind.Category).ToLookup(KeyOf);
        // Where most of the money goes first.
        var groups = new[] { CategoryTree.Spending, CategoryTree.Income, CategoryTree.Investments, CategoryTree.Transfers }
            .SelectMany(s => tree.LeavesUnder(s).Where(l => rules.Contains(l.Id)).Select(l => new Group(l.Id, tree.Find(s)!.Name, tree.PathInSection(l.Id), l.Id, null, rules[l.Id].ToList()))).ToList();
        if (rules.Contains(Open))
            groups.Add(new Group(Open, Categorizer.UncategorizedCategory, "Left Uncategorized, for you to decide each time", null, null, rules[Open].ToList()));
        if (Data.SharesCosts)
            groups.AddRange(LedgerBuilder.InOrder(Data.Rules, RuleKind.Tag).GroupBy(r => r.Tag).OrderByDescending(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Group(TagGroup + g.Key, "Shared and Private", $"Always {g.Key ?? "untagged"}, whatever the category", null, g.Key, g.ToList())));
        return groups;
    }

    private void ShowGroups()
    {
        // It is in one of the cards that are about to go.
        PutEditor(null);
        Groups.Children.Clear();
        _shownGroups.Clear();
        if (_editedId is not null && _editor.IsNew)
            PutEditor(Groups);
        var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rowsOf = Data.Rows.ToLookup(r => r.RuleId);
        var section = "";
        foreach (var group in GroupsNow())
        {
            var chips = group.Rules.Select(r => (Rule: r, Chips: RuleChip.Of(r, Data.Tree, Money.Base))).ToList();
            if (!words.All(w => group.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || chips.Any(c => c.Rule.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || c.Chips.Any(x => x.Label.Contains(w, StringComparison.CurrentCultureIgnoreCase)))))
                continue;
            if (group.Section != section)
            {
                section = group.Section;
                var title = Ui.Text(section, "BodyStrongTextBlockStyle");
                title.Margin = new Thickness(0, Groups.Children.Count == 0 ? 0 : 12, 0, 0);
                AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                Groups.Children.Add(title);
            }
            Groups.Children.Add(Card(group, chips, rowsOf));
            _shownGroups.Add(group.Key);
        }
        if (section == "")
            Groups.Children.Add(Ui.Text(words.Length == 0 ? "No rules yet. Choose a category in Transactions, and the app offers to make one."
                : $"No rule for “{SearchBox.Text.Trim()}”. Add it to a category with “Add merchant”, or file one of its payments in Transactions.", "MutedTextStyle"));
    }

    private Panel? _editorIn;

    // It can only be in one place. Where it is is remembered, and not asked of its Parent: the click test once found it still in a card after that.
    private void PutEditor(Panel? into)
    {
        _editorIn?.Children.Remove(_editor);
        _editorIn = into;
        into?.Children.Add(_editor);
    }

    private Border Card(Group group, List<(AppRule Rule, IReadOnlyList<RuleChip> Chips)> chips, ILookup<string, LedgerRow> rowsOf)
    {
        var rows = group.Rules.Sum(r => _stats.GetValueOrDefault(r.Id)?.Applies ?? 0);
        var isTag = group.Tag is not null || group.Key.StartsWith(TagGroup, StringComparison.Ordinal);
        var usual = !isTag && group.CategoryId is { } leaf && Data.SharesCosts && Data.Tree.SectionOf(leaf) == CategoryTree.Spending ? Data.Tree.DefaultTag(leaf) : null;

        var head = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var title = Ui.Text(group.Title, "BodyStrongTextBlockStyle");
        title.VerticalAlignment = VerticalAlignment.Center;
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (usual is not null)
            meta.Children.Add(new ContentControl { Content = new TagLabel { Text = usual, FontSize = 12 }, Style = null, IsTabStop = false });
        meta.Children.Add(Ui.Text(usual is null ? Ui.Rows(rows) : $"· {Ui.Rows(rows)}", "MutedCaptionStyle"));
        Grid.SetColumn(meta, 1);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Grid.SetColumn(buttons, 2);
        if (!isTag)
            buttons.Children.Add(Small("Change category", $"File {(rows == 1 ? "this row" : $"these {Ui.Rows(rows)}")} and later payments of {(group.Rules.Count == 1 ? "this rule" : "these rules")} somewhere else.", b => ChangeCategory(group, b)));
        buttons.Children.Add(Small(_openGroup == group.Key ? "Close conditions" : "Edit conditions", "Words, amounts, accounts and direction the rules look for.", _ => ToggleConditions(group)));
        var delete = new Button { Style = Ui.Style("IconButtonStyle"), Height = 28, Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 } };
        AutomationProperties.SetName(delete, $"Delete the rules of {group.Title}");
        ToolTipService.SetToolTip(delete, $"Delete {(group.Rules.Count == 1 ? "this rule" : $"these {group.Rules.Count} rules")}. The category stays.");
        delete.Click += (_, _) => _ = DeleteGroupAsync(group, rows);
        buttons.Children.Add(delete);
        head.Children.Add(title);
        head.Children.Add(meta);
        head.Children.Add(buttons);

        var content = new StackPanel { Spacing = 10, Children = { head } };
        var panel = new WrapPanel();
        foreach (var (rule, ofRule) in chips)
            foreach (var chip in ofRule)
                panel.Children.Add(Chip(group, rule, chip, rowsOf[rule.Id]));
        if (!isTag && group.Key != Open)
            panel.Children.Add(Add(group));
        content.Children.Add(panel);

        if (group.Rules.FirstOrDefault(r => RuleAnalysis.NeedsOwnName(r, Data.Tree)) is { } generic)
            content.Children.Add(Warning(group, generic));
        if (_openGroup == group.Key)
            AddConditions(content, group);
        if (_pending is { } pending && pending.Change.Group == group.Key)
            content.Children.Add(Preview(pending));
        if (_saved is { } saved && saved.Group == group.Key)
            content.Children.Add(SavedBar(saved.Text));

        var card = new Border { Child = content, Tag = group.Key, Style = Ui.Style(_asked == group.Key ? "SelectedRuleCardStyle" : "RuleCardStyle") };
        card.Padding = _asked == group.Key ? new Thickness(15, 11, 11, 11) : new Thickness(16, 12, 12, 12);
        AutomationProperties.SetName(card, $"{group.Title}, {Ui.Rows(rows)}");
        return card;
    }

    private static Button Small(string text, string tip, Action<Button> click)
    {
        var button = new Button { Content = text, FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => click(button);
        return button;
    }

    private Border Chip(Group group, AppRule rule, RuleChip chip, IEnumerable<LedgerRow> rows)
    {
        var isGone = _pending?.Change.Removed == chip;
        var stats = _stats.GetValueOrDefault(rule.Id);
        var isWarned = rule.NeedsNewerApp || stats is { NeverApplies: true } || RuleAnalysis.NeedsOwnName(rule, Data.Tree);
        var matcher = new RuleMatcher();
        var only = chip.Word is null ? null : new CompiledRule(chip.Only(rule));
        var count = rule.Kind == RuleKind.Tag || only is null ? stats?.Applies ?? 0
            : rows.Count(r => only.Matches(matcher, r.Tx, Data.Tree, null) || only.MatchesRefund(matcher, r.Tx, Data.Tree, null));

        var text = new TextBlock { Text = chip.Label, FontSize = 13, MaxWidth = 560, TextTrimming = TextTrimming.CharacterEllipsis };
        if (chip.Word is null)
            text.FontStyle = FontStyle.Italic;
        if (isGone)
            text.TextDecorations = TextDecorations.Strikethrough;
        var name = new Button { Content = text, Background = null, BorderThickness = new Thickness(0), Padding = new Thickness(12, 4, 4, 5), CornerRadius = new CornerRadius(14) };
        name.Click += (_, _) => Edit(rule, isNew: false);
        ToolTipService.SetToolTip(name, (rule.NeedsNewerApp ? "A newer version of the app made this rule. Update the app on this PC to use it."
            : stats is { NeverApplies: true } ? $"Never applies: {NameOfBlocker(stats)} above already catches these payments. See Reorder."
            : $"{string.Concat(RuleText.Sentence(rule, Data.Tree, Money.Base).Select(p => p.Text))}. {Ui.Rows(count)}.") + " Click to edit.");
        var remove = new Button { Background = null, BorderThickness = new Thickness(0), Padding = new Thickness(6, 6, 10, 6), CornerRadius = new CornerRadius(14), Content = new FontIcon { Glyph = "\uE711", FontSize = 9 }, IsEnabled = !isGone, VerticalAlignment = VerticalAlignment.Stretch };
        AutomationProperties.SetName(remove, $"Remove {chip.Label}");
        ToolTipService.SetToolTip(remove, $"Remove {chip.Label}. You see what changes before it is saved.");
        remove.Click += (_, _) => _ = RemoveAsync(group, rule, chip);
        return new Border
        {
            Style = Ui.Style(isWarned ? "CautionChipStyle" : "ChipStyle"),
            Opacity = isGone ? 0.6 : 1,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, remove } },
        };
    }

    private static string NameOfBlocker(RuleStats stats) =>
        Data.Rules.FirstOrDefault(r => r.Id == stats.BlockedBy) is { } blocker ? $"the rule '{blocker.Name}'" : "a rule";

    // ---------------------------------------------------------------- a new merchant

    private UIElement Add(Group group)
    {
        if (_addingTo != group.Key)
        {
            var open = new Button { Content = "+ Add merchant", FontSize = 13, Padding = new Thickness(12, 4, 12, 5), CornerRadius = new CornerRadius(14) };
            ToolTipService.SetToolTip(open, $"File payments with a name you type under {group.Title}.");
            open.Click += (_, _) =>
            {
                DropPreview();
                (_addingTo, _adding, _saved) = (group.Key, "", null);
                Refresh();
            };
            return open;
        }
        var box = new TextBox { Text = _adding, PlaceholderText = "Name, or a part of it", Width = 220 };
        AutomationProperties.SetName(box, $"Merchant to file under {group.Title}");
        var add = new Button { Content = "Add", IsEnabled = _adding.Trim().Length > 2 };
        var cancel = new Button { Content = "Cancel" };
        box.TextChanged += (_, _) =>
        {
            _adding = box.Text;
            add.IsEnabled = _adding.Trim().Length > 2;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && add.IsEnabled)
            {
                e.Handled = true;
                _ = AddAsync(group);
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
        add.Click += (_, _) => _ = AddAsync(group);
        cancel.Click += (_, _) => Close();
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { box, add, cancel } };

        void Close()
        {
            _addingTo = null;
            Refresh();
        }
    }

    private async Task AddAsync(Group group)
    {
        var rule = RuleChip.RuleFor(_adding.Trim(), group.CategoryId, Data.Tree, Data.TopOrder(RuleKind.Category));
        _addingTo = null;
        await PreviewAsync(new Change(group.Key, [.. Data.Rules, rule with { ChangedAt = AppRule.JustNow }],
            changes => changes.Count == 0 ? $"Adding {rule.Name}: no payment has that name yet, so nothing changes now." : $"Adding {rule.Name}: {Ui.Rows(changes.Count)} {(changes.Count == 1 ? "moves" : "move")} to {group.Title}.",
            () => Data.SaveRules([rule]), $"{rule.Name} added."));
    }

    // ------------------------------------------------------------- changes to a group

    private async Task RemoveAsync(Group group, AppRule rule, RuleChip chip)
    {
        // The card can be older than the rule: while something is being typed the cards stay as they are.
        if (!Data.Rules.Contains(rule))
        {
            (_editedId, _addingTo) = (null, null);
            Refresh();
            return;
        }
        var rest = chip.Without(rule);
        var rules = Data.Rules.Where(r => r.Id != rule.Id).Concat(rest is null ? [] : [rest]).ToList();
        await PreviewAsync(new Change(group.Key, rules, changes =>
            {
                var open = changes.Count(c => c.After.NeedsReview && !c.Before.NeedsReview);
                var elsewhere = changes.Count - open;
                return changes.Count == 0 ? $"Removing {chip.Label}: no row changes."
                    : $"Removing {chip.Label}: " + string.Join(", and ", new[]
                    {
                        open == 0 ? "" : $"{Ui.Rows(open)} {(open == 1 ? "goes" : "go")} back to Needs review",
                        elsewhere == 0 ? "" : $"{Ui.Rows(elsewhere)} {(elsewhere == 1 ? "is" : "are")} filed by other rules or your earlier choices",
                    }.Where(t => t != "")) + ".";
            },
            () => Data.TrimRules(rest is null ? [] : [rest], rest is null ? [rule.Id] : []), $"{chip.Label} removed.", chip));
    }

    private void ChangeCategory(Group group, FrameworkElement anchor) =>
        CategoryPicker.Show(anchor, group.CategoryId, new PickerOptions(AllowUncategorized: true), (id, added) =>
        {
            if (id == group.CategoryId)
                return;
            if (IsOutdated(group))
            {
                if (added is not null)
                    Data.UndoUnlessUsed(added);
                Refresh();
                return;
            }
            var moved = group.Rules.Select(r => r with { CategoryId = id, ChangedAt = AppRule.JustNow }).ToList();
            var ids = moved.Select(r => r.Id).ToHashSet();
            var place = id is null ? Categorizer.UncategorizedCategory : Data.Tree.ShortPath(id);
            // Chosen again: it was added for the change that this one replaces.
            if (added is null && id is not null && _change is { } replaced && replaced.AddedId == id)
                added = replaced.Added;
            _ = PreviewAsync(new Change(group.Key, [.. Data.Rules.Where(r => !ids.Contains(r.Id)), .. moved],
                changes => $"{Ui.Rows(changes.Count)} {(changes.Count == 1 ? "moves" : "move")} from {group.Title} to {place}.",
                () => Data.After(added, () => Data.SaveRules(moved)), $"Moved to {place}.", Added: added, AddedId: added is null ? null : id));
        });

    // A sync changed or deleted one of its rules after the card was made.
    private static bool IsOutdated(Group group) => !group.Rules.All(Data.Rules.Contains);

    private async Task DeleteGroupAsync(Group group, int rows)
    {
        var many = group.Rules.Count == 1 ? "the rule" : $"{group.Rules.Count} rules";
        if (!await Question.DeleteRule.AskAsync($"Delete {many} of {group.Title}?",
                $"{Ui.Rows(rows)} {(rows == 1 ? "is" : "are")} filed by {(group.Rules.Count == 1 ? "it" : "them")} now. {(rows == 1 ? "It goes" : "They go")} back to what other rules, or your earlier choices, say. What you filed yourself stays, and so does the category.", "Delete"))
            return;
        if (IsOutdated(group))
        {
            Refresh();
            return;
        }
        DropPreview();
        _undo = Data.TrimRules([], group.Rules.Select(r => r.Id));
        _saved = (group.Key, $"Deleted {many} of {group.Title}.");
        Data.Describe(_undo, _saved.Value.Text);
        Refresh();
    }

    // The user went on to something else. Also one that is being worked out right now must not appear any more.
    private void DropPreview(Change? next = null)
    {
        var dropped = _change;
        ForgetPreview();
        // A category that was added for it goes too, unless something uses it by now.
        if (dropped is { Added: { } added, AddedId: { } id } && next?.AddedId != id)
            Data.UndoUnlessUsed(added);
    }

    private void ForgetPreview()
    {
        (_change, _pending, _isWorking) = (null, null, false);
        _previewNumber++;
    }

    private void SavePreview(Pending pending)
    {
        // Not while it is being worked out again: the rows shown are no longer the ones it would change.
        if (_isWorking || _pending != pending)
            return;
        ForgetPreview();
        _saved = (pending.Change.Group, pending.Change.SavedText + (pending.Rows.Count == 0 ? "" : $" {Ui.Rows(pending.Rows.Count)} updated."));
        var title = GroupsNow().FirstOrDefault(g => g.Key == pending.Change.Group)?.Title ?? "Rules";
        _undo = Data.Describe(pending.Change.Save(), $"{title}: {pending.Change.SavedText}");
        Refresh();
    }

    // Works out what a change does and shows that in the group, with Save.
    private async Task PreviewAsync(Change change)
    {
        (_saved, _openGroup, _editedId, _addingTo) = (null, null, null, null);
        if (_change is not null && _change != change)
        {
            DropPreview(change);
            Refresh();
        }
        var number = ++_previewNumber;
        (_change, _isWorking) = (change, true);
        _savePreview?.IsEnabled = false;
        var (input, rows) = (Data.Input, Data.Rows);
        var changes = await Task.Run(() => RuleAnalysis.Changes(input, rows, change.Rules));
        if (number != _previewNumber)
            return;
        if (!ReferenceEquals(input, Data.Input))
        {
            // Something came in while it was worked out.
            if (HasSameRules(change.From))
            {
                await PreviewAsync(change);
                return;
            }
            DropPreview();
            Refresh();
            return;
        }
        (_pending, _isWorking) = (new Pending(change, change.Title(changes), changes), false);
        Refresh();
    }

    // A rule that is saved, here or by a sync, is another object from then on.
    private static bool HasSameRules(IReadOnlyList<AppRule> rules) => Data.Rules.Count == rules.Count && Data.Rules.All(rules.Contains);

    private Border Preview(Pending pending)
    {
        var kind = pending.Change.Group.StartsWith(TagGroup, StringComparison.Ordinal) ? RuleKind.Tag : RuleKind.Category;
        var lines = new StackPanel();
        foreach (var (before, after) in pending.Rows.Take(PreviewListed))
        {
            var row = new PreviewRow(before, after, kind);
            var line = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(72) }, new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(96) }, new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) } } };
            var place = Ui.Text("", "CaptionTextBlockStyle");
            place.Inlines.Add(new Run { Text = row.Now });
            place.Inlines.Add(new Run { Text = row.After, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            TextBlock[] cells = [Ui.Text(row.Date, "MutedCaptionStyle"), Ui.Text(row.Description), Ui.Text(row.Amount, "FigureStyle"), place];
            for (var i = 0; i < cells.Length; i++)
            {
                (cells[i].TextWrapping, cells[i].TextTrimming, cells[i].VerticalAlignment) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, VerticalAlignment.Center);
                Grid.SetColumn(cells[i], i);
                line.Children.Add(cells[i]);
            }
            lines.Children.Add(line);
        }
        var save = _savePreview = new Button { Content = "Save", Style = Ui.Style("AccentButtonStyle"), IsEnabled = !_isWorking };
        save.Click += (_, _) => SavePreview(pending);
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) =>
        {
            DropPreview();
            Refresh();
        };
        var panel = new StackPanel { Spacing = 8, Children = { Ui.Text(pending.Title, "BodyStrongTextBlockStyle"), lines } };
        if (pending.Rows.Count > PreviewListed)
            panel.Children.Add(Ui.Text($"and {Ui.Rows(pending.Rows.Count - PreviewListed)} more", "MutedCaptionStyle"));
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } });
        AutomationProperties.SetLiveSetting(panel, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        return new Border { Style = Ui.Style("MonoBoxStyle"), Padding = new Thickness(14, 12, 14, 12), Child = panel };
    }

    private InfoBar SavedBar(string text)
    {
        var undo = new Button { Content = "Undo" };
        undo.Click += OnUndo;
        var bar = new InfoBar { IsOpen = true, Severity = InfoBarSeverity.Success, Message = text, ActionButton = undo };
        bar.Closed += (_, _) => _saved = null;
        return bar;
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        if (_undo is { } undo)
            App.MainWindow.TakeBack(undo);
    }

    private void StopListening()
    {
        Data.Changed -= OnDataChanged;
        Data.Undone -= OnUndone;
        Data.Expired -= OnUndone;
    }

    // By the button here or the one at the top of the window.
    private void OnUndone(UndoStep step)
    {
        // The category that a change still being looked at would file into.
        if (_change?.Added == step)
            ForgetPreview();
        if (step == _undo)
            (_undo, _saved, DoneBar.IsOpen) = (null, null, false);
        if (step == _undoFiles)
            (_undoFiles, FilesBar.IsOpen) = (null, false);
        // The order may be what was taken back.
        if (Data.Rules.FirstOrDefault(r => r.Id == _editedId) is { } edited)
            _editor.MoveTo(edited.Order);
        Refresh();
    }

    private InfoBar Warning(Group group, AppRule rule)
    {
        // The open editor has a button of its own for this, which keeps what is being changed there.
        var add = new Button { Content = "Add your name", IsEnabled = _editedId != rule.Id };
        add.Click += async (_, _) =>
        {
            if (await RowDialogs.OwnNamesAsync() is not { } names)
                return;
            if (IsOutdated(group))
            {
                Refresh();
                return;
            }
            _undo = Data.SaveRules([rule with { Conditions = [.. rule.Conditions, RuleAnalysis.OwnNameCondition(names)] }]);
            Data.Describe(_undo, $"Added your name to the rule '{rule.Name}'");
            _saved = (group.Key, $"Now only payments to your own name match: {Ui.Rows(RuleAnalysis.Analyse(Data.Rows, Data.Tree, Data.Rules, RuleKind.Category)[rule.Id].Applies)}.");
            Refresh();
        };
        var wording = rule.Conditions.SelectMany(c => c.Values).FirstOrDefault(BankWording.IsGeneric);
        return new InfoBar
        {
            IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, ActionButton = add,
            Message = $"Banks use “{wording}” for payments to other people too. Add your name so only transfers to your own accounts match.",
        };
    }

    // ------------------------------------------------------------------- conditions

    private void ToggleConditions(Group group)
    {
        var isOpen = _openGroup == group.Key;
        DropPreview();
        (_openGroup, _saved, _editedId) = (isOpen ? null : group.Key, null, null);
        // One rule is all there is to choose from.
        if (!isOpen && group.Rules is [var only])
            Edit(only, isNew: false);
        else
            Refresh();
    }

    private void Edit(AppRule rule, bool isNew)
    {
        if (!isNew)
        {
            // As it is now: the card that was clicked can be older.
            if (Data.Rules.FirstOrDefault(r => r.Id == rule.Id) is not { } current)
            {
                Refresh();
                return;
            }
            rule = current;
        }
        // Asked for again while it is open: what has been changed in it stays.
        if (isNew || _editedId != rule.Id)
            _editor.Start(rule, isNew);
        DropPreview();
        (_editedId, _openGroup, _saved, _addingTo) = (rule.Id, isNew ? NewRule : KeyOf(rule), null, null);
        Refresh();
    }

    private void AddConditions(StackPanel content, Group group)
    {
        if (group.Rules.Count > 1)
            content.Children.Add(Ui.Text("Conditions · a payment is filed here if any line matches", "MutedCaptionStyle"));
        foreach (var rule in group.Rules)
        {
            if (rule.Id == _editedId)
            {
                PutEditor(content);
                continue;
            }
            if (group.Rules.Count == 1)
                continue;
            var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            var text = Ui.Text("When " + RuleText.Condition(rule, Data.Tree, Money.Base));
            text.VerticalAlignment = VerticalAlignment.Center;
            var edit = Small("Edit", $"Change the rule '{rule.Name}'", _ => Edit(rule, isNew: false));
            AutomationProperties.SetName(edit, $"Edit the rule '{rule.Name}'");
            Grid.SetColumn(edit, 1);
            line.Children.Add(text);
            line.Children.Add(edit);
            content.Children.Add(line);
        }
    }

    // --------------------------------------------------------------------- toolbar

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box says so a moment after the typing, when the page can have been left already.
        if (!this.IsStillShown() || IsOrdering)
            return;
        ShowGroups();
        ShowDone();
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (!Data.SharesCosts)
        {
            AddRule(RuleKind.Category);
            return;
        }
        var menu = new MenuFlyout();
        foreach (var (text, kind) in new[] { ("File payments into a category", RuleKind.Category), ("Mark payments Shared or Private", RuleKind.Tag) })
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => AddRule(kind);
            menu.Items.Add(item);
        }
        menu.ShowAt(AddButton);
    }

    private void AddRule(RuleKind kind)
    {
        Edit(kind == RuleKind.Tag
            ? new AppRule { Id = AppRule.NewId(), Kind = kind, Order = Data.TopOrder(kind), Tag = Tags.Shared }
            : new AppRule { Id = AppRule.NewId(), Order = Data.TopOrder(kind), Conditions = [new RuleCondition()], Direction = "out" }, isNew: true);
        GroupsView.ChangeView(null, 0, null);
        _editor.FocusName();
    }

    private void OnBackToReview(object sender, RoutedEventArgs e) => App.MainWindow.Go("review");

    private void ScrollTo(string key) => DispatcherQueue.Later(() =>
    {
        if (Groups.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == key) is { } card)
            GroupsView.ChangeView(null, Math.Max(0, card.TransformToVisual(Groups).TransformPoint(default).Y - 40), null, disableAnimation: true);
    }, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);

    // ----------------------------------------------------------------------- files

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var files = await Pickers.OpenFilesAsync(".json");
        if (files.Count == 0)
            return;
        var result = RuleJson.Import(Data, files);
        _undoFiles = result.Undo;
        if (_undoFiles is not null)
            Data.Describe(_undoFiles, "Imported rules and categories from files");
        var parts = new[]
        {
            result.CategoriesAdded == 0 ? "" : $"{result.CategoriesAdded} categories added",
            result.CategoryRules == 0 ? "" : $"{result.CategoryRules} category rules",
            result.TagRules == 0 ? "" : $"{result.TagRules} Shared/Private rules",
        }.Where(p => p != "").ToList();
        FilesBar.Severity = result.Problems.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        FilesBar.Title = parts.Count == 0 ? "Nothing imported" : $"Imported {string.Join(", ", parts)}. They replace the rules you had.";
        FilesBar.Message = string.Join(Environment.NewLine, result.Problems.Take(10).Concat(result.Problems.Count > 10 ? [$"and {result.Problems.Count - 10} more"] : []));
        FilesUndo.Visibility = Ui.Show(_undoFiles is not null);
        FilesBar.IsOpen = true;
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (Data.Tree.NameCollision is { } collision)
        {
            await Ui.MessageAsync("Not exported", $"Two categories have the same name: {collision}. Rename or merge one in Categories, then export again.");
            return;
        }
        if (await Pickers.FolderAsync() is not { } folder)
            return;
        var existing = new[] { "rules.json", "tags.json", "categories.json" }.Where(f => File.Exists(Path.Combine(folder, f))).ToList();
        if (existing.Count > 0 && await Ui.ShowAsync(Ui.Dialog("Replace files?", Ui.Text($"{string.Join(", ", existing)} already {(existing.Count == 1 ? "exists" : "exist")} in {folder}."), "Replace")) != ContentDialogResult.Primary)
            return;
        try
        {
            RuleJson.Export(Data, folder);
            (FilesBar.Severity, FilesBar.Title, FilesBar.Message) = (InfoBarSeverity.Success, "Exported", $"rules.json, tags.json and categories.json are in {folder}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            (FilesBar.Severity, FilesBar.Title, FilesBar.Message) = (InfoBarSeverity.Error, "Not exported", "The files couldn't be written to that folder.");
        }
        FilesUndo.Visibility = Visibility.Collapsed;
        FilesBar.IsOpen = true;
    }

    private void OnUndoFiles(object sender, RoutedEventArgs e)
    {
        if (_undoFiles is { } undo)
            App.MainWindow.TakeBack(undo);
    }

    // ----------------------------------------------------------------------- order

    private void OnReorder(object sender, RoutedEventArgs e)
    {
        DropPreview();
        (_saved, _addingTo) = (null, null);
        ShowOrder(true);
        Refresh();
    }

    private void OnOrderDone(object sender, RoutedEventArgs e)
    {
        _saved = null;
        ShowOrder(false);
        Refresh();
    }

    private void ShowOrder(bool isShown)
    {
        OrderView.Visibility = Ui.Show(isShown);
        GroupsView.Visibility = Tools.Visibility = Ui.Show(!isShown);
        OrderBar.IsOpen = isShown;
        var hasTagRules = Data.SharesCosts && Data.Rules.Any(r => r.Kind == RuleKind.Tag);
        KindChoice.Visibility = Ui.Show(hasTagRules);
        if (!hasTagRules)
            CategoryKind.IsChecked = true;
    }

    private void OnKindChanged(object sender, RoutedEventArgs e) => Refresh();

    private void ShowOrdered()
    {
        var rules = LedgerBuilder.InOrder(Data.Rules, OrderedKind).ToList();
        _ordered.Clear();
        foreach (var (rule, i) in rules.Select((r, i) => (r, i)))
        {
            var stats = _stats.GetValueOrDefault(rule.Id);
            _ordered.Add(new OrderedRule(rule, i + 1, stats, stats is { NeverApplies: true, BlockedBy: { } by } ? rules.FindIndex(r => r.Id == by) + 1 : null));
        }
    }

    private void OnReordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        // Taken now: an update that is waiting already would fill the list again in the old order.
        var ids = _ordered.Select(o => o.Rule.Id).ToList();
        // Once the drag is over: the list can't be filled again from inside its own event.
        DispatcherQueue.Later(() => SaveOrder(ids));
    }

    private void OnMoveAbove(object sender, RoutedEventArgs e)
    {
        var rule = ((OrderedRule)((FrameworkElement)sender).Tag).Rule;
        if (_stats.GetValueOrDefault(rule.Id)?.BlockedBy is not { } blocker)
            return;
        var ids = _ordered.Select(o => o.Rule.Id).Where(id => id != rule.Id).ToList();
        ids.Insert(ids.IndexOf(blocker), rule.Id);
        SaveOrder(ids);
    }

    private void SaveOrder(List<string> ids)
    {
        var before = Data.Rows.ToDictionary(r => r.Id);
        var undo = Data.Reorder(ids);
        if (undo.IsEmpty)
            return;
        // A rule whose conditions are open keeps what was changed in it, at its new place.
        if (_editedId is { } edited && ids.IndexOf(edited) is >= 0 and var place)
            _editor.MoveTo(place);
        var changed = Data.Rows.Count(r => !before[r.Id].IsFiledLike(r));
        Data.Describe(undo, "Changed the order of the rules");
        (_undo, _saved) = (undo, ("", $"Order saved. {(changed == 0 ? "No row changes." : $"{Ui.Rows(changed)} updated.")}"));
        Refresh();
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        var groups = GroupsNow();
        if (step == "remove")
        {
            var group = groups[0];
            await RemoveAsync(group, group.Rules[0], RuleChip.Of(group.Rules[0], Data.Tree, Money.Base)[0]);
        }
        else if (step.StartsWith("remove ", StringComparison.Ordinal))
        {
            var rule = Data.Rules.First(r => r.Conditions.Any(c => c.Values.Contains(step[7..], StringComparer.OrdinalIgnoreCase)));
            await RemoveAsync(groups.First(g => g.Rules.Contains(rule)), rule, RuleChip.Of(rule, Data.Tree, Money.Base).First(c => step[7..].Equals(c.Word, StringComparison.OrdinalIgnoreCase)));
            ScrollTo(KeyOf(rule));
        }
        else if (step.StartsWith("add ", StringComparison.Ordinal))
        {
            _adding = step[4..];
            await AddAsync(groups[0]);
        }
        else if (step == "save" && _pending is { } pending)
            SavePreview(pending);
        else if (step == "conditions")
        {
            var several = groups.First(g => g.Rules.Count > 1);
            ToggleConditions(several);
            Edit(several.Rules[0], isNew: false);
            ScrollTo(several.Key);
        }
        else if (step == "order")
            OnReorder(this, new RoutedEventArgs());
        else if (step == "wording")
            Data.SaveRules([RuleChip.RuleFor("MOBILE PAYMENT", CategoryTree.OwnAccounts, Data.Tree, Data.TopOrder(RuleKind.Category))]);
        else if (step == "never")
            Data.SaveRules([RuleChip.RuleFor("LIDL TALLINN", CategoryTree.SeedId("Spending", "Groceries", "Convenience"), Data.Tree, Data.Rules.Max(r => r.Order) + 1)]);
        else if (step == "new")
            AddRule(RuleKind.Category);
        else if (step == "new tag")
            AddRule(RuleKind.Tag);
        else if (step == "end")
            GroupsView.ChangeView(null, 100000, null, true);
        await Task.Delay(600);
    }
#endif
}
