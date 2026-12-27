using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace FinanceTracker.App.Controls;

/// <summary>The part of Settings under "Shared and Private": who costs are shared with, and at which ratio.</summary>
public sealed partial class SharingSettings : UserControl
{
    private readonly StackPanel _cards = new();
    private readonly DoneBar _done = new() { Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBox _partner = new() { Width = 240, PlaceholderText = "First name", MaxLength = 40, VerticalAlignment = VerticalAlignment.Center };
    private readonly HashSet<string> _open = [];

    // What says a name or a ratio. Renewed in place, so a click on a button isn't lost when leaving the name box changes the text.
    private readonly List<Action> _texts = [];
    private string _shown = "", _nameShown = "";
    private Border? _nameCard;

    public SharingSettings()
    {
        IsTabStop = false;
        Content = new StackPanel { Children = { _done, _cards } };
        AutomationProperties.SetName(_partner, "Name of the person you share with");
        _partner.LostFocus += (_, _) => SavePartner();
        _partner.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                SavePartner();
        };
        Loaded += (_, _) =>
        {
            Data.Changed += OnDataChanged;
            Show();
        };
        Unloaded += (_, _) => Data.Changed -= OnDataChanged;
    }

    /// <summary>In the first setup: of who owes whom only the day it starts and what is owed then, as the rest needs the statements.</summary>
    public bool IsSetup { get; set; }

    private static Workspace Data => AppServices.Workspace;

    private void OnDataChanged(object? sender, EventArgs e) => Show();

    /// <summary>Asks for a name and a ratio when Shared and Private is turned on and there is none yet.</summary>
    internal async Task AskAsync()
    {
        if (Data.SharesCosts && !Data.Sharing.HasRatio)
            Say(await SharingDialogs.StartAsync(!IsSetup));
    }

    /// <summary>Puts the keyboard in the name box while there is no name yet.</summary>
    internal void AskName()
    {
        if (_nameCard is null || Data.StoredPartner != "")
            return;
        UpdateLayout();
        _partner.Focus(FocusState.Programmatic);
    }

    private void Say(EventDone? done)
    {
        if (done is not null)
            _done.Say(done.Text, done.Undo);
    }

    private void SavePartner()
    {
        var name = _partner.Text.Trim();
        // Only what the user typed. The name can have changed on another PC while the box was in use.
        if (name != _nameShown && name != Data.StoredPartner)
            Data.Describe(Data.SetPartner(name), name == "" ? "Took out the name of the person you share with" : $"Changed the name to {name}");
        ShowPartner();
    }

    private void ShowPartner() => _partner.Text = _nameShown = Data.StoredPartner;

    private void Show()
    {
        var sharing = Data.Sharing;
        Visibility = Ui.Show(Data.SharesCosts);
        // Not under the user's hands while typing.
        if (_partner.FocusState == FocusState.Unfocused)
            ShowPartner();
        var structure = string.Join("|", sharing.Kinds.Select(k => $"{k.Id},{k.Steps.Count},{_open.Contains(k.Id)}")) + "|" + string.Join("|", AccountsOf()) + (sharing.Start is null ? "" : "|counted");
        if (structure == _shown && _cards.Children.Count > 0)
        {
            _texts.ForEach(t => t());
            return;
        }
        _shown = structure;
        _cards.Children.Clear();
        _texts.Clear();
        if (!sharing.HasRatio)
        {
            var set = new Button { Content = "Set your share…", VerticalAlignment = VerticalAlignment.Center };
            set.Click += async (_, _) => await AskAsync();
            _cards.Children.Add(Card("\uE8EF", "Your share of shared costs", "Not set, so shared costs count in full. Set it to see what is yours.", null, set));
            return;
        }
        // Kept, so that the name box doesn't lose the keyboard's place.
        _cards.Children.Add(_nameCard ??= Card("\uE77B", "You share with", "Used in words like “Anna's share”. It stays on your PCs and in your sync folder.", null, _partner));
        _cards.Children.Add(sharing.HasKinds ? Kinds() : OneKind(sharing.Usual!.Id));
        if (AccountsOf().Count > 0)
            _cards.Children.Add(Accounts());
        _cards.Children.Add(Between());
    }

