using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>
/// Everything about one payment in one place: what the bank says, how it is filed and why, the note, the files and the bank's own line. How it is filed can
/// be changed here too, through the same code as in the list, so that the dialog and the page behind it show what comes of it. Save keeps all of it as one
/// change. Cancel, Esc and closing the app take all of it back, also a split and an event that was made here.
/// </summary>
internal sealed class DetailsDialog
{
    public const string Glyph = "\uE946";

    private static Workspace Data => AppServices.Workspace;

    private readonly ReviewRow _row;
    private Grid _facts = new();
    private TextBlock _name = new(), _amount = new();
    private readonly Dictionary<string, Control> _controls = [];

    // Whether both sides of a transfer are one here. It ends when only one of them was filed as something else.
    private bool _isPair;
    private ContentDialog? _dialog;
    private bool _isReading;
    private string _shown = "";

    // What the dialog was opened for, as the bank's lines, the note and the files are made only then, and the side that those two are kept with.
    private string _sides = "";
    private LedgerRow? _noted;

    // What to say of each part that was changed since it was opened.
    private readonly List<(string Part, string Text)> _done = [];

    // What needs a dialog of its own, as there can be only one: this one closes for it, and comes back after it.
    private Func<Task>? _next;

    private bool _isSaved;
    private static DetailsDialog? _open;

    private DetailsDialog(LedgerRow row, LedgerRow? other)
    {
        _row = new ReviewRow(row, new ReviewLayout { SharesCosts = Data.SharesCosts }, other);
        _isPair = other is not null;
    }

    /// <summary>For a payment in a list of the bank's rows: a transfer with both its sides.</summary>
    public static async Task OpenAsync(string rowId)
    {
        if (Data.Rows.FirstOrDefault(r => r.Id == rowId) is not { } row)
            return;
        row = TransferSides.Once([row])[0];
        await ShowAsync(row, row.OtherSide);
    }

    /// <summary>Takes back what wasn't saved yet, as the app is closing.</summary>
    public static void CancelOpen()
    {
        if (_open is not null)
            Data.TakeBackGathered();
    }

    /// <returns>What was saved, or null.</returns>
    /// <param name="other">For a transfer on one line, the side where the money arrived.</param>
    /// <param name="showsLine">With the bank's own line open, for pictures of it.</param>
    public static async Task<EventDone?> ShowAsync(LedgerRow row, LedgerRow? other, bool showsLine = false)
    {
        if (Ui.IsDialogOpen || _open is not null)
            return null;
        var details = _open = new DetailsDialog(row, other);
        // Also what is done in the dialogs it opens, such as a category made for a split.
        Data.Gather();
        UndoStep? all = null;
        try
        {
            do
            {
                details._next = null;
                await details.ShowOnceAsync(showsLine);
                if (details._next is not { } next)
                    continue;
                AppServices.Sync.IsHeld = true;
                await next();
            }
            while (details._next is not null && details.Read());
        }
        finally
        {
            _open = null;
            // Also after an error, as the app goes on then.
            if (details._isSaved)
                all = Data.KeepGathered();
            else
                Data.TakeBackGathered();
            AppServices.Sync.IsHeld = false;
        }
        if (all is null)
            return null;
        // Of a split that was cancelled, a category made for it is there.
        if (details._done.Count == 0)
            details._done.Add(("categories", "Added a category."));
        var (parts, text) = (details._done.Select(d => d.Part).ToList(), string.Join(" ", details._done.Select(d => d.Text)));
        Data.Describe(all, details._row.Named(parts.Count == 1 ? text : $"Changed the {string.Join(", ", parts[..^1])} and {parts[^1]}."));
        return new EventDone(text, all);
    }

    private async Task ShowOnceAsync(bool showsLine)
    {
        _amount = new TextBlock { FontSize = 20, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(_amount, 1);
        _name = Ui.Text("", "SubtitleTextBlockStyle");
        _name.IsTextSelectionEnabled = true;
        var editor = Editor();
        _sides = Sides();
        // Another one each time, as it is shown once more after a split.
        _facts = new Grid { ColumnSpacing = 16, RowSpacing = 6, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(120) }, new ColumnDefinition() } };
        Fill();
        var content = new StackPanel
        {
            Spacing = 16, Width = 600, Padding = new Thickness(0, 0, 12, 0),
            Children = { new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { _name, _amount } }, _facts },
        };
        foreach (var side in _row.Both.Where(r => r.Tx.RawLine != ""))
            content.Children.Add(Line(side, _row.IsPair, showsLine));
        content.Children.Add(editor);

        _dialog = Ui.Dialog("Details", new ScrollViewer { Content = content }, "Save");
        ShowSave();
        _dialog.Resources["ContentDialogMaxWidth"] = 720.0;
        // Files that are still being read would be left out.
        _dialog.Closing += (_, e) => e.Cancel = _isReading && Exists(_row.Id);
        Data.Changed += OnDataChanged;
