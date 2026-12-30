using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>The goals Summary and Settings offer, and the questions about investing.</summary>
internal static class InvestingGoals
{
    private const decimal Most = 10_000_000;

    /// <summary>None, and the usual shares of income. Any other is the user's own.</summary>
    public static readonly IReadOnlyList<InvestingGoal?> Choices = [null, InvestingGoal.OfIncome(10), InvestingGoal.OfIncome(15), InvestingGoal.OfIncome(20)];

    private static Workspace Data => AppServices.Workspace;

    /// <summary>"15% of income", or "€600.00 a month".</summary>
    public static string Text(InvestingGoal goal) => goal.Percent is { } percent ? $"{percent}% of income" : $"{Money.Format(goal.Amount!.Value, goal.Currency!)} a month";

    /// <summary>What is set as invested outside the accounts, or what that is for while nothing is.</summary>
    public static string OutsideText()
    {
        var outside = Data.InvestedOutside;
        var now = outside[^1];
        return outside.All(o => o.Amount == 0) ? "A fixed amount each month that your statements don't show, such as pension taken from your salary. It is added to the total you invested each month, and counts toward your goal."
            : $"{Money.Format(now.Amount, now.Currency)} a month{(now.From is { } from ? $" from {from.Label}" : "")}. {(now.Amount == 0 || !Data.HasBaseCurrency || now.Currency == Data.BaseCurrency ? "It is added to the total you invested each month." : NotCounted)}";
    }

    /// <summary>What the button that asks for it says.</summary>
    public static string OutsideAction() => Data.InvestedOutside.All(o => o.Amount == 0) ? "Add…" : "Change…";

    /// <summary>Said of an amount that was typed when the totals were in another currency.</summary>
    public static string NotCounted => $"It isn't counted, as your totals are in {Data.BaseCurrency}.";

