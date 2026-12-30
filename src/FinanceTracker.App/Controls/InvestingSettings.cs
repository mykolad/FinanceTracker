using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>The investing goal and what is invested outside the imported accounts, in Settings and in the setup.</summary>
public sealed partial class InvestingSettings : UserControl
{
    private List<InvestingGoal?> _goals = [];
    private bool _isFilling, _hasIcons;

    private readonly ComboBox _goal = new() { MinWidth = 160 };
    private readonly TextBox _amount = new() { Width = 120, TextAlignment = TextAlignment.Right, PlaceholderText = Money.ForBox(0) };
    private readonly Button _outside;
    private readonly SettingRow _outsideRow;
    private string _amountShown = "";

    public InvestingSettings()
    {
        IsTabStop = false;
        _goal.SelectionChanged += OnGoalChosen;
        _outside = SettingRow.Button("", OnInvestedOutside, "Invested outside your bank accounts");
        var goal = new SettingRow("Investing goal", "A share of your income, or an amount of your own, to invest each month. Summary shows how close you are.", _goal);
        _outsideRow = new SettingRow("Invested outside your bank accounts", "", _amount, _outside);
        Content = new StackPanel { Children = { goal.View, _outsideRow.View } };
        _amount.LostFocus += (_, _) => SaveAmount();
        _amount.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
                SaveAmount();
        };
        Loaded += (_, _) =>
        {
            Data.Changed += OnDataChanged;
            if (IsSetup && !_hasIcons)
            {
                _hasIcons = true;
                goal.Icon = "\uE9D2";
                _outsideRow.Icon = "\uE710";
            }
            Show();
        };
        Unloaded += (_, _) => Data.Changed -= OnDataChanged;
    }

    /// <summary>In the first setup, where no statement says yet which currency an amount is in, it is asked for in a dialog.</summary>
    public bool IsSetup { get; set; }

    private static Workspace Data => AppServices.Workspace;

    // A sync, or Undo at the top of the window, can change it while it is shown.
    private void OnDataChanged(object? sender, EventArgs e) => Show();

    private void Show()
    {
        _isFilling = true;
        var goal = Data.InvestingGoal;
        // The user's own goal is in the list too, or nothing would be chosen.
        _goals = InvestingGoals.Choices.Contains(goal) ? [.. InvestingGoals.Choices] : [.. InvestingGoals.Choices, goal];
        var names = _goals.Select(g => g is null ? "No goal" : InvestingGoals.Text(g)).Append("Another goal…").ToList();
        // The same list isn't given again, as an open one would close.
        if (_goal.ItemsSource is not List<string> shown || !shown.SequenceEqual(names))
            _goal.ItemsSource = names;
        _goal.SelectedIndex = _goals.IndexOf(goal);
        _outsideRow.Text = InvestingGoals.OutsideText();
        var hasOne = Data.InvestedOutside.Any(o => o.Amount != 0);
        _amount.Visibility = Ui.Show(CanType);
        _outside.Content = !CanType ? InvestingGoals.OutsideAction() : "Counts from…";
        _outside.Visibility = Ui.Show(!CanType || hasOne);
        AutomationProperties.SetName(_amount, $"Invested outside your bank accounts each month, in {Data.InvestedOutside[^1].Currency}");
        // Not under the user's hands while typing.
        if (_amount.FocusState == FocusState.Unfocused)
            _amount.Text = _amountShown = Data.InvestedOutside[^1].Amount is not 0 and var now ? Money.ForBox(now) : "";
        _isFilling = false;
    }

    private async void OnGoalChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || _goal.SelectedIndex < 0)
            return;
        if (_goal.SelectedIndex < _goals.Count)
            Data.InvestingGoal = _goals[_goal.SelectedIndex];
        else
        {
            await InvestingGoals.AskAsync();
            Show();
        }
    }

    // In the currency of the totals. An amount in another one, or before that is known, needs the dialog.
    private bool CanType => !IsSetup && Data.HasBaseCurrency && (Data.InvestedOutside[^1] is var now && (now.Amount == 0 || now.Currency == Data.BaseCurrency));

    // The amount as it is set, from the month it counts from. A change from a month on is what the button is for.
    private void SaveAmount()
    {
        var typed = _amount.Text.Trim();
        if (!CanType || typed == _amountShown)
            return;
        if (InvestingGoals.ReadOutside(typed) is { } amount)
        {
            _amountShown = typed;
            if (amount != Data.InvestedOutside[^1].Amount)
                InvestingGoals.SetOutside(amount, Data.InvestedOutside[^1].From, Data.BaseCurrency);
        }
        // What was typed stands there as it was understood, or as it was before.
        _amount.Text = _amountShown = Data.InvestedOutside[^1].Amount is not 0 and var now ? Money.ForBox(now) : "";
    }

    private async void OnInvestedOutside()
    {
        await InvestingGoals.AskOutsideAsync();
        Show();
    }

#if DEBUG
    internal void DebugOutside() => OnInvestedOutside();
#endif
}
