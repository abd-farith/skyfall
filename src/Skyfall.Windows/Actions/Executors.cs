using System.Drawing;
using System.Drawing.Imaging;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;
using Skyfall.Windows.Input;
using Skyfall.Windows.Platform;
using Skyfall.Windows.Screen;
using static Skyfall.Windows.Interop.Native;

namespace Skyfall.Windows.Actions;

/// <summary>Shared pieces for the two executors that touch the computer.</summary>
public abstract class ExecutorBase(ScreenSource screen, AppLauncher launcher) : IExecutor
{
    protected ScreenSource Screen { get; } = screen;
    protected AppLauncher Launcher { get; } = launcher;

    public abstract Task<ExecResult> ExecuteAsync(Command command, ExecContext context, CancellationToken ct);
    public abstract void ReleaseAll();

    protected static ExecResult? CheckTarget(ExecContext ctx)
    {
        var app = ctx.Snapshot.App;
        if (app is null) return null;
        if (!IsWindow(app.Window)) return ExecResult.Fail($"{app.DisplayName} has closed.");
        if (WindowFacts.IsElevatedAboveUs(app.Window))
            return ExecResult.Fail($"{app.DisplayName} runs as administrator, so Windows doesn't let Skyfall control it. Run Skyfall as administrator to work with it.");
        return null;
    }

    /// <summary>The element #N as listed in this snapshot, checked again right before acting.</summary>
    protected (LiveElement? Element, ExecResult? Problem) Resolve(int number, ExecContext ctx)
    {
        var live = Screen.Live(number, ctx.Snapshot.Frame.Sequence);
        if (live is null) return (null, ExecResult.Fail($"#{number} is not in the list any more") with { Stale = true });
        try
        {
            var now = live.Element.BoundingRectangle;
            var name = live.Element.Name ?? "";
            var moved = Math.Abs(now.X - live.ScreenBounds.X) > 4 || Math.Abs(now.Y - live.ScreenBounds.Y) > 4
                        || Math.Abs(now.Width - live.ScreenBounds.Width) > 4;
            if (moved || !string.Equals(Normalize(name), Normalize(live.Info.Name), StringComparison.Ordinal))
                return (null, ExecResult.Fail($"#{number} moved or changed since the screenshot") with { Stale = true });
        }
        catch (Exception ex)
        {
            return (null, ExecResult.Fail($"#{number} is gone ({ex.GetType().Name}: {ex.Message})") with { Stale = true });
        }
        return (live, null);
    }

    private static string Normalize(string s) => s.Replace('\n', ' ').Replace('\r', ' ').Trim();

    /// <summary>Presses an element through UI Automation patterns, without moving the pointer.</summary>
    protected static ExecResult? Activate(AutomationElement e)
    {
        try
        {
            var p = e.Patterns;
            if (p.Invoke.TryGetPattern(out var invoke)) { invoke.Invoke(); return ExecResult.Success("invoke"); }
            if (p.Toggle.TryGetPattern(out var toggle)) { toggle.Toggle(); return ExecResult.Success("toggle"); }
            if (p.SelectionItem.TryGetPattern(out var select)) { select.Select(); return ExecResult.Success("select"); }
            if (p.ExpandCollapse.TryGetPattern(out var expand))
            {
                if (expand.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.Expanded) expand.Collapse();
                else expand.Expand();
                return ExecResult.Success("expand");
            }
            if (p.LegacyIAccessible.TryGetPattern(out var legacy) && !string.IsNullOrEmpty(legacy.DefaultAction.ValueOrDefault))
            {
                legacy.DoDefaultAction();
                return ExecResult.Success("default action");
            }
        }
        catch (Exception ex)
        {
            return ExecResult.Fail("The app refused: " + ex.Message);
        }
        return null;
    }

    /// <summary>Fills a field through its Value pattern and reads it back.</summary>
    protected static ExecResult? Fill(AutomationElement e, string text, bool append)
    {
        try
        {
            if (!e.Patterns.Value.TryGetPattern(out var value) || value.IsReadOnly.ValueOrDefault) return null;
            var current = append ? value.Value.ValueOrDefault ?? "" : "";
            var wanted = current + text;
            value.SetValue(wanted);
            var after = value.Value.ValueOrDefault ?? "";
            if (after == wanted || after.Replace("\r\n", "\n") == wanted.Replace("\r\n", "\n")) return ExecResult.Success("set value");
            return ExecResult.Fail("The field didn't take the text") with { NeedsDrive = true };
        }
        catch (Exception ex)
        {
            return ExecResult.Fail("The field refused the text: " + ex.Message) with { NeedsDrive = true };
        }
    }

