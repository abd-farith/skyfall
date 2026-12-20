using System.Windows;
using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Safety;
using Skyfall.Core.Screen;
using Skyfall.Core.Voice;
using Skyfall.Windows.Actions;
using Skyfall.Windows.Input;
using Skyfall.Windows.Platform;
using Skyfall.Windows.Screen;
using Skyfall.Windows.Voice;

namespace Skyfall.App.Services;

/// <summary>Does nothing; used for modes that never act (Dry run, Guide) — the runner never calls it to act.</summary>
internal sealed class NoExecutor : IExecutor
{
    public Task<ExecResult> ExecuteAsync(Command command, ExecContext context, CancellationToken ct) =>
        Task.FromResult(ExecResult.Fail("This mode never acts"));
    public void ReleaseAll() { }
}

/// <summary>
/// Everything behind the windows: settings and stores, the agent and its executors, the input
/// monitor, the microphone and the speaker. The UI talks to Skyfall only through this class.
/// </summary>
public sealed class Engine : IDisposable
{
    public SettingsStore Settings { get; }
    public CredentialKeyStore Keys { get; } = new();
    public HistoryStore History { get; }
    public MemoryStore Memory { get; } = new();
    public AppNotesStore AppNotes { get; } = new();
    public AgentEventHub Hub { get; } = new();
    public InputMonitor Monitor { get; }
    public ForegroundTracker Foreground { get; }
    public ScreenSource Screen { get; }
    public Microphone Microphone { get; } = new();
    public Speaker Speaker { get; } = new();

    /// <summary>On-device speech model downloads (they continue while windows open and close).</summary>
    public ModelDownloads Downloads { get; }

    private readonly UiaReader _uia = new();
    private readonly AppLauncher _launcher = new();
    private readonly InputDriver _input = new();
    private readonly BackgroundExecutor _background;
    private readonly DriveExecutor _drive;
    private readonly AgentRunner _runner;
    private readonly ProviderFactory _providers;
    private ILocalSpeech? _local;
    private AgentMode _runningMode;

    private readonly TakeoverGuard _takeover = new();
    private readonly TargetLock _target = new();

    /// <summary>The app the running request is locked to (null when not locked, e.g. Drive).</summary>
    public nint? LockedTarget => _target.Locked;

    /// <summary>The app the latest request worked in, also after it finished.</summary>
    public nint LastTarget => _target.Last;

    /// <summary>
    /// Passes approval requests to the card, and while one is open (and for a moment after it's
    /// answered, while the hand comes back) the mouse and keyboard don't count as taking over.
    /// </summary>
    private sealed class AskingBroker(IConfirmationBroker inner, Engine engine) : IConfirmationBroker
    {
        public async Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
        {
            engine._takeover.BeginAsking();
            try
            {
                return await inner.ConfirmAsync(request, ct).ConfigureAwait(false);
            }
            finally
            {
                engine._takeover.EndAsking(DateTimeOffset.UtcNow);
            }
        }
    }

