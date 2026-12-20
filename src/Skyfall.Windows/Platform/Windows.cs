using System.Diagnostics;
using System.Runtime.InteropServices;
using Skyfall.Core.Providers;
using Skyfall.Core.Screen;
using Skyfall.Windows.Interop;
using static Skyfall.Windows.Interop.Native;

namespace Skyfall.Windows.Platform;

/// <summary>Facts about top-level windows and the processes behind them.</summary>
public static class WindowFacts
{
    private static readonly int OwnPid = Environment.ProcessId;

    public static bool IsOwn(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == OwnPid;
    }

    public static AppInfo? Describe(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return null;
        var root = GetAncestor(hwnd, GA_ROOT);
        if (root != 0) hwnd = root;
        GetWindowThreadProcessId(hwnd, out var pid);
        var (name, display) = ProcessNames(pid);
        // Store apps run inside ApplicationFrameHost; the title names the real app.
        var title = WindowTitle(hwnd);
        if (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && title.Length > 0)
            display = title.Split(" - ").Last().Trim();
        return new AppInfo(name, display, title, (int)pid, hwnd);
    }

    public static (string Name, string Display) ProcessNames(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var name = p.ProcessName;
            string display = name;
            try
            {
                var desc = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) display = desc!;
            }
            catch { /* access denied for elevated or protected processes */ }
            return (name, Friendly(name, display));
        }
        catch
        {
            return ("unknown", "Unknown app");
        }
    }

    private static string Friendly(string name, string display) => name.ToLowerInvariant() switch
    {
        "msedge" => "Microsoft Edge",
        "chrome" => "Google Chrome",
        "firefox" => "Firefox",
        "explorer" => "File Explorer",
        "winword" => "Word",
        "excel" => "Excel",
        "powerpnt" => "PowerPoint",
        "outlook" or "olk" => "Outlook",
        "notepad" => "Notepad",
        "code" => "Visual Studio Code",
        "ms-teams" => "Microsoft Teams",
        _ => display,
    };

    /// <summary>True when the window belongs to a process running with higher rights than Skyfall (Windows blocks input to it).</summary>
    public static bool IsElevatedAboveUs(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        var theirs = IntegrityLevel(pid);
        var ours = IntegrityLevel((uint)OwnPid);
        return theirs is { } t && ours is { } o && t > o;
    }

    private static int? IntegrityLevel(uint pid)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0) return pid == OwnPid ? null : 0x3000; // can't even open it: assume high
        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return null;
            try
            {
                GetTokenInformation(token, TokenIntegrityLevel, 0, 0, out var needed);
                var buffer = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, needed, out _)) return null;
                    var sid = Marshal.ReadIntPtr(buffer);
                    var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    /// <summary>Visible, uncloaked top-level windows of a process, front to back.</summary>
    public static List<nint> WindowsOf(int pid)
    {
        var list = new List<nint>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var p);
            if (p == pid && IsWindowVisible(h) && !IsIconic(h) && !IsCloaked(h))
            {
                var r = WindowBounds(h);
                if (r.Width > 20 && r.Height > 20) list.Add(h);
            }
            return true;
        }, 0);
        return list;
    }

    /// <summary>Visible app windows (for "one app" pickers), one per process.</summary>
    public static List<AppInfo> RunningApps()
    {
        var seen = new HashSet<uint>();
        var apps = new List<AppInfo>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsCloaked(h) || IsOwn(h)) return true;
            var title = WindowTitle(h);
            if (title.Length == 0) return true;
            var ex = (long)GetWindowLongPtr(h, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (!seen.Add(pid)) return true;
            if (Describe(h) is { } app && app.ProcessName is not ("TextInputHost" or "ShellExperienceHost" or "SearchHost" or "StartMenuExperienceHost"))
                apps.Add(app);
            return true;
        }, 0);
        return apps.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>Monitors, in physical pixels (Skyfall runs per-monitor DPI aware).</summary>
public static class Displays
{
    public sealed record Display(nint Handle, ScreenRect Bounds, ScreenRect WorkArea, bool Primary, string Name);

