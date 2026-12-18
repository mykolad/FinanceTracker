namespace FinanceTracker.App.Views;

/// <summary>
/// A page that can say how it was left (what was open, filtered or searched), so going back to it
/// shows it the same way.
/// </summary>
internal interface IKeepsViewState
{
    object SaveViewState();

    /// <summary>The month the page shows now. The app's month can have moved on already as the page is left.</summary>
    Ledger.YearMonth ShownMonth { get; }

    /// <param name="state">What <see cref="SaveViewState"/> gave, after the page has been opened again.</param>
    void RestoreViewState(object state);
}
