using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Transactions the user types in, such as cash. Each returns what was done, or null.</summary>
internal static class ByHandDialogs
{
    private static Workspace Data => AppServices.Workspace;

#if DEBUG
    /// <summary>For pictures: chooses the category in the dialog that is open, as the list of categories closes itself when the window isn't in front.</summary>
    public static Action<string>? TryPick { get; private set; }
#endif

    /// <param name="row">The one to change, or null for a new one.</param>
    public static async Task<(EventDone Done, TransactionByHand Typed)?> AskAsync(LedgerRow? row = null)
    {
        var known = row is null ? null : TransactionByHand.Of(row.Tx);
        var today = DateOnly.FromDateTime(DateTime.Today);
        // Cash is mostly spent.
        var paid = new RadioButton { GroupName = "direction", Content = "Paid", IsChecked = known is null or { Amount: < 0 } };
        var received = new RadioButton { GroupName = "direction", Content = "Received", IsChecked = known is { Amount: > 0 } };
        var what = new TextBox { Text = known?.What ?? "", MaxLength = 100 };
        // One from a PC in another time zone can be of tomorrow.
        var date = SharingDialogs.Dates(known?.Date ?? today, last: known?.Date > today ? known.Date : today);
        var amount = new TextBox { Text = known is null ? "" : Money.ForBox(Math.Abs(known.Amount)), PlaceholderText = Money.ForBox(0), TextAlignment = TextAlignment.Right, MaxLength = 15 };
        // Cash of a trip can be in another currency, as long as the app has seen it before.
        var currencies = Data.Rows.Select(r => r.Tx.Currency).Append(known?.Currency ?? Data.BaseCurrency).Where(c => c != Data.BaseCurrency).Distinct().Order(StringComparer.Ordinal).Prepend(Data.BaseCurrency).ToList();
        var currency = new ComboBox { ItemsSource = currencies, SelectedItem = known?.Currency ?? Data.BaseCurrency, HorizontalAlignment = HorizontalAlignment.Stretch };
        var category = new CategoryButton { Options = new PickerOptions(AllowUncategorized: true), HorizontalAlignment = HorizontalAlignment.Stretch };
        // Chosen, that is the user's decision, which no rule fills in. Not chosen, the rules have a say.
        var isLeftOpen = false;
        var tag = new TagChoice();
        var preview = SharingDialogs.Preview();
        preview.Style = Ui.Style("MutedCaptionStyle");
        var dialog = Ui.Dialog(known is null ? "Add a transaction" : "Change this transaction", null!, known is null ? "Add transaction" : "Save");
        var id = known?.Id ?? AppRule.NewId();
        TransactionByHand? Typed() => what.Text.Trim() == "" || SharingDialogs.Day(date) is not { } day || !Money.TryParse(amount.Text, out var sum) || sum <= 0 || sum != Math.Round(sum, 2) ? null
            : new TransactionByHand(id, day, what.Text.Trim(), paid.IsChecked == true ? -sum : sum, (string)currency.SelectedItem);
        void Check()
        {
            what.PlaceholderText = paid.IsChecked == true ? "Eggs from the farm" : "Birthday money";
            // A tag rule can go by any part of it, also while the rest isn't typed in yet.
            var sum = Money.TryParse(amount.Text, out var much) && much > 0 ? Math.Round(much, 2) : 0;
            tag.Show(known is null ? category.SelectedId : null, new TransactionByHand(id, SharingDialogs.Day(date) ?? today, what.Text.Trim(), paid.IsChecked == true ? -sum : sum, (string)currency.SelectedItem));
            var typed = Typed();
            dialog.IsPrimaryButtonEnabled = typed is not null && typed != known;
            if (typed is null)
            {
                SharingDialogs.Say(preview, "Fill in what it was for, the date and the amount.");
                return;
            }
            SharingDialogs.Say(preview,
                typed.Currency != Data.BaseCurrency && (Data.RateOf(typed.Currency, typed.Date) is null || Data.RateOf(Data.BaseCurrency, typed.Date) is null)
                    ? $"Your totals are in {Data.BaseCurrency}. It counts in them once the app has the exchange rate of that day."
                    : known is null && isLeftOpen ? "It waits in Transactions until you choose a category."
                    : known is null && category.SelectedId is null ? "Without a category, your rules decide, or it waits in Transactions."
                    : $"It is counted in {YearMonth.Of(typed.Date).Label}.",
                typed.Amount < 0 ? $"If the cash came from an ATM, file that withdrawal under {Data.Tree.ShortPath(CategoryTree.OwnAccounts)}. Otherwise the money counts twice." : "",
                row is { IsSplit: true } && typed.Amount != known!.Amount ? "It is split. With another amount it becomes whole again." : "");
        }
        what.TextChanged += (_, _) => Check();
        amount.TextChanged += (_, _) => Check();
        date.DateChanged += (_, _) => Check();
        currency.SelectionChanged += (_, _) => Check();
        category.Picked += (_, _) =>
        {
            isLeftOpen = category.SelectedId is null;
            if (isLeftOpen)
                category.EmptyText = Categorizer.UncategorizedCategory;
            Check();
        };
#if DEBUG
        TryPick = picked =>
        {
            category.SelectedId = picked;
            Check();
        };
#endif
        tag.Changed += Check;
        void Turned()
        {
            // What money is spent on says nothing about money that comes in.
            category.SelectedId = null;
            category.EmptyText = "Choose a category";
            isLeftOpen = false;
            Check();
        }
        received.Checked += (_, _) => Turned();
        paid.Checked += (_, _) => Turned();
        // The cursor starts where the typing does. What stands before that box is chosen already.
        paid.IsTabStop = received.IsTabStop = false;
        what.GotFocus += (_, _) => paid.IsTabStop = received.IsTabStop = true;
        Check();
        var content = new StackPanel
        {
            Spacing = 14,
            Width = 440,
            Children =
            {
                Ui.Text($"For what is in no bank statement, such as cash. It is kept in an account called {TransactionByHand.Account}."),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 32, Children = { paid, received } },
                Ui.Labelled("What for", what),
                SharingDialogs.Side(Ui.Labelled("Date", date), Ui.Labelled(currencies.Count > 1 ? "Amount" : $"Amount ({currencies[0]})", amount)),
            },
        };
        if (currencies.Count > 1)
            content.Children.Add(Ui.Labelled("Currency", currency));
        // One that is there already is filed in Review, like any other.
        if (known is null)
        {
            content.Children.Add(Ui.Labelled("Category (optional)", category));
            content.Children.Add(tag.View);
        }
        content.Children.Add(preview);
        dialog.Content = content;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Typed() is not { } done)
            return null;
        var (picked, kind) = tag.Picked;
        return (known is null ? Add(done, isLeftOpen ? Assignment.Uncategorized : category.SelectedId, picked, kind) : Change(done), done);
    }

    internal static EventDone Add(TransactionByHand typed, string? categoryId, string? tag = null, string? kind = null) => new($"Added {Said(typed)}.", Data.AddByHand(typed, categoryId, tag, kind));

    internal static EventDone Change(TransactionByHand typed) => new($"Saved {Said(typed)}.", Data.ChangeByHand(typed));

    public static EventDone Delete(LedgerRow row) => new($"Deleted {Said(TransactionByHand.Of(row.Tx))}.", Data.DeleteByHand(row.Id));

    private static string Said(TransactionByHand typed) => $"{typed.What}, {Money.Signed(typed.Amount, typed.Currency)} on {Ui.ShortDate(typed.Date)}";
}

