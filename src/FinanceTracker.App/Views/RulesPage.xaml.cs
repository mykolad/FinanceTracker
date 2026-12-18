using FinanceTracker.App.Services;
using FinanceTracker.Ledger;
using FinanceTracker.Rules;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FinanceTracker.App.Views;

/// <summary>What the Rules page should open on.</summary>
/// <param name="RuleId">A rule to select.</param>
/// <param name="FromRow">A row of Review to make a new rule from.</param>
internal sealed record RulesRequest(string? RuleId = null, LedgerRow? FromRow = null);

/// <summary>How the rules were left.</summary>
/// <param name="Draft">A rule that was being made or changed and isn't saved.</param>
/// <param name="From">The amounts as they were typed, with <paramref name="To"/>: one that can't be read isn't in the draft.</param>
/// <param name="NeedsCategory">It is new, and where it files hasn't been chosen yet.</param>
internal sealed record RulesViewState(string? SelectedId, bool IsTagKind, string Search, AppRule? Draft = null, bool IsNew = false, bool NeedsCategory = false, string From = "", string To = "");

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

    public string SaveViewState() => ViewStates.Write(Rules.SaveViewState());

    public YearMonth ShownMonth => AppServices.Month;

    public void RestoreViewState(string state)
    {
        if (ViewStates.Read<RulesViewState>(state) is { } view)
            Rules.RestoreViewState(view);
    }

    private void OnDataChanged(object? sender, EventArgs e) => Rules.Refresh();

#if DEBUG
    public Task DebugStepAsync(string step) => Rules.DebugStepAsync(step);
#endif
}
