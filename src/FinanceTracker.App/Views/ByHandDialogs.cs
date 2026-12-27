using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Categorization;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Views;

/// <summary>Transactions the user types in, such as cash. Each returns what was done, or null.</summary>
internal static class ByHandDialogs
{
    private static Workspace Data => AppServices.Workspace;

    /// <param name="row">The one to change, or null for a new one.</param>
    public static async Task<(EventDone Done, TransactionByHand Typed)?> AskAsync(LedgerRow? row = null)
    {
        var known = row is null ? null : TransactionByHand.Of(row.Tx);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var received = new RadioButton { GroupName = "direction", Content = "Received", IsChecked = known is null or { Amount: > 0 } };
        var paid = new RadioButton { GroupName = "direction", Content = "Paid", IsChecked = known is { Amount: < 0 } };
        var what = new TextBox { Text = known?.What ?? "", PlaceholderText = "Birthday money", MaxLength = 100 };
        // One from a PC in another time zone can be of tomorrow.
        var date = SharingDialogs.Dates(known?.Date ?? today, last: known?.Date > today ? known.Date : today);
        var amount = new TextBox { Text = known is null ? "" : Money.ForBox(Math.Abs(known.Amount)), PlaceholderText = Money.ForBox(0), TextAlignment = TextAlignment.Right, MaxLength = 15 };
        // Cash of a trip can be in another currency, as long as the app has seen it before.
        var currencies = Data.Rows.Select(r => r.Tx.Currency).Append(known?.Currency ?? Data.BaseCurrency).Where(c => c != Data.BaseCurrency).Distinct().Order(StringComparer.Ordinal).Prepend(Data.BaseCurrency).ToList();
        var currency = new ComboBox { ItemsSource = currencies, SelectedItem = known?.Currency ?? Data.BaseCurrency, HorizontalAlignment = HorizontalAlignment.Stretch };
        var category = new CategoryButton { Options = new PickerOptions(AllowUncategorized: true), HorizontalAlignment = HorizontalAlignment.Stretch };
        // Chosen, that is the user's decision, which no rule fills in. Not chosen, the rules have a say.
        var isLeftOpen = false;
        var preview = SharingDialogs.Preview();
        var dialog = Ui.Dialog(known is null ? "Add a transaction" : "Change this transaction", null!, known is null ? "Add transaction" : "Save");
        var id = known?.Id ?? AppRule.NewId();
        TransactionByHand? Typed() => what.Text.Trim() == "" || SharingDialogs.Day(date) is not { } day || !Money.TryParse(amount.Text, out var sum) || sum <= 0 || sum != Math.Round(sum, 2) ? null
            : new TransactionByHand(id, day, what.Text.Trim(), paid.IsChecked == true ? -sum : sum, (string)currency.SelectedItem);
        void Check()
        {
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
        received.Checked += (_, _) => Check();
        paid.Checked += (_, _) => Check();
        Check();
        var content = new StackPanel
        {
            Spacing = 14,
            Width = 440,
            Children =
            {
                Ui.Text($"For what is in no bank statement, such as cash. It is kept in an account called {TransactionByHand.Account}."),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { received, paid } },
                Ui.Labelled("What for", what),
                SharingDialogs.Side(Ui.Labelled("Date", date), Ui.Labelled(currencies.Count > 1 ? "Amount" : $"Amount ({currencies[0]})", amount)),
            },
        };
        if (currencies.Count > 1)
            content.Children.Add(Ui.Labelled("Currency", currency));
        // One that is there already is filed in Review, like any other.
        if (known is null)
            content.Children.Add(Ui.Labelled("Category (optional)", category));
        content.Children.Add(SharingDialogs.Framed(preview));
        dialog.Content = content;
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Typed() is not { } done)
            return null;
        return (known is null ? Add(done, isLeftOpen ? Assignment.Uncategorized : category.SelectedId) : Change(done), done);
    }

    internal static EventDone Add(TransactionByHand typed, string? categoryId) => new($"Added {Said(typed)}.", Data.AddByHand(typed, categoryId));

    internal static EventDone Change(TransactionByHand typed) => new($"Saved {Said(typed)}.", Data.ChangeByHand(typed));

    public static EventDone Delete(LedgerRow row) => new($"Deleted {Said(TransactionByHand.Of(row.Tx))}.", Data.DeleteByHand(row.Id));

    private static string Said(TransactionByHand typed) => $"{typed.What}, {Money.Signed(typed.Amount, typed.Currency)} on {Ui.ShortDate(typed.Date)}";
}