#if DEBUG
        TryFile = id => File(id, null);
#endif
        try
        {
            _isSaved = await Ui.ShowAsync(_dialog) == ContentDialogResult.Primary;
        }
        finally
        {
            Data.Changed -= OnDataChanged;
            _dialog = null;
            // For the next one, when it comes back.
            content.Children.Remove(editor);
        }
        if (_isSaved)
            SaveNote();
    }

    // Kept while another dialog is open, with what was written so far. Only when it goes on about the other side of a transfer, that is saved with the side it
    // was written for, and is taken back with the rest.
    private NoteEditor Editor()
    {
        if (_editor is not null && _noted?.Id == _row.WithNote.Id)
            return _editor;
        SaveNote();
        Read();
        _noted = _row.WithNote;
        var editor = _editor = new NoteEditor(_noted) { NoteHeight = 60 };
        editor.Changed += () =>
        {
            _isReading = editor.IsReading;
            ShowSave();
            Turn();
        };
        return editor;
    }

    private void SaveNote()
    {
        // It can have been deleted on another PC meanwhile.
        if (_editor is not null && _noted is not null && Exists(_noted.Id) && _editor.Save() is { } done)
            Keep("note", done.Text, done.Undo);
    }

    private NoteEditor? _editor;

    // Only while there is something to save. Until it is saved it stays on this PC, and nothing from another one changes the payment meanwhile.
    private void ShowSave()
    {
        if (_dialog is null)
            return;
        var hasChanges = Data.HasGathered || _editor?.HasChanges == true;
        _dialog.IsPrimaryButtonEnabled = !_isReading && hasChanges;
        AppServices.Sync.IsHeld = hasChanges || _isReading;
    }

    private static bool Exists(string id) => Data.Rows.Any(r => r.Id == id);

    /// <summary>The payment as it is now. False when it is gone.</summary>
    private bool Read()
    {
        if (Data.Rows.FirstOrDefault(r => r.Id == _row.Id) is not { } now)
            return false;
        _row.Layout.SharesCosts = Data.SharesCosts;
        _row.Update(now, _isPair ? now.OtherSide : null);
        return true;
    }

    private void OnDataChanged(object? sender, EventArgs e)
    {
        if (!Read())
        {
            _dialog?.Hide();
            return;
        }
        // Not for what is about other payments, as a list that is open would close.
        if (Shown() != _shown)
            Fill();
        Turn();
    }

    private string Sides() => $"{_row.Id} {_row.Other?.Id}";

    // Opened anew once it is about one side of a transfer, or about both again. What was written so far is kept with the side it was written for. While a
    // file is being read that waits, as the file belongs to that side too.
    private void Turn()
    {
        if (_next is null && Sides() != _sides)
            Leave(() => Task.CompletedTask);
    }

    private string Shown() => string.Join('\n', _row.Layout.SharesCosts, _row.Row.Tx.Date, _row.Row.Tx.Description, _row.Amount, _row.Row.Tx.Currency, _row.Id, _row.Other?.Id, _row.Row.CategoryId, _row.CategoryPath, _row.Row.Tag, _row.KindId, Tag(_row), _row.EventName, _row.SourceLabel, _row.Reason, _row.Row.IsPayingBack);

    private void Fact(string name, FrameworkElement value, bool isControl = false)
    {
        var label = Ui.Text(name, "MutedCaptionStyle");
        // On the first line of what stands next to it, which is a little larger.
        label.Margin = new Thickness(0, isControl ? 8 : 2, 0, 0);
        _facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(label, _facts.RowDefinitions.Count - 1);
        Grid.SetRow(value, _facts.RowDefinitions.Count - 1);
        Grid.SetColumn(value, 1);
        _facts.Children.Add(label);
        _facts.Children.Add(value);
    }

    private void Say(string name, string value)
    {
        if (value == "")
            return;
        var text = Ui.Text(value);
        text.IsTextSelectionEnabled = true;
        AutomationProperties.SetName(text, $"{name}: {value}");
        Fact(name, text);
    }

    private void Fill()
    {
        _shown = Shown();
        _facts.Children.Clear();
        _facts.RowDefinitions.Clear();
        _controls.Clear();
        var tx = _row.Row.Tx;
        // A transfer that is only about one of its sides from now on has that side's.
        (_name.Text, _amount.Text, _amount.Style, _amount.FontSize) = (tx.Description, _row.Amount, _row.AmountStyle, 20);
        if (_row.Other is { Tx: var arrived })
        {
            Say("Left", EventText.LongDate(tx.Date));
            Fact("From", Account(_row.Row));
            Say("Arrived", EventText.LongDate(arrived.Date));
            Fact("To", Account(_row.Other));
            // Changed into another currency on the way, or with a fee taken off.
            if (arrived.Amount != -tx.Amount || arrived.Currency != tx.Currency)
                Say("Amount there", Money.Format(arrived.Amount, arrived.Currency));
            Say("Description", string.Join(Environment.NewLine, new[] { tx.Description, arrived.Description }.Where(t => t != "").Distinct()));
        }
        else
        {
            Say("Date", EventText.LongDate(tx.Date));
            Say(tx.Amount < 0 ? "Paid to" : "Received from", string.Join(Environment.NewLine, new[] { tx.Counterparty == tx.Description ? "" : tx.Counterparty, tx.CounterpartyIban }.Where(t => t != "")));
            Fact("Account", Account(_row.Row));
        }
        Say("Bank's category", tx.BankCategory);
        ShowCategory();
        ShowTag();
        ShowEvent();
        // Both sides can have a note or files. Only one of them is changed here.
        if (_row.IsPair && _row.Both.FirstOrDefault(r => r.Id != _noted?.Id) is { } second)
        {
            var also = new[] { Data.NoteOf(second.Id) ?? "", string.Join(", ", Data.FilesOf(second.Id).Select(f => f.Name)) }.Where(t => t != "").ToList();
            if (also.Count > 0)
                Say("Also noted", $"{string.Join(Environment.NewLine, also)}{Environment.NewLine}For {second.Tx.Account}. Choose \"Show both sides\" in the menu to change it.");
        }
        // Without a reason there is only how, such as "You".
        Say("Why", _row.HasSource == Visibility.Collapsed ? "" : _row.Reason == "" ? _row.SourceLabel : _row.Reason);
    }

    // -------------------------------------------------------------------- what can be changed

    /// <summary>What to say once it is saved.</summary>
    /// <param name="part">What of the payment was changed. Of several changes to it, the last one counts.</param>
    private void Keep(string part, string text, UndoStep undo)
    {
        if (undo.IsEmpty)
            return;
        _done.RemoveAll(d => d.Part == part);
        _done.Add((part, text));
        ShowSave();
    }

    // What was pressed is made anew with what it says now, so the cursor would be lost.
    private void Back(string control) => _facts.DispatcherQueue.Later(() =>
    {
        if (_dialog is not null && _controls.TryGetValue(control, out var now))
            now.Focus(FocusState.Programmatic);
    });

    private void Leave(Func<Task> next)
    {
        // The dialog doesn't close then, and it must not happen later either.
        if (_isReading || _dialog is null)
            return;
        _next = next;
        _dialog.Hide();
    }

    private Button SplitButton()
    {
        var split = new Button { Content = _row.Row.IsSplit ? "Change split…" : "Split…", VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(split, _row.Row.IsSplit ? "Change how it is split" : "Split it into several categories");
        split.Click += (_, _) => Leave(async () =>
        {
            if (await RowDialogs.SplitAsync(_row.Row) is { } done)
                Keep("category", done.Text, done.Undo);
        });
        return split;
    }

    private void ShowCategory()
    {
        var row = _row.Row;
        if (row.IsPayingBack || row.IsSplit)
        {
            Button button;
            if (row.IsPayingBack)
            {
                button = new Button { Content = "Not paying back" };
                button.Click += (_, _) =>
                {
                    var done = OwesText.NotPayBack([_row.Row]);
                    Keep("category", done.Text, done.Undo);
                    Back("Category");
                };
            }
            else
            {
                button = SplitButton();
            }
            _controls["Category"] = button;
            Fact("Category", new StackPanel { Spacing = 8, Children = { Lines(_row), button } });
            return;
        }
        var category = new CategoryButton
        {
            SelectedId = row.CategoryId, EmptyText = _row.CategoryPath, HorizontalAlignment = HorizontalAlignment.Stretch,
            Offer = () => RowChanges.Offered(_row.Row),
        };
        category.Filing = File;
        _controls["Category"] = category;
        var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { category } };
        // Each side of a transfer is split on its own, in the list.
        if (!_row.IsPair)
        {
            var split = SplitButton();
            Grid.SetColumn(split, 1);
            line.Children.Add(split);
        }
        Fact("Category", line, isControl: true);
    }

