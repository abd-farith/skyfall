using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Skyfall.Windows.Platform;

/// <summary>
/// A few facts about this PC the planner would otherwise spend turns finding out: where the user's folders
/// really are (Desktop and Documents are often moved into OneDrive), the Windows version and the default browser.
/// Read once; nothing here is secret or leaves the PC except inside the planner's prompt.
/// </summary>
public static partial class ComputerFacts
{
    private static string? _text;

    /// <summary>The facts as short lines for the planner's instructions.</summary>
    public static string Text => _text ??= Read();

    private static string Read()
    {
        var lines = new List<string>
        {
            $"User: {Environment.UserName} on {WindowsVersion()}",
            $"Desktop: {Folder(new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), Environment.SpecialFolder.DesktopDirectory)}",
            $"Documents: {Folder(new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), Environment.SpecialFolder.MyDocuments)}",
            $"Downloads: {Folder(new Guid("374DE290-123F-4565-9164-39C4925E467B"), null)}",
            $"Pictures: {Folder(new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB"), Environment.SpecialFolder.MyPictures)}",
        };
        if (DefaultBrowser() is { } browser) lines.Add($"Default browser: {browser}");
        return string.Join("\n", lines);
    }

    private static string WindowsVersion()
    {
        var build = Environment.OSVersion.Version.Build;
        return $"Windows {(build >= 22000 ? "11" : "10")} (build {build})";
    }

    private static string Folder(Guid id, Environment.SpecialFolder? fallback)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, 0, out var path) == 0 && path != 0)
            {
                try { return Marshal.PtrToStringUni(path) ?? ""; }
                finally { Marshal.FreeCoTaskMem(path); }
            }
        }
        catch { /* fall back below */ }
        return fallback is { } f ? Environment.GetFolderPath(f)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static string? DefaultBrowser()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var progId = key?.GetValue("ProgId") as string;
            if (string.IsNullOrEmpty(progId)) return null;
            var p = progId.ToLowerInvariant();
            return p.Contains("msedge") ? "Microsoft Edge"
                : p.Contains("chrome") ? "Google Chrome"
                : p.Contains("brave") ? "Brave"
                : p.Contains("firefox") ? "Firefox"
                : p.Contains("opera") ? "Opera"
                : p.Contains("vivaldi") ? "Vivaldi"
                : progId;
        }
        catch
        {
            return null;
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
