using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>A transaction that was found. There can be thousands, so its texts are made when it comes into view.</summary>
public sealed class SearchLine
{
    private readonly SearchHit _hit;
    private readonly HistoryTransaction _row;

    internal SearchLine(SearchHit hit, string baseCurrency) => (_hit, _row) = (hit, new HistoryTransaction(hit.Row, baseCurrency));

    public string Date => _row.Date;
    public string Description => _row.Description;
    public string Category => _row.Category;
    public string Account => _row.Account;
    public bool IsForInvesting => _row.IsForInvesting;
    public string Events => EventDialogs.Names(_hit.Row);
    public Visibility HasEvents => Ui.Show(_hit.Row.EventIds.Count > 0);
    public string Amount => Money.Format(_hit.Amount, _hit.Currency);
    public Style AmountStyle => Ui.Style(_hit.Amount > 0 ? "IncomingAmountStyle" : "AmountStyle");

    /// <summary>Of a split payment, when only some of its lines fit, or one that was converted for an answer.</summary>
    public Visibility IsPart => Ui.Show(HasWhole);
    private bool HasWhole => _hit.Amount != _hit.Row.Tx.Amount || _hit.Row.Converted is not null;
    public string Whole => (_hit.Row.Converted is null || _hit.Row.IsSplit ? "of " : "") + Money.Format(_hit.Row.Tx.Amount, _hit.Row.Tx.Currency) + (_hit.Row.Converted is null ? "" : ", converted");

    public string Spoken => Columns.Spoken((ListColumns.Date, Date), (ListColumns.Description, Description), (ListColumns.Amount, Amount + (HasWhole ? $" {Whole}" : "")), (ListColumns.Category, Category), (ListColumns.Account, AccountName.Spoken(Account, IsForInvesting))) + (Events == "" ? "" : $", {Events}") + ". Open in Transactions";
    public void Click() => _row.Click();
    public string RowId => _row.RowId;
}

