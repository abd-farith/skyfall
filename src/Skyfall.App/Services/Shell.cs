using System.Windows;
using System.Windows.Controls;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Skyfall.App.Views;
using Skyfall.Core.Agent;
using Skyfall.Core.Screen;
using Skyfall.Core.Voice;
using Frame = Skyfall.Core.Screen.Frame;
using Skyfall.Windows.Platform;
using Skyfall.Windows.Voice;

namespace Skyfall.App.Services;

/// <summary>
/// The app's shell: tray icon, palette, companion, ink, approval cards, voice, and the other
/// windows. Routes the agent's events to whatever shows them.
/// </summary>
public sealed class Shell : IDisposable
{
    private readonly Application _app;
    private readonly ConfirmPresenter _confirm;
    private Engine _engine = null!;
    private Requests _requests = null!;
    private PaletteWindow _palette = null!;
    private CompanionWindow _companion = null!;
    private TaskbarIcon? _tray;
    private MenuItem? _updateItem;
    private readonly Updates _updates = new();
    private readonly Dictionary<nint, InkWindow> _ink = [];
    private SettingsWindow? _settings;
    private HistoryWindow? _history;
    private bool _listening;
    private CommandBar _bar = null!;
    private string? _lastAnswer;
    private bool _verified;
    private nint _overlayWindow;   // the app the drawings and the answer are about
    private AgentMode _runningMode;
    private bool _answerUnderInk;
    private InkWindow? _lastInk;   // where the latest drawing went, so the answer can be written under it
    private DateTime _lastAnswerAt;
    private ScreenPoint _anchor;
    private int _stepCount;

    public Shell(Application app)
    {
        _app = app;
        _confirm = new ConfirmPresenter(app.Dispatcher);
    }

    public Engine Engine => _engine;
    public Requests Requests => _requests;

    public void Start(bool startHidden)
    {
        _engine = new Engine(_confirm);
        _companion = new CompanionWindow(() => _engine.Settings.Current);
        // The card keeps clear of the drawings, and of the bar when it's open for a follow-up.
        // Nothing Skyfall shows covers anything else it shows: the card keeps clear of the drawings, the
        // approval pills and the bar; a pill keeps clear of the drawings and the card.
        _companion.Obstacles = () =>
        {
            var list = _ink.Values.SelectMany(w => w.Occupied(withAnswer: true)).ToList();
            if (_bar.IsVisible && Placement.Bounds(_bar) is { IsEmpty: false } b) list.Add(new Rect(b.X, b.Y, b.Width, b.Height));
            list.AddRange(_confirm.OpenBounds());
            return list;
        };
        _confirm.Avoid = () =>
        {
            var list = _ink.Values.SelectMany(w => w.Occupied(withAnswer: true)).ToList();
            if (_companion.Bounds is { IsEmpty: false } c) list.Add(c);
            return list;
        };
        _requests = new Requests(_engine);
        _palette = new PaletteWindow(_engine, this, _requests);
        _bar = new CommandBar();
        CreateTray();
        WireLive();
        StartKeepingOnTop();
        WireEvents();
        WireAmbient();

        if (!_engine.Settings.Current.OnboardingDone)
        {
            var onboarding = new OnboardingWindow(_engine, this);
            onboarding.Show();
        }
        else if (!startHidden)
        {
            // Skyfall stays out of the way: it waits in the tray until you call it.
            var shortcut = Skyfall.Core.Commands.KeyChord.TryParse(_engine.Settings.Current.TalkShortcut, out var c) ? c.Display : "the shortcut";
            Notify("Skyfall is ready", VoiceOn
                ? $"Hold {shortcut} and say what you want done, or tap it to type."
                : $"Tap {shortcut} wherever you are and type what you want done.");
        }
        if (!_engine.Monitor.Healthy)
            Notify("Skyfall can't watch the keyboard", "Esc-twice and the talk shortcut won't work. Try restarting Skyfall.");
    }

    // ---- wiring --------------------------------------------------------------------------

