using FinanceTracker.App.Controls;
using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>What the Rules tab should open on.</summary>
/// <param name="RuleId">A rule to select.</param>
/// <param name="FromRow">A row of Review to make a new rule from.</param>
internal sealed record RulesRequest(string? RuleId = null, LedgerRow? FromRow = null);

public sealed partial class RulesPage : Page
#if DEBUG
    , IDebugSteps
#endif
{
    public RulesPage()
    {
        InitializeComponent();
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
        Categories.RuleOpened += (_, id) => Open(new RulesRequest(id));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Open(e.Parameter as RulesRequest ?? new RulesRequest());

    private void Open(RulesRequest request)
    {
        Tabs.SelectedItem = RulesTab;
        Rules.Open(request);
    }

    private void OnDataChanged(object? sender, EventArgs e) => RefreshShown();

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        Categories.Visibility = Ui.Show(sender.SelectedItem == CategoriesTab);
        Rules.Visibility = Ui.Show(sender.SelectedItem == RulesTab);
        RefreshShown();
    }

    private void RefreshShown()
    {
        if (Tabs.SelectedItem == CategoriesTab)
            Categories.Refresh();
        else
            Rules.Refresh();
    }

#if DEBUG
    public async Task DebugStepAsync(string step)
    {
        if (step == "categories")
            Tabs.SelectedItem = CategoriesTab;
        else if (step.StartsWith("cat ", StringComparison.Ordinal))
            await Categories.DebugStepAsync(step[4..]);
        else
            await Rules.DebugStepAsync(step);
    }
#endif
}
