using Skyfall.Windows.Voice;
using Xunit.Abstractions;

namespace Skyfall.Windows.Tests;

/// <summary>
/// Opt-in (SKYFALL_MIC_PROBE=1): records the real microphone for a few seconds with Skyfall's own
/// Microphone class and prints the loudness readings the speech detector would see. For tuning, not CI.
/// </summary>
public sealed class MicLevelProbe(ITestOutputHelper output)
{
    [Fact]
    public async Task Print_microphone_levels()
    {
        if (Environment.GetEnvironmentVariable("SKYFALL_MIC_PROBE") != "1")
        {
            output.WriteLine("Skipped: set SKYFALL_MIC_PROBE=1 to record the microphone.");
            return;
        }
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("SKYFALL_MIC_PROBE_SECONDS"), out var s) ? s : 4;
        var levels = new List<double>();
        using var mic = new Microphone();
        mic.Level += l => { lock (levels) levels.Add(l); };
        mic.Start(null);
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        mic.Stop();
        var sorted = levels.OrderBy(x => x).ToList();
        Assert.NotEmpty(sorted);
        output.WriteLine($"PROBE {sorted.Count} readings min {sorted[0]:N4} median {sorted[sorted.Count / 2]:N4} p90 {sorted[(int)(sorted.Count * 0.9)]:N4} max {sorted[^1]:N4}");
        output.WriteLine("PROBE first 40: " + string.Join(" ", levels.Take(40).Select(l => l.ToString("N3"))));
    }
}
