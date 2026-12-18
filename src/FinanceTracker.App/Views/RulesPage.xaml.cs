using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>What the Rules page should open on.</summary>
/// <param name="RuleId">A rule to select.</param>
/// <param name="FromRow">A row of Review to make a new rule from.</param>
internal sealed record RulesRequest(string? RuleId = null, LedgerRow? FromRow = null);

public sealed partial class RulesPage : Page, IKeepsViewState
#if DEBUG
    , IDebugSteps
#endif
{
    public RulesPage()
    {
        InitializeComponent();
        AppServices.Workspace.Changed += OnDataChanged;
        Unloaded += (_, _) => AppServices.Workspace.Changed -= OnDataChanged;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        Rules.Open(e.Parameter as RulesRequest ?? new RulesRequest());
        Rules.Refresh();
    }

    public string SaveViewState() => ViewStates.Write(new List<string?> { Rules.SelectedId });

    public YearMonth ShownMonth => AppServices.Month;

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<List<string?>>(state) is [{ } id])
            Rules.Open(new RulesRequest(id));
    }

    private void OnDataChanged(object? sender, EventArgs e) => Rules.Refresh();

#if DEBUG
    public Task DebugStepAsync(string step) => Rules.DebugStepAsync(step);
#endif
}