    private void WireEvents()
    {
        var ui = _app.Dispatcher;
        _engine.Monitor.TalkTapped += () => ui.BeginInvoke(() =>
        {
            // Double-tap: live mode on or off.
            var now = Environment.TickCount64;
            if (now - _lastTap < 450)
            {
                _lastTap = 0;
                _bar.Hide();
                ToggleLive();
                return;
            }
            _lastTap = now;
            // In live mode a single tap sends what you just said, without waiting for the pause.
            if (_live.IsOn)
            {
                _live.SendNow();
                return;
            }
            if (_listening) StopListening();
            else ToggleBar();
        });
        _engine.Monitor.TalkHoldStarted += () => ui.BeginInvoke(() =>
        {
            if (_live.IsOn) return; // already listening hands-free
            // With voice off, holding the shortcut opens the bar with a one-click way to turn it on.
            if (!VoiceOn) OfferVoice();
            else StartListening(fromHold: true);
        });
        _engine.Monitor.TalkHoldEnded += () => ui.BeginInvoke(StopListening);
        _engine.Monitor.EscapeOnce += () => ui.BeginInvoke(() =>
        {
            _confirm.CancelOpen(); // Esc means Cancel on an approval pill
            CancelListening();
            ClearInk();
            _companion.Dismiss();
        });
        _engine.Monitor.EscapeTwice += () => ui.BeginInvoke(() =>
        {
            foreach (var w in _ink.Values) w.Clear();
            _live.Stop("Live mode off");
            if (_listening) _engine.Microphone.Stop();
            _listening = false;
        });
        // Scrolling, clicking or typing changes what's under the drawings, so they go (the answer stays).
        _engine.Monitor.UserInput += _ => ui.BeginInvoke(() =>
        {
            if (_away) return; // you're working in another app: nothing under the drawings changed
            // An answer written under a highlight goes with it; the spark beside it has nothing left to say.
            if (_answerUnderInk) _companion.Dismiss();
            ClearInk();
        });
        _engine.Microphone.Level += level => ui.BeginInvoke(() =>
        {
            _companion.SetMicLevel(level);
            OnMicLevel(level);
        });
        _engine.Hub.Published += e => ui.BeginInvoke(() => OnAgentEvent(e));
        _confirm.Showing += showing => ui.BeginInvoke(() =>
        {
            // The pill says what it's waiting for; the spark only turns ember, so the two don't say it twice.
            if (showing) _companion.SetState(CompanionState.Waiting, "");
        });
        _engine.Settings.Changed += s => ui.BeginInvoke(() => LoginItem.Set(s.StartAtLogin));
        // An installed copy owns "Start with Windows": point it at the install's launcher, which survives updates.
        if (LoginItem.InstallRoot() is not null && _engine.Settings.Current.StartAtLogin) LoginItem.Set(true);
        _updates.Ready += version => ui.BeginInvoke(() =>
        {
            if (_updateItem is null) return;
            _updateItem.Header = $"Restart to update to {version}";
            _updateItem.Visibility = Visibility.Visible;
        });
        _updates.Start();
        // Drawings point at things in one app: once you switch to another, they'd point at nothing, so they go.
        // Skyfall's spark, card and drawings belong to the app a request works in. While you're in another
        // app they step aside (the request carries on; approval cards still show), and come back when you
        // return. When it finishes, the result is reported wherever you are; switching away then puts it away.
        _engine.Foreground.Changed += _ => ui.BeginInvoke(() =>
        {
            if (_engine.IsBusy && _runningMode == AgentMode.Drive) return; // Drive switches apps itself
            var app = _engine.IsBusy ? _engine.LockedTarget ?? 0 : _overlayWindow;
            if (app == 0) return;
            if (_engine.Foreground.LastExternal == app)
            {
                // Mid-task, coming back is confirmed by CheckAway after a moment: some apps jump to the front for
                // a split second when Skyfall presses or fills something in them, and that isn't you coming back.
                if (!_engine.IsBusy) SetAway(false);
                return;
            }
            if (_engine.IsBusy)
            {
                SetAway(true); // still working: stay out of sight until you come back (approval cards still show)
                return;
            }
            _overlayWindow = 0;
            ClearInk();
            _companion.Dismiss();
        });
    }

