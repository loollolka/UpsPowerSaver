using System.Runtime.InteropServices;

namespace UpsMode.Native;

/// <summary>
/// The room for the window on its monitor (without the taskbar). In real pixels, because monitors with
/// different scaling can stand side by side.
/// </summary>
internal static class Screens
{
    /// <summary>Height of the work area of the monitor the window is on. null: Windows did not tell.</summary>
    public static int? WorkHeight(IntPtr window) => Area(window) is RECT r ? r.Bottom - r.Top : null;

    /// <summary>Moves the window up if its lower edge is below the work area. Its upper edge always stays visible.</summary>
    public static void KeepInside(IntPtr window)
    {
        if (Area(window) is not RECT area || !GetWindowRect(window, out RECT w)) return;
        int top = Math.Max(area.Top, Math.Min(w.Top, area.Bottom - (w.Bottom - w.Top)));
        if (top < w.Top) SetWindowPos(window, IntPtr.Zero, w.Left, top, 0, 0, NoSize | NoZOrder | NoActivate);
    }

    private static RECT? Area(IntPtr window)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return GetMonitorInfo(MonitorFromWindow(window, DefaultToNearest), ref info) ? info.rcWork : null;
    }

    private const uint DefaultToNearest = 2;
    private const uint NoSize = 0x1, NoZOrder = 0x4, NoActivate = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
