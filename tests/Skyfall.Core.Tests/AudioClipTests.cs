using Skyfall.Core.Voice;

namespace Skyfall.Core.Tests;

public class AudioClipTests
{
    private static AudioClip Tone(double amplitude, double seconds = 0.5)
    {
        var n = (int)(16000 * seconds);
        var pcm = new byte[n * 2];
        for (var i = 0; i < n; i++)
        {
            var v = (short)(Math.Sin(i * 2 * Math.PI * 220 / 16000) * amplitude * short.MaxValue);
            pcm[i * 2] = (byte)v;
            pcm[i * 2 + 1] = (byte)(v >> 8);
        }
        return new AudioClip(pcm);
    }

    [Fact]
    public void Quiet_speech_is_not_mistaken_for_silence()
    {
        // About what a noise-suppressed laptop mic records for normal speech.
        Assert.True(Tone(0.009).Peak() > AudioClip.SilencePeak);
        Assert.True(Tone(0.0005).Peak() < AudioClip.SilencePeak);
    }

    [Fact]
    public void Quiet_clips_are_made_louder_without_clipping()
    {
        var quiet = Tone(0.01);
        var louder = quiet.Louder();
        Assert.InRange(louder.Peak(), quiet.Peak() * 7.5, 0.3);
        Assert.Same(Tone(0.5) is var loud ? loud : null, loud.Louder()); // already loud: unchanged
        var gainCapped = Tone(0.0005).Louder();
        Assert.InRange(gainCapped.Peak() / Tone(0.0005).Peak(), 7.5, 8.5); // noise isn't blown up past 8x
    }
}