    protected async Task<ExecResult> OpenAsync(OpenCommand open)
    {
        try
        {
            var message = await Task.Run(() => Launcher.Open(open.Target)).ConfigureAwait(false);
            return ExecResult.Success("shell", message);
        }
        catch (Exception ex)
        {
            return ExecResult.Fail(ex.Message);
        }
    }

    protected static ExecResult CopyRegion(CopyRegionCommand copy, ExecContext ctx)
    {
        var r = ctx.Snapshot.Frame.ToScreen(copy.Region);
        using var bmp = new Bitmap(Math.Max(1, r.Width), Math.Max(1, r.Height), PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var dst = g.GetHdc();
            var src = GetDC(0);
            try { BitBlt(dst, 0, 0, r.Width, r.Height, src, r.X, r.Y, SRCCOPY); }
            finally
            {
                ReleaseDC(0, src);
                g.ReleaseHdc(dst);
            }
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        var png = ms.ToArray();
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var image = new System.Windows.Media.Imaging.PngBitmapDecoder(new MemoryStream(png),
                    System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                System.Windows.Clipboard.SetImage(image);
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(3));
        return error is null ? ExecResult.Success("clipboard", "Copied to the clipboard") : ExecResult.Fail("Couldn't use the clipboard: " + error.Message);
    }
}

/// <summary>
/// Background mode: acts inside the target app while the user keeps working elsewhere.
/// UI Automation first (press, select, fill), posted window messages as a best effort, and an
/// honest "needs Drive" when neither can do it.
/// </summary>
public sealed class BackgroundExecutor(ScreenSource screen, AppLauncher launcher, Func<bool>? privateApp = null) : ExecutorBase(screen, launcher)
{
    public override async Task<ExecResult> ExecuteAsync(Command command, ExecContext ctx, CancellationToken ct)
    {
        // A PowerShell command needs no app on screen and never touches the pointer: Background runs it like Drive.
        if (command is RunCommand run)
            return privateApp?.Invoke() == true
                ? ExecResult.Fail("Private mode limits Skyfall to one app, so it doesn't run commands")
                : await ShellRunner.RunAsync(run.Script, ct).ConfigureAwait(false);

        // Some apps (WPF among them) pull themselves to the front when UI Automation fills a field or
        // presses a button. Background mode promises to leave you where you are, so give focus back.
        var before = GetAncestor(GetForegroundWindow(), GA_ROOT);
        var result = await ExecuteInBackgroundAsync(command, ctx, ct).ConfigureAwait(false);
        RestoreFocus(before, ctx.Snapshot.App);
        return result;
    }

    private static void RestoreFocus(nint before, AppInfo? target)
    {
        if (before == 0 || !IsWindow(before)) return;
        var now = GetAncestor(GetForegroundWindow(), GA_ROOT);
        if (now == before) return;
        GetWindowThreadProcessId(now, out var nowPid);
        GetWindowThreadProcessId(before, out var beforePid);
        // Only undo a switch to the app Skyfall is working in (or one it just opened);
        // if you moved to some other window yourself, leave it.
        var tookFocus = target is not null && nowPid == target.ProcessId;
        if (!tookFocus || beforePid == nowPid) return;
        Win32Window.Activate(before);
    }

