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
        // From when the app was stopped, or a program still had one open. Before the passphrase, as nobody has to know it for that.
        Views.FileCopies.Remove();
        try
        {
            if (!AppServices.DataFile.IsOpen)
            {
                _unlock = new Views.UnlockWindow(Open, AppLock.TookOver);
                _unlock.Open();
                return;
            }
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            Problems.ShowCannotStart(ex);
            Environment.Exit(1);
        }
        Open();
    }

    private Views.UnlockWindow? _unlock;

    /// <summary>What asks for Windows Hello or the passphrase now, or null.</summary>
    internal static Views.UnlockWindow? Unlock => (Current as App)?._unlock;

    /// <summary>In place of the main window, which is hidden with what was going on in it.</summary>
    internal static void ShowLocked(string window)
    {
        var app = (App)Current;
        app._unlock = new Views.UnlockWindow(() =>
        {
            app._unlock = null;
            AppLock.GoOn();
        }, window);
        app._unlock.Open();
    }

    private void Open()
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
        _unlock = null;
        MainWindow.Activate();
        _ = StoreLicense.RefreshAsync();
        AppServices.Sync.Start();
        AppLock.Start(MainWindow);
    }

    // Called on a background thread when a second launch hands over to this one.
    public static void BringToFront()
    {
        if (Unlock is { } unlock)
            unlock.DispatcherQueue.Later(unlock.BringToFront);
        else if (MainWindow is { } window)
            window.DispatcherQueue.Later(window.BringToFront);
    }
}
