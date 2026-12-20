using Skyfall.App.Services;

namespace Skyfall.Windows.Tests;

public sealed class LiveVoiceTests
{
    [Theory]
    [InlineData("Stop live.")]
    [InlineData("turn off live mode")]
    [InlineData("stop listening")]
    public void These_phrases_end_live_mode(string said) => Assert.True(LiveVoice.IsLiveOff(said));

    [Theory]
    [InlineData("stop")]                      // stops the task, keeps listening
    [InlineData("open the live score page")]  // a request that mentions "live"
    public void Other_phrases_dont(string said) => Assert.False(LiveVoice.IsLiveOff(said));
}