    private async Task<ExecResult> ExecuteInBackgroundAsync(Command command, ExecContext ctx, CancellationToken ct)
    {
        if (CheckTarget(ctx) is { } problem) return problem;
        var app = ctx.Snapshot.App;
        switch (command)
        {
            case ElementPressCommand ep:
            {
                var (live, err) = Resolve(ep.Element, ctx);
                if (err is not null) return err;
                return Activate(live!.Element) ?? NeedsDrive($"\"{live.Info.Name}\" can't be pressed without the mouse");
            }

            case TypeCommand { Element: { } n } type:
            {
                var (live, err) = Resolve(n, ctx);
                if (err is not null) return err;
                return Fill(live!.Element, type.Text, append: false) ?? NeedsDrive($"\"{live.Info.Name}\" can't be filled without the keyboard");
            }

            case TypeCommand type:
            {
                var focused = ctx.Snapshot.Elements.Focused;
                if (focused is not null && Screen.Live(focused.Number, ctx.Snapshot.Frame.Sequence) is { } live
                    && Fill(live.Element, type.Text, append: true) is { Ok: true } ok)
                    return ok;
                if (app is not null && PostText(app.Window, type.Text)) return ExecResult.Success("posted keys", "Sent the text to the app (not confirmed)");
                return NeedsDrive("There's no text field with focus that Skyfall can type into from the background");
            }

            case PressCommand press:
            {
                if (press.Chord.ModifierKeys.Any(m => m is "ctrl" or "alt" or "win"))
                    return NeedsDrive($"Shortcuts like {press.Chord.Display} need the real keyboard");
                // Enter on a focused button is a press.
                if (press.Chord.MainKey is "enter" or "space" && ctx.Snapshot.Elements.Focused is { Role: "button" or "link" or "checkbox" } fb
                    && Screen.Live(fb.Number, ctx.Snapshot.Frame.Sequence) is { } fl && Activate(fl.Element) is { Ok: true } pressed)
                    return pressed;
                if (app is not null && PostKey(app.Window, press.Chord)) return ExecResult.Success("posted key", "Sent the key to the app (not confirmed)");
                return NeedsDrive("The app didn't accept the key from the background");
            }

            case ClickCommand click when click.Button == MouseButton.Left && click.Count == 1:
            {
                if (ctx.Snapshot.Elements.HitTest(click.At) is { } hit && Screen.Live(hit.Number, ctx.Snapshot.Frame.Sequence) is { } live)
                {
                    if (!hit.Has(ElementFlags.TextInput) && Activate(live.Element) is { Ok: true } done)
                        return done with { Message = $"Pressed \"{hit.Name}\"" };
                }
                var point = ctx.Snapshot.Frame.ToScreen(click.At);
                if (app is not null && PostClick(app.Window, point)) return ExecResult.Success("posted click", "Sent a click to the window (not confirmed)");
                return NeedsDrive("Nothing there can be clicked without the mouse");
            }

            case ClickCommand:
                return NeedsDrive("Double and right clicks need the real mouse");

            case ScrollCommand scroll:
            {
                var doc = ctx.Snapshot.Elements.Elements
                    .Where(e => e.Role is "document" or "edit" && e.Bounds.Contains(scroll.At))
                    .OrderBy(e => e.Bounds.Area).FirstOrDefault();
                if (doc is not null && Screen.Live(doc.Number, ctx.Snapshot.Frame.Sequence) is { } live
                    && live.Element.Patterns.Scroll.TryGetPattern(out var sp))
                {
                    try
                    {
                        for (var i = 0; i < Math.Abs(scroll.Dy); i++)
                            sp.Scroll(ScrollAmount.NoAmount, scroll.Dy > 0 ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement);
                        for (var i = 0; i < Math.Abs(scroll.Dx); i++)
                            sp.Scroll(scroll.Dx > 0 ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement, ScrollAmount.NoAmount);
                        return ExecResult.Success("scroll pattern");
                    }
                    catch { /* fall through to a posted wheel */ }
                }
                var point = ctx.Snapshot.Frame.ToScreen(scroll.At);
                if (app is not null && PostWheel(app.Window, point, scroll.Dx, scroll.Dy)) return ExecResult.Success("posted wheel", "Sent a scroll to the window (not confirmed)");
                return NeedsDrive("This app can't be scrolled from the background");
            }

            case MoveCommand:
                return ExecResult.Success("none", "Background mode leaves your pointer where it is");

            case OpenCommand open:
                return await OpenAsync(open).ConfigureAwait(false);

            case CopyRegionCommand copy:
                return CopyRegion(copy, ctx);

            case FocusCommand:
                return NeedsDrive("Moving focus would pull the app in front of you");

            case DragCommand or HoldMouseCommand:
                return NeedsDrive("Dragging needs the real mouse");

            case HoldKeyCommand or ReleaseKeyCommand or ReleaseMouseCommand:
                return NeedsDrive("Holding keys needs the real keyboard");
        }
        return ExecResult.Fail($"Background mode can't run \"{command.Line}\"");
    }

    private static ExecResult NeedsDrive(string why) => ExecResult.Fail(why) with { NeedsDrive = true };

    public override void ReleaseAll() { }

    private static nint FocusWindowOf(nint root)
    {
        var thread = GetWindowThreadProcessId(root, out _);
        var info = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<GUITHREADINFO>() };
        if (GetGUIThreadInfo(thread, ref info) && info.hwndFocus != 0) return info.hwndFocus;
        return 0;
    }

