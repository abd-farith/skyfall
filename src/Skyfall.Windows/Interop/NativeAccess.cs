namespace Skyfall.Windows.Interop;

/// <summary>A few read-only Win32 facts for tests and diagnostics.</summary>
public static class NativeAccess
{
    public static nint Foreground() => Native.GetForegroundWindow();
}
