using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace FinanceTracker.App.Controls;

/// <summary>Settings › Sharing costs, and the same in the setup: who costs are shared with, and at which ratio.</summary>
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
        var structure = string.Join("|", sharing.Kinds.Select(k => $"{k.Id},{k.Steps.Count},{_open.Contains(k.Id)}")) + (sharing.Start is null ? "" : "|counted");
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
        _cards.Children.Add(_nameCard ??= Card("\uE77B", IsSetup ? "You share with" : "Their name", "Used in words like “Anna's share”. It stays on your PCs and in your sync folder.", null, _partner));
        _cards.Children.Add(sharing.HasKinds ? Kinds() : OneKind(sharing.Usual!.Id));
        if (!sharing.HasKinds && !IsSetup)
        {
            var add = SettingRow.Button("Add a kind…", async () => Say(await SharingDialogs.AddKindAsync()), "Add a kind of shared");
            _cards.Children.Add(new SettingRow("Kinds of shared", "One kind. Add another when some costs are split differently, such as holidays at 50 and 50.", add).View);
        }
        if (IsSetup)
            _cards.Children.Add(Between());
        else
            Counting();
    }

    private Border Card(string glyph, string title, string text, FrameworkElement? below, FrameworkElement? action)
    {
        if (!IsSetup)
        {
            var row = new SettingRow(title, text, action is null ? [] : [action]);
            return (below is null ? row : row.With(below)).View;
        }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (title != "")
            words.Children.Add(Ui.Text(title));
        if (text != "")
            words.Children.Add(Ui.Text(text, "MutedCaptionStyle"));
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
        if (IsSetup)
        {
            var add = new HyperlinkButton { Content = "Add another kind of shared, for example Holidays at 50 and 50", Style = Ui.Style("LinkStyle"), Padding = new Thickness(0, 4, 0, 4) };
            add.Click += async (_, _) => Say(await SharingDialogs.AddKindAsync());
            below.Children.Add(add);
        }
        var change = Change("Change your share");
        change.Click += async (_, _) => await ChangeAsync(id);
        change.VerticalAlignment = VerticalAlignment.Top;
        return Card("\uE8EF", IsSetup ? "Your share of shared costs" : "Your share", "Used to work out what is yours. Private payments are always all yours.", below, change);
    }

    // In the setup, of who owes whom only the day it starts.
    private Border Between()
    {
        var title = Ui.Text("");
        var since = Ui.Text("", "MutedCaptionStyle");
        _texts.Add(() => (title.Text, since.Text) = ($"Between you and {SharingText.Partner}", Since()));
        _texts[^1]();
        var start = SettingRow.Button(Data.Sharing.Start is null ? "Start counting…" : "Starting balance and date…", async () => Say(await OwesDialogs.StartAsync()));
        return Card(OwesText.Glyph, "", "", new StackPanel { Spacing = 8, Children = { title, since } }, start);
    }

    private string Since() => Data.Sharing.Start is { } from ? $"Counted from {EventText.LongDate(from.From)}, starting {(from.Owed == 0 ? $"at {OwesText.Sum(0)}" : $"with: {OwesText.Says(from.Owed)}")}. Earlier payments don't count."
        : IsSetup ? "Optional: who owes whom for shared costs, from a day you choose, and what was owed on that day." : "Who owes the other for shared costs. Not counted now.";

    private void Counting()
    {
        var title = SettingRow.Heading("");
        _cards.Children.Add(title);
        var isCounted = Data.Sharing.Start is not null;
        var start = SettingRow.Button(isCounted ? "Change…" : "Start counting…", async () => Say(await OwesDialogs.StartAsync()), isCounted ? "Change the starting balance and date" : null);
        var stop = SettingRow.Button("Stop counting", () => Say(OwesDialogs.Stop()));
        var count = new SettingRow("Who owes whom", "", isCounted ? [stop, start] : [start]);
        _cards.Children.Add(count.View);
        _texts.Add(() =>
        {
            title.Text = $"Between you and {SharingText.Partner}";
            count.Text = Since();
        });
        if (isCounted)
        {
            var payee = new TextBox { Width = 240, MaxLength = 100, PlaceholderText = "As the bank writes it" };
            payee.LostFocus += (_, _) =>
            {
                if (payee.Text.Trim() != Data.Sharing.Payee)
                    Data.Describe(Data.SetPayee(payee.Text), $"Changed the name {SharingText.Partner} has at the bank");
            };
            var name = new SettingRow("", "Transactions then asks whether money from or to it is paying back, unless you filed an earlier payment with the same description under a category.", payee).Under();
            _cards.Children.Add(name.View);
            var isFilling = false;
            var sure = SettingRow.Switch(isOn =>
            {
                if (!isFilling)
                    Data.Describe(Data.SetPayeeSure(isOn), $"Counting {SharingText.Partner}'s payments as paying back turned {(isOn ? "on" : "off")}");
            });
            var always = new SettingRow("Always count it as paying back", "Without asking", sure).Under();
            _cards.Children.Add(always.View);
            _texts.Add(() =>
            {
                name.Title = $"{SharingText.Partner}'s name on your statements";
                AutomationProperties.SetName(payee, $"{SharingText.Partner}'s name on your statements");
                if (payee.FocusState == FocusState.Unfocused)
                    payee.Text = Data.Sharing.Payee;
                isFilling = true;
                sure.IsOn = Data.Sharing.IsPayeeSure;
                isFilling = false;
                // It is about a name.
                always.IsShown = Data.Sharing.Payee != "";
            });
        }
        _texts.ForEach(t => t());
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
        return Card("\uE8EF", "Kinds of shared", "Each kind has its own ratio. New shared payments get the usual kind, or the kind their category uses.", below, null);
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
