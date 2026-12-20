using System.Runtime.InteropServices;

namespace Skyfall.Windows.Input;

/// <summary>
/// Lends the clipboard for one paste: saves what's on it, puts Skyfall's text there, and a moment later puts the
/// user's clipboard back exactly (every format: text, pictures, files), unless something else used the clipboard
/// meanwhile. Drive enters text this way because letters sent fast one by one get dropped or repeated by some
/// apps (Windows 11 Notepad). Skyfall's text and the restore are both kept out of clipboard history.
/// </summary>
internal static partial class ClipboardText
{
    /// <summary>How long the text stays on the clipboard: some apps read it a moment after Ctrl+V.</summary>
    public static readonly TimeSpan RestoreAfter = TimeSpan.FromSeconds(1.5);

    /// <summary>Clipboards bigger than this aren't saved (a huge picture): the caller types instead.</summary>
    private const long MaxSavedBytes = 64L * 1024 * 1024;

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    // Formats whose data is a GDI handle, not memory; Windows makes them again from the memory formats.
    private static readonly HashSet<uint> HandleFormats = [2 /*BITMAP*/, 3 /*METAFILEPICT*/, 9 /*PALETTE*/, 14 /*ENHMETAFILE*/,
        0x0082 /*DSPBITMAP*/, 0x0083 /*DSPMETAFILEPICT*/, 0x008E /*DSPENHMETAFILE*/];

    private static readonly object Gate = new();
    private static List<(uint Format, byte[] Data)>? _original; // the user's clipboard while Skyfall's text is on it
    private static uint _ours;                                    // the sequence number right after Skyfall put its text there
    private static CancellationTokenSource? _restore;

    /// <summary>
    /// Puts <paramref name="text"/> on the clipboard for a paste and schedules putting the user's clipboard back.
    /// False when the clipboard is busy or too big to save: the caller types instead.
    /// </summary>
    public static bool Lend(string text)
    {
        lock (Gate)
        {
            _restore?.Cancel();
            // Still holding the user's clipboard from the last paste: that's what goes back, not Skyfall's text.
            var original = _original is not null && GetClipboardSequenceNumber() == _ours ? _original : Save();
            if (original is null || !Put([(CF_UNICODETEXT, Unicode(text))])) return false;
            _original = original;
            _ours = GetClipboardSequenceNumber();
            var cts = _restore = new CancellationTokenSource();
            _ = Task.Delay(RestoreAfter, cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                lock (Gate)
                {
                    if (cts.IsCancellationRequested || _original is null) return;
                    // You copied something since: leave your clipboard alone.
                    if (GetClipboardSequenceNumber() == _ours) Put(_original);
                    _original = null;
                }
            }, TaskScheduler.Default);
            return true;
        }
    }

    private static byte[] Unicode(string text) => System.Text.Encoding.Unicode.GetBytes(text + "\0");

    /// <summary>Every memory format on the clipboard now, or null when it can't be read or is too big.</summary>
    private static List<(uint, byte[])>? Save()
    {
        if (!Open()) return null;
        try
        {
            var saved = new List<(uint, byte[])>();
            long total = 0;
            for (var f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            {
                if (HandleFormats.Contains(f)) continue;
                var h = GetClipboardData(f);
                if (h == 0) continue;
                var size = (long)GlobalSize(h);
                if (size <= 0) continue;
                total += size;
                if (total > MaxSavedBytes) return null;
                var p = GlobalLock(h);
                if (p == 0) continue;
                try
                {
                    var bytes = new byte[size];
                    Marshal.Copy(p, bytes, 0, (int)size);
                    saved.Add((f, bytes));
                }
                finally { GlobalUnlock(h); }
            }
            return saved;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>Replaces the clipboard with these formats, kept out of clipboard history and cloud clipboard.</summary>
    private static bool Put(List<(uint Format, byte[] Data)> formats)
    {
        if (!Open()) return false;
        try
        {
            if (!EmptyClipboard()) return false;
            foreach (var (format, data) in formats) SetData(format, data);
            var zero = new byte[4];
            SetData(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"), zero);
            SetData(RegisterClipboardFormat("CanIncludeInClipboardHistory"), zero);
            SetData(RegisterClipboardFormat("CanUploadToCloudClipboard"), zero);
            return true;
        }
        finally { CloseClipboard(); }
    }

    private static void SetData(uint format, byte[] data)
    {
        if (format == 0) return;
        var h = GlobalAlloc(GMEM_MOVEABLE, (nuint)Math.Max(1, data.Length));
        if (h == 0) return;
        var p = GlobalLock(h);
        if (p == 0) { GlobalFree(h); return; }
        Marshal.Copy(data, 0, p, data.Length);
        GlobalUnlock(h);
        if (SetClipboardData(format, h) == 0) GlobalFree(h); // on success the clipboard owns it
    }

    // Another app may hold the clipboard for a moment.
    private static bool Open()
    {
        for (var i = 0; i < 10; i++)
        {
            if (OpenClipboard(0)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    [LibraryImport("user32.dll")] private static partial uint GetClipboardSequenceNumber();
    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint owner);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] private static partial uint EnumClipboardFormats(uint format);
    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint format);
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint format, nint mem);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterClipboardFormat(string name);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint mem);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint mem);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint mem);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint mem);
}
