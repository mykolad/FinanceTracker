using Microsoft.UI.Dispatching;

namespace FinanceTracker.App.Services;

/// <summary>
/// Runs what comes after an await on the window's thread, as WinUI's own context does. With that one an error there
/// closes the app without <see cref="Microsoft.UI.Xaml.Application.UnhandledException"/>, and that is where the
/// errors of nearly every button end up, as those are async.
/// </summary>
internal sealed class CatchingContext(DispatcherQueue queue) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => queue.TryEnqueue(() =>
    {
        try
        {
            d(state);
        }
        catch (Exception ex) when (App.GoOnAfter(ex))
        {
        }
    });

    public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => this;
}
