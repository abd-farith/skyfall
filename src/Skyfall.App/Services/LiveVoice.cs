using System.Windows.Threading;
using Skyfall.Core.Voice;

namespace Skyfall.App.Services;

/// <summary>
/// Hands-free live mode: the microphone stays open, each phrase is cut out by the end of speech and turned
/// into text (on this PC with on-device speech), and handed on as a request. While Skyfall itself is talking
/// it doesn't listen (it would hear its own voice from the speakers as you, cut itself off and act on its own
/// words); Esc or a tap of the shortcut cuts a reply short. It turns itself off after ten quiet minutes.
/// </summary>
public sealed class LiveVoice(Engine engine, Dispatcher ui) : IDisposable
{
    public static readonly TimeSpan IdleOff = TimeSpan.FromMinutes(10);

    private VoiceActivity _vad = NewDetector();
    private DispatcherTimer? _idle;
    private long _lastSpeech;
    private long _bufferSince;
    private bool _hintShown;
    private bool _replyPlaying;

    public bool IsOn { get; private set; }

    /// <summary>A whole phrase was said and understood (on the UI thread).</summary>
    public event Action<string>? Heard;
    /// <summary>Someone started talking (on the UI thread).</summary>
    public event Action? SpeechStarted;
    /// <summary>A phrase ended and is being turned into text (on the UI thread).</summary>
    public event Action? Transcribing;
    /// <summary>Live mode went on or off, with the reason when it turned itself off.</summary>
    public event Action<bool, string?>? Changed;
    public event Action<string>? Problem;
    /// <summary>A phrase turned out to be only noise; back to listening.</summary>
    public event Action? NothingHeard;

    private static VoiceActivity NewDetector() => new(new VoiceActivity.Options(NoSpeechTimeoutMs: int.MaxValue));

    /// <summary>Turns live mode on. Returns a problem in plain words, or null.</summary>
    public string? Start()
    {
        if (IsOn) return null;
        var problem = engine.StartListening();
        if (problem is not null) return problem;
        IsOn = true;
        _hintShown = false;
        _vad = NewDetector();
        _lastSpeech = _bufferSince = Environment.TickCount64;
        engine.Microphone.Level += OnLevel;
        _idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _idle.Tick += (_, _) => OnIdleTick();
        _idle.Start();
        Changed?.Invoke(true, null);
        return null;
    }

    public void Stop(string? reason = null)
    {
        if (!IsOn) return;
        IsOn = false;
        engine.Microphone.Level -= OnLevel;
        engine.Microphone.Stop();
        _idle?.Stop();
        _idle = null;
        Changed?.Invoke(false, reason);
    }

    private void OnLevel(double level) => ui.BeginInvoke(() =>
    {
        if (!IsOn) return;
        var now = Environment.TickCount64;
        if (engine.Speaker.IsSpeaking)
        {
            // Skyfall is talking: what the microphone hears now is its own voice. Don't listen.
            if (!_replyPlaying) _vad = NewDetector();
            _replyPlaying = true;
            _lastSpeech = now;
            return;
        }
        if (_replyPlaying)
        {
            // The reply is over: drop the audio of it, and listen afresh.
            _replyPlaying = false;
            _vad = NewDetector();
            try { engine.RestartMicrophone(); _bufferSince = now; } catch { /* the next phrase will retry */ }
        }
        switch (_vad.Push(level, now))
        {
            case VoiceActivity.Event.SpeechStarted:
                _lastSpeech = now;
                SpeechStarted?.Invoke();
                break;
            case VoiceActivity.Event.SpeechEnded:
                // Too little actual voice (typing, a click, a cough): drop it without transcribing.
                if (_vad.VoicedMs < VoiceActivity.MinVoicedMs)
                {
                    App.Log($"live: ignored a {_vad.VoicedMs} ms sound");
                    try { engine.RestartMicrophone(); _bufferSince = now; } catch { /* the next phrase will retry */ }
                    NothingHeard?.Invoke();
                    break;
                }
                _lastSpeech = now;
                _ = FinishPhraseAsync("pause");
                break;
        }
    });

    /// <summary>A tap of the shortcut while live: send what was just said without waiting for the pause.</summary>
    public void SendNow()
    {
        if (!IsOn) return;
        if (engine.Speaker.IsSpeaking)
        {
            engine.Speaker.Stop(); // while Skyfall talks, a tap just cuts the reply short
            return;
        }
        _vad = NewDetector();
        _ = FinishPhraseAsync("tap");
    }

    private async Task FinishPhraseAsync(string endedBy)
    {
        var loudest = _vad.Loudest;
        var threshold = _vad.Threshold;
        Transcribing?.Invoke();
        var clip = engine.Microphone.Stop();
        try { engine.RestartMicrophone(); }
        catch (Exception ex)
        {
            Stop();
            Problem?.Invoke(ex.Message);
            return;
        }
        _bufferSince = Environment.TickCount64;
        var (text, problem) = await engine.TranscribeAsync(clip);
        App.Log($"live: phrase ended by {endedBy}, {clip?.Duration.TotalSeconds:0.0} s, loudest {loudest:0.000}, threshold {threshold:0.000}, " +
                (text.Length > 0 ? $"heard {text.Length} characters" : $"nothing heard{(problem is null ? "" : $" ({problem})")}"));
        if (!IsOn) return;
        if (text.Length > 0)
        {
            Heard?.Invoke(text);
            return;
        }
        // Say so rather than going quiet: a real failure, or (after a tap) that nothing came through.
        if (problem is not null && (endedBy == "tap" || !problem.StartsWith("I didn't hear", StringComparison.Ordinal))) Problem?.Invoke(problem);
        else if (endedBy == "tap") Problem?.Invoke("I didn't catch that. Try again a little closer to the microphone.");
        else NothingHeard?.Invoke();
    }

    private void OnIdleTick()
    {
        if (!IsOn) return;
        var now = Environment.TickCount64;
        // Heard sound but never enough to count as speech: say how to send by hand (once).
        if (!_hintShown && !_vad.Speaking && _vad.Loudest > 0.001 && _vad.Loudest < _vad.Threshold && now - _bufferSince > 15_000)
        {
            _hintShown = true;
            App.Log($"live: microphone quiet, loudest {_vad.Loudest:0.000} under threshold {_vad.Threshold:0.000}");
            Problem?.Invoke("Your microphone sounds very quiet. Tap the shortcut after you speak to send it.");
        }
        if (now - _lastSpeech > IdleOff.TotalMilliseconds)
        {
            Stop("Live mode turned off after 10 quiet minutes");
            return;
        }
        // Between phrases, drop the quiet audio collected so far so the buffer stays small.
        if (!_vad.Speaking && now - _bufferSince > 60_000)
        {
            try { engine.RestartMicrophone(); _bufferSince = now; }
            catch (Exception ex) { Stop(); Problem?.Invoke(ex.Message); }
        }
    }

    /// <summary>"stop live", "turn off live mode", "stop listening": the phrases that end live mode.</summary>
    public static bool IsLiveOff(string text)
    {
        var t = text.Trim().TrimEnd('.', '!').ToLowerInvariant();
        return t is "stop live" or "stop live mode" or "live off" or "turn off live" or "turn off live mode" or "stop listening"
            or "exit live mode" or "end live mode";
    }

    public void Dispose() => Stop();
}