    private void OnAgentEvent(AgentEvent e)
    {
        switch (e)
        {
            // The end of a task is shown by OnTaskFinished (the answer, or the outcome): a "done" here would
            // flash a summary at the pointer just before the answer appears somewhere else.
            case StatusChanged { Status: AgentStatus.Done }:
                break;
            case StatusChanged s:
                var state = s.Status switch
                {
                    AgentStatus.Listening => CompanionState.Listening,
                    AgentStatus.Thinking => CompanionState.Thinking,
                    AgentStatus.Working => CompanionState.Working,
                    AgentStatus.WaitingForYou => CompanionState.Waiting,
                    AgentStatus.Paused => CompanionState.Paused,
                    AgentStatus.Error => CompanionState.Error,
                    AgentStatus.Done => CompanionState.Done,
                    _ => CompanionState.Idle,
                };
                _companion.SetState(state, s.Label);
                UpdateTray(s.Label);
                break;
            case StepChanged sc when sc.Step.State is StepState.Checking && sc.Step.Line.TrimStart().StartsWith("task ", StringComparison.OrdinalIgnoreCase):
                break; // checklist bookkeeping isn't a step you need to see
            case StepChanged sc when sc.Step.State is StepState.Checking:
                _stepCount = sc.Step.Index + 1;
                _companion.SetLabel(sc.Step.Description);
                break;
            case TaskVerified:
                _verified = true;
                break;
            case PlanChanged pc:
                _companion.SetPlan(pc.Steps); // the checklist, in the card
                break;
            case CompanionTarget t:
                _companion.FlyTo(t.Point);
                if (t.Label is { } label) _companion.SetLabel(label);
                break;
            case Spoken sp:
                // Shown, not spoken: a voice that starts mid-task gets cut off by the next step and then the
                // answer starts over. The answer is spoken once, when the task ends.
                _companion.Say(sp.Text);
                break;
            case InkRequested ink when _engine.Settings.Current.AllowDrawing:
                _lastInk = InkFor(ink.Frame);
                _lastInk.Draw(ink.Ink, ink.Frame, ink.Elements);
                _engine.Monitor.WatchForUserInput = true;
                break;
            case FramesHeld held:
                _companion.SetState(CompanionState.Waiting, held.Reason);
                break;
            case TaskFinished:
                UpdateTray(null);
                break;
        }
    }

    private bool _away;
    private long _lastTap;
    private LiveVoice _live = null!;

    private void WireLive()
    {
        _live = new LiveVoice(_engine, _app.Dispatcher);
        _live.Changed += (on, reason) =>
        {
            _companion.SetLive(on);
            UpdateTray(on ? "live mode, just talk" : null);
            if (on) _companion.SetState(CompanionState.Idle, "Live \u00B7 just talk, double-tap the shortcut to stop");
            else if (reason is not null) _companion.SetState(CompanionState.Paused, reason);
        };
        _live.Problem += problem => _companion.SetState(CompanionState.Error, problem);
        // Always show what live mode is doing, so it never looks like it's just listening forever.
        _live.SpeechStarted += () => { if (!_engine.IsBusy) _companion.SetState(CompanionState.Listening, "Hearing you\u2026"); };
        _live.Transcribing += () => { if (!_engine.IsBusy) _companion.SetState(CompanionState.Thinking, "Writing down what you said"); };
        _live.NothingHeard += () => { if (!_engine.IsBusy) _companion.SetState(CompanionState.Idle, "Live \u00B7 just talk"); };
        _live.Heard += text => _ = OnLiveHeardAsync(text);
    }

    /// <summary>Double-tap the shortcut, or the tray item: hands-free listening on or off.</summary>
    public void ToggleLive()
    {
        if (_live.IsOn)
        {
            _live.Stop("Live mode off");
            return;
        }
        if (!VoiceOn)
        {
            OfferVoice();
            return;
        }
        if (_listening) CancelListening();
        if (_live.Start() is { } problem) ShowBar(problem, "Voice settings", () => { _bar.Hide(); OpenSettings("voice"); });
    }