    private static bool PostText(nint root, string text)
    {
        var target = FocusWindowOf(root);
        if (target == 0) return false;
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (!PostMessage(target, WM_CHAR, c == '\n' ? '\r' : c, 1)) return false;
        }
        return true;
    }

    private static bool PostKey(nint root, KeyChord chord)
    {
        var target = FocusWindowOf(root);
        if (target == 0 || chord.MainKey is null || !KeyMap.TryOf(chord.MainKey, out var vk)) return false;
        var scan = MapVirtualKey(vk, 0);
        nint down = (nint)(1 | (scan << 16));
        nint up = (nint)(1 | (scan << 16) | (1u << 30) | (1u << 31));
        return PostMessage(target, WM_KEYDOWN, vk, down) && PostMessage(target, WM_KEYUP, vk, up);
    }

    private static nint ChildAt(nint root, ScreenPoint p, out POINT client)
    {
        var hwnd = root;
        while (true)
        {
            var pt = new POINT { X = p.X, Y = p.Y };
            ScreenToClient(hwnd, ref pt);
            var child = ChildWindowFromPointEx(hwnd, pt, 0x0001 | 0x0004); // skip invisible and transparent
            if (child == 0 || child == hwnd)
            {
                client = pt;
                return hwnd;
            }
            hwnd = child;
        }
    }

    private static bool PostClick(nint root, ScreenPoint p)
    {
        var target = ChildAt(root, p, out var c);
        var lp = (nint)((c.Y << 16) | (c.X & 0xFFFF));
        return PostMessage(target, WM_MOUSEMOVE, 0, lp)
            && PostMessage(target, WM_LBUTTONDOWN, MK_LBUTTON, lp)
            && PostMessage(target, WM_LBUTTONUP, 0, lp);
    }

    private static bool PostWheel(nint root, ScreenPoint p, int dx, int dy)
    {
        var target = ChildAt(root, p, out _);
        var lp = (nint)((p.Y << 16) | (p.X & 0xFFFF)); // wheel messages use screen coordinates
        var ok = true;
        for (var i = 0; i < Math.Abs(dy); i++)
            ok &= PostMessage(target, WM_MOUSEWHEEL, (nint)((dy > 0 ? -WHEEL_DELTA : WHEEL_DELTA) << 16), lp);
        for (var i = 0; i < Math.Abs(dx); i++)
            ok &= PostMessage(target, WM_MOUSEHWHEEL, (nint)((dx > 0 ? WHEEL_DELTA : -WHEEL_DELTA) << 16), lp);
        return ok;
    }
}

