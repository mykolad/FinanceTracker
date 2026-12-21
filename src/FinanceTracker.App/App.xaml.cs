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
        // What was done before the error is stored already, so there is no need to close.
        UnhandledException += (_, e) =>
        {
            if (Problems.CanGoOn(e.Exception) && MainWindow is { } window)
            {
                e.Handled = true;
                window.ShowError();
            }
        };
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
    public static void BringToFront() => MainWindow?.DispatcherQueue.TryEnqueue(() => MainWindow.BringToFront());
}
