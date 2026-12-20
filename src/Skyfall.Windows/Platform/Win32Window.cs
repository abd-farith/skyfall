using Skyfall.Core.Screen;
using static Skyfall.Windows.Interop.Native;

namespace Skyfall.Windows.Platform;

/// <summary>Window helpers for the app's own windows, in physical pixels.</summary>
public static class Win32Window
{
    /// <summary>Hides the window from screenshots and screen capture (the model never sees Skyfall's own UI).</summary>
    public static void ExcludeFromCapture(nint hwnd)
    {
        // Developer switch for screenshots of Skyfall itself. With it on, the agent's own frames include Skyfall too.
        if (Environment.GetEnvironmentVariable("SKYFALL_SHOW_IN_CAPTURE") == "1") return;
        SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
    }

    /// <summary>Clicks pass through, it never takes focus, and it stays out of Alt+Tab.</summary>
    public static void MakeOverlay(nint hwnd) => MakeClickThrough(hwnd);

    /// <summary>Clickable, but never takes focus away from the app you're in.</summary>
    public static void MakeNoActivate(nint hwnd) => Interop.Native.MakeNoActivate(hwnd);

    public static void Place(nint hwnd, int x, int y, int width, int height, bool topmost) =>
        SetWindowPos(hwnd, topmost ? HWND_TOPMOST : 0, x, y, width, height, SWP_NOACTIVATE | (topmost ? 0 : SWP_NOZORDER));

    /// <summary>
    /// Puts a window back at the top of the always-on-top windows, but only when another app's always-on-top
    /// window actually covers it: reordering windows that are already on top makes the screen flicker.
    /// </summary>
    public static void KeepOnTop(nint hwnd)
    {
        if (IsCoveredByTopmost(hwnd))
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>True when a visible always-on-top window of another app sits above this one and overlaps it.</summary>
    public static bool IsCoveredByTopmost(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var me)) return false;
        var guard = 0;
        for (var w = GetWindow(hwnd, GW_HWNDPREV); w != 0 && guard++ < 500; w = GetWindow(w, GW_HWNDPREV))
        {
            if (!IsWindowVisible(w) || WindowFacts.IsOwn(w)) continue;
            if (((long)GetWindowLongPtr(w, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0) continue;
            if (!GetWindowRect(w, out var r) || r.Width <= 0 || r.Height <= 0) continue;
            if (r.Left < me.Right && me.Left < r.Right && r.Top < me.Bottom && me.Top < r.Bottom) return true;
        }
        return false;
    }

    /// <summary>The app window in front right now (0 if none). A dialog counts as the window that owns it.</summary>
    public static nint ForegroundRoot()
    {
        var fg = GetForegroundWindow();
        if (fg == 0) return 0;
        var root = GetAncestor(fg, GA_ROOTOWNER);
        return root != 0 ? root : fg;
    }

    /// <summary>True for Skyfall's own windows.</summary>
    public static bool IsOwn(nint hwnd) => WindowFacts.IsOwn(hwnd);

    /// <summary>Moves a window without touching where it sits among other windows (no flicker).</summary>
    public static void MoveOnly(nint hwnd, int x, int y) =>
        SetWindowPos(hwnd, 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);

    public static void Move(nint hwnd, int x, int y, bool topmost = true) =>
        SetWindowPos(hwnd, topmost ? HWND_TOPMOST : 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | (topmost ? 0 : SWP_NOZORDER));

    public static void Activate(nint hwnd)
    {
        var fg = GetForegroundWindow();
        var ours = GetCurrentThreadId();
        var theirs = GetWindowThreadProcessId(fg, out _);
        AttachThreadInput(ours, theirs, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            AttachThreadInput(ours, theirs, false);
        }
    }

    /// <summary>The scale factor (1.0 = 96 dpi) of a monitor.</summary>
    public static double ScaleOf(Displays.Display d) =>
        GetDpiForMonitor(d.Handle, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;

    public static double ScaleOfWindow(nint hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    public static ScreenRect Bounds(nint hwnd)
    {
        GetWindowRect(hwnd, out var r);
        return new ScreenRect(r.Left, r.Top, r.Width, r.Height);
    }
}
