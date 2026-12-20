using Skyfall.Core.Voice;

namespace Skyfall.Core.Tests;

public class SpeechFilterTests
{
    [Theory]
    [InlineData("Thank you.")]
    [InlineData(" thanks for watching! ")]
    [InlineData("you")]
    [InlineData("Gracias.")]      // what Whisper made of key clicks in a real check
    [InlineData("Merci.")]
    [InlineData("ご視聴ありがとうございました")]
    [InlineData("[Music]")]
    [InlineData("(keyboard clicking)")]
    [InlineData("you you you you")]
    [InlineData("T T S F")]       // what Canary made of key clicks in a real check
    [InlineData("A. B.")]
    [InlineData("...")]
    [InlineData("")]
    public void Words_whisper_invents_from_noise_are_dropped(string text) => Assert.True(SpeechFilter.IsLikelyNoise(text));

    [Theory]
    [InlineData("scroll down")]
    [InlineData("Thank you, now send the email to Priya")]
    [InlineData("open notepad")]
    [InlineData("stop")]
    [InlineData("open tab 2")]
    [InlineData("press a")]
    public void Real_requests_pass(string text) => Assert.False(SpeechFilter.IsLikelyNoise(text));
}
