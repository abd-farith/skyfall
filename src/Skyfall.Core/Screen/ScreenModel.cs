using System.Text;
using Skyfall.Core.Commands;

namespace Skyfall.Core.Screen;

/// <summary>A rectangle in physical screen pixels (virtual desktop coordinates).</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct ScreenPoint(int X, int Y);

/// <summary>
/// One captured picture of the screen (or of one app). <see cref="Region"/> is the part of the
/// virtual desktop it shows; frame pixels map linearly onto it.
/// </summary>
public sealed record Frame(
    byte[] Jpeg,
    int Width,
    int Height,
    ScreenRect Region,
    long Sequence,
    DateTimeOffset CapturedAt)
{
    public ScreenPoint ToScreen(PixelPoint p) => new(
        Region.X + (int)Math.Round((p.X + 0.5) * Region.Width / Width - 0.5),
        Region.Y + (int)Math.Round((p.Y + 0.5) * Region.Height / Height - 0.5));

    public ScreenRect ToScreen(PixelRect r)
    {
        var tl = ToScreen(new PixelPoint(r.X, r.Y));
        var w = (int)Math.Round((double)r.Width * Region.Width / Width);
        var h = (int)Math.Round((double)r.Height * Region.Height / Height);
        return new ScreenRect(tl.X, tl.Y, w, h);
    }

    public PixelPoint? ToFrame(ScreenPoint p)
    {
        if (!Region.Contains(p.X, p.Y)) return null;
        return new PixelPoint(
            (int)((long)(p.X - Region.X) * Width / Region.Width),
            (int)((long)(p.Y - Region.Y) * Height / Region.Height));
    }

    public PixelRect ToFrame(ScreenRect r)
    {
        var x = (int)Math.Floor((double)(r.X - Region.X) * Width / Region.Width);
        var y = (int)Math.Floor((double)(r.Y - Region.Y) * Height / Region.Height);
        var w = (int)Math.Ceiling((double)r.Width * Width / Region.Width);
        var h = (int)Math.Ceiling((double)r.Height * Height / Region.Height);
        return new PixelRect(x, y, w, h);
    }

    public ParseOptions ParseOptions(CoordinateSpace space) => new(Width, Height, space);
}

[Flags]
public enum ElementFlags
{
    None = 0,
    Disabled = 1 << 0,
    /// <summary>A password or other secret field. Its value is never read or sent.</summary>
    Password = 1 << 1,
    InDialog = 1 << 2,
    TextInput = 1 << 3,
    MultiLine = 1 << 4,
    Search = 1 << 5,
    AddressBar = 1 << 6,
    InMenu = 1 << 7,
    Focused = 1 << 8,
    ReadOnly = 1 << 9,
    Offscreen = 1 << 10,
}

/// <summary>An accessibility (UI Automation) element the model can address as #N.</summary>
public sealed record ElementInfo(
    int Number,
    string Role,
    string Name,
    string? Value,
    PixelRect Bounds,
    ElementFlags Flags,
    string? AutomationId = null,
    string? HelpText = null,
    string? DialogText = null)
{
    public bool Has(ElementFlags f) => (Flags & f) == f;

    /// <summary>Everything that names this element, for risk-word checks.</summary>
    public string Naming => string.Join(' ', new[] { Name, AutomationId, HelpText }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed class ElementTable
{
    public const int MaxPromptRows = 150;

    public static ElementTable Empty { get; } = new([], null);

    private readonly Dictionary<int, ElementInfo> _byNumber;

    public ElementTable(IReadOnlyList<ElementInfo> elements, string? appName)
    {
        Elements = elements;
        AppName = appName;
        _byNumber = elements.ToDictionary(e => e.Number);
    }

    public IReadOnlyList<ElementInfo> Elements { get; }
    public string? AppName { get; }
    public int Count => Elements.Count;

    public ElementInfo? this[int number] => _byNumber.GetValueOrDefault(number);

    public ElementInfo? Focused => Elements.FirstOrDefault(e => e.Has(ElementFlags.Focused));

    /// <summary>The smallest element whose bounds contain the point.</summary>
    public ElementInfo? HitTest(PixelPoint p) =>
        Elements.Where(e => e.Bounds.Contains(p) && !e.Has(ElementFlags.Offscreen))
                .OrderBy(e => e.Bounds.Area)
                .FirstOrDefault();

    /// <summary>The element list as the model sees it. Password values never appear.</summary>
    public string ToPrompt()
    {
        if (Elements.Count == 0) return "(no accessibility elements)";
        var sb = new StringBuilder();
        foreach (var e in Elements.Take(MaxPromptRows))
        {
            sb.Append('#').Append(e.Number).Append(' ').Append(e.Role);
            if (e.Name.Length > 0) sb.Append(" \"").Append(Clip(e.Name, 80)).Append('"');
            if (e.Has(ElementFlags.Password)) sb.Append(" (password)");
            else if (!string.IsNullOrEmpty(e.Value)) sb.Append(" = \"").Append(Clip(e.Value, 60)).Append('"');
            if (e.Has(ElementFlags.Disabled)) sb.Append(" (disabled)");
            if (e.Has(ElementFlags.Focused)) sb.Append(" (focused)");
            if (e.Has(ElementFlags.InMenu)) sb.Append(" (in open menu)");
            if (e.Has(ElementFlags.InDialog)) sb.Append(" (in dialog)");
            var c = e.Bounds.Center;
            sb.Append(" @").Append(c.X).Append(',').Append(c.Y).Append('\n');
        }
        if (Elements.Count > MaxPromptRows) sb.Append($"(+{Elements.Count - MaxPromptRows} more not listed)\n");
        return sb.ToString();
    }

    private static string Clip(string s, int max)
    {
        s = s.Replace('\n', ' ').Replace('"', '\'');
        return s.Length <= max ? s : s[..max] + "…";
    }
}

/// <summary>The app an action is aimed at.</summary>
public sealed record AppInfo(string ProcessName, string DisplayName, string? WindowTitle, int ProcessId, nint Window)
{
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "iexplore", "chromium", "zen", "librewolf",
    };

    private static readonly HashSet<string> FileManagers = new(StringComparer.OrdinalIgnoreCase) { "explorer" };

    public bool IsBrowser => Browsers.Contains(ProcessName);
    public bool IsFileManager => FileManagers.Contains(ProcessName);
}

/// <summary>Everything the agent knows about the screen at one moment.</summary>
public sealed record ScreenSnapshot(
    Frame Frame,
    ElementTable Elements,
    AppInfo? App,
    PixelPoint? Pointer,
    /// <summary>Set when frames are being held back (for example an unmaskable password field).</summary>
    string? HeldReason = null,
    /// <summary>A sharper crop the model asked for with "zoom".</summary>
    byte[]? ZoomJpeg = null);
