using System.Text.Json;
using System.Text.Json.Nodes;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Voice;

namespace Skyfall.Core.Tests;

public class SpokenReplyTests
{
    // ---- cutting text into pieces ----

    [Fact]
    public void First_sentence_is_its_own_piece_then_sentences_are_joined_up_to_the_limit()
    {
        var pieces = SpokenReply.Pieces("Done. I opened Downloads. It has 12 files. The newest is a PDF.", 200);
        Assert.Equal(["Done.", "I opened Downloads. It has 12 files. The newest is a PDF."], pieces);
    }

    [Fact]
    public void Pieces_never_exceed_the_limit_and_never_split_a_word()
    {
        var text = string.Join(" ", Enumerable.Repeat("The quick brown fox jumps over the lazy dog, again and again, without stopping for breath", 8)) + ".";
        var pieces = SpokenReply.Pieces(text, 200);
        Assert.All(pieces, p => Assert.InRange(p.Length, 1, 200));
        var words = text.Split(' ');
        Assert.Equal(words, string.Join(" ", pieces).Split(' '));
    }

    [Fact]
    public void Long_sentences_are_cut_after_a_comma_when_one_is_there()
    {
        var text = new string('a', 5) + " " + string.Join(" ", Enumerable.Repeat("word", 25)) + ", " + string.Join(" ", Enumerable.Repeat("more", 30)) + ".";
        var pieces = SpokenReply.Pieces("Hi. " + text, 200);
        Assert.Contains(pieces, p => p.EndsWith(','));
    }

    [Fact]
    public void Abbreviations_initials_and_decimals_do_not_end_a_sentence()
    {
        var pieces = SpokenReply.Pieces("Ask Dr. Lee, e.g. by mail. Version 3.5 by J. Smith is out. Ok!", 40);
        Assert.Equal("Ask Dr. Lee, e.g. by mail.", pieces[0]);
        Assert.Equal("Version 3.5 by J. Smith is out. Ok!", pieces[1]); // joined up to the limit, not cut at "3." or "J."
    }

    [Fact]
    public void Markdown_links_and_list_marks_are_not_read_out()
    {
        var plain = SpokenReply.Plain("## Result\n- **Two** files in `Downloads`\n- See [the guide](https://example.com/x) or https://example.com");
        Assert.Equal("Result.\nTwo files in Downloads.\nSee the guide or.", plain);
        Assert.Equal(["Result.", "Two files in Downloads. See the guide or."], SpokenReply.Pieces("## Result\n- **Two** files in `Downloads`\n- See [the guide](https://example.com/x) or https://example.com", 200));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("**")]
    public void Nothing_to_say_gives_no_pieces(string text) => Assert.Empty(SpokenReply.Pieces(text, 200));

    [Fact]
    public void An_overlong_word_is_cut_only_because_it_has_to_be()
    {
        var path = new string('x', 450);
        var pieces = SpokenReply.Pieces("Saved. " + path + ".", 200);
        Assert.All(pieces, p => Assert.True(p.Length <= 200));
        Assert.Equal(path + ".", string.Concat(pieces.Skip(1)));
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(5, 1.5)]
    [InlineData(-10, 0.5)]
    [InlineData(50, 3.0)]
    public void Speech_rate_maps_to_a_speed(int rate, double speed) => Assert.Equal(speed, SpokenReply.Speed(rate), 3);

    // ---- playing and stopping ----

    [Fact]
    public async Task Pieces_play_in_order_and_the_next_is_made_while_one_plays()
    {
        var made = new List<string>();
        var played = new List<string>();
        await SpokenReply.PlayAsync(["a", "b", "c"],
            (p, _) => { lock (made) made.Add(p); return Task.FromResult(new[] { (byte)p[0] }); },
            async (wav, _) =>
            {
                lock (made) Assert.True(made.Count >= Math.Min(3, played.Count + 2)); // the next one was already asked for
                played.Add(((char)wav[0]).ToString());
                await Task.Yield();
            },
            CancellationToken.None);
        Assert.Equal(["a", "b", "c"], played);
    }

