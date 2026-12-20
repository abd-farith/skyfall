using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Data;
using Skyfall.Core.Screen;
using Skyfall.Windows.Platform;
using static Skyfall.Windows.Interop.Native;

namespace Skyfall.Windows.Screen;

public sealed record CaptureSettings(int MaxEdge = 1280, long JpegQuality = 70);

/// <summary>
/// What the agent sees. Captures the monitor the target app is on (or only the target app's
/// windows in "one app" mode), reads its accessibility elements, blacks out password fields,
/// and encodes a JPEG. Skyfall's own windows are excluded from capture by Windows itself.
/// </summary>
public sealed class ScreenSource : IScreenSource, IDisposable
{
    private readonly UiaReader _uia;
    private readonly Func<AppInfo?> _target;
    private readonly Func<SkyfallSettings> _settings;

    /// <summary>
    /// True while the running request is locked to its app. If you've brought another app to the front
    /// meanwhile, the screenshot then shows only the locked app (drawn even where it's covered), so the
    /// model sees what it's working in rather than what you're doing.
    /// </summary>
    public Func<bool> TargetLocked { get; set; } = () => false;
    private readonly CaptureSettings _capture;
    private readonly object _lock = new();
    private long _sequence;
    private byte[]? _lastGrid;
    private ScreenRect _lastRegion;
    private Dictionary<int, LiveElement> _live = [];
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public ScreenSource(UiaReader uia, Func<AppInfo?> target, Func<SkyfallSettings> settings, CaptureSettings? capture = null)
    {
        _uia = uia;
        _target = target;
        _settings = settings;
        _capture = capture ?? new CaptureSettings();
    }

    private long _liveSequence;
    // The last full element read, for reuse when nothing acted and the screen is unchanged.
    private (nint Window, ScreenRect Region, byte[] Grid, UiaResult Result)? _lastRead;

    /// <summary>The live UIA element behind #N, if the snapshot it was listed in is still the latest one.</summary>
    public LiveElement? Live(int number, long sequence)
    {
        lock (_lock) return _liveSequence == sequence ? _live.GetValueOrDefault(number) : null;
    }

    public ScreenSnapshot? Latest { get; private set; }

    /// <summary>The app requests are aimed at right now.</summary>
    public AppInfo? TargetApp()
    {
        var s = _settings();
        if (s.Share == ShareScope.OneApp)
        {
            if (string.IsNullOrWhiteSpace(s.SharedApp)) return null;
            var t = _target();
            if (t is not null && t.ProcessName.Equals(s.SharedApp, StringComparison.OrdinalIgnoreCase)) return t;
            return WindowFacts.RunningApps().FirstOrDefault(a => a.ProcessName.Equals(s.SharedApp, StringComparison.OrdinalIgnoreCase));
        }
        return _target();
    }