/// <summary>Shared or Private for a transaction that is being typed in, with what the partner's share of it comes to.</summary>
internal sealed class TagChoice
{
    private static Workspace Data => AppServices.Workspace;

    private readonly RadioButton _shared, _private;
    private readonly TagLabel _label = new() { Shared = Tags.Shared, FontSize = 13, TextRoom = 160 };
    private readonly Button _arrow;
    private readonly TextBlock _share = SharingDialogs.Preview();

    // What it would be without a choice of the user's, and that choice. A choice that comes to the same isn't kept, so that the payment goes with its category.
    private (string? Tag, string? Kind) _usual, _picked;
    private TransactionByHand? _typed;
    private string? _categoryId;
    private bool _isShowing;

    public TagChoice()
    {
        _shared = new RadioButton { Style = Ui.Style("SegmentStyle"), GroupName = "tag of a new one", Content = _label, Padding = new Thickness(12, 4, 12, 4) };
        _private = new RadioButton { Style = Ui.Style("SegmentStyle"), GroupName = "tag of a new one", Content = new TagLabel { Text = Tags.Private, FontSize = 13 }, Padding = new Thickness(12, 4, 12, 4) };
        _arrow = new Button { Style = Ui.Style("IconButtonStyle"), Width = 24, MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Stretch, Content = new FontIcon { Glyph = "\uE70D", FontSize = 8 } };
        AutomationProperties.SetName(_private, Tags.Private);
        AutomationProperties.SetName(_arrow, "Kind of shared");
        ToolTipService.SetToolTip(_arrow, "Choose how it is shared, or that it is for your partner alone");
        // Not Click: a screen reader selects without one.
        _shared.Checked += (_, _) => Pick(Tags.Shared, null);
        _private.Checked += (_, _) => Pick(Tags.Private, null);
        _arrow.Click += (_, _) => RowChanges.KindMenu(Now.Tag == Tags.Shared ? Now.Kind : null, _typed?.Date, kind => Pick(Tags.Shared, kind)).ShowAt(_arrow);
        _share.Style = Ui.Style("MutedCaptionStyle");
        _share.VerticalAlignment = VerticalAlignment.Center;
        var track = new Border { Style = Ui.Style("SegmentTrackStyle"), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _shared, _arrow, _private } } };
        Grid.SetColumn(_share, 1);
        View = Ui.Labelled("Shared or Private", new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }, Children = { track, _share } });
        View.Visibility = Visibility.Collapsed;
    }

    public FrameworkElement View { get; }

    public event Action? Changed;

    private (string? Tag, string? Kind) Now => _picked.Tag is null ? _usual : (_picked.Tag, _picked.Kind ?? _usual.Kind);

    /// <summary>What to store: nothing where it is what it would be anyway.</summary>
    public (string? Tag, string? Kind) Picked
    {
        get
        {
            if (View.Visibility == Visibility.Collapsed || _picked.Tag is null)
                return (null, null);
            // With one kind Shared names none, unless the category goes another way, as anywhere else.
            var isUsualKind = _picked.Kind is null || (!Data.Sharing.HasKinds && _picked.Kind == _usual.Kind);
            return _picked.Tag == _usual.Tag && (isUsualKind || _picked.Kind == _usual.Kind) ? (null, null) : (_picked.Tag, isUsualKind ? KindToName : _picked.Kind);
        }
    }

    // The category can name a kind that was deleted and made private. Shared is what the user says here.
    private string? KindToName => _picked.Tag == Tags.Shared && _categoryId is not null && Data.Sharing.Resolve(Data.Tree.DefaultKind(_categoryId)) == Tags.Private ? _usual.Kind : null;

    private void Pick(string tag, string? kind)
    {
        if (_isShowing)
            return;
        _picked = (tag, kind);
        Changed?.Invoke();
    }

    /// <summary>For spending in a category that says which of the two it usually is. Only that is divided, and without a category Transactions asks for both.</summary>
    /// <param name="typed">As far as it is typed in.</param>
    public void Show(string? categoryId, TransactionByHand typed)
    {
        if (categoryId != _categoryId)
            _picked = (null, null);
        (_categoryId, _typed) = (categoryId, typed);
        _usual = categoryId is null || !Data.SharesCosts || Data.Tree.SectionOf(categoryId) != CategoryTree.Spending ? (null, null) : Data.UsualTag(typed, categoryId);
        View.Visibility = Ui.Show(_usual.Tag is not null);
        if (_usual.Tag is null)
            return;
        var (tag, kindId) = Now;
        _isShowing = true;
        (_shared.IsChecked, _private.IsChecked) = (tag == Tags.Shared, tag == Tags.Private);
        _isShowing = false;
        var kind = Data.Sharing.Find(kindId);
        _label.Shared = kind is null || kind == Data.Sharing.Usual ? Tags.Shared : kind.Name;
        AutomationProperties.SetName(_shared, _label.Shared);
        _arrow.Visibility = Ui.Show(Data.Sharing.HasRatio);
        var theirs = tag != Tags.Shared || kind is null ? 0 : Math.Abs(typed.Amount - Data.Sharing.Mine(typed.Amount, kindId, typed.Date));
        SharingDialogs.Say(_share, theirs == 0 ? "" : $"{SharingText.Partner}'s share is {Money.Format(theirs, typed.Currency)}");
    }
}
