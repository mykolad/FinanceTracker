using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>Says after an import which accounts look like ones for investing, to mark them there or say no. Takes no room while there are none.</summary>
public sealed partial class InvestingHints : UserControl
{
    private readonly DoneBar _done = new();
    private readonly TextBlock _title = Ui.Text("", "BodyStrongTextBlockStyle");
    private readonly StackPanel _lines = new() { Spacing = 10 };
    private readonly Border _card;
    private IReadOnlySet<string> _ids = new HashSet<string>();
    private IReadOnlyList<InvestingHint> _shown = [];
    private IReadOnlyList<CategoryNode> _categories = [];

    // What the user picked, by the account's number, as the lines are made anew when another one is answered.
    private readonly Dictionary<string, string> _picked = [];

    public InvestingHints()
    {
        IsTabStop = false;
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);
        _card = new Border
        {
            Style = Ui.Style("CardStyle"), Padding = new Thickness(16, 14, 16, 14), Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 10,
                Children = { new StackPanel { Children = { _title, Ui.Text("If you mark an account, money you put into it counts as invested, in the category you choose. You can change it later in Settings.", "MutedCaptionStyle") } }, _lines },
            },
        };
        Content = new StackPanel { Spacing = 8, Children = { _card, _done } };
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            Data.Undone += OnUndone;
            Data.Changed += OnDataChanged;
        };
        Unloaded += (_, _) =>
        {
            Data.Undone -= OnUndone;
            Data.Changed -= OnDataChanged;
        };
    }

    private static Workspace Data => AppServices.Workspace;

    /// <summary>Goes by the rows that came in. Only looks again when they are others, as the page says how far the sorting is all the time.</summary>
    internal void Show(IReadOnlySet<string> ids)
    {
        if (ids.SetEquals(_ids))
            return;
        _ids = ids;
        Look();
    }

    /// <summary>An account was marked, here or on another PC, or that was undone, so rows are filed differently.</summary>
    internal event Action? Filed;

    // Such as a new category, or an answer that was given on another PC.
    private void OnDataChanged(object? sender, EventArgs e)
    {
        if (Look())
            Filed?.Invoke();
    }

    private void OnUndone(UndoStep step)
    {
        Look();
        Filed?.Invoke();
    }

    /// <returns>Whether other accounts or categories are shown than before.</returns>
    internal bool Look()
    {
        var hints = Data.InvestingHints(_ids);
        // What was just done says so for as long as the page is open.
        Visibility = Ui.Show(hints.Count > 0 || _done.Visibility == Visibility.Visible);
        var categories = Data.Tree.LeavesUnder(CategoryTree.Investments).ToList();
        if (hints.SequenceEqual(_shown) && categories.Select(c => (c.Id, c.Name)).SequenceEqual(_categories.Select(c => (c.Id, c.Name))))
            return false;
        (_shown, _categories) = (hints, categories);
        _lines.Children.Clear();
        foreach (var hint in hints)
            _lines.Children.Add(Line(hint));
        _title.Text = hints.Count == 1 ? "This account looks like one for investing" : "These accounts look like ones for investing";
        _card.Visibility = Ui.Show(hints.Count > 0);
        if (hints.Count > 0)
            FrameworkElementAutomationPeer.FromElement(_title)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        return true;
    }

    private Grid Line(InvestingHint hint)
    {
        var name = InvestingAccountsDialog.NameOf(hint.Name, hint.Number);
        var leaves = _categories;
        var chosen = _picked.TryGetValue(hint.Number, out var picked) && leaves.Any(l => l.Id == picked) ? picked : hint.CategoryId;
        var box = new ComboBox { Width = 180, VerticalAlignment = VerticalAlignment.Center, ItemsSource = leaves.Select(l => l.Name).ToList(), SelectedIndex = leaves.TakeWhile(l => l.Id != chosen).Count() };
        box.SelectionChanged += (_, _) => _picked[hint.Number] = leaves[Math.Max(0, box.SelectedIndex)].Id;
        AutomationProperties.SetName(box, $"{name}: where money put into it counts");
        var yes = new Button { Content = "Mark for investing", VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(yes, $"Mark {name} for investing");
        yes.Click += (_, _) => Mark(hint, leaves[Math.Max(0, box.SelectedIndex)].Id);
        var no = new HyperlinkButton { Content = "No", Style = Ui.Style("LinkStyle"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(no, $"No, {name} isn't for investing");
        ToolTipService.SetToolTip(no, "Doesn't ask about this account again. Settings has it too.");
        no.Click += (_, _) =>
        {
            Data.SayNotForInvesting(hint.Number);
            Look();
        };
        var caption = Ui.Text($"\u201c{hint.Example}\u201d · {(hint.Payments == 1 ? "1 payment" : $"{hint.Payments:N0} payments")} like this", "MutedCaptionStyle");
        (caption.TextWrapping, caption.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new AccountName { Text = name }, caption } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { box, yes, no } };
        Grid.SetColumn(buttons, 1);
        return new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { words, buttons } };
    }

    private void Mark(InvestingHint hint, string categoryId)
    {
        if (InvestingAccountsDialog.Save(new Dictionary<string, string?> { [hint.Number] = categoryId }, $"Marked {InvestingAccountsDialog.NameOf(hint.Name, hint.Number)} for investing.") is { } done)
            _done.Say(done.Text, done.Undo);
        Look();
        Filed?.Invoke();
    }

#if DEBUG
    internal void DebugPress(bool yes)
    {
        if (Data.InvestingHints(_ids) is not [var first, ..])
            return;
        if (yes)
            Mark(first, first.CategoryId);
        else
        {
            Data.SayNotForInvesting(first.Number);
            Look();
        }
    }
#endif
}
