using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FiftyCal.Fps;

public enum WindowState
{
    /// <summary>Cannot tell: e.g. the agent runs as a service in session 0 and cannot see the user's desktop.</summary>
    Unknown,
    Foreground,
    /// <summary>Has windows, none of them in the foreground (alt-tabbed, behind another window).</summary>
    Background,
    Minimized,
}

/// <summary>
/// Whether a process's window is in the foreground. Used so that a game that stops presenting because it was minimized
/// or alt-tabbed is not reported as frozen. Only works when the agent runs in the same Windows session as the game
/// (console run); a service in session 0 gets <see cref="WindowState.Unknown"/>.
/// </summary>
public static class WindowStateProbe
{
    public static WindowState Get(int pid)
    {
        if (!OperatingSystem.IsWindows()) return WindowState.Unknown;
        try { return GetWindows(pid); }
        catch (Exception) { return WindowState.Unknown; }
    }

    [SupportedOSPlatform("windows")]
    private static WindowState GetWindows(int pid)
    {
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out var mine) || !ProcessIdToSessionId((uint)pid, out var theirs) || mine != theirs)
            return WindowState.Unknown;

        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && GetWindowThreadProcessId(fg, out var fgPid) != 0 && fgPid == pid)
            return WindowState.Foreground;

        bool any = false, minimized = false;
        EnumWindows((hwnd, _) =>
        {
            if (GetWindowThreadProcessId(hwnd, out var p) == 0 || p != pid || !IsWindowVisible(hwnd)) return true;
            any = true;
            if (IsIconic(hwnd)) minimized = true;
            return true;
        }, IntPtr.Zero);
        if (minimized) return WindowState.Minimized;
        return any ? WindowState.Background : WindowState.Minimized; // no visible window: hidden/minimized to tray
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
}
