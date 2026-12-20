using System.Security.Cryptography;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Skyfall.Core.Data;
using Skyfall.Core.Voice;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;

namespace Skyfall.Windows.Voice;

public sealed record MicrophoneInfo(string Id, string Name, bool IsDefault);

/// <summary>
/// The microphone, open only while the talk shortcut is held. Converts whatever the device
/// gives into 16 kHz mono PCM and reports the level for the listening animation.
/// </summary>
public sealed class Microphone : IDisposable
{
    public static readonly TimeSpan MaxClip = TimeSpan.FromSeconds(120);
    private WasapiCapture? _capture;
    private MemoryStream? _buffer;
    private WaveFormat? _format;
    private readonly object _lock = new();

    public event Action<double>? Level;

    public bool IsRecording { get; private set; }

    public static List<MicrophoneInfo> List()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            var def = e.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                ? e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID : null;
            return e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                .Select(d => new MicrophoneInfo(d.ID, d.FriendlyName, d.ID == def)).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Starts recording. Throws with a plain message when Windows blocks the microphone.</summary>
    public void Start(string? deviceId)
    {
        lock (_lock)
        {
            if (IsRecording) return;
            using var e = new MMDeviceEnumerator();
            MMDevice? device = null;
            if (deviceId is not null)
            {
                try { device = e.GetDevice(deviceId); } catch { device = null; }
            }
            if (device is null || device.State != DeviceState.Active)
            {
                if (!e.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
                    throw new InvalidOperationException("No microphone is connected.");
                device = e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            try
            {
                _capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 40);
                _format = _capture.WaveFormat;
                _buffer = new MemoryStream();
                _capture.DataAvailable += OnData;
                _capture.StartRecording();
                IsRecording = true;
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Windows is blocking the microphone. Turn on Settings › Privacy & security › Microphone › Let desktop apps access your microphone.");
            }
            catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x80070005)
            {
                throw new InvalidOperationException("Windows is blocking the microphone. Turn on Settings › Privacy & security › Microphone › Let desktop apps access your microphone.");
            }
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (_buffer is null || _format is null) return;
            var maxBytes = (long)(_format.AverageBytesPerSecond * MaxClip.TotalSeconds);
            if (_buffer.Length < maxBytes) _buffer.Write(e.Buffer, 0, e.BytesRecorded);
        }
        Level?.Invoke(Rms(e.Buffer, e.BytesRecorded, _format!));
    }

    /// <summary>The audio recorded so far, without stopping (for showing words while you speak).</summary>
    public AudioClip? Peek()
    {
        byte[] raw;
        WaveFormat format;
        lock (_lock)
        {
            if (!IsRecording || _buffer is null || _format is null) return null;
            raw = _buffer.ToArray();
            format = _format;
        }
        return raw.Length == 0 ? null : new AudioClip(ToPcm16Mono16k(raw, format));
    }

    /// <summary>Stops and returns the clip, or null if nothing was recorded.</summary>
    public AudioClip? Stop()
    {
        byte[] raw;
        WaveFormat format;
        lock (_lock)
        {
            if (!IsRecording) return null;
            IsRecording = false;
            try { _capture?.StopRecording(); } catch { /* already stopped */ }
            _capture?.Dispose();
            _capture = null;
            raw = _buffer?.ToArray() ?? [];
            format = _format!;
            _buffer = null;
        }
        if (raw.Length == 0) return null;
        return new AudioClip(ToPcm16Mono16k(raw, format));
    }

    private static double Rms(byte[] buffer, int count, WaveFormat f)
    {
        var samples = ToMonoFloats(buffer, count, f);
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Min(1, Math.Sqrt(sum / samples.Length) * 4);
    }

    // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT: shared-mode WASAPI capture usually reports 32-bit float this way.
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private static float[] ToMonoFloats(byte[] data, int count, WaveFormat f)
    {
        var channels = Math.Max(1, f.Channels);
        int bytesPerSample = f.BitsPerSample / 8;
        var frames = count / (bytesPerSample * channels);
        var mono = new float[frames];
        var isFloat = f.Encoding == WaveFormatEncoding.IeeeFloat
                      || (f is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubFormat);
        for (var i = 0; i < frames; i++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var o = (i * channels + c) * bytesPerSample;
                sum += isFloat && bytesPerSample == 4 ? BitConverter.ToSingle(data, o)
                    : bytesPerSample == 2 ? BitConverter.ToInt16(data, o) / 32768f
                    : bytesPerSample == 4 ? BitConverter.ToInt32(data, o) / 2147483648f
                    : bytesPerSample == 3 ? ((data[o] << 8 | data[o + 1] << 16 | data[o + 2] << 24) >> 8) / 8388608f
                    : 0;
            }
            mono[i] = sum / channels;
        }
        return mono;
    }

    private static byte[] ToPcm16Mono16k(byte[] raw, WaveFormat f)
    {
        var mono = ToMonoFloats(raw, raw.Length, f);
        var ratio = (double)f.SampleRate / 16000;
        var outLength = (int)(mono.Length / ratio);
        var pcm = new byte[outLength * 2];
        for (var i = 0; i < outLength; i++)
        {
            var pos = i * ratio;
            var i0 = (int)pos;
            var i1 = Math.Min(i0 + 1, mono.Length - 1);
            var frac = pos - i0;
            var s = mono[i0] * (1 - frac) + mono[i1] * frac;
            var v = (short)Math.Clamp(s * 32767, short.MinValue, short.MaxValue);
            pcm[i * 2] = (byte)v;
            pcm[i * 2 + 1] = (byte)(v >> 8);
        }
        return pcm;
    }

    public void Dispose()
    {
        try { Stop(); } catch { }
    }
}

/// <summary>
/// On-device speech recognition with OpenAI's Whisper large-v3 family, run by whisper.cpp through
/// Whisper.net. The voice never leaves the PC. Uses the GPU when it can (CUDA when NVIDIA's CUDA
/// runtime is installed, otherwise Vulkan with just the graphics driver) and falls back to the CPU.
/// </summary>
public sealed partial class LocalWhisper : ISpeechToText, IDisposable
{
    public sealed record Model(string Id, string Name, string Blurb, long Bytes, string Url, string Sha256, bool Legacy = false)
    {
        public string Size => Bytes >= 1_000_000_000 ? $"{Bytes / 1_000_000_000.0:0.0} GB" : $"{Bytes / 1_000_000} MB";
    }

    // All pinned to one revision of the official whisper.cpp model repository and checked by SHA-256.
    private const string Repo = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";

    public static readonly Model LargeV3Turbo = new(
        "large-v3-turbo", "Whisper Large v3 Turbo",
        "Recommended. Nearly as accurate as Large v3 and several times faster. 99 languages.",
        1_624_555_275, Repo + "ggml-large-v3-turbo.bin",
        "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69");

    public static readonly Model LargeV3 = new(
        "large-v3", "Whisper Large v3",
        "The most accurate. Slower, and best with a graphics card. 99 languages.",
        3_095_033_483, Repo + "ggml-large-v3.bin",
        "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2");

    public static readonly Model Base = new(
        "base", "Whisper Base",
        "Small and fast, but often mishears. Kept only if you already downloaded it.",
        147_951_465, Repo + "ggml-base.bin",
        "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", Legacy: true);

    /// <summary>Best first. The default download is the first one.</summary>
    public static IReadOnlyList<Model> Models { get; } = [LargeV3Turbo, LargeV3, Base];

    public static Model Default => LargeV3Turbo;

    private static readonly object RuntimeLock = new();
    private static bool _runtimeConfigured;

    private readonly Model _model;
    private Task<WhisperFactory>? _factory;

    private LocalWhisper(Model model) => _model = model;

    public Model Current => _model;

    /// <summary>"NVIDIA GPU (CUDA)", "GPU (Vulkan)" or "CPU" once the model has loaded; null before.</summary>
    public static string? Accelerator { get; private set; }

    /// <summary>Which GPU to use: -1 picks automatically (a discrete card over integrated graphics) on the next load.</summary>
    public static int GpuDevice { get; set; } = -1;

