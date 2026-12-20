using Microsoft.Win32;

namespace Skyfall.App.Services;

/// <summary>
/// "Start with Windows": the HKCU Run value. An installed copy registers Velopack's launcher in the install folder
/// (%LocalAppData%\SkyfallApp\Skyfall.exe), which survives updates; a build from source registers itself.
/// </summary>
public static class LoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Skyfall";

    /// <summary>The install folder when this copy was installed by Setup (it runs from &lt;root&gt;\current\), else null.</summary>
    public static string? InstallRoot()
    {
        var dir = Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory.TrimEnd('\\'));
        if (dir is null || !string.Equals(Path.GetFileName(dir), "current", StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetDirectoryName(dir);
        return root is not null && File.Exists(Path.Combine(root, "Update.exe")) ? root : null;
    }

    /// <summary>The program Windows should start at sign-in.</summary>
    public static string LaunchPath()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Skyfall.exe");
        if (InstallRoot() is { } root && Path.Combine(root, Path.GetFileName(exe)) is var stub && File.Exists(stub)) return stub;
        return exe;
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            if (enabled) key.SetValue(ValueName, $"\"{LaunchPath()}\" --background");
            else if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName);
        }
        catch { /* not fatal */ }
    }

    /// <summary>Uninstall: drop the Run value, but only if it starts this installed copy (never a build from source's).</summary>
    public static void Remove()
    {
        try
        {
            if (InstallRoot() is not { } root) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string value && value.Contains(root, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(ValueName);
        }
        catch { /* uninstall must not fail over this */ }
    }
}
