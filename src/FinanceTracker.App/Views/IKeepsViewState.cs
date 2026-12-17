namespace FinanceTracker.App.Views;

/// <summary>
/// A page that can say how it was left (what was open, filtered or searched), so going back to it
/// shows it the same way.
/// </summary>
internal interface IKeepsViewState
{
    object SaveViewState();

    /// <param name="state">What <see cref="SaveViewState"/> gave, after the page has been opened again.</param>
    void RestoreViewState(object state);
}