    /// <summary>Raised when the automatic pick settles on a GPU, so it can be remembered.</summary>
    public static event Action<int>? GpuChosen;

    public string? Company => null;

    public string Name => $"On this PC ({_model.Name}{(Accelerator is { } a ? $", {a}" : "")})";

    public static string PathFor(Model m) => System.IO.Path.Combine(SkyfallPaths.Models, $"ggml-{m.Id}.bin");

    public static bool IsInstalled(Model m) => File.Exists(PathFor(m));

    public static Model? Find(string id) => Models.FirstOrDefault(m => m.Id == id);

    /// <summary>The chosen model if it is downloaded, otherwise the best one that is.</summary>
    public static LocalWhisper? TryLoad(string id)
    {
        var chosen = Find(id);
        var pick = chosen is not null && IsInstalled(chosen) ? chosen : Models.FirstOrDefault(IsInstalled);
        return pick is null ? null : new LocalWhisper(pick);
    }

    /// <summary>
    /// Loads the model and runs one second of silence through it, so the GPU compiles its shaders now
    /// (a one-time cost after a driver install) instead of during the user's first request.
    /// </summary>
    public Task WarmUpAsync() => _warm ??= Task.Run(async () =>
    {
        try { await TranscribeAsync(new AudioClip(new byte[16000 * 2]), "en", CancellationToken.None).ConfigureAwait(false); }
        catch { /* warming is best effort; a real request will report problems */ }
    });

    private Task? _warm;

    private Task<WhisperFactory> Factory() => _factory ??= Task.Run(() =>
    {
        ConfigureRuntime();
        var devices = new List<(int Index, string Name, bool Integrated)>();
        void Collect(WhisperLogLevel level, string? message)
        {
            // whisper.cpp lists GPUs as "ggml_vulkan: 1 = NVIDIA GeForce RTX 4060 Laptop GPU (...) | uma: 0 | ..."
            if (message is null) return;
            var m = VulkanDeviceRegex().Match(message);
            if (m.Success) lock (devices) devices.Add((int.Parse(m.Groups[1].Value), m.Groups[2].Value.Trim(), m.Groups[3].Value == "1"));
        }
        using var log = LogProvider.AddLogger(Collect);

        WhisperFactory Create(int device) =>
            WhisperFactory.FromPath(PathFor(_model), new WhisperFactoryOptions { UseGpu = true, GpuDevice = Math.Max(0, device) });

        WhisperFactory factory;
        try
        {
            factory = Create(GpuDevice);
        }
        catch when (GpuDevice > 0)
        {
            // The remembered GPU is gone (new hardware or drivers): start over and pick again.
            GpuDevice = -1;
            factory = Create(0);
        }

        var used = Math.Max(0, GpuDevice);
        if (GpuDevice < 0)
        {
            // First load on this PC: if the runtime chose an integrated GPU and a discrete one exists, switch to it.
            List<(int Index, string Name, bool Integrated)> found;
            lock (devices) found = devices.DistinctBy(d => d.Index).ToList();
            var chosen = found.FirstOrDefault(d => d.Index == 0);
            var discrete = found.FirstOrDefault(d => !d.Integrated);
            if (chosen.Integrated && discrete.Name is not null)
            {
                factory.Dispose();
                factory = Create(discrete.Index);
                used = discrete.Index;
            }
            GpuDevice = used;
            GpuChosen?.Invoke(used);
        }

        string? deviceName;
        lock (devices) deviceName = devices.FirstOrDefault(d => d.Index == used).Name;
        Accelerator = RuntimeOptions.LoadedLibrary switch
        {
            RuntimeLibrary.Cuda => "NVIDIA GPU (CUDA)",
            RuntimeLibrary.Vulkan => deviceName is { Length: > 0 } ? $"{ShortGpuName(deviceName)} (Vulkan)" : "GPU (Vulkan)",
            null => null,
            _ => "CPU",
        };
        return factory;
    });