    /// <summary>A phrase said in live mode: stop, leave live mode, or a request (talking over a task replaces it).</summary>
    private async Task OnLiveHeardAsync(string text)
    {
        if (LiveVoice.IsLiveOff(text))
        {
            _live.Stop("Live mode off");
            return;
        }
        if (Skyfall.Core.Voice.SpeechChoice.IsStop(text))
        {
            _engine.Stop("You said stop");
            _companion.SetState(CompanionState.Paused, "Stopped");
            return;
        }
        if (_engine.IsBusy)
        {
            _engine.Stop("You talked over it");
            for (var i = 0; i < 60 && _engine.IsBusy; i++) await Task.Delay(50);
        }
        _anchor = Displays.Cursor();
        SubmitRequest(text, spoken: true);
    }

    /// <summary>
    /// Looks at the window really in front (the Start menu, Search, the desktop and untitled windows included,
    /// which the app-switch event doesn't report). While a Background task runs, anything other than its app
    /// means you're elsewhere: the spark, card and drawings stay hidden and still until you come back.
    /// </summary>
    private void CheckAway()
    {
        var fg = Win32Window.ForegroundRoot();
        if (fg == 0 || Win32Window.IsOwn(fg)) return; // Skyfall's own bar or card in front: not away
        if (Skyfall.Windows.Platform.ForegroundTracker.IsShellSurface(fg)) return; // the taskbar or desktop: not another app
        // Only while a request runs: once it has finished, its result is reported where you are and must stay.
        if (!_taskRunning || !_engine.IsBusy || _runningMode == AgentMode.Drive || _engine.LockedTarget is not { } app) return;
        if (fg != app)
        {
            _backTicks = 0;
            SetAway(true); // leaving hides Skyfall at once
        }
        else if (_away && ++_backTicks >= 3) SetAway(false); // back for ~1 second: really you, not an app jumping forward
    }

    private int _backTicks;
    private bool _taskRunning;

    /// <summary>You're in another app (true) or back in the request's app (false).</summary>
    private void SetAway(bool away)
    {
        if (_away == away) return;
        _away = away;
        _companion.Suspend(away);
        foreach (var w in _ink.Values) w.Suspended = away;
        _engine.Monitor.WatchForUserInput = !away && _ink.Values.Any(w => w.HasDrawings);
    }

    private void ClearInk()
    {
        _answerUnderInk = false;
        foreach (var w in _ink.Values) w.Clear();
        _engine.Monitor.WatchForUserInput = false;
    }

    private InkWindow InkFor(Frame frame)
    {
        var display = Displays.ForPoint(frame.Region.X + frame.Region.Width / 2, frame.Region.Y + frame.Region.Height / 2);
        if (!_ink.TryGetValue(display.Handle, out var w))
        {
            w = new InkWindow(display) { Suspended = _away };
            _ink[display.Handle] = w;
        }
        return w;
    }

    // ---- palette and task lifecycle ------------------------------------------------------

    /// <summary>Opens Activity: the conversation and step timeline. Only ever on request.</summary>
    public void ShowPalette() => _palette.ShowNear();

    // Nothing but the companion and the drawings: it says what it heard, shows each step as it works,
    // and writes the answer beside the pointer, where it stays until Esc or the next request.
    private void OnTaskStarting(string text, AgentMode mode, bool spoken)
    {
        _taskRunning = true;
        _stepCount = 0;
        _verified = false;
        _runningMode = mode;
        SetAway(false);
        ClearInk();
        _companion.Dismiss();
        // Activity never sits over the app Skyfall is working in; in Drive it would block the real mouse.
        if (mode == AgentMode.Drive && _palette.IsVisible && !_palette.IsActive) _palette.Hide();
        // When the wording picked a different mode ("how do I…" → Guide), say so first.
        var picked = mode != _requests.Mode ? $"{ModeNames.Of(mode)} \u00B7 " : "";
        _companion.SetState(CompanionState.Thinking, picked + (mode == AgentMode.DryRun ? "Planning \u00B7 Esc twice stops" : "Looking \u00B7 Esc twice stops"));
        // Spoken requests show what was heard, so a mishearing is caught early.
        if (spoken) _companion.SetHeard(text);
    }

