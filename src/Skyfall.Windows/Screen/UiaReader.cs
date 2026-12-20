using System.Drawing;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;

namespace Skyfall.Windows.Screen;

/// <summary>A numbered element plus the live UIA element behind it (for acting) and what it looked like when listed.</summary>
public sealed record LiveElement(ElementInfo Info, AutomationElement Element, ScreenRect ScreenBounds);

public sealed record UiaResult(
    IReadOnlyList<LiveElement> Elements,
    /// <summary>Screen rectangles of every password field found, listed or not. They are blacked out of frames.</summary>
    IReadOnlyList<ScreenRect> PasswordFields,
    /// <summary>False when the tree could not be read in time; password fields may then be missed.</summary>
    bool Complete);

/// <summary>
/// Reads a window's UI Automation tree with one cached request and turns it into the #N element
/// list the model sees. Values of password fields are never read.
/// </summary>
public sealed class UiaReader : IDisposable
{
    public const int MaxElements = 300;
    private readonly UIA3Automation _automation = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    // A read that ran past its budget keeps going (UIA calls can't be cancelled); the next read waits for
    // it instead of competing with it, which is what kept slow browser pages timing out over and over.
    private Task? _straggler;

    public UIA3Automation Automation => _automation;

    /// <summary>The last reason a read failed (for the check-up page and tests).</summary>
    public string? LastError { get; private set; }

    private static readonly HashSet<ControlType> Interactive =
    [
        ControlType.Button, ControlType.CheckBox, ControlType.ComboBox, ControlType.Edit, ControlType.Hyperlink,
        ControlType.ListItem, ControlType.MenuItem, ControlType.RadioButton, ControlType.Slider, ControlType.Spinner,
        ControlType.SplitButton, ControlType.TabItem, ControlType.TreeItem, ControlType.Document, ControlType.DataItem,
        ControlType.HeaderItem, ControlType.Menu,
    ];