/// <summary>Finds transactions of any month by words, amount, dates and how they are filed, and keeps searches the user wants again.</summary>
public sealed partial class SearchPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    private const string AnyText = "Any";

    private readonly TextBox _amountFrom = Amount("Smallest amount", "From"), _amountTo = Amount("Largest amount", "To");
    private readonly CalendarDatePicker _from = Date("First date", "From"), _to = Date("Last date", "To");
    private readonly ComboBox _account = new() { HorizontalAlignment = HorizontalAlignment.Stretch }, _tag = new() { HorizontalAlignment = HorizontalAlignment.Stretch }, _event = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _category = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    // The calendar and the list of categories have no way to choose none.
    private readonly HyperlinkButton _anyDate = Any("Any date"), _anyCategory = Any("Any category");
    private readonly List<FrameworkElement> _cells = [];
    private readonly FrameworkElement _tagCell, _eventCell;
    private readonly DispatcherQueueTimer _soon;

    // What the boxes stand for, in their order.
    private List<string?> _accounts = [], _tags = [], _events = [];
    private string? _categoryId;

    // What a newer version of the app asks for in a search that was opened here. It goes when the user starts over.
    private Dictionary<string, System.Text.Json.JsonElement>? _unknown;
    private bool _isFilling;
    private IReadOnlyList<SearchHit> _hits = [];

    // What the question on top asks of the transactions in the form. Null while there is no answer.
    private Wanted? _measure;
    private Wanted _of = Wanted.Spent;
    private bool _isGone;
    private CancellationTokenSource? _asking;

    public SearchPage()
    {
        InitializeComponent();
        // The box tells of its text a moment later. On a page that was left by then, that fails.
        Unloaded += (_, _) => Box.TextChanged -= OnTextChanged;
        _cells.Add(Labelled("Amount", Pair(_amountFrom, _amountTo)));
        _anyDate.Click += (_, _) => Fill(Now() with { From = null, To = null }, (_amountFrom.Text, _amountTo.Text), _measure, _of);
        _cells.Add(Labelled("Dates", Pair(_from, _to), _anyDate));
        _anyCategory.Click += (_, _) => Fill(Now() with { CategoryId = null }, (_amountFrom.Text, _amountTo.Text), _measure, _of);
        _cells.Add(Labelled("Category", _category, _anyCategory));
        _cells.Add(Labelled("Account", Named(_account, "Account")));
        _cells.Add(_tagCell = Labelled("Shared or Private", Named(_tag, "Shared or Private")));
        _cells.Add(_eventCell = Labelled("Event", Named(_event, "Event")));
        foreach (var cell in _cells)
            Filters.Children.Add(cell);

        // Once the typing pauses.
        _soon = DispatcherQueue.CreateTimer();
        (_soon.Interval, _soon.IsRepeating) = (TimeSpan.FromMilliseconds(150), false);
        _soon.Tick += (_, _) => Problems.Guard(Run);
        foreach (var box in new[] { _amountFrom, _amountTo })
            box.TextChanged += (_, _) => Soon();
        foreach (var date in new[] { _from, _to })
            date.DateChanged += (_, _) => Changed();
        foreach (var box in new[] { _account, _tag, _event })
            box.SelectionChanged += (_, _) => Changed();
        _category.Click += (_, _) => CategoryPicker.Show(_category, _categoryId, new PickerOptions(AllowUncategorized: true, Categories: true), (id, added) =>
        {
            if (added is not null)
                Data.Confirm(added);
            _categoryId = id ?? RowSearch.None;
            ShowCategory();
            Changed();
        });

        Data.Changed += OnDataChanged;
        // It can be downloaded, or deleted, while this page is open.
        AppServices.Model.ModelsChanged += OnModelsChanged;
        OnModelsChanged(this, EventArgs.Empty);
        Unloaded += (_, _) =>
        {
            _soon.Stop();
            Data.Changed -= OnDataChanged;
            AppServices.Model.ModelsChanged -= OnModelsChanged;
            _isGone = true;
            _asking?.Cancel();
            GiveBackMemory();
        };
        Loaded += (_, _) => FocusBox();
    }

    private static Workspace Data => AppServices.Workspace;

    internal void FocusBox() => Box.Focus(FocusState.Programmatic);

    protected override void OnNavigatedTo(NavigationEventArgs e) => Fill(new RowSearch());

    // ------------------------------------------------------------------- coming back

    public YearMonth ShownMonth => AppServices.Month;

    // The amounts as typed, also when they aren't amounts: without them the search would come back as a broader one.
    private sealed record ViewState(RowSearch Search, string AmountFrom, string AmountTo, string? Question = null, Wanted? Wanted = null, Wanted Of = Wanted.Spent);

    public string SaveViewState() => ViewStates.Write(new ViewState(Now(), _amountFrom.Text, _amountTo.Text, QuestionBox.Text, _measure, _of));

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<ViewState>(state) is { Search: { } search, AmountFrom: { } from, AmountTo: { } to } was)
        {
            QuestionBox.Text = was.Question ?? "";
            // Without the model there is nothing on the page that would say what the answer is to.
            Fill(search, (from, to), AppServices.Model.IsOn ? was.Wanted : null, was.Of);
        }
    }

    // ------------------------------------------------------------------- the form

    private static TextBox Amount(string name, string placeholder)
    {
        var box = new TextBox { PlaceholderText = placeholder, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static CalendarDatePicker Date(string name, string placeholder)
    {
        var date = new CalendarDatePicker
        {
            PlaceholderText = placeholder, DateFormat = "{day.integer} {month.abbreviated} {year.full}", FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday,
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0,
        };
        AutomationProperties.SetName(date, name);
        return date;
    }

    private static ComboBox Named(ComboBox box, string name)
    {
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }, Children = { left, right } };
    }

    private static HyperlinkButton Any(string name)
    {
        var link = new HyperlinkButton { Content = "Any", Style = Ui.Style("LinkStyle"), FontSize = 12, Padding = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(link, name);
        return link;
    }

    // What is in it has names of its own.
    private static StackPanel Labelled(string label, FrameworkElement content, HyperlinkButton? any = null)
    {
        // As high with the link as without it, or the fields next to each other would move apart.
        var head = new Grid { Height = 22, Children = { Ui.Text(label, "MutedCaptionStyle") } };
        if (any is not null)
            head.Children.Add(any);
        return new StackPanel { Spacing = 4, Children = { head, content } };
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Place();

    // As many next to each other as there is room for.
    private void Place()
    {
        var shown = _cells.Where(c => c.Visibility == Visibility.Visible).ToList();
        var columns = Math.Min(shown.Count, ActualWidth >= 1500 ? 6 : ActualWidth >= 760 ? 3 : 2);
        Filters.ColumnDefinitions.Clear();
        Filters.RowDefinitions.Clear();
        for (var i = 0; i < columns; i++)
            Filters.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i * columns < shown.Count; i++)
            Filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < shown.Count; i++)
        {
            Grid.SetColumn(shown[i], i % columns);
            Grid.SetRow(shown[i], i / columns);
        }
    }

    /// <summary>Shows a search in the form and runs it.</summary>
    private void Fill(RowSearch search, (string From, string To)? amounts = null, Wanted? measure = null, Wanted of = Wanted.Spent)
    {
        // What is asked for now takes the place of a question the model is still reading.
        _asking?.Cancel();
        _isFilling = true;
        (_measure, _of, AnswerPanel.Visibility) = (measure, of, Visibility.Collapsed);
        Box.Text = search.Text;
        (_amountFrom.Text, _amountTo.Text) = amounts ?? (Shown(search.AmountFrom), Shown(search.AmountTo));
        (_from.Date, _to.Date) = (search.From is { } from ? SharingDialogs.Moment(from) : null, search.To is { } to ? SharingDialogs.Moment(to) : null);
        (_categoryId, _unknown) = (search.CategoryId, search.Unknown);
        FillChoices(search.Account, search.Tag, search.EventId);
        ShowCategory();
        _isFilling = false;
        ShowSaved();
        Run();

        // With all the places that were typed, or the search would find something else now.
        static string Shown(decimal? amount) => amount?.ToString("0.00##########", System.Globalization.CultureInfo.CurrentCulture) ?? "";
    }

    // What is there to choose from, with what is chosen now. Something that is gone is still named, or the search would change unseen.
    private void FillChoices(string? account, string? tag, string? eventId)
    {
        var accounts = Data.Rows.Select(r => r.Tx.Account).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        _accounts = Choices(_account, [(null, AnyText), .. accounts.Select(a => ((string?)a, a))], account);
        _tags = Choices(_tag, [(null, AnyText), (Tags.Shared, Tags.Shared), (Tags.Private, Tags.Private), (RowSearch.None, "Neither yet")], tag);
        _events = Choices(_event, [(null, AnyText), (RowSearch.Any, "In an event"), (RowSearch.None, "In no event"), .. Data.Events.All.Select(e => ((string?)e.Id, e.Name))], eventId,
            // One that was merged stays itself, as that can be undone, and is called what it became.
            Data.Events.Find(eventId)?.Name ?? "Deleted event");
        _tagCell.Visibility = Ui.Show(Data.SharesCosts || tag is not null);
        _eventCell.Visibility = Ui.Show(Data.Events.All.Count > 0 || eventId is not null);
        Place();
    }

    private static List<string?> Choices(ComboBox box, List<(string? Value, string Text)> choices, string? chosen, string? goneText = null)
    {
        if (choices.All(c => c.Value != chosen))
            choices.Add((chosen, goneText ?? chosen!));
        box.ItemsSource = choices.Select(c => c.Text).ToList();
        box.SelectedIndex = choices.FindIndex(c => c.Value == chosen);
        return choices.Select(c => c.Value).ToList();
    }

    private void ShowCategory()
    {
        var text = _categoryId switch
        {
            null => AnyText,
            RowSearch.None => Categorizer.UncategorizedCategory,
            // Of a question about all of it.
            var id when CategoryTree.IsSection(id) => $"All {Data.Tree.Find(id)!.Name.ToLowerInvariant()}",
            var id => Data.Tree.Find(id) is { } node ? ReviewRow.Short(Data.Tree, node.Id) : "Deleted category",
        };
        var arrow = new FontIcon { Glyph = "\uE70D", FontSize = 12 };
        Grid.SetColumn(arrow, 1);
        _category.Content = new Grid
        {
            ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, arrow },
        };
        AutomationProperties.SetName(_category, $"Category: {text}. Change");
    }

    private RowSearch Now() => new()
    {
        Text = Box.Text,
        AmountFrom = Money.TryParse(_amountFrom.Text, out var from) ? Math.Abs(from) : null,
        AmountTo = Money.TryParse(_amountTo.Text, out var to) ? Math.Abs(to) : null,
        From = SharingDialogs.Day(_from),
        To = SharingDialogs.Day(_to),
        Account = _accounts.ElementAtOrDefault(_account.SelectedIndex),
        CategoryId = _categoryId,
        Tag = _tags.ElementAtOrDefault(_tag.SelectedIndex),
        EventId = _events.ElementAtOrDefault(_event.SelectedIndex),
        Unknown = _unknown,
    };

    private string? Problem(RowSearch search)
    {
        if (search.NeedsNewerApp)
            return "A newer version of the app made this search. Update the app on this PC to use it.";
        foreach (var box in new[] { _amountFrom, _amountTo })
        {
            if (box.Text.Trim() != "" && !Money.TryParse(box.Text, out _))
                return $"'{box.Text.Trim()}' isn't an amount.";
        }
        return search.AmountFrom > search.AmountTo ? "The first amount is larger than the second." : search.From > search.To ? "The first date is after the last." : null;
    }

    private void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box says so a moment after the typing, when the page can have been left already.
        if (this.IsStillShown())
            Soon();
    }

    private void Soon()
    {
        if (!_isFilling)
            _soon.Start();
    }

    private void Changed()
    {
        if (!_isFilling)
            Run();
    }

    private void OnDataChanged(object? sender, EventArgs e)
    {
        var search = Now();
        _isFilling = true;
        FillChoices(search.Account, search.Tag, search.EventId);
        ShowCategory();
        _isFilling = false;
        ShowSaved();
        Run();
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        QuestionBox.Text = "";
        Fill(new RowSearch());
        FocusBox();
    }

    // ------------------------------------------------------------------- a question

    private void OnModelsChanged(object? sender, EventArgs e)
    {
        AskCard.Visibility = Ui.Show(AppServices.Model.IsOn);
        if (_measure is not null && !AppServices.Model.IsOn)
            Fill(Now(), (_amountFrom.Text, _amountTo.Text));
    }

    private void OnAsk(object sender, RoutedEventArgs e) => _ = AskAsync();

    private void OnQuestionKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            _ = AskAsync();
    }

    private async Task AskAsync()
    {
        var question = QuestionBox.Text.Trim();
        if (question == "" || _asking is not null)
            return;
        var asking = _asking = new CancellationTokenSource();
        (AskButton.IsEnabled, Thinking.Visibility, AnswerPanel.Visibility) = (false, Visibility.Visible, Visibility.Collapsed);
        // The answer has to be to what is in the box.
        QuestionBox.IsReadOnly = true;
        // Nor may a change of the data bring the last one back meanwhile.
        _measure = null;
        ThinkingText.Text = "Reading the question. The first one takes some seconds longer.";
        try
        {
            using var held = AppLock.Hold();
            var answer = await AppServices.Model.ReadQuestionAsync(question, Data.Tree, Data.Events.All, asking.Token);
            asking.Token.ThrowIfCancellationRequested();
            _asking = null;
            if (LedgerQuestion.Understand(answer, question, Data, DateOnly.FromDateTime(DateTime.Today)) is { } understood)
                Fill(understood.Search, measure: understood.Wanted, of: understood.Of);
            else
            {
                // Nothing of an earlier question may look like the answer to this one.
                Fill(new RowSearch());
                if (answer is null)
                    Say("The AI model gave no answer.", "Ask again, or use the search below, which works without it.");
                else
                    Say("I can't answer that one.", "Ask what you spent, received, invested or had left, on what and when. One period at a time: \"How much did we spend on groceries in November?\"");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception) when (asking.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            _asking = null;
            Fill(new RowSearch());
            Say("The AI model didn't start.", "Search below works without it. If this goes on, download the model again in Settings.");
        }
        finally
        {
            _asking = null;
            (AskButton.IsEnabled, QuestionBox.IsReadOnly, Thinking.Visibility) = (true, false, Visibility.Collapsed);
            // The page was left while the model was thinking.
            if (_isGone)
                GiveBackMemory();
            asking.Dispose();
        }
    }

    // The model takes some gigabytes. It stays for the next question while this page is open. Also when it was switched off meanwhile.
    private void GiveBackMemory()
    {
        if (_asking is null && !AppServices.Sorting.IsRunning)
            _ = UnloadAsync();

        static async Task UnloadAsync()
        {
            try
            {
                await AppServices.Model.UnloadAsync();
            }
            catch (Exception ex)
            {
                Problems.Log.Note(ex);
            }
        }
    }

    private void Say(string answer, string note)
    {
        AnswerPanel.Visibility = Visibility.Visible;
        SharingDialogs.Say(AnswerText, answer);
        AnswerNote.Text = note;
    }

    // What the app took the question to mean is said each time, as the model gets one in five or so wrong.
    private void ShowAnswer(Answer answer, RowSearch search)
    {
        string Of(decimal amount) => Money.Format(amount, answer.Currency);
        var isIn = answer.Of == Wanted.Received;
        var done = isIn ? "received" : answer.Of == Wanted.Invested ? "invested" : "spent";
        var text = answer.Wanted switch
        {
            Wanted.Left => answer.Months == 0 ? "No transactions then" : answer.Amount < 0 ? $"{Of(-answer.Amount)} more went out than came in" : $"{Of(answer.Amount)} left over",
            _ when answer.Hits.Count == 0 => "Nothing found",
            Wanted.Count => answer.Hits.Count == 1 ? "Once" : $"{answer.Hits.Count:N0} times",
            Wanted.Largest => $"{Of(Math.Abs(answer.Hits[0].Amount))}, {answer.Hits[0].Row.Tx.Description}",
            Wanted.Average => $"{Of(answer.PerMonth)} a month",
            _ when answer.Amount < 0 => $"{Of(-answer.Amount)} more came back than was {done}",
            _ => $"{Of(answer.Amount)} {done}",
        };
        var asked = new[]
        {
            answer.Wanted switch { Wanted.Left => "What was left", Wanted.Count => "How often", Wanted.Largest => "The largest", Wanted.Average => "An average month", _ => char.ToUpperInvariant(done[0]) + done[1..] },
            search.Text.Trim() is { Length: > 0 } name ? $"'{name}'" : "",
            search.CategoryId is null ? "" : search.CategoryId == RowSearch.None ? Categorizer.UncategorizedCategory : CategoryTree.IsSection(search.CategoryId) ? $"all {Data.Tree.Find(search.CategoryId)!.Name.ToLowerInvariant()}" : Data.Tree.Find(search.CategoryId) is { } node ? Data.Tree.ShortPath(node.Id) : "a deleted category",
            search.EventId is null ? "" : Data.Events.Find(search.EventId)?.Name ?? (search.EventId == RowSearch.Any ? "in an event" : search.EventId == RowSearch.None ? "in no event" : "a deleted event"),
            search.Tag is null ? "" : search.Tag == RowSearch.None ? "neither Shared nor Private" : search.Tag,
            search.Account ?? "",
            (search.From, search.To) switch
            {
                (null, null) => "all your data",
                ({ } from, null) => $"since {Day(from)}",
                (null, { } to) => $"until {Day(to)}",
                ({ } from, { } to) => from == to ? Day(from) : $"{Day(from)} to {Day(to)}",
            },
        };
        var notes = new List<string> { $"Understood as: {string.Join(" · ", asked.Where(a => a != ""))}. If that isn't what you meant, change it below." };
        if (answer.Wanted == Wanted.Left)
            notes.Add($"{Of(answer.Income)} came in, {Of(answer.Spent)} was spent and {Of(answer.Invested)} invested.");
        if (answer.Wanted == Wanted.Average && answer.Hits.Count > 0)
            notes.Add($"{Of(answer.Amount)} in {(answer.Months == 1 ? "1 month" : $"{answer.Months} months")} with data.");
        if (answer.Back != 0)
            notes.Add($"{Of(answer.Back)} {(isIn ? "went back" : "came back")}, which isn't taken off.");
        if (Data.Sharing.HasRatio)
            notes.Add(answer.Wanted == Wanted.Left ? "Shared costs count for your share." : "Shared costs count in full.");
        if (answer.Uncategorized > 0)
            notes.Add($"{Ui.Transactions(answer.Uncategorized)} without a category {(answer.Uncategorized == 1 ? "isn't" : "aren't")} counted.");
        if (answer.Hits.Count(h => h.Row.Converted is not null) is > 0 and var converted)
            notes.Add($"{Ui.Transactions(converted)} in other currencies {(converted == 1 ? "is" : "are")} converted to {answer.Currency}.");
        if (answer.OtherCurrency > 0)
            notes.Add($"{Ui.Transactions(answer.OtherCurrency)} in other currencies {(answer.OtherCurrency == 1 ? "isn't" : "aren't")} counted.");
        Say(text, string.Join(" ", notes));

        static string Day(DateOnly date) => date.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
    }

    // ------------------------------------------------------------------- what is found

    private void Run()
    {
        _soon.Stop();
        var (count, months) = (Data.Rows.Count, Data.Months);
        Empty.Visibility = Ui.Show(count == 0);
        Body.Visibility = Form.Visibility = Ui.Show(count > 0);
        Subtitle.Text = count == 0 ? "" : $"{Ui.Transactions(count)}, {(months.Count == 1 ? months[0].Label : $"{months[^1].Label} to {months[0].Label}")}";

        var search = Now();
        var problem = Problem(search);
        var result = problem is not null || search.IsEmpty ? new SearchResult([]) : search.Find(Data);
        // What was left goes by whole months of everything, so with another search it is no answer any more.
        if (problem is null && _measure == Wanted.Left && !IsWholeMonths(search))
            (_measure, AnswerPanel.Visibility) = (null, Visibility.Collapsed);
        // Back as soon as what is wrong in the form is put right.
        if (problem is not null && _measure is not null)
            AnswerPanel.Visibility = Visibility.Collapsed;
        if (problem is null && _measure is { } measure)
        {
            var answer = Answer.For(Data, new LedgerQuestion(measure, search, _of));
            ShowAnswer(answer, search);
            result = new SearchResult(answer.Hits);
        }
        _hits = result.Hits;
        _anyDate.Visibility = Ui.Show(search.From is not null || search.To is not null);
        _anyCategory.Visibility = Ui.Show(search.CategoryId is not null);
        ClearButton.Visibility = Ui.Show(!search.IsEmpty || problem is not null);
        SaveButton.IsEnabled = problem is null && !search.IsEmpty;
        Found.Text = problem ?? (search.IsEmpty ? "Type something, or choose what to look for." : _hits.Count == 0 ? "Nothing found." : $"{Ui.Transactions(_hits.Count)} found");
        Sum.Text = _hits.Count > 0 ? SumOf(result) : problem is null && search.IsEmpty ? "A number finds amounts too: 45 finds everything from 45.00 to 45.99." : "";
        Sum.Visibility = Ui.Show(Sum.Text != "");
        Head.Visibility = Ui.Show(_hits.Count > 0);
        // What the partner paid isn't in Review.
        ReviewButton.Visibility = Ui.Show(_hits.Any(h => h.Row.Added is null));
        // Finding it goes through every transaction, so once rather than for each row.
        var currency = Data.BaseCurrency;
        Lines.SetItems(_hits.Select(h => new SearchLine(h, currency)).ToList());
    }

    private static bool IsWholeMonths(RowSearch search) => search is { Text: "", CategoryId: null, Tag: null, EventId: null, Account: null, AmountFrom: null, AmountTo: null, From: { Day: 1 }, To: { } to }
        && (to.AddDays(1).Day == 1 || to == DateOnly.FromDateTime(DateTime.Today));

    private static string SumOf(SearchResult result) => string.Join(" · ", result.Totals.SelectMany(t => new[]
    {
        t.Out == 0 ? "" : $"{Money.Format(-t.Out, t.Currency)} out", t.In == 0 ? "" : $"{Money.Format(t.In, t.Currency)} in",
    }).Append(result.Transfers == 0 ? "" : $"{(result.Transfers == 1 ? "1 of them is a transfer" : $"{result.Transfers:N0} of them are transfers")} between your own accounts").Where(t => t != ""));

    private void OnRowContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args) => RowChanges.ShowMenu(sender, args);

    private void OnReview(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("review", new ReviewRequest(_hits.Where(h => h.Row.Added is null).Select(h => h.Row.Id).ToList(), Box.Text.Trim() is { Length: > 0 } text ? $"Search: {text}" : "Search", IsAnyMonth: true, WithTransfers: true));

    private void OnImport(object sender, RoutedEventArgs e) => App.MainWindow.Go("import");

    // ------------------------------------------------------------------- saved searches

    private void ShowSaved()
    {
        Saved.Children.Clear();
        foreach (var saved in Data.SavedSearches)
        {
            var delete = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
            delete.Click += (_, _) => Done.Say($"Deleted the search '{saved.Name}'.", Data.DeleteSearch(saved.Id));
            var chip = new SplitButton { Content = saved.Name, FontSize = 13, Flyout = new MenuFlyout { Items = { delete } }, IsEnabled = true };
            AutomationProperties.SetName(chip, $"Saved search: {saved.Name}");
            if (saved.Search.NeedsNewerApp)
                ToolTipService.SetToolTip(chip, "A newer version of the app made this search. Update the app on this PC to use it.");
            else
                chip.Click += (_, _) => Fill(saved.Search);
            Saved.Children.Add(chip);
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var search = Now();
        var name = new TextBox { Text = search.Text.Trim(), MaxLength = 40, PlaceholderText = "Such as Car repairs" };
        var note = Ui.Text("", "MutedCaptionStyle");
        var dialog = Ui.Dialog("Save this search", new StackPanel { Spacing = 8, Width = 360, Children = { Ui.Labelled("Name", name), note } }, "Save");
        void Check()
        {
            dialog.IsPrimaryButtonEnabled = name.Text.Trim() != "";
            note.Text = Data.SavedSearches.Any(s => s.Name.Equals(name.Text.Trim(), StringComparison.OrdinalIgnoreCase)) ? "There is one of this name. This one takes its place." : "It looks through all transactions again each time, also new ones.";
        }
        name.TextChanged += (_, _) => Check();
        Check();
        name.SelectAll();
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary)
            Done.Say($"Saved the search '{name.Text.Trim()}'.", Data.SaveSearch(name.Text, search));
    }

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        var words = step.Split(' ', 2);
        switch (words[0])
        {
            case "question": QuestionBox.Text = words[1]; return AskAsync();
            // As if the model had said it: the question, and its answer.
            case "understood" when words[1].Split('|') is [var asked, var answer]:
                AskCard.Visibility = Visibility.Visible;
                QuestionBox.Text = asked;
                if (LedgerQuestion.Understand(answer, asked, Data, DateOnly.FromDateTime(DateTime.Today)) is { } understood)
                    Fill(understood.Search, measure: understood.Wanted, of: understood.Of);
                break;
            case "text": Box.Text = words[1]; break;
            case "amounts": (_amountFrom.Text, _amountTo.Text) = (words[1].Split(' ')[0], words[1].Split(' ')[1]); break;
            case "category": Fill(Now() with { CategoryId = CategoryTree.SeedId([.. words[1].Split('/')]) }); break;
            case "event": _event.SelectedIndex = int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture); break;
            case "tag": _tag.SelectedIndex = int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture); break;
            case "ask": OnSave(this, new RoutedEventArgs()); break;
            case "keep": Done.Say($"Saved the search '{words[1]}'.", Data.SaveSearch(words[1], Now())); break;
            case "dates": Fill(Now() with { From = DateOnly.Parse(words[1].Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture), To = DateOnly.Parse(words[1].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture) }); break;
            case "clear": OnClear(this, new RoutedEventArgs()); break;
            case "review": OnReview(this, new RoutedEventArgs()); break;
        }
        return Task.CompletedTask;
    }
#endif
}