    /// <summary>Asks for a goal of the user's own.</summary>
    public static async Task AskAsync()
    {
        var now = Data.InvestingGoal;
        // What the question says, even if a sync changes the currency of the totals while it is open.
        // Before the first statement nothing says which currency that will be, so it is asked.
        var isAsked = !Data.HasBaseCurrency;
        var currency = isAsked ? now?.Currency ?? Money.Expected : Data.BaseCurrency;
        var pick = new ComboBox { ItemsSource = Money.Currencies.Union([currency]).ToList(), SelectedItem = currency, HorizontalAlignment = HorizontalAlignment.Stretch };
        var inCurrency = Ui.Labelled("Currency", pick);
        var number = new TextBox { Text = now?.Percent is { } percent ? percent.ToString() : now?.Currency == currency ? Money.ForBox(now.Amount!.Value) : "" };
        var unit = new ComboBox { ItemsSource = new[] { isAsked ? "Amount a month" : $"{currency} a month", "% of income" }, SelectedIndex = now?.Percent is null ? 0 : 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var problem = Ui.Text("", "MutedCaptionStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        var dialog = Ui.Dialog("Your investing goal", new StackPanel
        {
            Spacing = 12,
            Width = 380,
            Children = { SharingDialogs.Side(Ui.Labelled("Goal", number), Ui.Labelled("Counted as", unit)), inCurrency, problem },
        }, "Save");
        InvestingGoal? Read() => !Money.TryParse(number.Text, out var value) || value <= 0 ? null
            : unit.SelectedIndex == 0 ? decimal.Round(value, 2) is > 0 and <= Most and var amount ? InvestingGoal.Of(amount, isAsked ? (string)pick.SelectedItem : currency) : null
            : value <= 100 && value == decimal.Truncate(value) ? InvestingGoal.OfIncome((int)value) : null;
        void Check()
        {
            inCurrency.Visibility = Ui.Show(isAsked && unit.SelectedIndex == 0);
            dialog.IsPrimaryButtonEnabled = Read() is not null;
            SharingDialogs.Say(problem, number.Text.Trim() == "" || Read() is not null ? "" : unit.SelectedIndex == 0 ? "Type an amount, such as 600." : "Type a whole number from 1 to 100.");
        }
        number.TextChanged += (_, _) => Check();
        unit.SelectionChanged += (_, _) => Check();
        Check();
        if (await Ui.ShowAsync(dialog) == ContentDialogResult.Primary && Read() is { } goal)
            Data.InvestingGoal = goal;
    }

    /// <summary>Asks what is invested each month without going through the imported accounts.</summary>
    public static async Task AskOutsideAsync()
    {
        var known = Data.InvestedOutside;
        // Before the first statement nothing says which currency the totals will be in.
        var currencies = Data.HasBaseCurrency ? [] : Money.Currencies.Union([known[^1].Currency]).ToList();
        var currency = currencies.Count > 0 && known[^1].Amount > 0 ? known[^1].Currency : Money.Expected;
        var pick = new ComboBox { ItemsSource = currencies, SelectedItem = currency, HorizontalAlignment = HorizontalAlignment.Stretch };
        var now = known[^1].Currency == currency ? known[^1].Amount : 0;
        var hasOne = known.Any(s => s.Amount > 0);
        var amount = new TextBox { Text = now == 0 ? "" : Money.ForBox(now), PlaceholderText = Money.ForBox(0) };
        // A change of the amount leaves the months before it alone, unless it was a mistake.
        var thisMonth = YearMonth.Of(DateOnly.FromDateTime(DateTime.Today));
        // As far back as there are statements or an amount, and a year in any case.
        var first = AppServices.Workspace.Months.Append(thisMonth.Add(-11)).Concat(known.Select(k => k.From).OfType<YearMonth>()).Min();
        List<YearMonth?> months = [null];
        for (var month = first; month.CompareTo(thisMonth) <= 0; month = month.Add(1))
            months.Insert(0, month);
        // As it is set, so that it can be seen and corrected.
        var at = hasOne ? Math.Max(0, months.IndexOf(known[^1].From)) : months.Count - 1;
        var from = new ComboBox { ItemsSource = months.Select(m => m?.Label ?? "Every month").ToList(), SelectedIndex = at, HorizontalAlignment = HorizontalAlignment.Stretch };
        var problem = Ui.Text("", "MutedCaptionStyle");
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        FrameworkElement when = currencies.Count == 0 ? SharingDialogs.Side(Ui.Labelled($"Each month, in {currency}", amount), Ui.Labelled("Counts from", from))
            : new StackPanel { Spacing = 12, Children = { SharingDialogs.Side(Ui.Labelled("Each month", amount), Ui.Labelled("Currency", pick)), Ui.Labelled("Counts from", from) } };
        var dialog = Ui.Dialog("Invested outside your bank accounts", new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                Ui.Text("A fixed amount you invest every month that your statements don't show, such as pension taken from your salary."),
                when, problem,
                Ui.Text("It counts toward your goal and in what you invested on Summary. Income, spending and what is left over stay as your statements have them, and so do History and the Excel report.", "MutedCaptionStyle"),
            },
        }, "Save");
        decimal? Read() => ReadOutside(amount.Text);
        void Check()
        {
            dialog.IsPrimaryButtonEnabled = Read() is { } value && (value > 0 || hasOne);
            SharingDialogs.Say(problem, Read() is null ? "Type an amount, such as 200." : from.SelectedIndex == months.Count - 1 ? hasOne ? "Replaces what you entered before, for every month. If the amount changed, choose the month it did." : ""
                : hasOne && from.SelectedIndex >= at ? $"Replaces what you entered before, from {months[from.SelectedIndex]!.Value.Label} on. If the amount changed later, choose that month."
                : hasOne ? "Months before that keep what you entered before." : "Months before that count nothing.");
        }
        amount.TextChanged += (_, _) => Check();
        from.SelectionChanged += (_, _) => Check();
        Check();
        if (await Ui.ShowAsync(dialog) != ContentDialogResult.Primary || Read() is not { } chosen)
            return;
        currency = pick.SelectedItem as string ?? currency;
        SetOutside(chosen, months[from.SelectedIndex], currency);
    }

    /// <summary>The amount that was typed, nothing for an empty box, or null for something else.</summary>
    public static decimal? ReadOutside(string text) => text.Trim() == "" ? 0 : Money.TryParse(text, out var value) && decimal.Round(value, 2) is >= 0 and <= Most and var rounded ? rounded : null;

    public static void SetOutside(decimal amount, YearMonth? from, string currency) =>
        Data.Describe(Data.SetInvestedOutside(amount, from, currency), $"Invested outside your bank accounts: {Money.Format(amount, currency)} a month");
}