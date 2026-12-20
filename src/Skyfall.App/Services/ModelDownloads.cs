using System.Windows;
using Skyfall.Windows.Voice;

namespace Skyfall.App.Services;

/// <summary>
/// Speech-model downloads that outlive the window that started them: progress survives page
/// changes, a download can be cancelled and later resumed, and a finished model becomes the one
/// voice uses.
/// </summary>
public sealed class ModelDownloads(Engine engine)
{
    public sealed class Job
    {
        public required LocalWhisper.Model Model { get; init; }
        public required CancellationTokenSource Cancel { get; init; }
        public double Progress { get; set; }
        public string? Error { get; set; }
    }

    private readonly Dictionary<string, Job> _jobs = [];

    /// <summary>Raised on the UI thread whenever a download moves, finishes or fails.</summary>
    public event Action<LocalWhisper.Model>? Changed;

    public Job? Running(LocalWhisper.Model m) => _jobs.GetValueOrDefault(m.Id);

    public string? LastError(LocalWhisper.Model m) => _errors.GetValueOrDefault(m.Id);

    private readonly Dictionary<string, string> _errors = [];

    public void Start(LocalWhisper.Model m)
    {
        if (_jobs.ContainsKey(m.Id) || LocalWhisper.IsInstalled(m)) return;
        _errors.Remove(m.Id);
        var job = new Job { Model = m, Cancel = new CancellationTokenSource(), Progress = (double)LocalWhisper.PartialBytes(m) / m.Bytes };
        _jobs[m.Id] = job;
        Changed?.Invoke(m);
        var ui = Application.Current.Dispatcher;
        var progress = new Progress<double>(p =>
        {
            job.Progress = p;
            Changed?.Invoke(m);
        });
        _ = Task.Run(async () =>
        {
            try
            {
                await LocalWhisper.DownloadAsync(m, progress, job.Cancel.Token);
                await ui.InvokeAsync(() => engine.UseLocalModel(m.Id));
            }
            catch (OperationCanceledException)
            {
                // Paused: the partial file stays so the next start resumes.
            }
            catch (Exception ex)
            {
                await ui.InvokeAsync(() => _errors[m.Id] = $"Download failed: {ex.Message}");
            }
            finally
            {
                await ui.InvokeAsync(() =>
                {
                    _jobs.Remove(m.Id);
                    Changed?.Invoke(m);
                });
            }
        });
    }

    public void Pause(LocalWhisper.Model m)
    {
        if (_jobs.TryGetValue(m.Id, out var job)) job.Cancel.Cancel();
    }

    public void CancelAll()
    {
        foreach (var job in _jobs.Values) job.Cancel.Cancel();
    }
}
