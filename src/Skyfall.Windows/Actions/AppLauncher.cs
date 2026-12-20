using System.Diagnostics;
using Skyfall.Core.Safety;

namespace Skyfall.Windows.Actions;

/// <summary>
/// Opens an app by name (Start-menu shortcuts and installed Store apps), a folder, or a web/mail
/// link. Program files are never run by path.
/// </summary>
public sealed class AppLauncher
{
    private sealed record Entry(string Name, string Launch, bool IsAumid);

    private List<Entry>? _apps;
    private DateTime _loaded;
    private readonly object _lock = new();

    public string Open(string target)
    {
        if (OpenTargetRules.Check(target) is { } refusal) throw new InvalidOperationException(refusal);
        var t = target.Trim().Trim('"');

        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            Shell(t);
            return t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? "Started an email draft" : $"Opened {t}";
        }

        var folder = KnownFolder(t) ?? (Path.IsPathRooted(t) && Directory.Exists(t) ? t : null);
        if (folder is not null)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = false });
            return $"Opened the {Path.GetFileName(folder.TrimEnd('\\')) ?? folder} folder";
        }

        var match = FindApp(t);
        if (match is not null)
        {
            if (match.IsAumid) Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{match.Launch}") { UseShellExecute = false });
            else Shell(match.Launch);
            return $"Opened {match.Name}";
        }

        // Registered app names such as "notepad", "chrome" or "winword".
        try
        {
            Shell(t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : t.Replace(" ", ""));
            return $"Opened {t}";
        }
        catch (Exception)
        {
            throw new InvalidOperationException($"No app called \"{t}\" was found. Check the name in the Start menu.");
        }
    }

    private static void Shell(string what) => Process.Start(new ProcessStartInfo(what) { UseShellExecute = true });

    private static string? KnownFolder(string name)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return name.ToLowerInvariant().Replace(" folder", "") switch
        {
            "downloads" or "download" => Path.Combine(home, "Downloads"),
            "documents" or "my documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "pictures" or "photos folder" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "home" or "user folder" => home,
            _ => null,
        };
    }

    private Entry? FindApp(string name)
    {
        var apps = Apps();
        var n = name.ToLowerInvariant();
        var exact = apps.Where(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count >= 1) return exact[0];
        var starts = apps.Where(a => a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (starts.Count == 1) return starts[0];
        var words = apps.Where(a => a.Name.ToLowerInvariant().Split(' ').Contains(n)).ToList();
        if (words.Count == 1) return words[0];
        if (starts.Count > 1)
        {
            // "Word" should find "Word" over "WordPad"; prefer the shortest name.
            var shortest = starts.OrderBy(a => a.Name.Length).First();
            if (starts.Count(a => a.Name.Length == shortest.Name.Length) == 1) return shortest;
            throw new InvalidOperationException($"Several apps match \"{name}\": {string.Join(", ", starts.Take(4).Select(a => a.Name))}. Say the full name.");
        }
        return null;
    }

    private List<Entry> Apps()
    {
        lock (_lock)
        {
            if (_apps is not null && DateTime.UtcNow - _loaded < TimeSpan.FromMinutes(5)) return _apps;
        }
        var list = new List<Entry>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                     Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                 })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("readme", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new Entry(name, file, false));
            }
        }
        foreach (var (name, aumid) in StoreApps())
            if (!list.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                list.Add(new Entry(name, aumid, true));
        lock (_lock)
        {
            _apps = list;
            _loaded = DateTime.UtcNow;
        }
        return list;
    }

    /// <summary>Everything in the Start menu's app list, Store apps included, through the Shell's AppsFolder.</summary>
    private static List<(string Name, string Aumid)> StoreApps()
    {
        var result = new List<(string, string)>();
        var thread = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type is null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic item in folder.Items())
                {
                    string name = item.Name;
                    string path = item.Path;
                    if (!string.IsNullOrWhiteSpace(name) && path.Contains('!')) result.Add((name, path));
                }
            }
            catch
            {
                // The Shell list is a bonus; Start-menu shortcuts still work without it.
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(5));
        return result;
    }
}