    [Fact]
    public async Task Stopping_while_a_piece_is_being_made_plays_nothing()
    {
        using var cts = new CancellationTokenSource();
        var slow = new TaskCompletionSource<byte[]>();
        var played = 0;
        var run = SpokenReply.PlayAsync(["one", "two"], (_, _) => slow.Task, (_, _) => { played++; return Task.CompletedTask; }, cts.Token);
        cts.Cancel();
        slow.SetResult([1]); // the piece arrives after the stop
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(0, played);
    }

    [Fact]
    public async Task Stopping_between_pieces_stops_the_rest()
    {
        using var cts = new CancellationTokenSource();
        var played = new List<string>();
        var run = SpokenReply.PlayAsync(["one", "two", "three"], (p, _) => Task.FromResult(new[] { (byte)p[0] }),
            (wav, _) => { played.Add(((char)wav[0]).ToString()); if (played.Count == 1) cts.Cancel(); return Task.CompletedTask; }, cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(["o"], played);
    }

    // ---- falling back to Windows' voice ----

    private sealed class FakeVoice(string name, string? company, Func<string, byte[]> say) : ITextToSpeech
    {
        public int Calls;
        public string? Company => company;
        public string Name => name;
        public int MaxChars => 200;
        public Task<byte[]> SynthesizeAsync(string text, double speed, CancellationToken ct) { Calls++; return Task.FromResult(say(text)); }
    }

    [Fact]
    public async Task A_failing_cloud_voice_falls_back_for_the_rest_of_the_reply()
    {
        var cloud = new FakeVoice("Gemini", "Google", _ => throw new ProviderException("No Gemini key is saved", authProblem: true));
        var windows = new FakeVoice("Windows", null, t => [(byte)t[0]]);
        Exception? reported = null;
        var voice = new FallbackVoice(cloud, windows, ex => reported = ex);
        Assert.Equal(new[] { (byte)'a' }, await voice.SynthesizeAsync("a", 1, CancellationToken.None));
        Assert.Equal(new[] { (byte)'b' }, await voice.SynthesizeAsync("b", 1, CancellationToken.None));
        Assert.Equal(1, cloud.Calls); // not retried for every piece
        Assert.True(voice.UsedFallback);
        Assert.Null(voice.Company);
        Assert.IsType<ProviderException>(reported);
    }

    [Fact]
    public async Task Being_stopped_is_not_a_failure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cloud = new FakeVoice("Gemini", "Google", _ => throw new OperationCanceledException(cts.Token));
        var windows = new FakeVoice("Windows", null, _ => [1]);
        var voice = new FallbackVoice(cloud, windows);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => voice.SynthesizeAsync("a", 1, cts.Token));
        Assert.False(voice.UsedFallback);
        Assert.Equal(0, windows.Calls);
    }

    // ---- cloud request shapes ----

    [Fact]
    public void Gemini_request_asks_for_audio_in_the_chosen_voice()
    {
        var body = GeminiVoice.Body(GeminiVoice.DefaultModel, "Kore", "Hello there.");
        Assert.Equal("gemini-3.8-flash-lite-tts", body["model"]!.GetValue<string>());
        Assert.Equal("user_input", body["input"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("Hello there.", body["input"]![0]!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("audio", body["response_format"]!["type"]!.GetValue<string>());
        Assert.Equal("Kore", body["generation_config"]!["speech_config"]![0]!["voice"]!.GetValue<string>());
        Assert.False(body["store"]!.GetValue<bool>());
    }

    [Fact]
    public void Gemini_audio_is_read_from_the_model_output()
    {
        var wav = Wav.FromPcm16([1, 0, 2, 0], 24000);
        var json = new JsonObject
        {
            ["steps"] = new JsonArray
            {
                new JsonObject { ["type"] = "user_input", ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = "hi" } } },
                new JsonObject
                {
                    ["type"] = "model_output",
                    ["content"] = new JsonArray { new JsonObject { ["type"] = "audio", ["mime_type"] = "audio/wav", ["data"] = Convert.ToBase64String(wav) } },
                },
            },
        }.ToJsonString();
        Assert.Equal(wav, GeminiVoice.Audio(json));
    }

    [Fact]
    public void Gemini_raw_pcm_is_wrapped_as_24khz_wav()
    {
        var json = $$"""{"steps":[{"type":"model_output","content":[{"type":"audio","mime_type":"audio/l16","data":"{{Convert.ToBase64String(new byte[] { 1, 0, 2, 0 })}}"}]}]}""";
        var wav = GeminiVoice.Audio(json);
        Assert.True(Wav.IsWav(wav));
        Assert.Equal(24000, BitConverter.ToInt32(wav, 24));
    }

    [Fact]
    public void Gemini_without_audio_says_so_in_plain_words()
    {
        var ex = Assert.Throws<ProviderException>(() => GeminiVoice.Audio("""{"steps":[{"type":"model_output","content":[{"type":"text","text":"no"}]}]}"""));
        Assert.Contains("no audio", ex.Message);
    }

    [Fact]
    public void Groq_request_uses_orpheus_wav_and_at_most_200_characters()
    {
        var body = GroqVoice.Body("troy", new string('a', 250));
        Assert.Equal("canopylabs/orpheus-v1-english", body["model"]!.GetValue<string>());
        Assert.Equal("troy", body["voice"]!.GetValue<string>());
        Assert.Equal("wav", body["response_format"]!.GetValue<string>());
        Assert.Equal(200, body["input"]!.GetValue<string>().Length);
        Assert.Equal(200, new GroqVoice("troy", new MemoryKeyStore()).MaxChars);
    }

    [Fact]
    public void Float_samples_become_16_bit_wav()
    {
        var wav = Wav.FromFloat([0f, 1f, -1f, 2f], 44100);
        Assert.True(Wav.IsWav(wav));
        Assert.Equal(44100, BitConverter.ToInt32(wav, 24));
        Assert.Equal(32767, BitConverter.ToInt16(wav, 46));
        Assert.Equal(-32767, BitConverter.ToInt16(wav, 48));
        Assert.Equal(32767, BitConverter.ToInt16(wav, 50)); // clipped, not wrapped
    }
}