    private static string ShortGpuName(string name)
    {
        var cut = name.IndexOf(" (", StringComparison.Ordinal);
        return (cut > 0 ? name[..cut] : name).Replace("(TM)", "").Replace("(R)", "").Trim();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"ggml_vulkan:\s*(\d+)\s*=\s*(.+?)\s*\|\s*uma:\s*(\d)")]
    private static partial System.Text.RegularExpressions.Regex VulkanDeviceRegex();

    private static void ConfigureRuntime()
    {
        lock (RuntimeLock)
        {
            if (_runtimeConfigured) return;
            // Fastest first; each is skipped when this PC can't load it.
            RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cuda, RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
            _runtimeConfigured = true;
        }
    }

    public async Task<string> TranscribeAsync(AudioClip clip, string language, CancellationToken ct)
    {
        var factory = await Factory().ConfigureAwait(false);
        using var processor = factory.CreateBuilder()
            .WithLanguage(language is { Length: >= 2 } && language != "auto" ? language : "auto")
            .WithNoContext()
            .Build();
        var samples = new float[clip.Pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(clip.Pcm16, i * 2) / 32768f;
        var text = new System.Text.StringBuilder();
        await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
            text.Append(segment.Text);
        var result = text.ToString().Trim();
        // Whisper writes these for silence or noise.
        return result is "[BLANK_AUDIO]" or "(silence)" or "[Music]" or "[ Silence ]" ? "" : result;
    }

    /// <summary>
    /// Downloads a model, resuming a partial download, and checks its SHA-256 before it is used.
    /// Progress is 0–1.
    /// </summary>
    public static async Task DownloadAsync(Model m, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(SkyfallPaths.Models);
        var final = PathFor(m);
        var partial = final + ".part";
        var have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (have > m.Bytes) { File.Delete(partial); have = 0; }

        if (have < m.Bytes)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, m.Url);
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
                if (done - lastReport > 4 << 20 || done == m.Bytes)
                {
                    progress.Report(Math.Min(1, (double)done / m.Bytes));
                    lastReport = done;
                }
            }
        }

        progress.Report(1);
        await using (var check = File.OpenRead(partial))
        {
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct).ConfigureAwait(false));
            if (hash != m.Sha256)
            {
                check.Close();
                File.Delete(partial);
                throw new InvalidOperationException("The downloaded model didn't match its checksum, so it was deleted. Try again.");
            }
        }
        File.Move(partial, final, overwrite: true);
    }

    /// <summary>Bytes of a paused download, so the UI can offer "Resume".</summary>
    public static long PartialBytes(Model m) => File.Exists(PathFor(m) + ".part") ? new FileInfo(PathFor(m) + ".part").Length : 0;

    public static void Remove(Model m)
    {
        if (File.Exists(PathFor(m))) File.Delete(PathFor(m));
        if (File.Exists(PathFor(m) + ".part")) File.Delete(PathFor(m) + ".part");
    }

    public void Dispose()
    {
        if (_factory is { IsCompletedSuccessfully: true } f) f.Result.Dispose();
    }
}

/// <summary>Spoken replies with Windows' built-in voices: offline and free.</summary>
public sealed class Speaker : IDisposable
{
    private global::Windows.Media.Playback.MediaPlayer? _player;
    private readonly object _lock = new();

    public static IReadOnlyList<string> Voices() =>
        global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.Select(v => v.DisplayName).ToList();

    public async Task SpeakAsync(string text, string? voice, int rate)
    {
        Stop();
        using var synth = new global::Windows.Media.SpeechSynthesis.SpeechSynthesizer();
        if (voice is not null && global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.DisplayName == voice) is { } v)
            synth.Voice = v;
        synth.Options.SpeakingRate = Math.Clamp(1.0 + rate / 10.0, 0.5, 3.0);
        var stream = await synth.SynthesizeTextToStreamAsync(text);
        lock (_lock)
        {
            _player = new global::Windows.Media.Playback.MediaPlayer
            {
                Source = global::Windows.Media.Core.MediaSource.CreateFromStream(stream, stream.ContentType),
            };
            _player.Play();
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _player?.Pause();
            _player?.Dispose();
            _player = null;
        }
    }

    public void Dispose() => Stop();
}