    public async Task<ScreenSnapshot> SnapshotAsync(SnapshotOptions options, CancellationToken ct)
    {
        var settings = _settings();
        var app = TargetApp();
        var oneApp = settings.Share == ShareScope.OneApp;
        if (oneApp && app is null)
            return Held("Private mode is on, but the app you picked isn't open. Open it, or share the whole screen in Settings.");

        // Which part of the desktop to capture.
        ScreenRect region;
        if (options.Region is { } user) region = user;
        else if (oneApp || InBackground(app)) region = AppBounds(app!);
        else if (settings.MonitorIndex >= 0 && Displays.All() is { } ds && settings.MonitorIndex < ds.Count) region = ds[settings.MonitorIndex].Bounds;
        else region = Displays.ForWindow(app?.Window ?? 0).Bounds;
        if (region.IsEmpty) return Held("The app's window is not visible. Restore it and try again.");

        var scale = Math.Min(1.0, (double)_capture.MaxEdge / Math.Max(region.Width, region.Height));
        var fw = Math.Max(1, (int)Math.Round(region.Width * scale));
        var fh = Math.Max(1, (int)Math.Round(region.Height * scale));
        PixelRect? ToFrame(ScreenRect r)
        {
            var x = (int)Math.Floor((r.X - region.X) * scale);
            var y = (int)Math.Floor((r.Y - region.Y) * scale);
            var w = (int)Math.Ceiling(r.Width * scale);
            var h = (int)Math.Ceiling(r.Height * scale);
            if (x + w <= 0 || y + h <= 0 || x >= fw || y >= fh) return null;
            var cx = Math.Max(0, x);
            var cy = Math.Max(0, y);
            return new PixelRect(cx, cy, Math.Max(1, Math.Min(fw, x + w) - cx), Math.Max(1, Math.Min(fh, y + h) - cy));
        }

        // Nothing acted since the last look and the screen is the same: reuse that element list (saves the slowest step).
        if (options.MayReuseElements && options.WithElements && app is not null && options.Zoom is null && options.Region is null
            && TryReuse(app.Window, region, oneApp) is { } reused)
            return reused;

        // Read the accessibility tree while the pixels are captured.
        var uiaTask = options.WithElements && app is not null
            // Web pages have far bigger trees, and browsers build them only when first asked: give them longer.
            ? _uia.ReadAsync(app.Window, ToFrame, TimeSpan.FromMilliseconds(app.IsBrowser ? 3000 : 1500), ct)
            : Task.FromResult(new UiaResult([], [], true));

        using var full = oneApp || (options.Region is null && InBackground(app)) ? CaptureApp(app!, region) : CaptureRegion(region);
        var uia = await uiaTask.ConfigureAwait(false);

        // Password fields are blacked out by their bounds; their values are never read.
        var masks = uia.PasswordFields.ToList();
        var passwordsChecked = uia.Complete;
        if (!uia.Complete && app?.IsBrowser == true && await _uia.PasswordFieldsAsync(app.Window, TimeSpan.FromMilliseconds(3000), ct).ConfigureAwait(false) is { } found)
        {
            masks.AddRange(found);
            passwordsChecked = true;
        }
        if (_uia.FocusedPassword() is { } focusedPassword) masks.Add(focusedPassword);
        using (var g = Graphics.FromImage(full))
        {
            foreach (var m in masks)
                g.FillRectangle(Brushes.Black, m.X - region.X - 2, m.Y - region.Y - 2, m.Width + 4, m.Height + 4);
        }

        string? held = null;
        if (!passwordsChecked && app?.IsBrowser == true)
            held = "Skyfall can't check this page for password fields yet, so it isn't sending the screen. It will retry in a moment.";

        var jpeg = Encode(full, fw, fh);
        byte[]? zoom = null;
        if (options.Zoom is { } z)
        {
            var src = new Rectangle((int)(z.X / scale), (int)(z.Y / scale), (int)Math.Max(8, z.Width / scale), (int)Math.Max(8, z.Height / scale));
            src.Intersect(new Rectangle(0, 0, full.Width, full.Height));
            if (src.Width > 4 && src.Height > 4)
            {
                using var crop = full.Clone(src, PixelFormat.Format24bppRgb);
                var zs = Math.Min(2.0, (double)_capture.MaxEdge / Math.Max(src.Width, src.Height));
                zoom = Encode(crop, (int)(src.Width * zs), (int)(src.Height * zs));
            }
        }

        var frame = new Frame(jpeg, fw, fh, region, Interlocked.Increment(ref _sequence), DateTimeOffset.Now);
        var cursor = Displays.Cursor();
        var pointer = frame.ToFrame(cursor);
        var table = new ElementTable(uia.Elements.Select(e => e.Info).ToList(), app?.DisplayName);
        lock (_lock)
        {
            _live = uia.Elements.ToDictionary(e => e.Info.Number);
            _liveSequence = frame.Sequence;
            _lastGrid = Grid(full);
            _lastRegion = region;
            _lastRead = app is not null && uia.Complete && held is null ? (app.Window, region, _lastGrid, uia) : null;
        }
        var snap = new ScreenSnapshot(frame, table, app, pointer, held, zoom);
        Latest = snap;
        return snap;

        ScreenSnapshot Held(string reason)
        {
            using var black = new Bitmap(640, 360);
            var f = new Frame(Encode(black, 640, 360), 640, 360, new ScreenRect(0, 0, 640, 360), Interlocked.Increment(ref _sequence), DateTimeOffset.Now);
            return new ScreenSnapshot(f, ElementTable.Empty, app, null, reason);
        }
    }