#if DEBUG
    /// <summary>For pictures: the one that is open files its payment there, as the list of categories closes itself when the window isn't in front.</summary>
    public static Action<string>? TryFile { get; private set; }
#endif

    private void File(string? categoryId, UndoStep? added)
    {
        if (categoryId is null)
            return;
        var (undo, text, filed) = RowChanges.File(_row.Row, _row.Other, categoryId, added);
        Keep("category", text ?? RowChanges.FiledAs(Data.Rows.FirstOrDefault(r => r.Id == filed.Id) ?? filed), undo);
        if (text is not null)
        {
            // From here on it is about the side that was filed.
            _isPair = false;
            _row.Update(Data.Rows.FirstOrDefault(r => r.Id == filed.Id) ?? filed, null);
            if (Shown() != _shown)
                Fill();
            Turn();
        }
        Back("Category");
    }

    private void ShowTag()
    {
        var row = _row.Row;
        if (_row.HasTag == Visibility.Collapsed)
        {
            Say("Tag", Tag(_row));
            return;
        }
        var tags = new TagButtons();
        tags.Show(row.Tag, _row.KindId, row.Tx.Date, _row.HasKindArrow == Visibility.Visible);
        // Not at once, as the buttons are made anew with what they say then.
        tags.Picked += (tag, kindId) => _facts.DispatcherQueue.Later(() => SetTag(tag, kindId));
        _controls["Tag"] = tags.Chosen;
        var line = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }, Children = { tags.View } };
        var says = Ui.Text(Tag(_row) is { Length: > 0 } parts ? parts : row.Tag switch { Tags.Shared => "You pay for it together", Tags.Private => "Only yours", _ => "Not tagged" }, "MutedCaptionStyle");
        says.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(says, 1);
        line.Children.Add(says);
        Fact("Tag", line, isControl: true);
    }

    // For this payment only. Later ones get the tag of their category.
    private void SetTag(string tag, string? picked)
    {
        // It can have closed meanwhile, or be about a split by now.
        if (_dialog is null || _row.HasTag == Visibility.Collapsed)
            return;
        var row = _row.Row;
        // As in a split: with one kind Shared names none, unless the event or category goes another way, so it goes along when those change.
        var usual = Data.Sharing.Resolve(Data.Events.Find(row.Events.Of(0, 1))?.Kind ?? (row.CategoryId is { } category ? Data.Tree.DefaultKind(category) : null));
        if (!Data.Sharing.HasKinds && picked == Data.Sharing.Usual?.Id && picked == usual)
            picked = null;
        var undo = Data.SetTag([_row.Id], tag, picked);
        var now = Data.Rows.FirstOrDefault(r => r.Id == _row.Id) ?? row;
        Keep("tag", picked is null ? RowChanges.FiledAs(now, isTagOnly: true) : $"{RowChanges.SharedAs(now.Parts[0].KindId)}.", undo);
        Back("Tag");
    }

    private void ShowEvent()
    {
        if (!_row.Row.CanBeInEvent)
        {
            Say("Event", _row.EventName);
            return;
        }
        var label = new TextBlock { Text = _row.EventName == "" ? "Add to event…" : _row.EventName, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        var pick = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = EventText.Glyph, FontSize = 14 }, label } } };
        AutomationProperties.SetName(pick, _row.EventName == "" ? "Add to event" : $"Event: {_row.EventName}. Change");
        pick.Click += (_, _) => EventPicker.Show(pick, [_row.Row], new EventChoices(
            id => AddToEvent(id, null),
            name =>
            {
                if (name is not null)
                    AddToEvent(null, name);
            },
            id =>
            {
                // The list can have been open while a sync deleted the event or merged it.
                if (Data.Events.Find(id) is { } now)
                    Keep("event", $"Taken out of {now.Name}.", Data.TakeOut([_row.Id], now.Id));
                Back("Event");
            }, HasPage: false));
        _controls["Event"] = pick;
        Fact("Event", pick, isControl: true);
    }

    private void AddToEvent(string? eventId, string? newName)
    {
        if (eventId is not null && (eventId = Data.Events.Resolve(eventId)) is null)
            return;
        // Which event it leaves can be seen here, but not which lines of a split go along.
        if (_row.Row.IsSplit && EventDialogs.InOther([_row.Row], eventId).Count > 0)
        {
            Leave(async () =>
            {
                if (await EventDialogs.MayMoveAsync([_row.Row], eventId, Data.Events.Find(eventId)?.Name ?? newName!))
                    Add();
            });
            return;
        }
        Add();
        Back("Event");

        void Add()
        {
            // It can have been deleted, or the name taken, while the question was open.
            if (eventId is not null ? (eventId = Data.Events.Resolve(eventId)) is null : Data.Events.NameProblem(newName!) is not null)
                return;
            var (made, id) = eventId is null ? Data.AddEvent(newName!) : (null, eventId);
            Keep("event", $"Added to {Data.Events.Find(id)!.Name}.", Data.After(made, () => Data.SetEvent([_row.Id], id)));
        }
    }

    // -------------------------------------------------------------------- what is only shown

    private static AccountName Account(LedgerRow side) => new() { Text = side.Tx.Account, IsForInvesting = side.IsAccountForInvesting, TextStyle = Ui.Style("BodyTextBlockStyle"), Lines = 2 };

    private static StackPanel Lines(ReviewRow row)
    {
        var lines = new StackPanel { Spacing = 2 };
        foreach (var part in row.Row.IsSplit ? row.Row.Split.Select(l => ((string?)l.CategoryId, (decimal?)l.Amount)) : [(row.Row.CategoryId, null)])
        {
            var (id, amount) = part;
            var tree = AppServices.Workspace.Tree;
            var path = !row.Row.IsSplit ? row.CategoryPath : tree.Leaf(id) is { } leaf ? tree.Path(leaf.Id) : Categorizer.UncategorizedCategory;
            var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
            if (!row.Row.IsPayingBack && tree.Leaf(id) is not null)
                line.Children.Add(Ui.CategoryIcon(id));
            var text = Ui.Text(amount is { } much ? $"{path} · {Money.Format(much, row.Row.Tx.Currency)}" : path);
            Grid.SetColumn(text, line.Children.Count);
            Grid.SetColumnSpan(text, 2 - line.Children.Count);
            line.Children.Add(text);
            lines.Children.Add(line);
        }
        return lines;
    }

    /// <summary>"You 60% · Anna 40% · Anna's part 33.05 €". For each line of a split payment, with its amount and tag in front.</summary>
    private static string Tag(ReviewRow row)
    {
        var data = AppServices.Workspace;
        if (!data.SharesCosts || row.Row.IsPayingBack)
            return "";
        return string.Join(Environment.NewLine, row.Row.Parts.Where(p => p.Tag is not null && CategoryTree.HasTags(p.SectionId)).Select(part =>
        {
            var kind = data.Sharing.Find(part.KindId);
            var theirs = kind is null ? 0 : part.Original - data.Sharing.Mine(part.Original, part.KindId, row.Row.Tx.Date);
            var says = new[]
            {
                !row.Row.IsSplit ? "" : kind is null ? part.Tag! : SharingText.Label(kind),
                kind is null ? "" : SharingText.Pair(kind.On(row.Row.Tx.Date).Mine),
                theirs == 0 ? "" : $"{SharingText.Partner}'s part {Money.Format(Math.Abs(theirs), row.Row.Tx.Currency)}",
            }.Where(t => t != "");
            return (row.Row.IsSplit ? $"{Money.Format(Math.Abs(part.Original), row.Row.Tx.Currency)}: " : "") + string.Join(" · ", says);
        }));
    }

    // Made when it is opened, as most of the time nobody does.
    private static Expander Line(LedgerRow side, bool isPair, bool isOpen)
    {
        var line = new Expander
        {
            Header = isPair ? $"The bank's own line, {side.Tx.Account}" : "The bank's own line",
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        line.Expanding += (_, _) => line.Content ??= new BankLineView(side.Tx);
        line.IsExpanded = isOpen;
        return line;
    }
}
