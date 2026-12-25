using FinanceTracker.App.Services;
using FinanceTracker.App.Views;
using FinanceTracker.Ledger;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FinanceTracker.App.Controls;

/// <summary>The investing goal and what is invested outside the imported accounts, in Settings and in the setup.</summary>
public sealed partial class InvestingSettings : UserControl
{
    private List<InvestingGoal?> _goals = [];
    private bool _isFilling;

    public InvestingSettings()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Data.Changed += OnDataChanged;
            Show();
        };
        Unloaded += (_, _) => Data.Changed -= OnDataChanged;
    }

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
        if (GoalBox.ItemsSource is not List<string> shown || !shown.SequenceEqual(names))
            GoalBox.ItemsSource = names;
        GoalBox.SelectedIndex = _goals.IndexOf(goal);
        SharingDialogs.Say(OutsideText, InvestingGoals.OutsideText());
        OutsideButton.Content = InvestingGoals.OutsideAction();
        _isFilling = false;
    }

    private async void OnGoalChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || GoalBox.SelectedIndex < 0)
            return;
        if (GoalBox.SelectedIndex < _goals.Count)
            Data.InvestingGoal = _goals[GoalBox.SelectedIndex];
        else
        {
            await InvestingGoals.AskAsync();
            Show();
        }
    }

    private async void OnInvestedOutside(object sender, RoutedEventArgs e)
    {
        await InvestingGoals.AskOutsideAsync();
        Show();
    }

#if DEBUG
    internal void DebugOutside() => OnInvestedOutside(this, new RoutedEventArgs());
#endif
}