    /// <summary>
    /// A new frame with the previous element list, when the same window looks exactly as it did at the
    /// last full read. Password fields are blacked out from that read, as positions haven't changed.
    /// </summary>
    private ScreenSnapshot? TryReuse(nint window, ScreenRect region, bool oneApp)
    {
        (nint Window, ScreenRect Region, byte[] Grid, UiaResult Result) last;
        lock (_lock)
        {
            if (_lastRead is not { } r) return null;
            last = r;
        }
        if (last.Window != window || !last.Region.Equals(region)) return null;
        var app = TargetApp();
        if (app is null || app.Window != window) return null;
        using var full = oneApp || InBackground(app) ? CaptureApp(app, region) : CaptureRegion(region);
        var grid = Grid(full);
        if (ChangedCells(last.Grid, grid) != 0) return null;

        var scale = Math.Min(1.0, (double)_capture.MaxEdge / Math.Max(region.Width, region.Height));
        var fw = Math.Max(1, (int)Math.Round(region.Width * scale));
        var fh = Math.Max(1, (int)Math.Round(region.Height * scale));
        var masks = last.Result.PasswordFields.ToList();
        if (_uia.FocusedPassword() is { } focusedPassword) masks.Add(focusedPassword);
        using (var g = Graphics.FromImage(full))
            foreach (var m in masks)
                g.FillRectangle(Brushes.Black, m.X - region.X - 2, m.Y - region.Y - 2, m.Width + 4, m.Height + 4);

        var frame = new Frame(Encode(full, fw, fh), fw, fh, region, Interlocked.Increment(ref _sequence), DateTimeOffset.Now);
        var table = new ElementTable(last.Result.Elements.Select(e => e.Info).ToList(), app.DisplayName);
        lock (_lock)
        {
            _liveSequence = frame.Sequence; // the same live elements stay valid for this frame
            _lastGrid = grid;
        }
        var snap = new ScreenSnapshot(frame, table, app, frame.ToFrame(Displays.Cursor()), null, null);
        Latest = snap;
        return snap;
    }

