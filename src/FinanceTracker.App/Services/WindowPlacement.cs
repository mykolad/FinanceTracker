using System.Runtime.InteropServices;

namespace FinanceTracker.App.Services;

/// <summary>Where the window is and how big, to open it there the next time.</summary>
internal static class WindowPlacement
{
    private const int Hidden = 0, Maximized = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length, Flags, ShowCmd;
        public int MinX, MinY, MaxX, MaxY;
        public int Left, Top, Right, Bottom;
    }

    /// <summary>The window's place when it is neither maximized nor minimized, and whether it is maximized.</summary>
    public static string? Save(IntPtr window)
    {
        var p = new Placement { Length = Marshal.SizeOf<Placement>() };
        // A window that is minimized goes back to maximized when the flag says so.
        return GetWindowPlacement(window, ref p) ? $"{p.Left},{p.Top},{p.Right},{p.Bottom},{(p.ShowCmd == Maximized || (p.Flags & 2) != 0 ? 1 : 0)}" : null;
    }

    /// <summary>Puts the window back, still hidden. Windows moves it into view when the monitor it was on is gone.</summary>
    /// <returns>Whether it was maximized, or null when the place couldn't be used.</returns>
    public static bool? Restore(IntPtr window, string? saved)
    {
        var parts = (saved ?? "").Split(',').Select(v => int.TryParse(v, out var n) ? n : (int?)null).OfType<int>().ToList();
        if (parts is not [var left, var top, var right, var bottom, var isMaximized] || right <= left || bottom <= top)
            return null;
        var p = new Placement { Length = Marshal.SizeOf<Placement>(), ShowCmd = Hidden, MinX = -1, MinY = -1, MaxX = -1, MaxY = -1, Left = left, Top = top, Right = right, Bottom = bottom };
        return SetWindowPlacement(window, ref p) ? isMaximized == 1 : null;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
}
