using System.Diagnostics.Eventing.Reader;
using System.Reflection;
using System.Runtime.InteropServices;
using FinanceTracker.Reporting;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;

namespace FinanceTracker.App.Services;

/// <summary>
/// What happens when something goes wrong: an ordinary error is shown and the app goes on, after a crash it is opened
/// again (<see cref="CrashWatcher"/>), and either can be reported. The report is only text on this PC until the user sends it themselves.
/// </summary>
internal static class Problems
{
    /// <summary>Where the user sends a report. The privacy policy names it too.</summary>
    public const string Address = "offworldbudget@outlook.com";

    // More errors than this in a minute, and going on makes no sense.
    private const int ErrorsAllowed = 5;

    private static readonly Queue<DateTimeOffset> Errors = new();

    /// <summary>Only for the app that is running, not for a second launch that hands over to it.</summary>
    public static RunLog Log { get; } = new(AppServices.DataFolder, About(), DateTimeOffset.Now.AddMilliseconds(-Environment.TickCount64));

    public static void Start()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Note(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Note(e.Exception);
#if DEBUG
        // It looks at how the app ended, and wants no other one.
        if (ClickTest.IsPlanned)
            return;
#endif
        CrashWatcher.Start();
    }

    private static void Note(Exception error)
    {
        Log.Note(error);
#if DEBUG
        // Run.log goes when the app is closed, and the click test wants to know.
        if (ClickTest.IsPlanned)
            ClickTest.NoteError(error);
#endif
    }

    /// <summary>Notes an error nothing caught, and says whether the app can go on.</summary>
    public static bool CanGoOn(Exception error)
    {
        Note(error);
        var now = DateTimeOffset.Now;
        while (Errors.TryPeek(out var first) && now - first > TimeSpan.FromMinutes(1))
            Errors.Dequeue();
        Errors.Enqueue(now);
        return Errors.Count <= ErrorsAllowed && error is not OutOfMemoryException;
    }

    /// <summary>Does something a moment later on the window's thread. An error in it is shown, where the queue's own TryEnqueue lets it close the app.</summary>
    public static void Later(this DispatcherQueue queue, Action action, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal) =>
        queue.TryEnqueue(priority, () => Guard(action));

    /// <summary>For what runs outside the events of controls, such as a timer's tick.</summary>
    public static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (App.GoOnAfter(ex))
        {
        }
    }

    /// <summary>A window's message says that Windows is closing the app, to shut down or to update it.</summary>
    public static void WatchForShutdown(IntPtr window) => SetWindowSubclass(window, OnMessage, 1, 0);

    // Kept here, or it would be collected while Windows still calls it.
    private static readonly SubclassProc OnMessage = (window, message, wParam, lParam, _, _) =>
    {
        if (message == EndSession && wParam != 0)
            Log.End();
        return DefSubclassProc(window, message, wParam, lParam);
    };

    /// <summary>
    /// Notes what was clicked, by its kind and its name in the code. A name that isn't in the code of the page is left
    /// out, and so is what the control says, as either can be a merchant.
    /// </summary>
    public static void NoteClick(object source, params object?[] pages)
    {
        for (var at = source as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is not (ButtonBase or SelectorItem or TreeViewItem or ComboBox or ToggleSwitch or NavigationViewItem))
                continue;
            var name = ((FrameworkElement)at).Name;
            var isInCode = name != "" && pages.Any(p => p?.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) is not null);
            Log.Note($"Click {at.GetType().Name}{(isInCode ? " " + name : "")}");
            return;
        }
    }

    /// <summary>All there is to report. Takes a moment, as it asks Windows about the crash.</summary>
    public static Task<string> ReportAsync() => Task.Run(() =>
    {
        var windows = WindowsOnCrash();
        return Log.Report() + (windows is null ? "" : $"{Environment.NewLine}{Environment.NewLine}== What Windows noted about the last crash =={Environment.NewLine}{windows}");
    });

    private static IEnumerable<string> About()
    {
        yield return $"{AppServices.Name} {typeof(Problems).Assembly.GetName().Version} {RuntimeInformation.ProcessArchitecture}";
        yield return $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}";
        foreach (var card in GraphicsCards())
            yield return $"Graphics {card}";
    }

    internal static List<string> GraphicsCards()
    {
        var found = new List<string>();
        try
        {
            // The class of display adapters. Under it is a numbered key for each.
            using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var number in adapters?.GetSubKeyNames().Where(n => n.All(char.IsAsciiDigit)) ?? [])
            {
                using var adapter = adapters!.OpenSubKey(number);
                if (adapter?.GetValue("DriverDesc") is string name)
                    found.Add($"{name}, driver {adapter.GetValue("DriverVersion")}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
        return found.Distinct().ToList();
    }

    // Which module it was in is all that is left of a crash in native code. The event also has the app's path, with the
    // user's name in it, so only these four go out.
    private static string? WindowsOnCrash()
    {
        try
        {
            var name = Path.GetFileName(Environment.ProcessPath);
            var query = new EventLogQuery("Application", PathType.LogName, "*[System[Provider[@Name='Application Error'] and EventID=1000 and TimeCreated[timediff(@SystemTime) <= 604800000]]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            while (reader.ReadEvent() is { } crash)
            {
                using (crash)
                {
                    if (crash.Properties.Count > 7 && string.Equals(crash.Properties[0].Value as string, name, StringComparison.OrdinalIgnoreCase))
                        return $"{crash.TimeCreated:yyyy-MM-dd HH:mm:ss} code {crash.Properties[6].Value} in {Path.GetFileName(crash.Properties[3].Value as string)} {crash.Properties[4].Value} +{crash.Properties[7].Value}";
                }
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>For when there is no window to say it in.</summary>
    public static void ShowCannotStart(Exception error) => MessageBox(0,
        $"{AppServices.Name} couldn't start ({error.GetType().Name}). {(error is Storage.DataNoteException ? error.Message + " " : "")}Your data is still in\n{AppServices.DataFolder}\n\nThe file run.log there says what went wrong. It holds none of your transactions.",
        AppServices.Name, ErrorIcon);

    private const uint EndSession = 0x0016, ErrorIcon = 0x10;

    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    /// <summary>
    /// Ends the app's process, once its window has closed and everything is stored. Leaving it to Windows takes the
    /// interface apart first, and .NET crashes when it cleans up one of its controls after that.
    /// </summary>
    public static void EndProcess() => TerminateProcess(GetCurrentProcess(), 0);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(nint process, uint exitCode);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(nint owner, string text, string title, uint type);
}