public class VoiceCatalogueTests
{
    private sealed class Keys(params string[] saved) : IKeyStore
    {
        public string? Get(string keyName) => saved.Contains(keyName) ? "key" : null;
        public void Set(string keyName, string value) { }
        public void Remove(string keyName) { }
    }

    private static readonly string[] WindowsVoices = ["Microsoft Zira", "Microsoft David"];

    [Theory]
    [InlineData(null, VoiceEngine.Windows, null)]
    [InlineData("", VoiceEngine.Windows, null)]
    [InlineData("Microsoft Zira", VoiceEngine.Windows, "Microsoft Zira")]
    [InlineData("gemini:Kore", VoiceEngine.Gemini, "Kore")]
    [InlineData("groq:troy", VoiceEngine.Groq, "troy")]
    [InlineData("GROQ:troy", VoiceEngine.Groq, "troy")]
    [InlineData("supertonic:F1", VoiceEngine.Supertonic, "F1")]
    public void Settings_values_parse_and_older_windows_names_still_work(string? setting, VoiceEngine engine, string? name)
    {
        var id = VoiceId.Parse(setting);
        Assert.Equal(engine, id.Engine);
        Assert.Equal(name, id.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Microsoft Zira")]
    [InlineData("gemini:Kore")]
    [InlineData("groq:troy")]
    [InlineData("supertonic:M3")]
    public void Settings_values_round_trip(string? setting) => Assert.Equal(setting, VoiceId.Parse(setting).Setting);

    [Fact]
    public void The_voice_setting_survives_saving_and_loading()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skyfall-voice-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path);
            store.Update(s => s.Voice = "gemini:Kore");
            Assert.Equal("gemini:Kore", new SettingsStore(path).Current.Voice);
            Assert.Null(new SkyfallSettings().Voice); // Windows' default voice is the default
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Only_windows_voices_are_offered_without_keys()
    {
        var options = VoiceCatalogue.Options(WindowsVoices, new Keys(), false, null);
        Assert.Equal([null, "Microsoft Zira", "Microsoft David"], options.Select(o => o.Setting));
        Assert.Equal("Windows default", options[0].Label);
    }

    [Fact]
    public void Cloud_voices_appear_with_their_key()
    {
        var gemini = VoiceCatalogue.Options(WindowsVoices, new Keys("GEMINI_API_KEY"), false, null);
        Assert.Contains(gemini, o => o.Setting == "gemini:Kore" && o.Label == "Gemini · Kore, firm");
        Assert.DoesNotContain(gemini, o => o.Setting?.StartsWith("groq:") == true);
        Assert.Equal(3 + VoiceCatalogue.Gemini.Count, gemini.Count);

        var both = VoiceCatalogue.Options(WindowsVoices, new Keys("GEMINI_API_KEY", "GROQ_API_KEY"), false, null);
        Assert.Contains(both, o => o.Setting == "groq:troy" && o.Label == "Groq · Troy, male");
        Assert.Equal(both.Count, both.Select(o => o.Setting).Distinct().Count());
    }

    [Fact]
    public void A_chosen_voice_that_is_no_longer_offered_stays_visible_as_unavailable()
    {
        var options = VoiceCatalogue.Options(WindowsVoices, new Keys(), false, "gemini:Kore");
        Assert.Equal("Gemini · Kore (not available)", options[^1].Label);
        Assert.Equal("gemini:Kore", options[^1].Setting);
    }

    [Fact]
    public void Windows_voices_are_always_picked_as_they_are()
    {
        var pick = VoiceCatalogue.Pick("Microsoft Zira", new Keys(), _ => false, false);
        Assert.Equal(new VoiceId(VoiceEngine.Windows, "Microsoft Zira"), pick.Voice);
        Assert.Null(pick.Company);
        Assert.Null(pick.Problem);
        Assert.Equal(VoiceId.WindowsDefault, VoiceCatalogue.Pick(null, new Keys(), _ => false, false).Voice);
    }

    [Theory]
    [InlineData("gemini:Kore", "GEMINI_API_KEY", "Google")]
    [InlineData("groq:troy", "GROQ_API_KEY", "Groq")]
    public void A_cloud_voice_needs_its_key_and_consent(string setting, string key, string company)
    {
        var noKey = VoiceCatalogue.Pick(setting, new Keys(), _ => true, false);
        Assert.Equal(VoiceId.WindowsDefault, noKey.Voice);
        Assert.Contains("key", noKey.Problem);

        var noConsent = VoiceCatalogue.Pick(setting, new Keys(key), _ => false, false);
        Assert.Equal(VoiceId.WindowsDefault, noConsent.Voice);
        Assert.Null(noConsent.Company);
        Assert.Contains($"Agree to share with {company}", noConsent.Problem);

        var ok = VoiceCatalogue.Pick(setting, new Keys(key), c => c == company, false);
        Assert.Equal(VoiceId.Parse(setting), ok.Voice);
        Assert.Equal(company, ok.Company);
        Assert.Null(ok.Problem);
    }

    [Fact]
    public void Voice_names_are_matched_without_case_and_unknown_ones_fall_back()
    {
        Assert.Equal("Kore", VoiceCatalogue.Pick("gemini:kore", new Keys("GEMINI_API_KEY"), _ => true, false).Voice.Name);
        var unknown = VoiceCatalogue.Pick("gemini:Nobody", new Keys("GEMINI_API_KEY"), _ => true, false);
        Assert.Equal(VoiceId.WindowsDefault, unknown.Voice);
        Assert.Contains("isn't offered", unknown.Problem);
    }

    [Theory]
    [InlineData("Microsoft Zira", null)]
    [InlineData("gemini:Kore", "Google")]
    [InlineData("groq:troy", "Groq")]
    [InlineData("supertonic:F1", null)]
    public void Company_of_a_voice(string setting, string? company) => Assert.Equal(company, VoiceCatalogue.CompanyOf(VoiceId.Parse(setting)));

    // ---- Supertonic, on this PC ----

    [Fact]
    public void Supertonic_voices_appear_once_downloaded_and_need_no_key_or_consent()
    {
        Assert.DoesNotContain(VoiceCatalogue.Options(WindowsVoices, new Keys(), false, null), o => o.Group == "On this PC");
        var options = VoiceCatalogue.Options(WindowsVoices, new Keys(), true, null);
        Assert.Equal(10, options.Count(o => o.Group == "On this PC"));
        Assert.Contains(options, o => o.Setting == "supertonic:F1" && o.Label == "Supertonic · Female 1 (on this PC)");
        Assert.Contains(options, o => o.Setting == "supertonic:M5" && o.Label == "Supertonic · Male 5 (on this PC)");

        var pick = VoiceCatalogue.Pick("supertonic:f2", new Keys(), _ => false, true);
        Assert.Equal(new VoiceId(VoiceEngine.Supertonic, "F2"), pick.Voice);
        Assert.Null(pick.Company);
        Assert.Null(pick.Problem);
    }

    [Fact]
    public void Supertonic_not_downloaded_or_unknown_falls_back_to_windows()
    {
        var missing = VoiceCatalogue.Pick("supertonic:F1", new Keys(), _ => true, false);
        Assert.Equal(VoiceId.WindowsDefault, missing.Voice);
        Assert.Contains("isn't downloaded", missing.Problem);
        Assert.Equal(VoiceId.WindowsDefault, VoiceCatalogue.Pick("supertonic:X9", new Keys(), _ => true, true).Voice);
    }

    [Fact]
    public void Supertonic_is_a_voice_model_never_a_speech_to_text_model()
    {
        var m = VoiceModels.Supertonic;
        Assert.Equal(SpeechModelKind.Supertonic, m.Kind);
        Assert.DoesNotContain(m, SpeechModels.All);
        Assert.Null(SpeechModels.Find(m.Id));
        Assert.Equal(7, m.Files.Count);
        Assert.All(m.Files, f =>
        {
            Assert.Matches("^https://huggingface.co/csukuangfj2/sherpa-onnx-supertonic-3-tts-int8-2026-05-11/resolve/[0-9a-f]{40}/" + System.Text.RegularExpressions.Regex.Escape(f.Name) + "$", f.Url);
            Assert.Matches("^[0-9a-f]{64}$", f.Sha256);
            Assert.True(f.Bytes > 0);
        });
        Assert.InRange(m.Bytes, 140_000_000, 150_000_000);
        Assert.Equal("145 MB", m.Size);
        Assert.Equal(Path.Combine("supertonic-3", "voice.bin"), m.RelativePath(m.Files[^1]));
    }

    [Theory]
    [InlineData("fr", "en-US", "fr")]
    [InlineData("auto", "de-DE", "de")]
    [InlineData("auto", "zh-CN", "en")]
    [InlineData("ta", "ko-KR", "ko")]
    [InlineData(null, "en-GB", "en")]
    public void Supertonic_speaks_the_speech_language_else_the_windows_language_else_english(string? setting, string ui, string expected) =>
        Assert.Equal(expected, VoiceModels.SupertonicLanguage(setting, new System.Globalization.CultureInfo(ui)));
}

public class KeyUsesTests
{
    [Fact]
    public void Each_key_says_what_it_is_used_for()
    {
        Assert.Equal("Used for planning.", KeyUses.Sentence(Vendors.Anthropic));
        Assert.Equal("Used for planning and speech-to-text.", KeyUses.Sentence(Vendors.OpenAI));
        Assert.Equal("Used for planning, speech-to-text and spoken replies.", KeyUses.Sentence(Vendors.Gemini));
        Assert.Equal("Used for speech-to-text and spoken replies.", KeyUses.Sentence(Vendors.Groq));
        Assert.Equal("Used for planning.", KeyUses.Sentence(Vendors.OpenRouter));
    }

    [Fact]
    public void Only_groq_is_voice_only()
    {
        var voiceOnly = Vendors.All.Where(v => v.KeyName is not null && KeyUses.IsVoiceOnly(v)).ToList();
        Assert.Equal([Vendors.Groq], voiceOnly);
        Assert.All(Vendors.Planners, v => Assert.False(KeyUses.IsVoiceOnly(v)));
    }

    [Fact]
    public void Voices_that_need_a_key_match_the_keys_that_say_spoken_replies()
    {
        Assert.Contains(KeyUses.SpokenReplies, KeyUses.For(Vendors.Gemini));
        Assert.Contains(KeyUses.SpokenReplies, KeyUses.For(Vendors.Groq));
        Assert.DoesNotContain(KeyUses.SpokenReplies, KeyUses.For(Vendors.OpenAI)); // its TTS endpoint is being shut down
    }
}
