namespace Skyfall.Core.Voice;

/// <summary>
/// Tells when someone starts and stops talking, from the microphone's loudness (0–1) over time. The noise
/// floor follows the room, so a steady fan or hum never counts as speech; speech must rise clearly above
/// it for a moment to start, and a pause of <see cref="Options.EndSilenceMs"/> ends it.
/// </summary>
public sealed class VoiceActivity(VoiceActivity.Options? options = null)
{
    // Microphones with Windows' own noise processing read close to zero in silence and fairly quietly in
    // speech, so the bar is mostly set by the room's measured floor and only a small minimum.
    public sealed record Options(
        double MinThreshold = 0.006,
        double FloorRatio = 3,
        int StartMs = 150,
        int EndSilenceMs = 800,
        int MaxUtteranceMs = 30_000,
        int NoSpeechTimeoutMs = 8_000);

    public enum Event { None, SpeechStarted, SpeechEnded, NoSpeech }

    private readonly Options _o = options ?? new Options();
    private double _floor = -1;
    private double _smooth = -1;   // loudness smoothed over ~80 ms: speech dips between sounds, this doesn't
    private long _firstMs = -1, _lastMs = -1, _aboveSince = -1, _dipSince = -1, _belowSince = -1, _speechSince = -1;
    private const double SmoothMs = 80;   // how quickly the smoothed loudness follows
    private const long DipMs = 120;       // a start survives dips this short (gaps between sounds)

    public bool Speaking { get; private set; }

    /// <summary>The level speech has to rise above right now.</summary>
    public double Threshold => Math.Max(_o.MinThreshold, _floor * _o.FloorRatio + 0.004);

    /// <summary>How long the phrase that just ended was actually voiced, in ms (short bursts are noise, not speech).</summary>
    public long VoicedMs { get; private set; }

    /// <summary>Phrases with less voice than this are treated as noise (typing, a click, a cough).</summary>
    public const long MinVoicedMs = 350;

    /// <summary>The loudest reading so far (for diagnosing a microphone that's too quiet).</summary>
    public double Loudest { get; private set; }

    /// <summary>Feeds one loudness reading taken at <paramref name="ms"/> (any steady clock, in milliseconds).</summary>
    public Event Push(double level, long ms)
    {
        if (_firstMs < 0) _firstMs = ms;
        if (level > Loudest) Loudest = level;
        if (_floor < 0) _floor = level;
        // Readings come every 10–40 ms depending on the device; smooth by time, not by count.
        var dt = _lastMs < 0 ? SmoothMs : Math.Max(1, ms - _lastMs);
        _lastMs = ms;
        _smooth = _smooth < 0 ? level : _smooth + (level - _smooth) * (1 - Math.Exp(-dt / SmoothMs));

        if (!Speaking)
        {
            // The floor drops quickly to quiet and rises slowly to steady noise; speech passes over it.
            _floor = level < _floor ? _floor * 0.7 + level * 0.3 : _floor * 0.98 + level * 0.02;
            // Starting uses the raw reading (a click fades too slowly when smoothed), with short dips allowed.
            if (level > Threshold)
            {
                if (_aboveSince < 0) _aboveSince = ms;
                _dipSince = -1;
                if (ms - _aboveSince >= _o.StartMs)
                {
                    Speaking = true;
                    _speechSince = _aboveSince;
                    _voiced = ms - _aboveSince;
                    _belowSince = -1;
                    return Event.SpeechStarted;
                }
            }
            else if (_aboveSince >= 0)
            {
                // A short dip between sounds doesn't cancel a start; a longer quiet does.
                if (_dipSince < 0) _dipSince = ms;
                if (ms - _dipSince > DipMs) _aboveSince = _dipSince = -1;
            }
            return _speechSince < 0 && ms - _firstMs >= _o.NoSpeechTimeoutMs ? Event.NoSpeech : Event.None;
        }

        if (level > Threshold) _voiced += (long)dt;
        if (_smooth < Threshold * 0.8)
        {
            if (_belowSince < 0) _belowSince = ms;
            if (ms - _belowSince >= _o.EndSilenceMs) return End();
        }
        else _belowSince = -1;
        return ms - _speechSince >= _o.MaxUtteranceMs ? End() : Event.None;
    }

    private long _voiced;

    private Event End()
    {
        Speaking = false;
        VoicedMs = _voiced;
        _voiced = 0;
        _aboveSince = _dipSince = _belowSince = -1;
        return Event.SpeechEnded;
    }
}
