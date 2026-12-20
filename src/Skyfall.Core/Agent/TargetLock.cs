namespace Skyfall.Core.Agent;

/// <summary>
/// Pins a request to the app it started in, for the whole request. Switching between other apps while
/// Skyfall works never moves it, and neither does an app Skyfall opens: the request keeps working in, and
/// looking at, the app it started in. Drive mode isn't pinned: it switches apps on purpose.
/// </summary>
public sealed class TargetLock
{
    private readonly object _gate = new();
    private nint _window;
    private bool _active;

    /// <summary>Starts a request in <paramref name="window"/>. With <paramref name="locked"/> false (Drive), the target follows the foreground.</summary>
    public void Begin(nint window, bool locked)
    {
        lock (_gate)
        {
            _window = window;
            _active = locked && window != 0;
        }
    }

    /// <summary>The request is over. <see cref="Last"/> keeps the app it ran in.</summary>
    public void End()
    {
        lock (_gate) _active = false;
    }

    /// <summary>The window the running request is pinned to, or null when the target should follow the foreground.</summary>
    public nint? Locked
    {
        get { lock (_gate) return _active ? _window : null; }
    }

    /// <summary>The app the latest request worked in (also after it ended); 0 if none.</summary>
    public nint Last
    {
        get { lock (_gate) return _window; }
    }
}
