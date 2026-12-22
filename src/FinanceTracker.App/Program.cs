using System.Security.Cryptography;
using System.Text;
using FinanceTracker.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace FinanceTracker.App;

// Replaces the XAML-generated entry point, so a second launch can hand over to the running
// app before any window exists: the database must have one writer.
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [CrashWatcher.Argument, var id])
            return CrashWatcher.Run(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture));

        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (args is [ModelProcess.Argument, var requests, var replies])
            return ModelProcess.Run(requests, replies);

        var instance = AppInstance.FindOrRegisterForKey(InstanceKey());
        if (!instance.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // On another thread: this one is an STA and would block the call it waits for.
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait(TimeSpan.FromSeconds(5));
            return 0;
        }

        instance.Activated += (_, _) => App.BringToFront();
        Application.Start(initialization =>
        {
            SynchronizationContext.SetSynchronizationContext(new CatchingContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    // One instance per data folder, so a throwaway folder can be used next to the real one.
    private static string InstanceKey() =>
        "OffworldBudget-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppServices.DataFolder.ToUpperInvariant())))[..16];
}