    private void OnTaskFinished(string text, AgentMode mode, TaskResult result)
    {
        _taskRunning = false;
        // Talking over a running task stops it; its result mustn't replace the listening state.
        if (_listening) return;
        if (_away)
        {
            // Finished while you're in another app: report it right where you are, at your pointer.
            // The drawings point at the app you left, so they go; the result belongs to where you are now.
            ClearInk();
            SetAway(false);
            _companion.MoveToPointer();
            _overlayWindow = _engine.Foreground.LastExternal;
        }
        else _overlayWindow = _engine.LastTarget != 0 ? _engine.LastTarget : _engine.Foreground.LastExternal;
        if (result.Answer is { Length: > 0 } answer)
        {
            _lastAnswer = answer;
            _lastAnswerAt = DateTime.UtcNow;
            // Under the latest highlight when something is highlighted; otherwise beside the spark.
            var under = _lastInk is { } ink && ink.WriteBelowLatest(answer, CompanionWindow.AnswerTime(answer));
            if (under) _engine.Monitor.WatchForUserInput = true;
            _answerUnderInk = under;
            _companion.Answer(answer, writtenElsewhere: under);
            _engine.Speak(answer); // the answer is on screen now: the voice starts as it types out
            if (_verified) _companion.Landed();
            return;
        }
        _companion.SetPlan([]); // the result takes the plan's place, in full-size words
        var state = result.Outcome switch
        {
            TaskOutcome.Completed or TaskOutcome.Answered => CompanionState.Done,
            TaskOutcome.Stopped or TaskOutcome.NeedsYou => CompanionState.Paused,
            _ => CompanionState.Error,
        };
        _companion.SetState(state, result.Summary);
        if (_verified && state == CompanionState.Done) _companion.Landed(); // landed and checked
    }

    // ---- the command bar at the pointer -----------------------------------------------------

