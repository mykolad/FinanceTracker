using FinanceTracker.App.Services;
using Microsoft.UI.Xaml;

namespace FinanceTracker.App;

public partial class App : Application
{
    public static MainWindow MainWindow { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => LogCrash(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
        _ = StoreLicense.RefreshAsync();
        AppServices.Sync.Start();
    }

    // Called on a background thread when a second launch hands over to this one.
    public static void BringToFront() => MainWindow?.DispatcherQueue.TryEnqueue(() => MainWindow.BringToFront());

    // Kept on this PC, for the user to send if they want to. The type and place only: an
    // exception's message can quote a bank row.
    private static void LogCrash(Exception exception)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppServices.DataFolder, "crash.log"),
                $"{DateTimeOffset.Now:O} {exception.GetType()} 0x{exception.HResult:X8}{Environment.NewLine}{exception.StackTrace}{Environment.NewLine}{Environment.NewLine}");
#if DEBUG
            File.AppendAllText(Path.Combine(AppServices.DataFolder, "crash.log"), exception + Environment.NewLine);
#endif
        }
        catch (IOException)
        {
        }
    }
}
