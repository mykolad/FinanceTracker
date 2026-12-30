using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using FinanceTracker.App.Controls;
using FinanceTracker.App.Views;
using FinanceTracker.Importing;
using FinanceTracker.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FinanceTracker.App.Services;

/// <summary>
/// Locks the app when nobody has used it for a while, and when Windows is locked. Only where opening it takes Windows Hello or the passphrase, as
/// there would be nothing to ask for otherwise.
///
/// The window goes at once. Where nothing is half done, the process ends with it and another one asks (<see cref="Restart"/>): that is the only way to be sure
/// that neither the key nor a payment is left in memory. Otherwise it stays, hidden, until what was going on has finished.
/// </summary>
internal static class AppLock
{
    /// <summary>For the process that takes over: the one it waits for, and how the window was.</summary>
    public const string Argument = "--locked", InFront = "front", Behind = "behind", Minimized = "minimized";

    /// <summary>Minutes without anything being done in the app.</summary>
    public const int Usual = 5, WithWindows = 0, Never = -1;

    private const int WindowsLocked = 7;
    private const uint SessionChange = 0x02B1, Activated = 0x0006, PowerChange = 0x0218;
    private const int Suspends = 4;

    // For how long a locked app stays at most to finish with the sync folder: a little more than the old files there have to wait.
    private static readonly TimeSpan StaysForSync = SyncFolder.CleanupDelay + TimeSpan.FromMinutes(2);

    private static long _lockedAt;
    private static bool IsTimeOver => Environment.TickCount64 - _lockedAt >= StaysForSync.TotalMilliseconds;

    // Started here for the old files. Unlike any other sync it may be cut off: what is left goes after the next unlock.
    private static bool _isRemovingOldFiles;
    private static string? _staysFor;

    private static long _lastUsed;
    private static DispatcherTimer? _timer;

    /// <summary>Its window is hidden and the data still open.</summary>
    public static bool IsLocked { get; private set; }

    /// <summary>The PC goes to sleep, so the process ends without another sync.</summary>
    public static bool IsSuspending { get; private set; }

    /// <summary>How this process was started, when it took over from a locked one.</summary>
    public static string? TookOver { get; private set; }

    public static bool CanLock => AppServices.DataFile.AsksAtStart;

    /// <summary>After how many minutes, or <see cref="WithWindows"/> or <see cref="Never"/>. Of this PC only.</summary>
    public static int After
    {
        get => int.TryParse(AppServices.Workspace.GetLocal("lockAfter"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var minutes) ? minutes : Usual;
        set => AppServices.Workspace.SetLocal("lockAfter", value == Usual ? null : value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>In the process that takes over, before anything looks at the data: the database must have one writer.</summary>
    public static void WaitForOther(string id, string window)
    {
        TookOver = window;
        try
        {
            using var other = Process.GetProcessById(int.Parse(id, CultureInfo.InvariantCulture));
            other.WaitForExit(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Gone already.
        }
    }

    public static void Start(MainWindow window)
    {
        _lastUsed = Environment.TickCount64;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => Problems.Guard(Look);
        _timer.Start();
        WTSRegisterSessionNotification(window.Handle, 0);
        SetWindowSubclass(window.Handle, OnMessage, 2, 0);
    }

    // Kept here, or it would be collected while Windows still calls it.
    private static readonly SubclassProc OnMessage = (window, message, wParam, lParam, _, _) =>
    {
        // Whoever types and goes on in another app a moment later was here until then, which looking every few seconds would miss.
        if (message == Activated)
            _lastUsed = Math.Max(_lastUsed, LastInputAt());
        if (message == SessionChange && wParam == WindowsLocked)
            App.MainWindow.DispatcherQueue.Later(() =>
            {
                if (After != Never)
                    Lock();
            });
        // The PC goes to sleep: the key shouldn't be in memory all that time just for old files. They go after the next unlock. Right here, as
        // Windows doesn't wait for what is done later.
        if (message == PowerChange && wParam == Suspends && IsLocked && App.Unlock is { IsAtWork: false })
            Problems.Guard(() =>
            {
                IsSuspending = true;
                // Something else is half done, and goes on after the sleep.
                if (!Restart())
                    IsSuspending = false;
            });
        return DefSubclassProc(window, message, wParam, lParam);
    };

    private static void Look()
    {
        // The mouse and the keyboard in whichever window of this app is in front, dialogs and file pickers too. In another app they don't count.
        if (IsInFront())
            _lastUsed = Math.Max(_lastUsed, LastInputAt());
        if (IsLocked)
        {
            // The time for the old files has come. They go in a sync of its own, as the last one before the end has only a few seconds.
            if (AppServices.Workspace.Sync.RemovesOldFilesAt <= DateTimeOffset.UtcNow && IsFinishingSync() && !AppServices.Sync.IsRunning)
                _ = RemoveOldFilesAsync();
            // Half a passphrase that nobody goes on with doesn't keep the key in memory either.
            if (App.Unlock is { IsUntouched: true } || (IsTimeOver && App.Unlock is { IsAtWork: false } && Environment.TickCount64 - _lastUsed > 60_000))
                Restart();
        }
        else if (After > 0 && TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastUsed) >= TimeSpan.FromMinutes(After))
        {
            Lock();
        }
    }

    private static async Task RemoveOldFilesAsync()
    {
        _isRemovingOldFiles = true;
        try
        {
            await AppServices.Sync.SyncAsync();
        }
        finally
        {
            _isRemovingOldFiles = false;
        }
    }

    private static long LastInputAt()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) ? Environment.TickCount64 - unchecked((uint)Environment.TickCount - input.Time) : 0;
    }

    private static int _held;

    /// <summary>For work in the background that must not be cut off, such as writing a workbook. The window still goes, and the process once this is disposed.</summary>
    public static IDisposable Hold() => new Holding();

    private sealed partial class Holding : IDisposable
    {
        private bool _isOver;

        public Holding() => _held++;

        public void Dispose()
        {
            if (!_isOver)
                _held--;
            _isOver = true;
        }
    }

    public static void Lock()
    {
        if (IsLocked || !CanLock || App.MainWindow.IsClosed)
            return;
        (IsLocked, _lockedAt, _staysFor) = (true, Environment.TickCount64, null);
        Problems.Log.Note("Locked");
        _window = !IsInFront() ? App.MainWindow.IsMinimized ? Minimized : Behind : InFront;
        // Menus and tooltips are windows of their own. A dialog goes with its window and is there again afterwards.
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(App.MainWindow.Root.XamlRoot).Where(p => p.Child is FlyoutPresenter or MenuFlyoutPresenter or ToolTip))
            popup.IsOpen = false;
        App.MainWindow.AppWindow.Hide();
        // Readable copies of receipts.
        FileCopies.Remove();
        if (!Restart())
            App.ShowLocked(_window);
    }