    public static List<Display> All()
    {
        var list = new List<Display>();
        EnumDisplayMonitors(0, 0, (nint m, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(m, ref info))
            {
                list.Add(new Display(m,
                    new ScreenRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Width, info.rcMonitor.Height),
                    new ScreenRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Width, info.rcWork.Height),
                    (info.dwFlags & 1) != 0, info.szDevice));
            }
            return true;
        }, 0);
        return list.OrderByDescending(d => d.Primary).ToList();
    }

    public static Display ForWindow(nint hwnd)
    {
        var m = hwnd != 0 ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);
        return All().FirstOrDefault(d => d.Handle == m) ?? All().First();
    }

    public static Display ForPoint(int x, int y)
    {
        var m = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return All().FirstOrDefault(d => d.Handle == m) ?? All().First();
    }

    public static ScreenRect VirtualDesktop() => new(
        GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
        GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

    public static ScreenPoint Cursor()
    {
        GetCursorPos(out var p);
        return new ScreenPoint(p.X, p.Y);
    }
}

/// <summary>Keys live in Windows Credential Manager (per user, encrypted by Windows), with environment variables as a fallback.</summary>
public sealed class CredentialKeyStore : IKeyStore
{
    private const string Prefix = "Skyfall:";

    public string? Get(string keyName)
    {
        if (CredRead(Prefix + keyName, CRED_TYPE_GENERIC, 0, out var ptr))
        {
            try
            {
                var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
                if (cred.CredentialBlobSize > 0)
                    return Marshal.PtrToStringUni(cred.CredentialBlob, (int)cred.CredentialBlobSize / 2);
            }
            finally { CredFree(ptr); }
        }
        var env = Environment.GetEnvironmentVariable(keyName);
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    public bool IsSaved(string keyName)
    {
        if (!CredRead(Prefix + keyName, CRED_TYPE_GENERIC, 0, out var ptr)) return false;
        CredFree(ptr);
        return true;
    }

    public bool FromEnvironment(string keyName) => !IsSaved(keyName) && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(keyName));

    public void Set(string keyName, string value)
    {
        value = value.Trim();
        var blob = Marshal.StringToHGlobalUni(value);
        try
        {
            var cred = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = Prefix + keyName,
                CredentialBlob = blob,
                CredentialBlobSize = (uint)(value.Length * 2),
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                UserName = keyName,
                Comment = "API key saved by Skyfall",
            };
            if (!CredWrite(ref cred, 0))
                throw new InvalidOperationException($"Windows could not save the key (error {Marshal.GetLastWin32Error()})");
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(blob);
        }
    }

    public void Remove(string keyName) => CredDelete(Prefix + keyName, CRED_TYPE_GENERIC, 0);
}

/// <summary>
/// Remembers the last window the user worked in that isn't Skyfall's own: that is the app a
/// request is aimed at, even while the command palette has focus.
/// </summary>
public sealed class ForegroundTracker : IDisposable
{
    private readonly WinEventProc _proc;
    private nint _hook;

    public ForegroundTracker()
    {
        _proc = OnForeground;
        // Must be created on a thread with a message loop (the UI thread).
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        Consider(GetForegroundWindow());
    }

    public nint LastExternal { get; private set; }

    public AppInfo? Target => LastExternal != 0 && IsWindow(LastExternal) ? WindowFacts.Describe(LastExternal) : null;

    public event Action<AppInfo?>? Changed;

    /// <summary>
    /// The taskbar, its hidden-icons flyout, the desktop, the task switcher, Start and Search: Windows itself,
    /// not an app. Being there (say, after opening Skyfall from its tray icon) isn't working in another app.
    /// </summary>
    public static bool IsShellSurface(nint hwnd) => ClassName(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
        or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "Progman" or "WorkerW"
        or "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow" or "ForegroundStaging" or "Windows.UI.Core.CoreWindow";

    private void OnForeground(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time) => Consider(hwnd);

    private void Consider(nint hwnd)
    {
        if (hwnd == 0 || WindowFacts.IsOwn(hwnd)) return;
        // The taskbar, desktop and task switcher are not apps to act in.
        if (IsShellSurface(hwnd)) return;
        if (WindowTitle(hwnd).Length == 0 && ClassName(hwnd) != "CabinetWClass") return;
        LastExternal = hwnd;
        Changed?.Invoke(WindowFacts.Describe(hwnd));
    }

    public void Dispose()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
        _hook = 0;
    }
}