    private Border Card(string glyph, string title, string text, FrameworkElement? below, FrameworkElement? action)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(title), Ui.Text(text, "MutedCaptionStyle") } };
        if (below is not null)
            words.Children.Add(below);
        var grid = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var icon = new FontIcon { Glyph = glyph, FontSize = 18 };
        if (below is not null)
            (icon.VerticalAlignment, icon.Margin) = (VerticalAlignment.Top, new Thickness(0, 4, 0, 0));
        grid.Children.Add(icon);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (action is not null)
        {
            Grid.SetColumn(action, 2);
            grid.Children.Add(action);
        }
        return new Border { Style = Ui.Style("SettingCardStyle"), Margin = new Thickness(24, 0, 0, 4), Child = grid };
    }

    private Border OneKind(string id)
    {
        var below = Ratio(id);
        var add = new HyperlinkButton { Content = "Add another kind of shared, for example Holidays at 50 and 50", Style = Ui.Style("LinkStyle"), Padding = new Thickness(0, 4, 0, 4) };
        add.Click += async (_, _) => Say(await SharingDialogs.AddKindAsync());
        below.Children.Add(add);
        var change = Change("Change your share");
        change.Click += async (_, _) => await ChangeAsync(id);
        change.VerticalAlignment = VerticalAlignment.Top;
        return Card("\uE8EF", "Your share of shared costs", "Used to work out what is yours. Private payments are always all yours. For what you buy for your partner alone, choose “For” and their name from the arrow next to Shared.", below, change);
    }

    private static List<(string Bank, string Account)> AccountsOf() => Data.Rows.Select(r => (r.Tx.Bank, r.Tx.Account)).Distinct().Order().ToList();

    private Border Accounts()
    {
        var below = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var account in AccountsOf())
        {
            var name = account.Account.Contains(account.Bank, StringComparison.OrdinalIgnoreCase) ? account.Account : $"{account.Bank} · {account.Account}";
            var choices = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var isJoint in new[] { false, true })
            {
                var choice = new RadioButton { Content = isJoint ? "Joint" : "Mine", Style = Ui.Style("SegmentStyle"), FontSize = 13, Padding = new Thickness(12, 4, 12, 4), GroupName = $"joint {account}" };
                AutomationProperties.SetName(choice, $"{name}: {(isJoint ? "joint, it belongs to both of you" : "mine")}");
                choice.Click += (_, _) =>
                {
                    if (Data.Sharing.JointAccounts.Contains(account) != isJoint)
                    {
                        var undo = Data.SetJoint(account.Bank, account.Account, isJoint);
                        Say(new EventDone($"{name} {(isJoint ? "belongs to both of you. Nobody owes anything for what is paid from it" : "is yours")}.{OwesText.Now()}", undo));
                    }
                };
                _texts.Add(() => choice.IsChecked = Data.Sharing.JointAccounts.Contains(account) == isJoint);
                _texts[^1]();
                choices.Children.Add(choice);
            }
            var track = new Border { Style = Ui.Style("SegmentTrackStyle"), Child = choices };
            Grid.SetColumn(track, 1);
            var label = new AccountName { Text = name, Lines = 2, VerticalAlignment = VerticalAlignment.Center };
            // It can be marked further down on this page.
            _texts.Add(() => label.IsForInvesting = Data.Rows.Any(r => r.IsAccountForInvesting && (r.Tx.Bank, r.Tx.Account) == account));
            _texts[^1]();
            below.Children.Add(new Border
            {
                Style = Ui.Style("RowStyle"), Padding = new Thickness(0, 6, 0, 6),
                Child = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { label, track } },
            });
        }
        return Card("\uE825", "Your accounts", "A joint account belongs to both of you. Shared costs paid from it don't make anyone owe anything. Its statements are yours too, so you import them as usual.", below, null);
    }

    private Border Between()
    {
        var start = new Button { VerticalAlignment = VerticalAlignment.Top, Content = Data.Sharing.Start is null ? "Start counting…" : "Starting balance and date…" };
        start.Click += async (_, _) => Say(await OwesDialogs.StartAsync());
        var title = Ui.Text("");
        var since = Ui.Text("", "MutedCaptionStyle");
        _texts.Add(() =>
        {
            title.Text = $"Between you and {SharingText.Partner}";
            since.Text = Data.Sharing.Start is { } from ? $"Counted from {EventText.LongDate(from.From)}, starting {(from.Owed == 0 ? $"at {OwesText.Sum(0)}" : $"with: {OwesText.Says(from.Owed)}")}. Earlier payments don't count."
                : IsSetup ? "Optional: who owes whom for shared costs, from a day you choose, and what was owed on that day." : "Who owes whom for shared costs. Not counted now.";
        });
        _texts[^1]();
        var below = new StackPanel { Spacing = 8, Children = { title, since } };
        if (Data.Sharing.Start is not null && !IsSetup)
        {
            var payee = new TextBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 100, PlaceholderText = "As the bank writes it" };
            payee.LostFocus += (_, _) =>
            {
                if (payee.Text.Trim() != Data.Sharing.Payee)
                    Data.Describe(Data.SetPayee(payee.Text), $"Changed the name {SharingText.Partner} has at the bank");
            };
            var sure = new CheckBox { Content = "Always count it as paying back, without asking" };
            sure.Click += (_, _) => Data.Describe(Data.SetPayeeSure(sure.IsChecked == true), $"Counting {SharingText.Partner}'s payments as paying back turned {(sure.IsChecked == true ? "on" : "off")}");
            var open = new HyperlinkButton { Style = Ui.Style("LinkStyle"), Padding = new Thickness(0, 4, 0, 4) };
            open.Click += (_, _) => App.MainWindow.Go("owes");
            var label = Ui.Labelled("", payee);
            _texts.Add(() =>
            {
                var partner = SharingText.Partner;
                ((TextBlock)label.Children[0]).Text = $"{partner}'s name on your statements. Transactions then asks whether money from or to it is paying back, unless you filed an earlier payment with the same description under a category.";
                AutomationProperties.SetName(payee, $"{partner}'s name on your statements");
                if (payee.FocusState == FocusState.Unfocused)
                    payee.Text = Data.Sharing.Payee;
                (sure.IsChecked, sure.IsEnabled) = (Data.Sharing.IsPayeeSure, Data.Sharing.Payee != "");
                open.Content = $"Open {OwesText.Page}";
            });
            _texts[^1]();
            below.Children.Add(label);
            below.Children.Add(sure);
            below.Children.Add(open);
        }
        Grid.SetColumn(below, 1);
        Grid.SetColumn(start, 2);
        var icon = new FontIcon { Glyph = OwesText.Glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        return new Border
        {
            Style = Ui.Style("SettingCardStyle"), Margin = new Thickness(24, 0, 0, 4),
            Child = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { icon, below, start } },
        };
    }

    private static Button Change(string name)
    {
        var change = new Button { Content = "Change…" };
        AutomationProperties.SetName(change, name);
        return change;
    }

    private Border Kinds()
    {
        var below = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var kind in Data.Sharing.Kinds)
        {
            var id = kind.Id;
            var name = Ui.Text(kind.Name, "BodyStrongTextBlockStyle");
            var usual = new Border { Style = Ui.Style("PillStyle"), Child = Ui.Text("Usual", "CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
            var change = Change($"Change the ratio of {kind.Name}");
            var more = new Button { Style = Ui.Style("IconButtonStyle"), Content = new FontIcon { Glyph = "\uE712", FontSize = 14 } };
            _texts.Add(() =>
            {
                if (Data.Sharing.Find(id) is not { } now)
                    return;
                var isUsual = now == Data.Sharing.Usual;
                name.Text = now.Name;
                usual.Visibility = Ui.Show(isUsual);
                AutomationProperties.SetName(change, $"Change the ratio of {now.Name}");
                AutomationProperties.SetName(more, $"More for {now.Name}");
                more.Flyout = More(now, isUsual);
            });
            _texts[^1]();
            change.Click += async (_, _) => await ChangeAsync(id);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { change, more }, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(buttons, 1);
            var words = Ratio(id);
            words.Children.Insert(0, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name, usual } });
            below.Children.Add(new Border
            {
                Style = Ui.Style("RowStyle"), Padding = new Thickness(0, 10, 0, 10),
                Child = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { words, buttons } },
            });
        }
        var add = new Button { Content = "Add a kind…", Margin = new Thickness(0, 10, 0, 0) };
        add.Click += async (_, _) => Say(await SharingDialogs.AddKindAsync());
        below.Children.Add(add);
        return Card("\uE8EF", "Kinds of shared", "Each kind has its own ratio. New shared payments get the usual kind, or the kind their category uses. For what you buy for your partner alone, choose “For” and their name from the arrow next to Shared.", below, null);
    }

    private MenuFlyout More(SharedKind kind, bool isUsual)
    {
        var menu = new MenuFlyout();
        void Item(string text, Func<Task> run, bool isEnabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = isEnabled };
            item.Click += async (_, _) => await run();
            menu.Items.Add(item);
        }
        Item("Rename…", async () => Say(await SharingDialogs.RenameAsync(kind)));
        Item("Make usual", () => { Say(SharingDialogs.MakeUsual(kind)); return Task.CompletedTask; }, !isUsual);
        Item(isUsual ? "Delete… (make another usual first)" : "Delete…", async () => Say(await SharingDialogs.DeleteAsync(kind)), !isUsual);
        return menu;
    }

    private async Task ChangeAsync(string id)
    {
        if (Data.Sharing.Find(id) is { } kind)
            Say(await SharingDialogs.ChangeAsync(kind, IsSetup));
    }

    /// <summary>The ratio as words and a bar, with its history under it.</summary>
    private StackPanel Ratio(string id)
    {
        var pair = Ui.Text("");
        var since = Ui.Text("", "MutedCaptionStyle");
        since.VerticalAlignment = VerticalAlignment.Center;
        var bar = new Grid { Width = 140, Height = 8, ColumnSpacing = 2, VerticalAlignment = VerticalAlignment.Center, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        var rest = new Rectangle { Style = Ui.Style("UntaggedBarStyle") };
        Grid.SetColumn(rest, 1);
        bar.Children.Add(new Rectangle { Style = Ui.Style("SharedBarStyle") });
        bar.Children.Add(rest);
        var panel = new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0), Children = { pair, bar, since } } } };
        _texts.Add(() =>
        {
            if (Data.Sharing.Find(id) is not { } kind)
                return;
            pair.Text = SharingText.Pair(kind.Now.Mine);
            since.Text = SharingText.Since(kind);
            (bar.ColumnDefinitions[0].Width, bar.ColumnDefinitions[1].Width) = (new GridLength(kind.Now.Mine.Mine, GridUnitType.Star), new GridLength(kind.Now.Mine.Other.Mine, GridUnitType.Star));
        });
        _texts[^1]();

        // With one ratio there is no history, and Change… shows all there is.
        if (Data.Sharing.Find(id)!.Steps.Count == 1)
            return panel;
        var isOpen = _open.Contains(id);
        if (isOpen)
            panel.Children.Add(History(id));
        var toggle = new HyperlinkButton { Content = isOpen ? "Hide history" : "Show history", Style = Ui.Style("LinkStyle"), Padding = new Thickness(0, 4, 0, 4) };
        toggle.Click += (_, _) =>
        {
            if (!_open.Remove(id))
                _open.Add(id);
            Show();
            // The link was made anew. The keyboard's place goes with it.
            Find(id)?.Focus(FocusState.Programmatic);
        };
        toggle.Tag = "history " + id;
        panel.Children.Add(toggle);
        return panel;
    }

    private Control? Find(string id)
    {
        static IEnumerable<DependencyObject> All(DependencyObject root) => Enumerable.Range(0, Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root))
            .Select(i => Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i)).SelectMany(c => All(c).Prepend(c));
        UpdateLayout();
        return All(_cards).OfType<HyperlinkButton>().FirstOrDefault(b => b.Tag as string == "history " + id);
    }

    private StackPanel History(string id)
    {
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        var count = Data.Sharing.Find(id)!.Steps.Count;
        for (var i = count - 1; i >= 0; i--)
        {
            var at = i;
            var when = Ui.Text("", "MutedTextStyle");
            var pair = Ui.Text("");
            Grid.SetColumn(pair, 1);
            SharedKind? Now() => Data.Sharing.Find(id) is { } kind && kind.Steps.Count > at ? kind : null;
            _texts.Add(() =>
            {
                if (Now() is not { } kind)
                    return;
                pair.Text = SharingText.Pair(kind.Steps[at].Mine);
                when.Text = kind.Steps[at].From is { } from ? $"From {EventText.LongDate(from)}" : count > 1 ? $"Until {EventText.LongDate(kind.Steps[1].From!.Value.AddDays(-1))}" : "From the start";
            });
            _texts[^1]();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            void Link(string text, Func<SharedKind, Task<EventDone?>> run)
            {
                var link = new HyperlinkButton { Content = text, Style = Ui.Style("LinkStyle") };
                AutomationProperties.SetName(link, $"{text.TrimEnd('…')}: {when.Text}, {pair.Text}");
                link.Click += async (_, _) =>
                {
                    if (Now() is { } kind)
                        Say(await run(kind));
                };
                buttons.Children.Add(link);
            }
            if (at == 0)
                Link("Correct…", SharingDialogs.CorrectAsync);
            else
            {
                Link("Change date…", k => SharingDialogs.MoveAsync(k, k.Steps[at]));
                Link("Remove…", k => SharingDialogs.RemoveAsync(k, k.Steps[at]));
            }
            Grid.SetColumn(buttons, 2);
            list.Children.Add(new Border
            {
                Style = Ui.Style("RowStyle"), Padding = new Thickness(0, 6, 0, 6),
                Child = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(140) }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { when, pair, buttons } },
            });
        }
        return list;
    }

