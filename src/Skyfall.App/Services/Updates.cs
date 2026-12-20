using System.Threading;
using Velopack;
using Velopack.Sources;

namespace Skyfall.App.Services;

/// <summary>
/// Quiet self-updates for an installed copy (Velopack, from the GitHub Releases feed). Checks a minute after start and
/// every 12 hours, downloads in the background, and says so with one tray line. A downloaded update installs on the
/// next start, or now from the tray line. Builds from source never check. Failures only go to the log.
/// SKYFALL_UPDATE_FEED=&lt;folder or URL&gt; points it at another feed, for testing an update without publishing one.
/// </summary>
public sealed class Updates : IDisposable
{
    public const string RepoUrl = "https://github.com/abd-farith/skyfall";
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Every = TimeSpan.FromHours(12);

    private readonly UpdateManager? _manager;
    private Timer? _timer;
    private int _checking;

    /// <summary>An update was downloaded and is ready to install (its version).</summary>
    public event Action<string>? Ready;

    public string? ReadyVersion { get; private set; }

    public Updates()
    {
        try
        {
            var feed = Environment.GetEnvironmentVariable("SKYFALL_UPDATE_FEED");
            var manager = string.IsNullOrWhiteSpace(feed)
                ? new UpdateManager(new GithubSource(RepoUrl, null, false))
                : new UpdateManager(feed.Trim());
            if (manager.IsInstalled) _manager = manager;
        }
        catch (Exception ex) { App.Log("Updates are off: " + ex.Message); }
    }

    /// <summary>Starts checking. Call after subscribing to <see cref="Ready"/>.</summary>
    public void Start()
    {
        if (_manager is null) return;
        if (_manager.UpdatePendingRestart is { } pending) Announce(pending.Version.ToString());
        _timer = new Timer(_ => _ = CheckAsync(), null, FirstCheck, Every);
    }

    private async Task CheckAsync()
    {
        if (_manager is null || Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null) return;
            var version = info.TargetFullRelease.Version.ToString();
            if (version == ReadyVersion) return;
            await _manager.DownloadUpdatesAsync(info).ConfigureAwait(false);
            App.Log($"Update {version} downloaded; it installs on the next start.");
            Announce(version);
        }
        catch (Exception ex) { App.Log("Update check failed: " + ex.Message); }
        finally { Volatile.Write(ref _checking, 0); }
    }

    private void Announce(string version)
    {
        ReadyVersion = version;
        Ready?.Invoke(version);
    }

    /// <summary>Hands the downloaded update to Velopack, which installs it once Skyfall exits and starts it again in
    /// the tray. Returns false when there's nothing to install; on true the caller shuts Skyfall down.</summary>
    public bool ApplyAndRestart()
    {
        try
        {
            if (_manager?.UpdatePendingRestart is not { } pending) return false;
            _manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true, restartArgs: ["--background"]);
            return true;
        }
        catch (Exception ex)
        {
            App.Log("Couldn't start the update: " + ex.Message);
            return false;
        }
    }

    public void Dispose() => _timer?.Dispose();
}
