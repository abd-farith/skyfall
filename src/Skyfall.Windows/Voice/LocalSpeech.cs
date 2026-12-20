using System.Security.Cryptography;
using Skyfall.Core.Data;
using Skyfall.Core.Voice;

namespace Skyfall.Windows.Voice;

/// <summary>An on-device speech model, loaded (or ready to load) on this PC. The voice never leaves it.</summary>
public interface ILocalSpeech : ISpeechToText, IDisposable
{
    SpeechModel Current { get; }

    /// <summary>What it runs on ("NVIDIA GPU (CUDA)", "CPU"…) once loaded; null before.</summary>
    string? Accelerator { get; }

    /// <summary>Loads the model ahead of the first request. Best effort; safe to call repeatedly.</summary>
    Task WarmUpAsync();
}

/// <summary>Downloading, finding and loading on-device speech models, whatever runs them.</summary>
public static class LocalSpeech
{
    public static string PathFor(SpeechModel m, SpeechModelFile f) => Path.Combine(SkyfallPaths.Models, m.RelativePath(f));

    public static bool IsInstalled(SpeechModel m) => m.Files.All(f => File.Exists(PathFor(m, f)));

    /// <summary>The chosen model if it is downloaded, otherwise the best one that is.</summary>
    public static ILocalSpeech? TryLoad(string id)
    {
        var chosen = SpeechModels.Find(id);
        var pick = chosen is not null && IsInstalled(chosen) ? chosen : SpeechModels.All.FirstOrDefault(IsInstalled);
        return pick is null ? null : Create(pick);
    }

    private static ILocalSpeech Create(SpeechModel m) => m.Kind switch
    {
        SpeechModelKind.Whisper => new LocalWhisper(m),
        _ => new LocalSherpa(m),
    };

    /// <summary>
    /// Downloads a model file by file, resuming a partial download, and checks each file's SHA-256 before it
    /// is used. Progress is 0–1 over the whole model.
    /// </summary>
    public static async Task DownloadAsync(SpeechModel m, IProgress<double> progress, CancellationToken ct)
    {
        long before = 0;
        foreach (var file in m.Files)
        {
            var final = PathFor(m, file);
            if (!File.Exists(final))
            {
                var offset = before;
                await DownloadFileAsync(file, final, new Relay(done => progress.Report(Math.Min(1, (double)(offset + done) / m.Bytes))), ct).ConfigureAwait(false);
            }
            before += file.Bytes;
        }
        progress.Report(1);
    }

    private static async Task DownloadFileAsync(SpeechModelFile f, string final, IProgress<long> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        var partial = final + ".part";
        var have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (have > f.Bytes) { File.Delete(partial); have = 0; }

        if (have < f.Bytes)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, f.Url);
            if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            using var response = await Skyfall.Core.Providers.Http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var resumed = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
            if (!resumed) have = 0; // the server sent the whole file again
            await using var src = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            var buffer = new byte[1 << 20];
            long done = have;
            int read;
            var lastReport = 0L;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (done - lastReport > 4 << 20 || done == f.Bytes)
                {
                    progress.Report(done);
                    lastReport = done;
                }
            }
        }

        await using (var check = File.OpenRead(partial))
        {
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct).ConfigureAwait(false));
            if (hash != f.Sha256)
            {
                check.Close();
                File.Delete(partial);
                throw new InvalidOperationException("The downloaded model didn't match its checksum, so it was deleted. Try again.");
            }
        }
        File.Move(partial, final, overwrite: true);
    }

    /// <summary>Bytes already on disk of a model that isn't fully downloaded, so the UI can offer "Resume".</summary>
    public static long PartialBytes(SpeechModel m)
    {
        if (IsInstalled(m)) return 0;
        long sum = 0;
        foreach (var f in m.Files)
        {
            var path = PathFor(m, f);
            if (File.Exists(path)) sum += f.Bytes;
            else if (File.Exists(path + ".part")) sum += new FileInfo(path + ".part").Length;
        }
        return sum;
    }

    private sealed class Relay(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    public static void Remove(SpeechModel m)
    {
        foreach (var f in m.Files)
        {
            var path = PathFor(m, f);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".part")) File.Delete(path + ".part");
        }
        // Models with a folder of their own: remove it once it's empty.
        var folder = Path.GetDirectoryName(PathFor(m, m.Files[0]))!;
        if (!string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(SkyfallPaths.Models).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }
}
