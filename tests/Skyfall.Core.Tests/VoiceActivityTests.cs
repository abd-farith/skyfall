using Skyfall.Core.Voice;

namespace Skyfall.Core.Tests;

public class VoiceActivityTests
{
    // Feeds readings every 40 ms (the microphone's buffer size) and returns the events with their times.
    private static List<(VoiceActivity.Event Event, long Ms)> Run(VoiceActivity vad, params (double Level, int Ms)[] spans)
    {
        var events = new List<(VoiceActivity.Event, long)>();
        long t = 0;
        foreach (var (level, duration) in spans)
            for (var end = t + duration; t < end; t += 40)
                if (vad.Push(level, t) is not VoiceActivity.Event.None and var e) events.Add((e, t));
        return events;
    }

    [Fact]
    public void Speech_then_a_pause_ends_the_utterance()
    {
        var events = Run(new VoiceActivity(), (0.01, 600), (0.3, 1500), (0.01, 1200));
        Assert.Equal([VoiceActivity.Event.SpeechStarted, VoiceActivity.Event.SpeechEnded], events.Select(e => e.Event));
        var ended = events[1].Ms;
        Assert.InRange(ended, 2100 + 800, 2100 + 900); // about 800 ms after the speech stopped
    }

    [Fact]
    public void A_short_pause_between_words_does_not_end_it()
    {
        var events = Run(new VoiceActivity(), (0.01, 400), (0.3, 600), (0.01, 400), (0.3, 600), (0.01, 1000));
        Assert.Equal([VoiceActivity.Event.SpeechStarted, VoiceActivity.Event.SpeechEnded], events.Select(e => e.Event));
    }

    [Fact]
    public void A_steady_fan_is_never_speech()
    {
        var events = Run(new VoiceActivity(new VoiceActivity.Options(NoSpeechTimeoutMs: 100_000)), (0.08, 6000));
        Assert.Empty(events);
    }

    [Fact]
    public void Talking_over_a_steady_fan_still_counts()
    {
        var events = Run(new VoiceActivity(), (0.08, 2000), (0.45, 1200), (0.08, 1200));
        Assert.Equal([VoiceActivity.Event.SpeechStarted, VoiceActivity.Event.SpeechEnded], events.Select(e => e.Event));
    }

    [Fact]
    public void A_click_is_too_short_to_start_speech()
    {
        var events = Run(new VoiceActivity(new VoiceActivity.Options(NoSpeechTimeoutMs: 100_000)), (0.01, 500), (0.6, 80), (0.01, 1000));
        Assert.Empty(events);
    }

    [Fact]
    public void A_noise_suppressed_mic_that_is_silent_at_zero_still_hears_quiet_speech()
    {
        // Measured on an AMD microphone array with Windows noise processing: silence reads 0.0000-0.0006.
        var events = Run(new VoiceActivity(), (0.0, 600), (0.025, 1200), (0.0003, 1200));
        Assert.Equal([VoiceActivity.Event.SpeechStarted, VoiceActivity.Event.SpeechEnded], events.Select(e => e.Event));
    }

    [Fact]
    public void Choppy_real_speech_read_every_10_ms_still_starts_and_ends()
    {
        // Real speech dips between sounds: 30 ms loud, 20 ms almost silent, over and over, read every 10 ms.
        var vad = new VoiceActivity();
        var events = new List<VoiceActivity.Event>();
        long t = 0;
        void Feed(double level, int ms) { for (var end = t + ms; t < end; t += 10) if (vad.Push(level, t) is not VoiceActivity.Event.None and var e) events.Add(e); }
        Feed(0.0, 500);
        for (var i = 0; i < 30; i++) { Feed(0.03, 30); Feed(0.001, 20); }
        Feed(0.0, 1200);
        Assert.Equal([VoiceActivity.Event.SpeechStarted, VoiceActivity.Event.SpeechEnded], events);
    }

    [Fact]
    public void A_burst_of_typing_is_too_little_voice_to_count_as_speech()
    {
        // Key clicks: 20 ms loud, 60 ms quiet, for half a second; just enough to "start", far too little voice.
        var vad = new VoiceActivity();
        long t = 0;
        var ended = false;
        void Feed(double level, int ms) { for (var end = t + ms; t < end; t += 10) if (vad.Push(level, t) == VoiceActivity.Event.SpeechEnded) ended = true; }
        Feed(0.0, 300);
        for (var i = 0; i < 6; i++) { Feed(0.08, 20); Feed(0.0, 60); }
        Feed(0.0, 1500);
        if (ended) Assert.True(vad.VoicedMs < VoiceActivity.MinVoicedMs, $"voiced {vad.VoicedMs} ms");
    }

    [Fact]
    public void A_spoken_phrase_has_enough_voice()
    {
        var vad = new VoiceActivity();
        Run(vad, (0.0, 400), (0.05, 1500), (0.0, 1200));
        Assert.True(vad.VoicedMs >= VoiceActivity.MinVoicedMs, $"voiced {vad.VoicedMs} ms");
    }

    [Fact]
    public void Nothing_said_at_all_is_reported()
    {
        var events = Run(new VoiceActivity(new VoiceActivity.Options(NoSpeechTimeoutMs: 3000)), (0.01, 3500));
        Assert.Equal(VoiceActivity.Event.NoSpeech, Assert.Single(events.Take(1)).Event);
    }
}