    public async Task<UiaResult> ReadAsync(nint hwnd, Func<ScreenRect, PixelRect?> toFrame, TimeSpan budget, CancellationToken ct)
    {
        if (hwnd == 0) return new UiaResult([], [], true);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await DrainStragglerAsync(budget, ct).ConfigureAwait(false))
            {
                LastError = "An earlier read of the app's controls is still running";
                return new UiaResult([], [], false);
            }
            // UIA calls can hang on a busy app; never let that stall the agent.
            var work = Task.Run(() => Read(hwnd, toFrame), ct);
            var finished = await Task.WhenAny(work, Task.Delay(budget, ct)).ConfigureAwait(false);
            if (finished == work) return await work.ConfigureAwait(false);
            _straggler = work;
            LastError = $"Reading the app's controls took longer than {budget.TotalMilliseconds:0} ms";
            return new UiaResult([], [], false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LastError = $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
            return new UiaResult([], [], false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Waits (up to <paramref name="budget"/>) for a read that overran earlier. False if it's still running.</summary>
    private async Task<bool> DrainStragglerAsync(TimeSpan budget, CancellationToken ct)
    {
        if (_straggler is not { } old) return true;
        if (!old.IsCompleted) await Task.WhenAny(old, Task.Delay(budget, ct)).ConfigureAwait(false);
        if (!old.IsCompleted) return false;
        _straggler = null;
        return true;
    }

    /// <summary>
    /// Only the password fields, asked for with a condition the app evaluates itself, so it's much faster
    /// than reading the whole tree. Used when the full read of a big web page runs out of time: if this
    /// completes, the screen can still be sent safely (without the element list for that turn).
    /// Returns null when even this couldn't finish.
    /// </summary>
    public async Task<IReadOnlyList<ScreenRect>?> PasswordFieldsAsync(nint hwnd, TimeSpan budget, CancellationToken ct)
    {
        if (hwnd == 0) return [];
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!await DrainStragglerAsync(budget, ct).ConfigureAwait(false)) return null;
            var work = Task.Run(() =>
            {
                var a = _automation;
                var root = a.FromHandle(hwnd);
                var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
                cache.Add(a.PropertyLibrary.Element.BoundingRectangle);
                using var active = cache.Activate();
                var found = root.FindAll(TreeScope.Descendants, new FlaUI.Core.Conditions.PropertyCondition(a.PropertyLibrary.Element.IsPassword, true));
                return (IReadOnlyList<ScreenRect>)found
                    .Select(e => Safe(() => e.BoundingRectangle))
                    .Where(r => r.Width > 1 && r.Height > 1)
                    .Select(r => new ScreenRect(r.X, r.Y, r.Width, r.Height))
                    .ToList();
            }, ct);
            var finished = await Task.WhenAny(work, Task.Delay(budget, ct)).ConfigureAwait(false);
            if (finished == work) return await work.ConfigureAwait(false);
            _straggler = work;
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LastError = $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private UiaResult Read(nint hwnd, Func<ScreenRect, PixelRect?> toFrame)
    {
        var a = _automation;
        var p = a.PropertyLibrary;
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        cache.Add(p.Element.Name);
        cache.Add(p.Element.ControlType);
        cache.Add(p.Element.BoundingRectangle);
        cache.Add(p.Element.AutomationId);
        cache.Add(p.Element.ClassName);
        cache.Add(p.Element.IsEnabled);
        cache.Add(p.Element.IsOffscreen);
        cache.Add(p.Element.IsPassword);
        cache.Add(p.Element.HasKeyboardFocus);
        cache.Add(p.Element.HelpText);
        cache.Add(p.Value.Value);
        cache.Add(p.Value.IsReadOnly);
        cache.Add(p.Window.IsModal);
        cache.TreeFilter = FlaUI.Core.Conditions.TrueCondition.Default;

        // The window itself is fetched normally (fetching it through the cache makes the search fail);
        // everything below it comes back in one cached call.
        var root = a.FromHandle(hwnd);
        var rootIsDialog = Safe(() => root.ClassName) == "#32770" || Safe(() => root.Patterns.Window.PatternOrDefault?.IsModal.ValueOrDefault) == true;
        var rootBounds = Safe(() => root.BoundingRectangle);
        var rootName = Safe(() => root.Name) ?? "";
        using var active = cache.Activate();
        var all = root.FindAllDescendants();

        // Dialogs: the window itself if it is one, and any modal window inside it.
        var dialogs = new List<(Rectangle Bounds, string Text)>();
        string DialogText(Rectangle b, string fallback)
        {
            var text = string.Join(" ", all
                .Where(t => Safe(() => t.ControlType) == ControlType.Text && b.Contains(Safe(() => t.BoundingRectangle)))
                .Select(t => Safe(() => t.Name) ?? "")
                .Where(x => x.Length > 0)
                .Take(8));
            if (text.Length == 0) text = fallback;
            return text.Length > 240 ? text[..240] : text;
        }
        if (rootIsDialog) dialogs.Add((rootBounds, DialogText(rootBounds, rootName)));
        foreach (var e in all)
        {
            if (Safe(() => e.ControlType) != ControlType.Window) continue;
            if (Safe(() => e.ClassName) != "#32770" && !Prop<bool>(e, p.Window.IsModal)) continue;
            var b = Safe(() => e.BoundingRectangle);
            dialogs.Add((b, DialogText(b, Safe(() => e.Name) ?? "")));
        }

        var passwords = new List<ScreenRect>();
        var candidates = new List<(AutomationElement E, Rectangle R, ControlType T)>();
        foreach (var e in all)
        {
            var r = Safe(() => e.BoundingRectangle);
            if (r.Width <= 1 || r.Height <= 1) continue;
            if (Safe(() => e.Properties.IsPassword.ValueOrDefault)) passwords.Add(new ScreenRect(r.X, r.Y, r.Width, r.Height));
            var type = Safe(() => e.ControlType);
            if (!Interactive.Contains(type)) continue;
            if (Safe(() => e.Properties.IsOffscreen.ValueOrDefault)) continue;
            candidates.Add((e, r, type));
        }

        // Reading order: rows of ~12 px, then left to right.
        var ordered = candidates.OrderBy(c => c.R.Y / 12).ThenBy(c => c.R.X).Take(MaxElements);
        var list = new List<LiveElement>();
        var n = 0;
        foreach (var (e, r, type) in ordered)
        {
            var screen = new ScreenRect(r.X, r.Y, r.Width, r.Height);
            if (toFrame(screen) is not { } frameRect) continue;
            var name = Clean(Safe(() => e.Name));
            var automationId = Safe(() => e.AutomationId);
            var className = Safe(() => e.ClassName) ?? "";
            var flags = ElementFlags.None;
            if (!Safe(() => e.Properties.IsEnabled.ValueOrDefault)) flags |= ElementFlags.Disabled;
            var isPassword = Safe(() => e.Properties.IsPassword.ValueOrDefault);
            if (isPassword) flags |= ElementFlags.Password;
            if (Safe(() => e.Properties.HasKeyboardFocus.ValueOrDefault)) flags |= ElementFlags.Focused;
            var knowsReadOnly = e.FrameworkAutomationElement.TryGetPropertyValue<bool>(p.Value.IsReadOnly, out var ro);
            // Rich text documents (Notepad, Word, editors) often don't offer the value pattern at all: that says
            // nothing about whether you can type in them, so only an explicit "read-only" counts there.
            var readOnly = type == ControlType.Document ? knowsReadOnly && ro : !knowsReadOnly || ro;
            if (type is ControlType.Edit or ControlType.Document || (type == ControlType.ComboBox && !readOnly))
            {
                flags |= ElementFlags.TextInput;
                if (type == ControlType.Document) flags |= ElementFlags.MultiLine;
                if (readOnly && type != ControlType.ComboBox) flags |= ElementFlags.ReadOnly;
            }
            var naming = $"{name} {automationId} {className}".ToLowerInvariant();
            if (naming.Contains("search") || naming.Contains("find")) flags |= ElementFlags.Search;
            if (naming.Contains("address") && (naming.Contains("bar") || naming.Contains("search"))) flags |= ElementFlags.AddressBar;
            if (type == ControlType.MenuItem) flags |= ElementFlags.InMenu;
            string? dialogText = null;
            var dialog = dialogs.FirstOrDefault(d => d.Bounds.Contains(r));
            if (dialog.Bounds.Width > 0)
            {
                flags |= ElementFlags.InDialog;
                dialogText = dialog.Text;
            }
            string? value = null;
            if (!isPassword)
            {
                value = Clean(Prop<string>(e, p.Value.Value));
                if (value?.Length > 200) value = value[..200];
            }
            var help = Clean(Safe(() => e.HelpText));
            var info = new ElementInfo(++n, RoleOf(type), name ?? "", string.IsNullOrEmpty(value) ? null : value, frameRect, flags,
                string.IsNullOrWhiteSpace(automationId) ? null : automationId, string.IsNullOrWhiteSpace(help) ? null : help, dialogText);
            list.Add(new LiveElement(info, e, screen));
        }
        return new UiaResult(list, passwords, true);
    }

    /// <summary>The focused element anywhere, if it is a password field (cheap check before each frame).</summary>
    public ScreenRect? FocusedPassword()
    {
        try
        {
            var f = _automation.FocusedElement();
            if (f is null || !f.Properties.IsPassword.ValueOrDefault) return null;
            var r = f.BoundingRectangle;
            return new ScreenRect(r.X, r.Y, r.Width, r.Height);
        }
        catch
        {
            return null;
        }
    }

    public static string RoleOf(ControlType t) => t switch
    {
        ControlType.Button => "button",
        ControlType.CheckBox => "checkbox",
        ControlType.ComboBox => "combobox",
        ControlType.Edit => "edit",
        ControlType.Hyperlink => "link",
        ControlType.ListItem => "listitem",
        ControlType.MenuItem => "menuitem",
        ControlType.Menu => "menu",
        ControlType.RadioButton => "radio",
        ControlType.Slider => "slider",
        ControlType.Spinner => "spinner",
        ControlType.SplitButton => "button",
        ControlType.TabItem => "tab",
        ControlType.TreeItem => "treeitem",
        ControlType.Document => "document",
        ControlType.DataItem => "dataitem",
        ControlType.HeaderItem => "headeritem",
        _ => t.ToString().ToLowerInvariant(),
    };

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s?.Trim();
        s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return s.Length > 120 ? s[..120] : s;
    }

    private static T? Prop<T>(AutomationElement e, FlaUI.Core.Identifiers.PropertyId id)
    {
        try { return e.FrameworkAutomationElement.TryGetPropertyValue<T>(id, out var v) ? v : default; }
        catch { return default; }
    }

    private static T Safe<T>(Func<T> read)
    {
        try { return read(); }
        catch { return default!; }
    }

    public void Dispose()
    {
        _automation.Dispose();
        _gate.Dispose();
    }
}
