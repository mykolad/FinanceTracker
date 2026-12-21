using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace FinanceTracker.App.Services;

/// <summary>
/// Opens the app again after a crash. That takes a second process, this same program without a window, which does nothing
/// but wait for the app to end. Windows has a way of its own (RegisterApplicationRestart), but it asks the user first,
/// and doesn't do it at all where its messages about crashes are off.
/// </summary>
internal static class CrashWatcher
{
    public const string Argument = "--watch";

    // An app that crashes sooner than this would only do so again and again.
    private static readonly TimeSpan LongEnough = TimeSpan.FromMinutes(1);

    // What a console program ends with when it is told to stop.
    private const int Stopped = unchecked((int)0xC000013A);

    // What the C runtime's abort ends with where it doesn't report a crash to Windows. All other codes of a crash are negative.
    private const int Aborted = 3;

    /// <summary>In the app: starts the process that watches it.</summary>
    public static void Start()
    {
        try
        {
            using var started = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [Argument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture)]) { UseShellExecute = false });
        }
        catch (Win32Exception ex)
        {
            // The app works without it.
            Problems.Log.Note(ex);
        }
    }

    /// <summary>In the process that watches.</summary>
    public static int Run(int appId)
    {
        try
        {
            using var app = Process.GetProcessById(appId);
            // Opened while the app runs, as there is no asking how it ended without it.
            _ = app.SafeHandle;
            var started = app.StartTime;
            app.WaitForExit();
            // Closing the app gives 0, ending it in Task Manager 1, and signing out of Windows a large positive number.
            var hasCrashed = app.ExitCode is < 0 and not Stopped or Aborted;
            if (!hasCrashed || app.ExitTime - started < LongEnough || !Reporting.RunLog.IsOpen(AppServices.DataFolder))
                return 0;
            var again = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            // A developer's list of steps, which may well be what made it crash.
            again.Environment.Remove("FINANCETRACKER_CAPTURE");
            using var next = Process.Start(again);
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // It was gone before it could be watched.
            return 1;
        }
    }
}
