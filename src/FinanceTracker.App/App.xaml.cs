using FinanceTracker.App.Services;
using Microsoft.UI.Xaml;

namespace FinanceTracker.App;

public partial class App : Application
{
    public static MainWindow MainWindow { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        Problems.Start();
        UnhandledException += (_, e) => e.Handled = GoOnAfter(e.Exception);
    }

    /// <summary>
    /// Says that something went wrong instead of closing: what was done before is stored already. False when there are
    /// too many errors, or no window to say it in.
    /// </summary>
    internal static bool GoOnAfter(Exception error)
    {
        // What was still under way when the window closed finds its page gone. There is nobody left to tell.
        if (MainWindow is { IsClosed: true })
        {
#if DEBUG
            if (ClickTest.IsPlanned)
                ClickTest.NoteLate(error);
#endif
            return true;
        }
        if (!Problems.CanGoOn(error) || MainWindow is not { } window)
            return false;
        window.ShowError();
        return true;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            MainWindow = new MainWindow();
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            Problems.ShowCannotStart(ex);
            Environment.Exit(1);
        }
        MainWindow.Activate();
        _ = StoreLicense.RefreshAsync();
        AppServices.Sync.Start();
    }

    // Called on a background thread when a second launch hands over to this one.
    public static void BringToFront() => MainWindow?.DispatcherQueue.Later(() => MainWindow.BringToFront());
}
