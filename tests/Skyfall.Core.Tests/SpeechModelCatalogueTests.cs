using System.Globalization;
using System.Text.RegularExpressions;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Voice;

namespace Skyfall.Core.Tests;

public class SpeechModelCatalogueTests
{
    [Fact]
    public void Catalogue_offers_parakeet_canary_and_the_whisper_models_with_unchanged_ids()
    {
        var ids = SpeechModels.All.Select(m => m.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(["parakeet:v3", "large-v3-turbo", "canary:180m-flash", "large-v3", "base"], ids);
        Assert.Same(SpeechModels.Parakeet, SpeechModels.Find("parakeet:v3"));
        Assert.Same(SpeechModels.Canary, SpeechModels.Find("canary:180m-flash"));
        Assert.Null(SpeechModels.Find("nope"));
        Assert.Equal(SpeechModelKind.Parakeet, SpeechModels.Parakeet.Kind);
        Assert.Equal(SpeechModelKind.Canary, SpeechModels.Canary.Kind);
        Assert.All(SpeechModels.All.Where(m => m.Id.StartsWith("large") || m.Id == "base"), m => Assert.Equal(SpeechModelKind.Whisper, m.Kind));
        Assert.True(SpeechModels.WhisperBase.Legacy);
    }

    [Fact]
    public void Every_file_is_pinned_to_a_revision_and_has_a_sha256()
    {
        foreach (var m in SpeechModels.All)
        {
            Assert.NotEmpty(m.Files);
            foreach (var f in m.Files)
            {
                Assert.Matches(new Regex(@"^https://huggingface\.co/[\w.-]+/[\w.-]+/resolve/[0-9a-f]{40}/"), f.Url);
                Assert.EndsWith("/" + f.Name, f.Url);
                Assert.Matches(new Regex("^[0-9a-f]{64}$"), f.Sha256);
                Assert.True(f.Bytes > 0);
            }
            Assert.Equal(m.Files.Count, m.Files.Select(f => f.Name).Distinct().Count());
        }
    }

    [Fact]
    public void Sizes_match_the_published_files()
    {
        Assert.Equal(671_607_391, SpeechModels.Parakeet.Bytes);
        Assert.Equal("671 MB", SpeechModels.Parakeet.Size);
        Assert.Equal(207_170_046, SpeechModels.Canary.Bytes);
        Assert.Equal("207 MB", SpeechModels.Canary.Size);
        Assert.Equal("1.6 GB", SpeechModels.WhisperLargeV3Turbo.Size);
    }

    [Fact]
    public void Whisper_models_stay_single_files_in_the_models_folder_and_others_get_their_own_folder()
    {
        var turbo = SpeechModels.WhisperLargeV3Turbo;
        Assert.Equal("ggml-large-v3-turbo.bin", turbo.RelativePath(turbo.Files[0]));
        var parakeet = SpeechModels.Parakeet;
        Assert.Equal(Path.Combine("parakeet-v3", "tokens.txt"), parakeet.RelativePath(parakeet.Files.Single(f => f.Name == "tokens.txt")));
        Assert.Equal(["encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt"], parakeet.Files.Select(f => f.Name));
        Assert.Equal(["encoder.int8.onnx", "decoder.int8.onnx", "tokens.txt"], SpeechModels.Canary.Files.Select(f => f.Name));
    }

    [Theory]
    [InlineData("auto", "en-US", "parakeet:v3")]
    [InlineData("auto", "de-DE", "parakeet:v3")]
    [InlineData("auto", "uk-UA", "parakeet:v3")]
    [InlineData("auto", "hi-IN", "large-v3-turbo")]
    [InlineData("auto", "ja-JP", "large-v3-turbo")]
    [InlineData("hi", "en-US", "large-v3-turbo")] // the speech language is set: it wins over Windows
    [InlineData("fr", "ja-JP", "parakeet:v3")]
    [InlineData("", "", "large-v3-turbo")] // invariant culture, nothing set
    public void Default_model_follows_the_language(string speechLanguage, string windows, string expected) =>
        Assert.Equal(expected, SpeechModels.DefaultFor(speechLanguage, CultureInfo.GetCultureInfo(windows)).Id);

    [Theory]
    [InlineData("fr", "en-US", "fr")]
    [InlineData("FR-ca", "en-US", "fr")]
    [InlineData(" es_MX ", "de-DE", "es")]
    [InlineData("auto", "de-DE", "de")]
    [InlineData("auto", "fr-CA", "fr")]
    [InlineData("hi", "es-ES", "es")] // not one of Canary's four: the Windows language
    [InlineData("hi", "hi-IN", "en")] // neither: English
    [InlineData("auto", "ja-JP", "en")]
    [InlineData("", "", "en")]
    public void Canary_language_comes_from_the_setting_then_windows_then_english(string setting, string windows, string expected) =>
        Assert.Equal(expected, SpeechModels.CanaryLanguage(setting, CultureInfo.GetCultureInfo(windows)));

    [Theory]
    [InlineData("auto", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("en", "en")]
    [InlineData("EN-gb", "en")]
    [InlineData("zh_Hant", "zh")]
    [InlineData("12", null)]
    [InlineData("english", null)]
    public void Language_codes_are_normalised(string? input, string? expected) => Assert.Equal(expected, SpeechModels.Code(input));

    // ---- engine choice ----

    private sealed class Keys(params string[] saved) : IKeyStore
    {
        public string? Get(string keyName) => saved.Contains(keyName) ? "key" : null;
        public void Set(string keyName, string value) { }
        public void Remove(string keyName) { }
    }

    private sealed class FakeLocal : ISpeechToText
    {
        public string? Company => null;
        public string Name => "On this PC (NVIDIA Parakeet v3, CPU)";
        public Task<string> TranscribeAsync(AudioClip clip, string language, CancellationToken ct) => Task.FromResult("");
    }

    [Fact]
    public void Automatic_uses_the_on_device_model_when_one_is_downloaded_else_a_cloud_key()
    {
        var local = new FakeLocal();
        var s = new SkyfallSettings { Speech = SpeechEngine.Auto };
        Assert.Same(local, SpeechChoice.Pick(s, new Keys(Vendors.OpenAI.KeyName!), () => local).Engine);
        var cloud = SpeechChoice.Pick(s, new Keys(Vendors.Groq.KeyName!), () => null).Engine;
        Assert.Equal("Groq", cloud?.Company);
        var none = SpeechChoice.Pick(s, new Keys(), () => null);
        Assert.Null(none.Engine);
        Assert.Contains("download", none.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void On_this_pc_never_falls_back_to_the_cloud_and_cloud_never_loads_a_local_model()
    {
        var local = new FakeLocal();
        var keys = new Keys(Vendors.OpenAI.KeyName!);
        Assert.Same(local, SpeechChoice.Pick(new SkyfallSettings { Speech = SpeechEngine.OnThisPc }, keys, () => local).Engine);
        var missing = SpeechChoice.Pick(new SkyfallSettings { Speech = SpeechEngine.OnThisPc }, keys, () => null);
        Assert.Null(missing.Engine);
        Assert.NotNull(missing.Problem);

        var loaded = false;
        var cloud = SpeechChoice.Pick(new SkyfallSettings { Speech = SpeechEngine.Cloud }, keys, () => { loaded = true; return local; });
        Assert.False(loaded);
        Assert.NotNull(cloud.Engine?.Company);

        var off = SpeechChoice.Pick(new SkyfallSettings { Speech = SpeechEngine.Off }, keys, () => { loaded = true; return local; });
        Assert.Null(off.Engine);
        Assert.False(loaded);
    }

    // ---- long clips ----

    private static AudioClip Speechlike(double seconds, params double[] pausesAt)
    {
        var n = (int)(16000 * seconds);
        var pcm = new byte[n * 2];
        for (var i = 0; i < n; i++)
        {
            var t = i / 16000.0;
            var quiet = pausesAt.Any(p => Math.Abs(t - p) < 0.15);
            var v = quiet ? (short)0 : (short)(Math.Sin(i * 2 * Math.PI * 180 / 16000) * 0.3 * short.MaxValue);
            pcm[i * 2] = (byte)v;
            pcm[i * 2 + 1] = (byte)(v >> 8);
        }
        return new AudioClip(pcm);
    }

    [Fact]
    public void Short_clips_are_not_split()
    {
        var clip = Speechlike(12);
        Assert.Same(clip, Assert.Single(clip.SplitAtPauses(30)));
    }

    [Fact]
    public void Long_clips_are_split_at_pauses_into_pieces_no_longer_than_the_limit()
    {
        var clip = Speechlike(95, 26.0, 52.5, 80.0);
        var pieces = clip.SplitAtPauses(30);
        Assert.Equal(4, pieces.Count);
        Assert.All(pieces, p => Assert.True(p.Duration.TotalSeconds <= 30.001));
        Assert.Equal(clip.Pcm16.Length, pieces.Sum(p => p.Pcm16.Length)); // nothing lost or repeated
        Assert.Equal(clip.Pcm16, pieces.SelectMany(p => p.Pcm16).ToArray());
        // Each cut lands inside a pause.
        Assert.InRange(pieces[0].Duration.TotalSeconds, 25.85, 26.15);
        Assert.InRange(pieces[0].Duration.TotalSeconds + pieces[1].Duration.TotalSeconds, 52.35, 52.65);
    }
}