/// <summary>Drive mode: the real mouse and keyboard, like a person. The input monitor stops it the moment the user moves.</summary>
public sealed class DriveExecutor(ScreenSource screen, AppLauncher launcher, InputDriver input, Func<bool> privateApp)
    : ExecutorBase(screen, launcher)
{
    public override async Task<ExecResult> ExecuteAsync(Command command, ExecContext ctx, CancellationToken ct)
    {
        // Commands need no app on screen (and so no target check). One shared private mode still applies: no commands.
        if (command is RunCommand run)
            return privateApp()
                ? ExecResult.Fail("Private mode limits Skyfall to one app, so it doesn't run commands")
                : await ShellRunner.RunAsync(run.Script, ct).ConfigureAwait(false);

        if (CheckTarget(ctx) is { } problem) return problem;
        var frame = ctx.Snapshot.Frame;

        // Commands that don't need the app in front.
        switch (command)
        {
            case OpenCommand open:
                return await OpenAsync(open).ConfigureAwait(false);
            case CopyRegionCommand copy:
                return CopyRegion(copy, ctx);
            case ReleaseKeyCommand rk:
                input.ReleaseKey(rk.Key);
                return ExecResult.Success("input");
            case ReleaseMouseCommand rm:
                input.ReleaseMouse(rm.Button);
                return ExecResult.Success("input");
        }

        if (ctx.Snapshot.App is { } app && !await BringForwardAsync(app.Window, ct).ConfigureAwait(false))
            return ExecResult.Fail($"Couldn't bring {app.DisplayName} to the front");

        // Keys go to whatever window is in front. If that isn't the app anymore (a pop-up, a chat window, a
        // notification took focus), typing would land there, and Enter could send it: don't.
        if (command is TypeCommand or PressCommand or HoldKeyCommand && ctx.Snapshot.App is { Window: not 0 } front
            && !InFront(front.Window))
            return ExecResult.Fail($"Another window came to the front, so I didn't type into it. {front.DisplayName} has to be in front first");

        switch (command)
        {
            case ClickCommand click:
            {
                var p = frame.ToScreen(click.At);
                if (CoveredByAnotherApp(ctx, p) is { } covered) return covered;
                await input.ClickAsync(p, click.Button, click.Count, ct).ConfigureAwait(false);
                return ExecResult.Success("mouse");
            }
            case MoveCommand move:
                input.MoveTo(frame.ToScreen(move.At));
                return ExecResult.Success("mouse");
            case DragCommand drag:
            {
                var from = frame.ToScreen(drag.From);
                if (CoveredByAnotherApp(ctx, from) is { } covered) return covered;
                await input.DragAsync(from, frame.ToScreen(drag.To), ct).ConfigureAwait(false);
                return ExecResult.Success("mouse");
            }
            case ScrollCommand scroll:
                await input.ScrollAsync(frame.ToScreen(scroll.At), scroll.Dx, scroll.Dy, ct).ConfigureAwait(false);
                return ExecResult.Success("mouse");
            case PressCommand press:
                input.Press(press.Chord);
                return ExecResult.Success("keyboard");
            case TypeCommand { Element: { } n } type:
            {
                var (live, err) = Resolve(n, ctx);
                if (err is not null) return err;
                if (Fill(live!.Element, type.Text, append: false) is { Ok: true } filled) return filled;
                try { live.Element.Focus(); } catch { /* click instead */ }
                var c = live.ScreenBounds;
                await input.ClickAsync(new ScreenPoint(c.X + c.Width / 2, c.Y + c.Height / 2), MouseButton.Left, 1, ct).ConfigureAwait(false);
                input.Press(KeyChord.Parse("ctrl+a"));
                await Task.Delay(40, ct).ConfigureAwait(false);
                await input.EnterTextAsync(type.Text, ct).ConfigureAwait(false);
                return ExecResult.Success("keyboard");
            }
            case TypeCommand type:
                await input.EnterTextAsync(type.Text, ct).ConfigureAwait(false);
                return ExecResult.Success("keyboard");
            case ElementPressCommand ep:
            {
                var (live, err) = Resolve(ep.Element, ctx);
                if (err is not null) return err;
                if (Activate(live!.Element) is { Ok: true } done) return done;
                var c = live.ScreenBounds;
                await input.ClickAsync(new ScreenPoint(c.X + c.Width / 2, c.Y + c.Height / 2), MouseButton.Left, 1, ct).ConfigureAwait(false);
                return ExecResult.Success("mouse");
            }
            case FocusCommand f:
            {
                var (live, err) = Resolve(f.Element, ctx);
                if (err is not null) return err;
                try
                {
                    live!.Element.Focus();
                    return ExecResult.Success("focus");
                }
                catch (Exception ex)
                {
                    return ExecResult.Fail("Couldn't focus it: " + ex.Message);
                }
            }
            case HoldKeyCommand hk:
                input.HoldKey(hk.Key);
                return ExecResult.Success("keyboard");
            case HoldMouseCommand hm:
                input.HoldMouse(hm.Button);
                return ExecResult.Success("mouse");
        }
        return ExecResult.Fail($"Drive mode can't run \"{command.Line}\"");
    }

    public override void ReleaseAll() => input.ReleaseAll();

    /// <summary>In one-app mode, refuse clicks that would land on some other app's window.</summary>
    private ExecResult? CoveredByAnotherApp(ExecContext ctx, ScreenPoint p)
    {
        if (!privateApp() || ctx.Snapshot.App is not { } app) return null;
        var hwnd = WindowFromPoint(new POINT { X = p.X, Y = p.Y });
        var root = GetAncestor(hwnd, GA_ROOT);
        GetWindowThreadProcessId(root, out var pid);
        if (pid == app.ProcessId || WindowFacts.IsOwn(root)) return null;
        return ExecResult.Fail("Another app's window covers that spot, and Private mode only acts in the app you picked");
    }

    /// <summary>True when <paramref name="hwnd"/> (or a dialog or pop-up it owns) has the keyboard.</summary>
    private static bool InFront(nint hwnd)
    {
        var fg = GetForegroundWindow();
        return fg == hwnd || GetAncestor(fg, GA_ROOT) == hwnd || Win32Window.ForegroundRoot() == hwnd
               || GetAncestor(hwnd, GA_ROOTOWNER) == Win32Window.ForegroundRoot();
    }

    private static async Task<bool> BringForwardAsync(nint hwnd, CancellationToken ct)
    {
        if (hwnd == 0) return true;
        if (GetAncestor(GetForegroundWindow(), GA_ROOT) == hwnd) return true;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        var fg = GetForegroundWindow();
        var ours = GetCurrentThreadId();
        var theirs = GetWindowThreadProcessId(fg, out _);
        // Windows only lets the foreground thread hand focus over; borrow its input state briefly.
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
        for (var i = 0; i < 10; i++)
        {
            if (GetAncestor(GetForegroundWindow(), GA_ROOT) == hwnd) return true;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return GetAncestor(GetForegroundWindow(), GA_ROOT) == hwnd;
    }
}
