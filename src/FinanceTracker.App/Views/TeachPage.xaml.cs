using System.Collections.ObjectModel;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using FinanceTracker.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>A way to file a merchant in one click.</summary>
public sealed class TeachChoice(TeachCard card, PastChoice choice)
{
    public string Label { get; } = AppServices.Workspace.Tree.ShortPath(choice.CategoryId!) + (choice.Tag is null ? "" : $", {choice.Tag}");
    public string Spoken => $"File {card.Name} as {Label}";

    // A tag the user has just picked on the card counts for more than the one that comes with the choice.
    public void Choose() => card.File(choice.CategoryId!, card.Tag ?? choice.Tag);
}

/// <summary>A merchant waiting for a decision.</summary>
public sealed class TeachCard
{
    private readonly TeachPage _page;

    internal TeachCard(OpenMerchant merchant, TeachPage page)
    {
        (Merchant, _page) = (merchant, page);
        var rows = merchant.Rows;
        var (from, to) = (rows.Min(r => r.Month), rows.Max(r => r.Month));
        var when = from == to ? from.Label : from.Year == to.Year ? $"{from.Name}–{to.Label}" : $"{from.Label}–{to.Label}";
        var currencies = rows.Select(r => r.Tx.Currency).Distinct().ToList();
        var amounts = rows.Select(r => Math.Abs(r.Tx.Amount)).ToList();
        var much = currencies.Count > 1 ? ""
            : amounts.Min() == amounts.Max() ? $" · {Money.Format(amounts[0], currencies[0])}"
            : $" · {Money.Format(amounts.Min(), currencies[0])} to {Money.Format(amounts.Max(), currencies[0])}";
        Details = $"{Ui.Rows(rows.Count)}{(merchant.IsOut ? "" : " of money in")} · {when}{much}";
        Choices = merchant.Choices.Select(c => new TeachChoice(this, c)).ToList();
    }

    internal OpenMerchant Merchant { get; }
    internal string? Tag { get; private set; }
    public string Name => Merchant.Name;
    public string Group => $"{Merchant.Key} {Merchant.IsOut}";
    public string Details { get; }
    public IReadOnlyList<TeachChoice> Choices { get; }
    public Visibility HasChoices => Ui.Show(Choices.Count > 0);
    public string ShowRowsName => $"Show rows of {Name}";
    public string ChooseName => $"Choose category for {Name}";
    public string SharedName => $"{Name} is Shared";
    public string PrivateName => $"{Name} is Private";

    public void SetShared() => Tag = Tags.Shared;

    public void SetPrivate() => Tag = Tags.Private;

    public void ShowRows() => App.MainWindow.Go("review", new ReviewRequest(Merchant.Rows.Select(r => r.Id).ToList(), Name, IsAnyMonth: true));

    internal void File(string categoryId, string? tag) => _page.File(this, categoryId, tag);
}