    public Engine(IConfirmationBroker broker)
    {
        SkyfallPaths.Ensure();
        Settings = new SettingsStore();
        Downloads = new ModelDownloads(this);
        History = new HistoryStore();
        Monitor = new InputMonitor { Tolerance = Settings.Current.Tolerance };
        Monitor.SetTalkShortcut(Settings.Current.TalkShortcut);
        Foreground = new ForegroundTracker();
        // A request stays in the app it started in for its whole run, whatever you switch to and whatever it opens (Drive excepted).
        Screen = new ScreenSource(_uia, () => _target.Locked is { } locked ? WindowFacts.Describe(locked) : Foreground.Target, () => Settings.Current)
        {
            TargetLocked = () => _target.Locked is not null,
        };
        _background = new BackgroundExecutor(Screen, _launcher, () => Settings.Current.Share == ShareScope.OneApp);
        _drive = new DriveExecutor(Screen, _launcher, _input, () => Settings.Current.Share == ShareScope.OneApp);
        _providers = new ProviderFactory(Keys, vendor => Settings.Current.BaseUrlFor(vendor));

        var decider = new SwitchingDecider(this);
        var gate = new SafetyGate(decider, new HeuristicDecider());
        _runner = new AgentRunner(Screen, ExecutorFor, new AskingBroker(broker, this), gate, decider, Hub, CreatePlanner, Settings,
            new StoredContextSource(Settings, AppNotes, Memory), BuildOptions);

        Monitor.EscapeTwice += () => Stop("Stopped: you pressed Esc twice");
        Monitor.EscapeOnce += () => Speaker.Stop();
        Monitor.UserTookOver += kind =>
        {
            // Answering an approval card means moving and clicking: that's not taking over.
            if (_takeover.Ignore(DateTimeOffset.UtcNow)) return;
            if (_runner.IsBusy && _runningMode is AgentMode.Drive or AgentMode.DryRun)
                Stop(kind == UserInputKind.Key ? "You started typing, so Skyfall stopped" : "You moved the mouse, so Skyfall stopped");
        };
        Settings.Changed += s =>
        {
            Monitor.Tolerance = s.Tolerance;
            if (Monitor.TalkShortcut != s.TalkShortcut) Monitor.SetTalkShortcut(s.TalkShortcut);
        };

        // On-device speech: reuse the GPU picked last time, remember a new pick, and load the model
        // shortly after start so the first time you talk isn't slowed by it.
        // Older installs chose the small Base model; move them to a large-v3 model once one is downloaded.
        if (SpeechModels.Find(Settings.Current.LocalSpeechModel) is { Legacy: true }
            && SpeechModels.All.FirstOrDefault(m => !m.Legacy && LocalSpeech.IsInstalled(m)) is { } better)
            Settings.Update(s => s.LocalSpeechModel = better.Id);
        LocalWhisper.GpuDevice = Settings.Current.SpeechGpuDevice;
        LocalWhisper.GpuChosen += index =>
        {
            if (Settings.Current.SpeechGpuDevice != index) Settings.Update(s => s.SpeechGpuDevice = index);
        };
        _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => WarmUpLocalSpeech(), TaskScheduler.Default);
    }

    public bool IsBusy => _runner.IsBusy;

    public event Action<TaskRequest, TaskResult>? TaskCompleted;

    // ---- models ----------------------------------------------------------------------

    public ProviderSpec PlannerSpec => Settings.Current.PlannerSpec();

    private IModelProvider CreatePlanner(PlannerTier tier) => _providers.Create(tier == PlannerTier.Fast ? FastPlannerSpec : PlannerSpec);

    /// <summary>
    /// The quick model that plans first: the vendor's fast model (Haiku for Claude). The model the user
    /// picked takes over when a task turns out to be hard. Local and single-model setups use one model.
    /// </summary>
    public ProviderSpec FastPlannerSpec
    {
        get
        {
            var planner = PlannerSpec;
            var fast = planner.Vendor.DefaultDecider;
            return planner.Vendor.IsLocal || fast.Length == 0 || fast == planner.Model ? planner : new ProviderSpec(planner.Vendor, fast);
        }
    }

    public IModelProvider CreateProvider(ProviderSpec spec) => _providers.Create(spec);

    /// <summary>The decision model in use, or null for the offline heuristics.</summary>
    public ProviderSpec? DeciderSpec()
    {
        var s = Settings.Current;
        if (s.Decider is { Length: > 0 } explicitSpec)
        {
            try { return ProviderSpec.Parse(explicitSpec); } catch (FormatException) { return null; }
        }
        var planner = PlannerSpec;
        if (planner.Vendor.IsLocal || planner.Vendor.DefaultDecider.Length == 0) return null;
        if (planner.Vendor.KeyName is { } k && Keys.Get(k) is null) return null;
        return new ProviderSpec(planner.Vendor, planner.Vendor.DefaultDecider);
    }

    private sealed class SwitchingDecider(Engine engine) : IDecider
    {
        private readonly HeuristicDecider _offline = new();
        private (string Spec, IDecider Decider)? _cached;

        private IDecider Current()
        {
            if (engine.DeciderSpec() is not { } spec) return _offline;
            if (spec.Vendor.Company is { } c && !engine.Settings.HasConsent(c)) return _offline;
            var key = spec.ToString();
            if (_cached is { } cached && cached.Spec == key) return cached.Decider;
            var d = new ModelDecider(engine._providers.Create(spec));
            _cached = (key, d);
            return d;
        }

        public string Name => Current().Name;
        public Task<double> RiskAsync(RiskQuestion q, CancellationToken ct) => Current().RiskAsync(q, ct);
        public Task<double> StepDoneAsync(DoneQuestion q, CancellationToken ct) => Current().StepDoneAsync(q, ct);
    }

    private AgentOptions BuildOptions()
    {
        var s = Settings.Current;
        return new AgentOptions
        {
            ConfirmationsEnabled = s.ConfirmationsEnabled,
            ConfirmCountdown = TimeSpan.FromSeconds(Math.Clamp(s.ConfirmSeconds, 5, 120)),
            DriveHandoff = s.AllowDrive,
            ComputerFacts = Skyfall.Windows.Platform.ComputerFacts.Text,
            Effort = s.Effort,
            VerifyDone = s.VerifyDone,
            PrivateApp = s.Share == ShareScope.OneApp,
        };
    }

    private IExecutor ExecutorFor(AgentMode mode) => mode switch
    {
        AgentMode.Background => _background,
        AgentMode.Drive => _drive,
        _ => new NoExecutor(),
    };

    /// <summary>Companies that would receive data with the current settings (model, decision model, voice).</summary>
    public IReadOnlyList<string> Recipients()
    {
        var list = Settings.RecipientsFor(Settings.Current).ToList();
        if (DeciderSpec()?.Vendor.Company is { } d && !list.Contains(d)) list.Add(d);
        if (SpeechEngineChoice().Engine?.Company is { } v && !list.Contains(v)) list.Add(v);
        if (ReplyVoiceCompany() is { } r && !list.Contains(r)) list.Add(r);
        return list;
    }

    public IReadOnlyList<string> MissingConsent() => Recipients().Where(c => !Settings.HasConsent(c)).ToList();

    // ---- running tasks ---------------------------------------------------------------

    public async Task<TaskResult> RunAsync(string text, AgentMode mode, RequestOrigin origin = RequestOrigin.User,
        ScreenRect? region = null, IReadOnlyList<string>? lines = null, string? conversation = null)
    {
        if (mode == AgentMode.Drive && !Settings.Current.AllowDrive)
            return new TaskResult(TaskOutcome.NeedsYou, "Drive mode is off. Turn it on to let Skyfall use your mouse and keyboard.", [], TimeSpan.Zero);

        WarmUpReplyVoice();
        var request = new TaskRequest(text, mode, origin, Displays.Cursor(), conversation, region, lines);
        var started = DateTimeOffset.Now;
        _runningMode = mode;
        _target.Begin(Foreground.LastExternal, locked: mode != AgentMode.Drive);
        Monitor.WatchForTakeover = mode is AgentMode.Drive or AgentMode.DryRun;
        TaskResult result;
        try
        {
            result = await Task.Run(() => _runner.RunAsync(request)).ConfigureAwait(false);
        }
        finally
        {
            Monitor.WatchForTakeover = false;
            _target.End();
        }

        var provider = lines is not null ? "direct" : result.Steps.Count == 0 && result.Outcome == TaskOutcome.NeedsYou ? PlannerSpec.ToString() : PlannerSpec.ToString();
        if (Settings.Current.RememberHistory && result.Outcome != TaskOutcome.Refused)
        {
            try { History.Save(TaskRecord.From(request, provider, result, started)); } catch { /* history is a convenience */ }
        }
        if (result.Trace is { } trace) Skyfall.App.App.Log($"task {result.Outcome}: {trace}");
        TaskCompleted?.Invoke(request, result);
        return result;
    }

    private long _lastPrewarm;

    /// <summary>
    /// Called when the shortcut is pressed: reads the target app's screen and controls in the background
    /// so the request's first look can reuse them (browsers also build their accessibility tree on first
    /// ask, which is slow). Does nothing while a task runs or if it ran in the last two seconds.
    /// </summary>
    public void Prewarm()
    {
        if (IsBusy) return;
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastPrewarm) < 2000) return;
        Interlocked.Exchange(ref _lastPrewarm, now);
        _ = Task.Run(async () =>
        {
            try { await Screen.SnapshotAsync(new SnapshotOptions(), CancellationToken.None).ConfigureAwait(false); }
            catch { /* only a head start */ }
        });
    }

    public void Stop(string reason)
    {
        _runner.Stop(reason);
        _input.ReleaseAll();
        Speaker.Stop();
    }

    /// <summary>
    /// Speaks a reply out loud when spoken replies are on. Called by the shell right after the text is on
    /// screen, so the voice never starts before the words appear.
    /// </summary>
    public void Speak(string text) => Speak(text, evenIfOff: false);

    /// <summary>Speaks with the chosen voice; <paramref name="evenIfOff"/> for "Play a sample" in Settings.</summary>
    public void Speak(string text, bool evenIfOff)
    {
        if ((!Settings.Current.SpeakReplies && !evenIfOff) || string.IsNullOrWhiteSpace(text)) return;
        var pick = ReplyVoice();
        if (pick.Problem is { } problem) Skyfall.App.App.Log($"spoken reply: {problem}");
        var windows = new WindowsVoice(null);
        var voice = pick.Voice.Engine == VoiceEngine.Windows
            ? (ITextToSpeech)new WindowsVoice(pick.Voice.Name)
            : new FallbackVoice(ReplyVoiceEngine(pick.Voice), windows,
                ex => Skyfall.App.App.Log($"spoken reply: {VoiceCatalogue.Label(pick.Voice)} failed, using Windows' voice: {Skyfall.Core.Providers.Http.Scrub(ex.Message)}"));
        _ = Speaker.SpeakAsync(text, voice, SpokenReply.Speed(Settings.Current.SpeechRate),
            ex => Skyfall.App.App.Log($"spoken reply failed: {ex.Message}"));
    }

    /// <summary>The voice replies are spoken with now, and why it fell back to Windows' voice, if it did.</summary>
    public VoicePick ReplyVoice() => VoiceCatalogue.Pick(Settings.Current.Voice, Keys, Settings.HasConsent, SupertonicVoice.IsInstalled());

    /// <summary>The company the chosen reply voice sends text to (when its key is saved and replies are spoken), for the consent bar.</summary>
    public string? ReplyVoiceCompany()
    {
        if (!Settings.Current.SpeakReplies) return null;
        var id = VoiceId.Parse(Settings.Current.Voice);
        return VoiceCatalogue.CompanyOf(id) is { } c && VoiceCatalogue.Pick(Settings.Current.Voice, Keys, _ => true, false).Company == c ? c : null;
    }

    private SupertonicVoice? _supertonic;

    private SupertonicVoice Supertonic() => _supertonic ??= new SupertonicVoice(() => Settings.Current.SpeechLanguage);

    /// <summary>Loads the on-device voice while a request runs, so its reply isn't held up by loading.</summary>
    public void WarmUpReplyVoice()
    {
        if (Settings.Current.SpeakReplies && ReplyVoice().Voice.Engine == VoiceEngine.Supertonic) _ = Supertonic().WarmUpAsync();
    }

    /// <summary>A Supertonic download finished: speak with it, unless another non-Windows voice is already chosen.</summary>
    public void UseSupertonic()
    {
        if (VoiceId.Parse(Settings.Current.Voice).Engine == VoiceEngine.Windows)
            Settings.Update(s => s.Voice = new VoiceId(VoiceEngine.Supertonic, VoiceModels.SupertonicVoices[0]).Setting);
    }

    /// <summary>Frees the on-device voice before its files are removed.</summary>
    public void ResetSupertonic()
    {
        _supertonic?.Dispose();
        _supertonic = null;
    }

    private ITextToSpeech ReplyVoiceEngine(VoiceId id) => id.Engine switch
    {
        VoiceEngine.Supertonic => VoiceWithName(Supertonic(), id.Name!),
        VoiceEngine.Gemini => new GeminiVoice(id.Name!, Keys),
        VoiceEngine.Groq => new GroqVoice(id.Name!, Keys),
        _ => new WindowsVoice(null),
    };

    private static SupertonicVoice VoiceWithName(SupertonicVoice v, string name)
    {
        v.Voice = name;
        return v;
    }

    // ---- voice -----------------------------------------------------------------------

    public SpeechChoice.Choice SpeechEngineChoice() =>
        SpeechChoice.Pick(Settings.Current, Keys, () => _local ??= LocalSpeech.TryLoad(Settings.Current.LocalSpeechModel));

    public void ResetLocalSpeech()
    {
        _local?.Dispose();
        _local = null;
    }

    /// <summary>Use this downloaded model for voice from now on (and load it in the background).</summary>
    public void UseLocalModel(string id)
    {
        Settings.Update(s =>
        {
            s.LocalSpeechModel = id;
            if (s.Speech is SpeechEngine.Off or SpeechEngine.Cloud) s.Speech = SpeechEngine.Auto;
        });
        ResetLocalSpeech();
        WarmUpLocalSpeech();
    }

    /// <summary>Loads the on-device model if voice will use it. Safe to call any time.</summary>
    public void WarmUpLocalSpeech()
    {
        try
        {
            if (SpeechEngineChoice().Engine is ILocalSpeech local) _ = local.WarmUpAsync();
        }
        catch { /* best effort */ }
    }

    /// <summary>The on-device model voice will use, if one is downloaded.</summary>
    public SpeechModel? ActiveLocalModel =>
        (_local ??= LocalSpeech.TryLoad(Settings.Current.LocalSpeechModel))?.Current;

    /// <summary>What the on-device model runs on, once it has loaded.</summary>
    public string? LocalAccelerator => _local?.Accelerator;

    /// <summary>Opens the microphone. Returns a problem in plain words, or null.</summary>
    public string? StartListening()
    {
        Speaker.Stop();
        var choice = SpeechEngineChoice();
        if (choice.Engine is null) return choice.Problem;
        if (choice.Engine.Company is { } c && !Settings.HasConsent(c))
            return $"Voice goes to {c} for transcription. Open Skyfall and accept sharing with {c} first.";
        // Load the on-device model while the user is still speaking, so the first clip isn't slowed by it.
        if (choice.Engine is ILocalSpeech local) _ = local.WarmUpAsync();
        try
        {
            Microphone.Start(Settings.Current.Microphone);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private Task<string>? _interim;

    /// <summary>The longest clip previewed when on-device speech runs on the processor.</summary>
    private static readonly TimeSpan CpuPreviewLimit = TimeSpan.FromSeconds(12);

    /// <summary>
    /// The words said so far, while still listening, for showing them as you speak. On-device speech only
    /// (it never sends audio out just for a preview); null when there's nothing new to show or a preview is
    /// still being worked out.
    /// </summary>
    public async Task<string?> InterimTranscriptAsync()
    {
        if (!Microphone.IsRecording || _interim is { IsCompleted: false }) return null;
        if (SpeechEngineChoice().Engine is not ILocalSpeech local) return null;
        var clip = Microphone.Peek();
        if (clip is null || clip.Duration < TimeSpan.FromMilliseconds(800) || clip.Peak() < Skyfall.Core.Voice.AudioClip.SilencePeak) return null;
        // On the processor, previewing a long clip takes long enough to hold up the final transcript (which waits
        // for it), so previews stop there and the words shown so far stay until you let go.
        if (local.Accelerator == "CPU" && clip.Duration > CpuPreviewLimit) return null;
        clip = clip.Louder();
        var task = Task.Run(() => local.TranscribeAsync(clip, Settings.Current.SpeechLanguage, CancellationToken.None));
        _interim = task;
        try
        {
            var words = (await task.ConfigureAwait(false)).Trim();
            return Skyfall.Core.Voice.SpeechFilter.IsLikelyNoise(words) ? null : words;
        }
        catch { return null; }
    }

    /// <summary>Closes the microphone and turns the clip into text. Empty text means nothing was said.</summary>
    public async Task<(string Text, string? Problem)> FinishListeningAsync()
    {
        var clip = Microphone.Stop();
        // Let a preview that's still running finish first, so the final transcript doesn't wait behind it on the GPU.
        if (_interim is { } preview)
        {
            try { await preview.ConfigureAwait(false); } catch { /* only a preview */ }
        }
        return await TranscribeAsync(clip).ConfigureAwait(false);
    }

    /// <summary>Opens the microphone again straight away (live mode starts a new phrase).</summary>
    public void RestartMicrophone()
    {
        Microphone.Stop();
        Microphone.Start(Settings.Current.Microphone);
    }

    /// <summary>Turns a recorded clip into text. Empty text means nothing was said.</summary>
    public async Task<(string Text, string? Problem)> TranscribeAsync(Skyfall.Core.Voice.AudioClip? clip)
    {
        if (clip is null || clip.Duration < TimeSpan.FromMilliseconds(250)) return ("", null);
        if (clip.Peak() < Skyfall.Core.Voice.AudioClip.SilencePeak) return ("", "I didn't hear anything. Check the microphone in Settings › Voice.");
        clip = clip.Louder(); // quiet microphones: raise the volume so speech recognition hears it clearly
        var engine = SpeechEngineChoice().Engine;
        if (engine is null) return ("", "No speech recognition is set up.");
        try
        {
            var text = (await Task.Run(() => engine.TranscribeAsync(clip, Settings.Current.SpeechLanguage, CancellationToken.None)).ConfigureAwait(false)).Trim();
            // Noise turned into words ("Thank you.", "you") is not something you said.
            return Skyfall.Core.Voice.SpeechFilter.IsLikelyNoise(text) ? ("", null) : (text, null);
        }
        catch (Exception ex)
        {
            return ("", "Speech recognition failed: " + Http.Scrub(ex.Message));
        }
    }

    public void Dispose()
    {
        Stop("Skyfall is closing");
        Downloads.CancelAll();
        Monitor.Dispose();
        Foreground.Dispose();
        Microphone.Dispose();
        Speaker.Dispose();
        _supertonic?.Dispose();
        _local?.Dispose();
        _uia.Dispose();
        History.Dispose();
    }
}