    private void WireAmbient()
    {
        _bar.SetMode(_requests.Mode);
        _bar.Submitted += OnBarSubmitted;
        _bar.IsVisibleChanged += (_, _) =>
        {
            // After the current UI work: a submitted request has started by then and keeps the spark.
            if (!_bar.IsVisible)
                _app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                {
                    if (!_bar.IsVisible && !_engine.IsBusy && !_listening) _companion.Disappear();
                });
        };
        _bar.ModeChosen += ChooseMode;
        _bar.ModeCycled += step => ChooseMode(_requests.Next(step));
        // The mic hands over to voice: the bar closes and listening happens at the pointer, never both at once.
        _bar.MicClicked += () =>
        {
            if (_live.IsOn)
            {
                _bar.SetHint("Live mode is on: just talk. Double-tap the shortcut to turn it off.");
                return;
            }
            if (!VoiceOn) OfferVoice();
            else StartListening(fromHold: false);
        };
        _requests.ModeChanged += _bar.SetMode;
        _requests.Starting += OnTaskStarting;
        _requests.Finished += OnTaskFinished;
    }

    private void ChooseMode(AgentMode mode)
    {
        if (!_requests.SetMode(mode))
        {
            _bar.SetHint("Drive uses your real mouse and keyboard. Move the mouse or press Esc twice to take back control.", "Allow Drive", () =>
            {
                _requests.AllowDrive();
                ChooseMode(AgentMode.Drive);
            });
            return;
        }
        _bar.SetHint(ModeNames.Explain(mode));
    }

    public void ToggleBar()
    {
        if (_bar.IsVisible && _bar.IsActive) _bar.Hide();
        else ShowBar();
    }

    private bool VoiceOn => _engine.Settings.Current.Speech != Skyfall.Core.Data.SpeechEngine.Off;

    private string ShortcutText =>
        Skyfall.Core.Commands.KeyChord.TryParse(_engine.Settings.Current.TalkShortcut, out var c) ? c.Display : "the shortcut";

    /// <summary>Opens the bar at the pointer, with a hint about anything that would stop a request.</summary>
    public void ShowBar(string? hint = null, string? action = null, Action? onAction = null)
    {
        if (_listening) CancelListening(); // the bar and listening never show together
        _engine.Prewarm();
        if (!_engine.IsBusy) _companion.Appear();
        if (!_bar.IsVisible) _anchor = Displays.Cursor();
        _bar.SetMode(_requests.Mode);
        _bar.SetRecall(_requests.Recall);
        _bar.SetTalkShortcut(ShortcutText, VoiceOn);
        if (hint is not null) _bar.SetHint(hint, action, onAction);
        else if (_engine.IsBusy) _bar.SetHint("Skyfall is working on something. Press Esc twice to stop it.");
        else if (_lastAnswer is { } last && DateTime.UtcNow - _lastAnswerAt < TimeSpan.FromMinutes(5))
            _bar.SetHint("Ask a follow-up, or keep the last answer.", "Copy answer", () =>
            {
                try { Clipboard.SetText(last); } catch { /* clipboard busy */ }
                _bar.SetHint("Copied.");
            });
        else if (_engine.PlannerSpec.Vendor.KeyName is { } key && _engine.Keys.Get(key) is null)
            _bar.SetHint($"No {_engine.PlannerSpec.Vendor.DisplayName} key yet: only quick commands like \"scroll down\" work.", "Add key", () => { _bar.Hide(); OpenSettings("models"); });
        else _bar.SetHint(null);
        _bar.ShowAt(_anchor);
    }

    private void OnBarSubmitted(string text) => SubmitRequest(text, spoken: false);

    /// <summary>Runs a typed or spoken request, or says in the bar what has to happen first.</summary>
    private void SubmitRequest(string text, bool spoken)
    {
        if (spoken) _companion.SetState(CompanionState.Hidden);
        if (_engine.IsBusy)
        {
            ShowBar("Skyfall is still working. Press Esc twice to stop it first.");
            _bar.Reject();
            return;
        }
        if (_requests.ConsentNeeded(text) is { Count: > 0 } missing)
        {
            if (!_bar.IsVisible) ShowBar();
            _bar.ShowAt(_anchor, text);
            _bar.SetHint(_requests.ConsentSentence(missing), "I agree", () =>
            {
                _requests.Agree(missing);
                SubmitRequest(text, spoken);
            });
            _bar.Reject();
            return;
        }
        if (_bar.IsVisible) _bar.Accept();
        // Give the app you were in its focus back before Skyfall starts working in it.
        if (_engine.Foreground.LastExternal is var target and not 0) Win32Window.Activate(target);
        _ = _requests.RunAsync(text, spoken);
    }

    /// <summary>Voice is off: offer to turn it on right here, downloading the on-device model if needed.</summary>
    private void OfferVoice()
    {
        var model = SpeechModels.Recommended(_engine.Settings.Current.SpeechLanguage);
        var installed = SpeechModels.All.FirstOrDefault(LocalSpeech.IsInstalled);
        if (_engine.Downloads.Running(model) is { } job)
        {
            ShowBar($"Getting the speech model ready ({job.Progress:P0}). You can type meanwhile.");
            return;
        }
        var message = installed is not null
            ? "Talk to Skyfall instead of typing: hold the shortcut, speak, let go."
            : $"Talk to Skyfall instead of typing. {model.Name} runs on this PC ({model.Size} download, nothing leaves your PC).";
        ShowBar(message, "Turn on voice", () =>
        {
            if (installed is not null)
            {
                _engine.UseLocalModel(installed.Id);
                _bar.SetTalkShortcut(ShortcutText, true);
                _bar.SetHint($"Voice is on. Hold {ShortcutText} and speak, or click the mic.");
            }
            else
            {
                _engine.Downloads.Start(model);
                _bar.SetHint("Downloading the speech model in the background. Voice turns on by itself when it's done.");
            }
        });
    }

    // ---- voice ---------------------------------------------------------------------------

    public void ToggleListening()
    {
        if (_listening) StopListening();
        else if (!VoiceOn) OfferVoice();
        else StartListening(fromHold: false);
    }

    private void StartListening(bool fromHold)
    {
        if (_listening) return;
        if (_engine.IsBusy) _engine.Stop("Stopped so you can talk");
        _engine.Prewarm();
        // Typing and talking never show at once: talking closes the bar and gives the app its focus back.
        if (_bar.IsVisible)
        {
            _bar.Hide();
            if (_engine.Foreground.LastExternal is var app and not 0) Win32Window.Activate(app);
        }
        else _anchor = Displays.Cursor();
        if (_engine.SpeechEngineChoice().Engine?.Company is { } company && !_engine.Settings.HasConsent(company))
        {
            ShowBar(_requests.ConsentSentence([company]), "I agree", () =>
            {
                _requests.Agree([company]);
                _bar.SetHint($"Thanks. Hold {ShortcutText} or click the mic to talk.");
            });
            return;
        }
        var problem = _engine.StartListening();
        if (problem is not null)
        {
            _companion.SetState(CompanionState.Error, problem);
            ShowBar(problem, "Voice settings", () => { _bar.Hide(); OpenSettings("voice"); });
            return;
        }
        _listening = true;
        // Tap-to-talk ends by itself when you stop talking; holding the key ends when you let go.
        _vad = fromHold ? null : new Skyfall.Core.Voice.VoiceActivity();
        StartInterimWords();
        _companion.Dismiss();
        _companion.SetState(CompanionState.Listening, fromHold ? "Listening\u2026 let go to send" : "Listening\u2026 just stop talking to send");
        _palette.SetStatus(AgentStatus.Listening, "Listening\u2026");
    }

    private async void StopListening()
    {
        if (!_listening) return;
        _listening = false;
        StopVoiceHelpers();
        _companion.SetState(CompanionState.Thinking, "Writing down what you said");
        var (text, problem) = await _engine.FinishListeningAsync();
        _palette.SetStatus(AgentStatus.Idle, "Ready");
        if (problem is not null)
        {
            _companion.SetState(CompanionState.Error, problem);
            return;
        }
        if (text.Length == 0)
        {
            _companion.SetState(CompanionState.Hidden);
            return;
        }
        if (Skyfall.Core.Voice.SpeechChoice.IsStop(text))
        {
            _engine.Stop("You said stop");
            _companion.SetState(CompanionState.Paused, "Stopped");
            return;
        }
        SubmitRequest(text, spoken: true);
    }

    private Skyfall.Core.Voice.VoiceActivity? _vad;
    private System.Windows.Threading.DispatcherTimer? _interimTimer;

    private void OnMicLevel(double level)
    {
        if (!_listening || _vad is null) return;
        switch (_vad.Push(level, Environment.TickCount64))
        {
            case Skyfall.Core.Voice.VoiceActivity.Event.SpeechEnded:
                // A short sound (typing, a click) isn't speech: keep listening instead of sending it.
                if (_vad.VoicedMs < Skyfall.Core.Voice.VoiceActivity.MinVoicedMs) _vad = new Skyfall.Core.Voice.VoiceActivity();
                else StopListening(); // you stopped talking: send it
                break;
            case Skyfall.Core.Voice.VoiceActivity.Event.NoSpeech:
                CancelListening();
                _companion.SetState(CompanionState.Paused, "I didn't hear anything");
                break;
        }
    }

    /// <summary>About once a second while listening, shows the words heard so far (on-device speech only).</summary>
    private void StartInterimWords()
    {
        _interimTimer?.Stop();
        _interimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _interimTimer.Tick += async (_, _) =>
        {
            var words = await _engine.InterimTranscriptAsync();
            if (_listening && words is { Length: > 0 }) _companion.SetHeard(words);
        };
        _interimTimer.Start();
    }

    private void StopVoiceHelpers()
    {
        _interimTimer?.Stop();
        _interimTimer = null;
        _vad = null;
    }

    /// <summary>Esc while listening: close the mic and throw the recording away.</summary>
    private void CancelListening()
    {
        if (!_listening) return;
        _listening = false;
        StopVoiceHelpers();
        _engine.Microphone.Stop();
        _companion.SetState(CompanionState.Hidden);
        _palette.SetStatus(AgentStatus.Idle, "Ready");
    }

    // ---- other windows -------------------------------------------------------------------

    public async Task<ScreenRect?> SelectRegionAsync() => await new RegionSelectWindow().PickAsync();

    public void OpenSettings(string? page)
    {
        if (_settings is null || !_settings.IsLoaded)
        {
            _settings = new SettingsWindow(_engine, this);
            _settings.Closed += (_, _) => _settings = null;
        }
        _settings.Show();
        _settings.Activate();
        if (page is not null) _settings.Navigate(page);
    }

    public void OpenHistory()
    {
        if (_history is null || !_history.IsLoaded)
        {
            _history = new HistoryWindow(_engine, this);
            _history.Closed += (_, _) => _history = null;
        }
        _history.Show();
        _history.Activate();
    }

    public void RunFromHistory(string text, AgentMode mode)
    {
        _palette.ShowNear();
        _palette.Submit(text, spoken: false);
    }

    public void RestartOnboarding()
    {
        _engine.Settings.Update(s => s.OnboardingDone = false);
        new OnboardingWindow(_engine, this).Show();
    }

    // ---- staying on top -------------------------------------------------------------------

    /// <summary>
    /// Other always-on-top windows (a sign-in prompt, a pinned app) that open later would cover the
    /// companion, drawings, bar or approval card, so every visible one is put back on top a few times
    /// a second. Start, Search and the secure sign-in desktop sit in layers no ordinary app can reach.
    /// </summary>
    private void StartKeepingOnTop()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += (_, _) =>
        {
            CheckAway();
            foreach (Window w in _app.Windows)
            {
                if (!w.IsVisible || !w.Topmost) continue;
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                if (hwnd != 0) Win32Window.KeepOnTop(hwnd);
            }
        };
        timer.Start();
    }

    // ---- tray ----------------------------------------------------------------------------

    private void CreateTray()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, Action onClick)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => onClick();
            return mi;
        }
        menu.Items.Add(Item("Ask Skyfall…", () => ShowBar()));
        menu.Items.Add(Item("Talk", ToggleListening));
        menu.Items.Add(Item("Live mode (hands-free)", ToggleLive));
        menu.Items.Add(Item("Stop", () => _engine.Stop("Stopped")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Activity", ShowPalette));
        menu.Items.Add(Item("Settings", () => OpenSettings(null)));
        menu.Items.Add(new Separator());
        // Hidden until an update has downloaded; otherwise it installs by itself on the next start.
        _updateItem = Item("Restart to update", () => { if (_updates.ApplyAndRestart()) _app.Shutdown(); });
        _updateItem.Visibility = Visibility.Collapsed;
        menu.Items.Add(_updateItem);
        menu.Items.Add(Item("Quit Skyfall", () => _app.Shutdown()));

        _tray = new TaskbarIcon
        {
            ToolTipText = "Skyfall",
            IconSource = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/skyfall.ico")),
            ContextMenu = menu,
            NoLeftClickDelay = true,
        };
        _tray.TrayLeftMouseUp += (_, _) => ToggleBar();
        _tray.ToolTipText = "Skyfall: hold the shortcut to talk, tap it to type";
        _tray.ForceCreate();
    }

    private void UpdateTray(string? status)
    {
        if (_tray is not null) _tray.ToolTipText = status is null ? "Skyfall" : $"Skyfall — {status}";
    }

    public void Notify(string title, string message)
    {
        try { _tray?.ShowNotification(title, message, NotificationIcon.Info); }
        catch { /* notifications are optional */ }
    }

    public void Dispose()
    {
        _updates.Dispose();
        _live?.Dispose();
        _tray?.Dispose();
        _engine?.Dispose();
    }
}