/// <summary>Files merchants rather than rows, over every month: the quickest way through a whole year.</summary>
public sealed partial class TeachPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    private readonly ObservableCollection<TeachCard> _cards = [];
    private UndoStep? _undo;
    private (OpenMerchant Merchant, string CategoryId, string? Tag)? _last;

    public TeachPage()
    {
        InitializeComponent();
        List.ItemsSource = _cards;
        Refresh();
        Data.Changed += OnDataChanged;
        AppServices.Sorting.Changed += OnDataChanged;
        Unloaded += (_, _) =>
        {
            Data.Changed -= OnDataChanged;
            AppServices.Sorting.Changed -= OnDataChanged;
        };
    }

    private static Workspace Data => AppServices.Workspace;

    private void OnDataChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var rows = Data.Rows;
        var open = Teaching.Open(rows);
        Show(open);
        Nothing.Visibility = Ui.Show(open.Count == 0);

        var left = rows.Count(r => r.NeedsReview);
        ProgressPanel.Visibility = Ui.Show(rows.Count > 0);
        FiledBar.Maximum = Math.Max(1, rows.Count);
        FiledBar.Value = rows.Count - left;
        var sorting = AppServices.Sorting;
        FiledText.Text = $"{rows.Count - left:N0} of {Ui.Rows(rows.Count)} filed · {(open.Count == 1 ? "1 merchant" : $"{open.Count:N0} merchants")} left"
            + (sorting.IsRunning ? " · AI is adding suggestions" : "");

        var others = rows.Where(r => r.NeedsReview && !Teaching.IsOpen(r)).ToList();
        Foot.Visibility = Ui.Show(others.Count > 0);
        FootText.Text = $"{Ui.Rows(others.Count)} can't be filed by merchant, such as payments to people and transfers ·";
    }

    // In place, so the list stays where it was scrolled to and a tag just picked isn't lost.
    private void Show(IReadOnlyList<OpenMerchant> open)
    {
        static bool IsSame(OpenMerchant a, OpenMerchant b) => a.Rows.Select(r => r.Id).SequenceEqual(b.Rows.Select(r => r.Id))
            && a.Choices.Select(c => (c.CategoryId, c.Tag)).SequenceEqual(b.Choices.Select(c => (c.CategoryId, c.Tag)));

        var wanted = open.ToDictionary(m => (m.Key, m.IsOut));
        for (var i = _cards.Count - 1; i >= 0; i--)
        {
            if (!wanted.TryGetValue((_cards[i].Merchant.Key, _cards[i].Merchant.IsOut), out var merchant) || !IsSame(merchant, _cards[i].Merchant))
                _cards.RemoveAt(i);
        }
        for (var i = 0; i < open.Count; i++)
        {
            if (i < _cards.Count && _cards[i].Merchant.Key == open[i].Key && _cards[i].Merchant.IsOut == open[i].IsOut)
                continue;
            var at = _cards.ToList().FindIndex(c => c.Merchant.Key == open[i].Key && c.Merchant.IsOut == open[i].IsOut);
            if (at >= 0)
                _cards.Move(at, i);
            else
                _cards.Insert(i, new TeachCard(open[i], this));
        }
    }

    private void OnChooseCategory(object sender, RoutedEventArgs e)
    {
        var card = (TeachCard)((FrameworkElement)sender).Tag;
        var suggested = card.Merchant.Choices.Select(c => (c.CategoryId!, Confidence.Medium)).DistinctBy(c => c.Item1).ToList();
        CategoryPicker.Show((FrameworkElement)sender, null, suggested.Count == 0 ? new PickerOptions() : new PickerOptions(suggested), id =>
        {
            if (id is not null)
                File(card, id, card.Tag);
        });
    }

    internal void File(TeachCard card, string categoryId, string? tag)
    {
        var merchant = card.Merchant;
        _last = (merchant, categoryId, tag);
        _undo = Data.Teach([merchant], categoryId, tag);
        var related = Teaching.Related(Data.Rows, merchant.Key, merchant.IsOut, categoryId);
        RelatedLink.Visibility = Ui.Show(related.Count > 0);
        RelatedLink.Content = related.Count == 1 ? $"File '{related[0].Merchant.Name}' the same way?" : $"File {related.Count:N0} merchants with a similar name the same way?";
        Tell($"{merchant.Name}: {Ui.Rows(merchant.Rows.Count)} filed as {Named(categoryId, tag)}.");
    }

    private static string Named(string categoryId, string? tag) => Data.Tree.Path(categoryId) + (tag is null ? "" : $", {tag}");

    private void Tell(string text)
    {
        DoneBar.Message = text;
        DoneBar.IsOpen = true;
    }

    private async void OnRelated(object sender, RoutedEventArgs e)
    {
        if (_last is not { } last)
            return;
        var boxes = Teaching.Related(Data.Rows, last.Merchant.Key, last.Merchant.IsOut, last.CategoryId)
            .Select(r => new CheckBox { Content = $"{r.Merchant.Name} · {Ui.Rows(r.Merchant.Rows.Count)}", IsChecked = r.IsLikely, Tag = r.Merchant }).ToList();
        if (boxes.Count == 0)
            return;
        var list = new StackPanel();
        foreach (var box in boxes)
            list.Children.Add(box);
        var dialog = Ui.Dialog("Merchants with a similar name", new StackPanel
        {
            Spacing = 12,
            Children = { Ui.Text($"Untick the ones that aren't {Named(last.CategoryId, last.Tag)}."), new ScrollViewer { Content = list, MaxHeight = 360 } },
        }, "File them");
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary)
            return;
        var chosen = boxes.Where(b => b.IsChecked == true).Select(b => (OpenMerchant)b.Tag).ToList();
        if (chosen.Count == 0)
            return;
        _undo = Data.Teach(chosen, last.CategoryId, last.Tag);
        RelatedLink.Visibility = Visibility.Collapsed;
        Tell($"{(chosen.Count == 1 ? chosen[0].Name : $"{chosen.Count:N0} merchants")}: {Ui.Rows(chosen.Sum(m => m.Rows.Count))} filed as {Named(last.CategoryId, last.Tag)}.");
    }

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        DoneBar.IsOpen = false;
        if (_undo is { } undo)
            Data.Undo(undo);
        _undo = null;
    }

    private void OnOthers(object sender, RoutedEventArgs e) =>
        App.MainWindow.Go("review", new ReviewRequest(Data.Rows.Where(r => r.NeedsReview && !Teaching.IsOpen(r)).Select(r => r.Id).ToList(), "Not by merchant", IsAnyMonth: true));

#if DEBUG
    public Task DebugStepAsync(string step)
    {
        if (step.StartsWith("file ", StringComparison.Ordinal))
            File(_cards.First(c => c.Name == step[5..]), CategoryTree.SeedId("Spending", "Groceries", "Supermarket"), null);
        else if (step == "related")
            OnRelated(this, new RoutedEventArgs());
        else if (step == "ai")
            AppServices.Sorting.Start(Data.Rows.Select(r => r.Id));
        return Task.CompletedTask;
    }
#endif
}