#if DEBUG
    internal async Task DebugStepAsync(string step)
    {
        var words = step.Split(' ');
        var kind = Data.Sharing.Kinds.Count > 0 ? Data.Sharing.Usual! : null;
        switch (words[0])
        {
            case "start": Data.StartSharing("Anna", new Ratio(1, 3), words.Length > 1 ? new OweStart(DateOnly.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture), 0) : null); break;
            case "ratio": Say(SharingDialogs.Changed(kind!, DateOnly.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture), FinanceTracker.Ledger.Ratio.TryParse(words[2], out var mine) ? mine : default)); break;
            case "count": _ = OwesDialogs.StartAsync(words.Length > 1 ? decimal.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture) : 0); break;
            case "begin": _ = SharingDialogs.StartAsync(); break;
            case "kind": Data.AddKind(words[1], FinanceTracker.Ledger.Ratio.Half); break;
            case "history": _open.Add(kind!.Id); Show(); break;
            case "ask": _ = AskAsync(); break;
            case "change": _ = ChangeAsync(kind!.Id); break;
            case "remove": _ = SharingDialogs.RemoveAsync(kind!, kind!.Now); break;
            case "move": _ = SharingDialogs.MoveAsync(kind!, kind!.Now); break;
            case "addkind": _ = SharingDialogs.AddKindAsync(); break;
            case "deletekind": _ = SharingDialogs.DeleteAsync(Data.Sharing.Kinds[^1]); break;
        }
        await Task.Delay(400);
    }
#endif
}