    public async Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken ct)
    {
        byte[]? baseline;
        ScreenRect region;
        lock (_lock)
        {
            baseline = _lastGrid;
            region = _lastRegion;
        }
        if (baseline is null || region.IsEmpty)
        {
            await Task.Delay(timeout, ct).ConfigureAwait(false);
            return true;
        }
        // Return as soon as the app has reacted and stopped drawing, instead of a fixed pause.
        var deadline = DateTime.UtcNow + timeout;
        byte[]? previous = null;
        var changed = false;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(changed ? 70 : 100, ct).ConfigureAwait(false);
            using var now = CaptureRegion(region);
            var grid = Grid(now);
            if (!changed && ChangedCells(baseline, grid) >= 2) changed = true;
            else if (changed && previous is not null && ChangedCells(previous, grid) == 0) return true; // changed, then still
            previous = grid;
        }
        return changed;
    }

    // ---- capture ---------------------------------------------------------------------

    /// <summary>The request is locked to <paramref name="app"/> and some other app is in front of it.</summary>
    private bool InBackground(AppInfo? app)
    {
        if (app is null || !TargetLocked()) return false;
        var fg = GetForegroundWindow();
        if (fg == 0 || WindowFacts.IsOwn(fg)) return false;
        var root = GetAncestor(fg, GA_ROOT);
        return (root != 0 ? root : fg) != app.Window;
    }

    private static Bitmap CaptureRegion(ScreenRect r)
    {
        var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);
        var dst = g.GetHdc();
        var src = GetDC(0);
        try
        {
            BitBlt(dst, 0, 0, r.Width, r.Height, src, r.X, r.Y, SRCCOPY | CAPTUREBLT);
        }
        finally
        {
            ReleaseDC(0, src);
            g.ReleaseHdc(dst);
        }
        return bmp;
    }

    private static ScreenRect AppBounds(AppInfo app)
    {
        var windows = WindowFacts.WindowsOf(app.ProcessId);
        if (windows.Count == 0) return default;
        var display = Displays.ForWindow(windows[0]).Bounds;
        int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
        foreach (var w in windows)
        {
            var rc = WindowBounds(w);
            // Keep to the monitor the main window is on.
            l = Math.Min(l, Math.Max(rc.Left, display.X));
            t = Math.Min(t, Math.Max(rc.Top, display.Y));
            r = Math.Max(r, Math.Min(rc.Right, display.Right));
            b = Math.Max(b, Math.Min(rc.Bottom, display.Bottom));
        }
        return r > l && b > t ? new ScreenRect(l, t, r - l, b - t) : default;
    }

    /// <summary>Only the app's own windows, drawn even when covered by others; everything else stays black.</summary>
    private static Bitmap CaptureApp(AppInfo app, ScreenRect region)
    {
        var canvas = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(canvas);
        g.Clear(Color.Black);
        var windows = WindowFacts.WindowsOf(app.ProcessId);
        windows.Reverse(); // back to front
        foreach (var w in windows)
        {
            GetWindowRect(w, out var wr);
            if (wr.Width <= 0 || wr.Height <= 0) continue;
            using var one = new Bitmap(wr.Width, wr.Height, PixelFormat.Format32bppRgb);
            using (var wg = Graphics.FromImage(one))
            {
                var hdc = wg.GetHdc();
                try { PrintWindow(w, hdc, PW_RENDERFULLCONTENT); }
                finally { wg.ReleaseHdc(hdc); }
            }
            var visible = WindowBounds(w);
            var src = new Rectangle(visible.Left - wr.Left, visible.Top - wr.Top, visible.Width, visible.Height);
            g.DrawImage(one, new Rectangle(visible.Left - region.X, visible.Top - region.Y, visible.Width, visible.Height), src, GraphicsUnit.Pixel);
        }
        return canvas;
    }

    private byte[] Encode(Bitmap source, int width, int height)
    {
        using var scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, 0, 0, width, height);
        }
        using var ms = new MemoryStream();
        using var p = new EncoderParameters(1);
        p.Param[0] = new EncoderParameter(Encoder.Quality, _capture.JpegQuality);
        scaled.Save(ms, Jpeg, p);
        return ms.ToArray();
    }

    // ---- change detection ------------------------------------------------------------

    private const int GridW = 64, GridH = 40;

    private static byte[] Grid(Bitmap bmp)
    {
        using var small = new Bitmap(GridW, GridH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(bmp, 0, 0, GridW, GridH);
        }
        var data = small.LockBits(new Rectangle(0, 0, GridW, GridH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var grid = new byte[GridW * GridH];
            unsafe
            {
                for (var y = 0; y < GridH; y++)
                {
                    var row = (byte*)data.Scan0 + y * data.Stride;
                    for (var x = 0; x < GridW; x++)
                    {
                        var px = row + x * 3;
                        grid[y * GridW + x] = (byte)((px[0] * 29 + px[1] * 150 + px[2] * 77) >> 8);
                    }
                }
            }
            return grid;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    /// <summary>How many grid cells changed brightness noticeably (ignores video noise and cursor blink).</summary>
    private static int ChangedCells(byte[] a, byte[] b)
    {
        var n = 0;
        for (var i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > 10) n++;
        return n;
    }

    public void Dispose() { }
}