    private static string _window = InFront;

    /// <summary>The user proved who they are, and the app goes on where it was.</summary>
    public static void GoOn()
    {
        (IsLocked, _lastUsed) = (false, Environment.TickCount64);
        Problems.Log.Note("Unlocked");
        App.MainWindow.AppWindow.Show();
        App.MainWindow.BringToFront();
    }

    /// <summary>Hands over to a new process, which has neither the key nor the data until somebody unlocks it.</summary>
    /// <returns>False when that would lose something, or can't be done.</returns>
    private static bool Restart()
    {
        if (WhatIsGoingOn() is { } what)
        {
            // It is asked every few seconds.
            if (what != _staysFor)
                Problems.Log.Note($"Stays open: {what}");
            _staysFor = what;
            return false;
        }
        try
        {
            App.MainWindow.SaveSession();
            var next = new ProcessStartInfo(Environment.ProcessPath!, [Argument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), IsInFront() ? InFront : _window == InFront ? Behind : _window]) { UseShellExecute = false };
            // A developer's list of steps has been done.
            next.Environment.Remove("FINANCETRACKER_CAPTURE");
#if DEBUG
            if (Environment.GetEnvironmentVariable("FINANCETRACKER_CAPTURE_THEN") is { } steps)
                next.Environment["FINANCETRACKER_CAPTURE"] = steps;
#endif
            using var started = Process.Start(next);
            if (started is null)
                return false;
        }
        catch (Win32Exception ex)
        {
            Problems.Log.Note(ex);
            return false;
        }
        // The new one can come to the front only when this one lets it.
        AllowSetForegroundWindow(-1);
        App.MainWindow.Close();
        return true;
    }

    // Words of the code only, as they go into run.log.
    private static string? WhatIsGoingOn() =>
        Ui.IsDialogOpen ? "a dialog"
        : _held > 0 ? "work of its own"
        : Pickers.IsOpen ? "a file dialog"
        : AppServices.Sorting.IsRunning || AppServices.Model.IsBusy || AppServices.Model.IsDownloading ? "the model"
        : (AppServices.Sync.IsRunning && !(_isRemovingOldFiles && (IsSuspending || IsTimeOver))) || AppServices.Sync.IsReadOnly ? "sync"
        : AppServices.ImportSession.Any(f => f.Status is not (ImportStatus.Imported or ImportStatus.ImportedWithWarnings or ImportStatus.Unreadable)) ? "an import"
        : App.MainWindow.CurrentPage is FirstRunPage ? "the setup"
        : App.MainWindow.CurrentPage is IKeepsViewState { HasUnsaved: true } ? "a choice that waits"
        // The others write down what was typed when they are left.
        : App.MainWindow.CurrentPage is not IKeepsViewState and { } page && HasTyped(page) ? "typing"
        : IsFinishingSync() ? "the sync folder"
        : null;

    // Changes that aren't sent yet, and old files that go a while after the encryption was changed: other PCs may wait for either. Not where the folder
    // can't be written to, and never for long, as the key is in memory meanwhile. The files are tried once.
    private static bool IsFinishingSync() =>
        !IsSuspending && !IsTimeOver
        && AppServices.Workspace.Sync is { CouldSend: true } sync && (sync.HasUnsent || sync.RemovesOldFilesAt is not null);

    /// <summary>Whether something was typed in a box on this page, which the next process wouldn't know of.</summary>
    public static bool HasTyped(DependencyObject under) =>
        under is TextBox { CanUndo: true } || Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(under)).Any(i => HasTyped(VisualTreeHelper.GetChild(under, i)));

    private static bool IsInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == Environment.ProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size, Time;
    }

    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(nint window, uint flags);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
}
