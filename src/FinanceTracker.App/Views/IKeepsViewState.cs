using System.Text.Json;

namespace FinanceTracker.App.Views;

/// <summary>
/// A page that can say how it was left (what was open, filtered or searched), so going back to it, or
/// starting the app again, shows it the same way. The state is text, as it outlives the app.
/// </summary>
internal interface IKeepsViewState
{
    string SaveViewState();

    /// <summary>Something the user chose waits for them to apply it, and isn't in the state.</summary>
    bool HasUnsaved => false;

    /// <summary>The month the page shows now. The app's month can have moved on already as the page is left.</summary>
    Ledger.YearMonth ShownMonth { get; }

    /// <param name="state">What <see cref="SaveViewState"/> gave, after the page has been opened again.</param>
    void RestoreViewState(string state);
}

internal static class ViewStates
{
    public static string Write<T>(T state) => JsonSerializer.Serialize(state);

    /// <summary>Null when another version of the app wrote it in a form this one can't read.</summary>
    public static T? Read<T>(string state) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(state);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
