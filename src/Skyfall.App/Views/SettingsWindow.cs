using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Skyfall.App.Controls;
using Skyfall.App.Services;
using Skyfall.Core.Agent;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Voice;
using Skyfall.Windows.Input;
using Skyfall.Windows.Platform;
using Skyfall.Windows.Voice;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using PasswordBox = System.Windows.Controls.PasswordBox;

namespace Skyfall.App.Views;

/// <summary>Settings in plain words. Every page explains what a switch does and what leaves the PC.</summary>
public sealed class SettingsWindow : FluentWindow
{
    private readonly Engine _engine;
    private readonly Shell _shell;
    private readonly ListBox _nav = new() { Width = 224, Padding = new Thickness(12, 8, 12, 8), BorderThickness = new Thickness(0) };
    private readonly ContentControl _page = new();
    private readonly Dictionary<string, Func<UIElement>> _pages;

    private SkyfallSettings S => _engine.Settings.Current;

    public SettingsWindow(Engine engine, Shell shell)
    {
        _engine = engine;
        _shell = shell;
        Title = "Skyfall settings";
        Width = 920;
        Height = 680;
        WindowBackdropType = WindowBackdropType.None;
        SetResourceReference(BackgroundProperty, "Sky.Ground");
        ExtendsContentIntoTitleBar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/skyfall.ico"));
        Ui.FollowTheme(this);
        _nav.SetResourceReference(BackgroundProperty, "Sky.Rail");

        _pages = new Dictionary<string, Func<UIElement>>
        {
            ["general"] = General,
            ["models"] = Models,
            ["voice"] = Voice,
            ["safety"] = Safety,
            ["privacy"] = Privacy,
            ["shortcuts"] = Shortcuts,
            ["checkup"] = Checkup,
            ["about"] = About,
        };
        foreach (var (key, label, icon) in new[]
                 {
                     ("general", "General", SymbolRegular.Settings20), ("models", "Model & keys", SymbolRegular.BrainCircuit20),
                     ("voice", "Voice", SymbolRegular.Mic20), ("safety", "Safety", SymbolRegular.ShieldCheckmark20),
                     ("privacy", "Privacy & memory", SymbolRegular.LockClosed20), ("shortcuts", "Shortcuts", SymbolRegular.Keyboard20),
                     ("checkup", "Check-up", SymbolRegular.HeartPulse20), ("about", "About", SymbolRegular.Info20),
                 })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new SymbolIcon(icon) { FontSize = 18, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row, Tag = key };
            item.SetResourceReference(StyleProperty, "NavItem");
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            _nav.Items.Add(item);
        }
        _nav.SelectionChanged += (_, _) =>
        {
            if (_nav.SelectedItem is ListBoxItem { Tag: string key }) Show(key);
        };

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "Sky.Ground");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new TitleBar { Title = "Skyfall settings" });
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(_nav);
        var scroll = new ScrollViewer { Content = _page, Padding = new Thickness(32, 16, 32, 32), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Content = root;
        _nav.SelectedIndex = 0;
        void OnDownload(SpeechModel m)
        {
            if (_nav.SelectedItem is not ListBoxItem { Tag: "voice" }) return;
            // Progress updates the row in place; starting, finishing or failing rebuilds the page.
            if (_engine.Downloads.Running(m) is { } job && _progressViews.TryGetValue(m.Id, out var update)) update(job.Progress);
            else Refresh();
        }
        _engine.Downloads.Changed += OnDownload;
        Closed += (_, _) => _engine.Downloads.Changed -= OnDownload;
        // The AI tools host starts a moment after the switch is turned on: show its state when it's known.
        if (McpHost.Current is { } mcp)
        {
            void OnMcp() => Dispatcher.BeginInvoke(() =>
            {
                if (_nav.SelectedItem is ListBoxItem { Tag: "general" }) Refresh();
            });
            mcp.Changed += OnMcp;
            Closed += (_, _) => mcp.Changed -= OnMcp;
        }
    }

    public void Navigate(string page)
    {
        foreach (ListBoxItem item in _nav.Items)
            if ((string)item.Tag == page) _nav.SelectedItem = item;
    }

    private void Show(string key) => _page.Content = _pages[key]();

    private void Refresh()
    {
        if (_nav.SelectedItem is ListBoxItem { Tag: string key }) Show(key);
    }

    private void Save(Action<SkyfallSettings> change) => _engine.Settings.Update(change);

    // ---- pages -----------------------------------------------------------------------------

    private UIElement General() => Ui.Vertical(
        Ui.Title("General"),
        Ui.Row("Mode for new requests", $"{ModeNames.Explain(S.DefaultMode)} Switch any time in the command bar (Tab, or Ctrl+1 to Ctrl+4).", Ui.Combo(
            Enum.GetValues<AgentMode>().Select(m => (ModeNames.Of(m), m)), S.DefaultMode, m => { Save(s => s.DefaultMode = m); Refresh(); }, 200)),
        Ui.Row("Show the companion", "The glowing spark that shows where Skyfall is about to act.", Ui.Toggle(S.ShowCompanion, v => Save(s => s.ShowCompanion = v))),
        Ui.Row("Follow my pointer when idle", "Off: the companion appears only while Skyfall works.", Ui.Toggle(S.CompanionFollowsCursor, v => Save(s => s.CompanionFollowsCursor = v))),
        Ui.Row("Companion speed", null, Ui.Combo([("Slow", CompanionSpeed.Slow), ("Normal", CompanionSpeed.Normal), ("Fast", CompanionSpeed.Fast)], S.CompanionSpeed, v => Save(s => s.CompanionSpeed = v))),
        Ui.Row("Let Skyfall draw on screen", "In Guide mode it circles, highlights and points at things. Drawings fade by themselves; Esc clears them.", Ui.Toggle(S.AllowDrawing, v => Save(s => s.AllowDrawing = v))),
        Ui.Row("Start with Windows", "Skyfall waits quietly in the tray until you call it.", Ui.Toggle(S.StartAtLogin, v => Save(s => s.StartAtLogin = v))),
        AiTools(),
        Ui.Row("Run the setup again", null, Ui.Button("Start setup", () => { Close(); _shell.RestartOnboarding(); })));

    /// <summary>"Let AI tools use Skyfall": the switch, and once it's on, how to connect.</summary>
    private UIElement AiTools()
    {
        var row = Ui.Row("Let AI tools use Skyfall",
            "Claude Code, Codex, Cursor and other MCP tools can see the app you're in and ask Skyfall to act. Every step goes through the same safety rules and approval cards, and they can never use Drive.",
            Ui.Toggle(S.AllowAiTools, v => { Save(s => s.AllowAiTools = v); Refresh(); }));
        if (!S.AllowAiTools) return row;

        var host = McpHost.Current;
        var status = host?.Problem is { } problem ? Ui.Status(problem, "Bad")
            : host is { Running: true } ? Ui.Status($"On at {host.Address} (this PC only)", "Good")
            : Ui.Status("Starting", "Info");
        var line = Ui.Input(McpHost.ClaudeAddLine());
        line.IsReadOnly = true;
        System.Windows.Automation.AutomationProperties.SetName(line, "Command that adds Skyfall to Claude Code");
        var copyLine = Ui.Button("Copy", () => System.Windows.Clipboard.SetText(line.Text), icon: SymbolRegular.Copy20);
        Wpf.Ui.Controls.Button? copyToken = null;
        copyToken = Ui.Button("Copy token", () =>
        {
            try
            {
                System.Windows.Clipboard.SetText(McpHost.EnsureToken(_engine.Keys));
                copyToken!.Content = "Token copied";
            }
            catch (Exception ex)
            {
                copyToken!.Content = "Couldn't copy: " + ex.Message;
            }
        }, icon: SymbolRegular.Key20);
        return Ui.Vertical(row, Ui.Card(
            status,
            Ui.Caption("Add Skyfall to Claude Code: paste this in a terminal."),
            Ui.FieldRow(line, copyLine),
            Ui.Caption("Other tools connect to the address above over HTTP, with the header Authorization: Bearer and the token."),
            Ui.Horizontal(copyToken)));
    }

    private UIElement Models()
    {
        var spec = _engine.PlannerSpec;
        var model = Ui.Input(spec.Model, 240, "The model name exactly as the provider spells it");
        var baseUrl = Ui.Input(S.BaseUrlFor(spec.Vendor.Id) ?? spec.Vendor.DefaultBaseUrl ?? "", 300);
        var vendorCombo = Ui.Combo(Vendors.Planners.Select(v => (v.DisplayName, v)), spec.Vendor, v =>
        {
            Save(s => s.Planner = $"{v.Id}:{v.DefaultPlanner}");
            Refresh();
        }, 260);
        model.LostFocus += (_, _) =>
        {
            var m = model.Text.Trim();
            if (m.Length > 0 && m != _engine.PlannerSpec.Model) Save(s => s.Planner = $"{_engine.PlannerSpec.Vendor.Id}:{m}");
        };
        baseUrl.LostFocus += (_, _) => Save(s => s.BaseUrls[_engine.PlannerSpec.Vendor.Id] = baseUrl.Text.Trim());

        var panel = Ui.Vertical(
            Ui.Title("Model & keys"),
            Ui.Caption("The model plans each step from a screenshot of the app and its list of buttons and fields. Bigger models are more careful; smaller ones are faster."),
            Ui.Section("Planner"),
            Ui.Row("Provider", spec.Vendor.Company is { } c ? $"Your screen goes to {c} while a request runs." : "Nothing leaves this PC.", vendorCombo),
            Ui.Row("Model", $"Default: {spec.Vendor.DefaultPlanner}", Ui.Horizontal(model, Ui.Button("Default", () => { Save(s => s.Planner = $"{spec.Vendor.Id}:{spec.Vendor.DefaultPlanner}"); Refresh(); }, ControlAppearance.Transparent))),
            Ui.Row("Speed or care", "Fast answers quickest. Careful thinks longer on hard tasks.", Ui.Combo([("Fast", Effort.Fast), ("Balanced", Effort.Balanced), ("Careful", Effort.Careful)], S.Effort, v => Save(s => s.Effort = v))));
        if (spec.Vendor.IsLocal || spec.Vendor.Id == "openai-compatible" || spec.Vendor.Id == "openai")
            panel.Children.Add(Ui.Row("Server address", "Only change this for your own or a company gateway.", baseUrl));

        var deciderText = _engine.DeciderSpec() is { } d ? $"{d.Vendor.DisplayName} · {d.Model}" : "Offline rules (no model)";
        panel.Children.Add(Ui.Section("Safety checks"));
        panel.Children.Add(Ui.Row("Decision model", $"A small fast model judges whether a step is risky or finished. Now: {deciderText}.",
            Ui.Combo([("Automatic (recommended)", ""), ("Offline rules only", "offline")], S.Decider is null ? "" : S.Decider == "offline" ? "offline" : "",
                v => Save(s => s.Decider = v.Length == 0 ? null : "offline"))));

        var keyed = Vendors.All.Where(v => v.KeyName is not null).ToList();
        panel.Children.Add(Ui.Section("Keys for models"));
        panel.Children.Add(Ui.Caption("Keys are stored in Windows Credential Manager, encrypted for your account. Skyfall never shows a saved key again and never writes keys to files or logs."));
        foreach (var vendor in keyed.Where(v => !KeyUses.IsVoiceOnly(v)))
            panel.Children.Add(KeyRow(vendor));
        panel.Children.Add(Ui.Section("Keys for voice only"));
        panel.Children.Add(Ui.Caption("These companies can't plan steps; they only turn your voice into text or read replies aloud (Settings › Voice)."));
        foreach (var vendor in keyed.Where(KeyUses.IsVoiceOnly))
            panel.Children.Add(KeyRow(vendor));
        return panel;
    }

    private Border KeyRow(VendorInfo vendor)
    {
        var keyName = vendor.KeyName!;
        var saved = _engine.Keys.IsSaved(keyName);
        var fromEnv = _engine.Keys.FromEnvironment(keyName);
        var status = Ui.Status(saved ? "Saved" : fromEnv ? $"Using {keyName} from your environment" : "Not set", saved || fromEnv ? "Good" : "Muted");
        var box = new PasswordBox { Padding = new Thickness(6, 4, 6, 4) };
        System.Windows.Automation.AutomationProperties.SetName(box, $"{vendor.DisplayName} API key");
        var result = Ui.Caption("");
        var save = Ui.Button("Check and save", () => { }, ControlAppearance.Primary);
        var saveAnyway = Ui.Button("Save without checking", () => { });
        saveAnyway.Visibility = Visibility.Collapsed;
        save.Click += async (_, _) =>
        {
            var key = box.Password.Trim();
            if (key.Length < 8) { result.Text = "That key looks too short."; return; }
            save.IsEnabled = false;
            result.Text = "Checking with one small request…";
            var outcome = await KeyCheck.CheckAsync(_engine, vendor, key);
            save.IsEnabled = true;
            if (outcome.Ok)
            {
                _engine.Keys.Set(keyName, key);
                box.Clear();
                result.Text = outcome.Message + " Saved.";
                Refresh();
            }
            else
            {
                result.Text = outcome.Message;
                saveAnyway.Visibility = outcome.BadKey ? Visibility.Collapsed : Visibility.Visible;
            }
        };
        saveAnyway.Click += (_, _) =>
        {
            if (box.Password.Trim().Length < 8) return;
            _engine.Keys.Set(keyName, box.Password.Trim());
            box.Clear();
            Refresh();
        };
        var remove = Ui.Button("Remove", () => { _engine.Keys.Remove(keyName); Refresh(); }, ControlAppearance.Transparent);
        remove.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        var link = new Wpf.Ui.Controls.HyperlinkButton { Content = "Get a key", NavigateUri = vendor.KeyHelpUrl, Padding = new Thickness(4, 0, 4, 0) };
        if (string.IsNullOrEmpty(vendor.KeyHelpUrl)) link.Visibility = Visibility.Collapsed;
        return Ui.Card(
            Ui.Horizontal(Ui.Text(vendor.DisplayName.Replace(" (voice only)", ""), strong: true), new Border { Width = 10 }, link),
            Ui.Caption(KeyUses.Sentence(vendor)),
            status,
            Ui.FieldRow(box, save, saveAnyway, remove),
            result);
    }

    private UIElement Voice()
    {
        var choice = _engine.SpeechEngineChoice();
        var mics = Microphone.List();
        var micCombo = Ui.Combo(new[] { ("Windows default", (string?)null) }.Concat(mics.Select(m => (m.Name + (m.IsDefault ? " (default)" : ""), (string?)m.Id))), S.Microphone, v => Save(s => s.Microphone = v), 300);
        var level = new ProgressBar { Width = 200, Height = 6, Maximum = 1 };
        var testing = false;
        var test = Ui.Button("Test microphone", () => { });
        test.Click += async (_, _) =>
        {
            if (testing) return;
            testing = true;
            void OnLevel(double l) => Dispatcher.BeginInvoke(() => level.Value = l);
            _engine.Microphone.Level += OnLevel;
            try
            {
                _engine.Microphone.Start(S.Microphone);
                test.Content = "Speak now…";
                await Task.Delay(3000);
                _engine.Microphone.Stop();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, ex.Message, "Microphone");
            }
            finally
            {
                _engine.Microphone.Level -= OnLevel;
                test.Content = "Test microphone";
                level.Value = 0;
                testing = false;
            }
        };

        var voices = Speaker.Voices();
        return Ui.Vertical(
            Ui.Title("Voice"),
            Ui.Caption($"Hold {Pretty(S.TalkShortcut)} anywhere and speak; let go when you're done. The microphone is open only while you hold it."),
            Ui.Section("Turning speech into text"),
            Ui.Row("Speech recognition", choice.Engine is { } e ? $"Now: {e.Name}{(e.Company is { } c ? $" — your voice goes to {c}" : "")}" : choice.Problem,
                Ui.Combo([("Automatic", SpeechEngine.Auto), ("On this PC only", SpeechEngine.OnThisPc), ("Cloud", SpeechEngine.Cloud), ("Off", SpeechEngine.Off)], S.Speech, v => { Save(s => s.Speech = v); Refresh(); })),
            Ui.Caption("On-device models are free and private: your voice never leaves this PC. Each is downloaded once from a pinned revision of its official model repository on Hugging Face and checked by its SHA-256 fingerprint. Whisper runs on your graphics card when it can; NVIDIA's models run on the processor."),
            ModelList(),
            Ui.Row("Language", "auto, or a code like en, es, fr, de, hi. Canary needs en, fr, de or es; auto uses your Windows language.", LanguageBox()),
            Ui.Row("Microphone", null, micCombo),
            Ui.Row("Check the level", null, Ui.Horizontal(test, level)),
            Ui.Section("Spoken replies"),
            Ui.Row("Speak answers out loud", "Reads the answer as it appears. Talking, Esc or the talk shortcut stops it.", Ui.Toggle(S.SpeakReplies, v => Save(s => s.SpeakReplies = v))),
            ReplyVoiceRow(voices),
            SupertonicCard(),
            Ui.Row("Try it", null, Ui.Button("Play a sample", () => _engine.Speak("Hi, I'm Skyfall. Tell me what to do and I'll do it.", evenIfOff: true))));
    }

    /// <summary>
    /// The one voice picker: Windows voices, and cloud voices for the keys you've saved. Says where the text
    /// goes, and offers the once-per-company agreement right here when a cloud voice needs it.
    /// </summary>
    private UIElement ReplyVoiceRow(IReadOnlyList<string> windowsVoices)
    {
        const string windowsDefault = "\u0001windows-default"; // the combo can't select a null value
        var options = VoiceCatalogue.Options(windowsVoices, _engine.Keys, SupertonicVoice.IsInstalled(), S.Voice);
        var combo = Ui.Combo(options.Select(o => (o.Label, o.Setting ?? windowsDefault)), S.Voice ?? windowsDefault,
            v => { Save(s => s.Voice = v == windowsDefault ? null : v); Refresh(); }, 300);

        var chosen = VoiceId.Parse(S.Voice);
        var company = VoiceCatalogue.CompanyOf(chosen);
        var pick = _engine.ReplyVoice();
        string description;
        if (company is null) description = "On this PC: nothing leaves it.";
        else if (pick.Problem is null) description = $"The text of each spoken reply goes to {company}.";
        else description = pick.Problem;

        var row = Ui.Row("Voice", description, combo);
        if (company is not null && _engine.Keys.Get(chosen.Engine == VoiceEngine.Gemini ? Vendors.Gemini.KeyName! : Vendors.Groq.KeyName!) is not null
            && !_engine.Settings.HasConsent(company))
        {
            var agree = Ui.Button($"I agree to share with {company}", () =>
            {
                _engine.Settings.Update(s => s.ConsentedCompanies.Add(company));
                Refresh();
            }, ControlAppearance.Primary);
            return Ui.Vertical(row, Ui.Card(Ui.Caption($"Spoken replies with this voice send the reply's text to {company}. Withdraw any time in Privacy & memory."), agree));
        }
        return row;
    }

    private readonly Dictionary<string, Action<double>> _progressViews = [];

    /// <summary>The on-device voice: download (with progress, pause and resume) or remove, like the speech models.</summary>
    private Border SupertonicCard()
    {
        var m = VoiceModels.Supertonic;
        var installed = LocalSpeech.IsInstalled(m);
        var job = _engine.Downloads.Running(m);
        var partial = LocalSpeech.PartialBytes(m);
        var inUse = installed && VoiceId.Parse(S.Voice).Engine == VoiceEngine.Supertonic;

        var title = Ui.Horizontal(Ui.Text($"{m.Name}, an on-device voice", strong: true));
        if (inUse) title.Children.Add(Tag("In use"));
        var body = Ui.Vertical(title, Ui.Caption($"{m.Blurb} {m.Size}, from the sherpa-onnx project's copy on Hugging Face, checked by its SHA-256 fingerprint."));

        string status;
        string tone;
        if (job is not null) { status = $"Downloading… {job.Progress:P0} of {m.Size}"; tone = "Info"; }
        else if (_engine.Downloads.LastError(m) is { } err) { status = err; tone = "Bad"; }
        else if (installed) { status = inUse ? "In use for spoken replies." : "Downloaded. Pick a Supertonic voice above."; tone = "Good"; }
        else if (partial > 0) { status = $"Paused at {(double)partial / m.Bytes:P0}."; tone = "Warn"; }
        else { status = "Not downloaded."; tone = "Muted"; }
        body.Children.Add(Ui.Status(status, tone));

        if (job is not null)
        {
            var bar = new ProgressBar { Value = job.Progress * 100, Height = 4, Margin = new Thickness(0, 8, 0, 0), Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
            System.Windows.Automation.AutomationProperties.SetName(bar, $"{m.Name} download");
            body.Children.Add(bar);
            var statusText = ((Grid)body.Children[^2]).Children.OfType<TextBlock>().First();
            _progressViews[m.Id] = p =>
            {
                bar.Value = p * 100;
                statusText.Text = $"Downloading… {p:P0} of {m.Size}";
            };
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        if (job is not null) buttons.Children.Add(Ui.Button("Pause", () => _engine.Downloads.Pause(m)));
        else if (!installed) buttons.Children.Add(Ui.Button(partial > 0 ? "Resume download" : $"Download ({m.Size})", () => _engine.Downloads.Start(m), ControlAppearance.Primary, SymbolRegular.ArrowDownload16));
        else
            buttons.Children.Add(Ui.Button("Remove", () =>
            {
                _engine.Speaker.Stop();
                _engine.ResetSupertonic();
                if (inUse) Save(s => s.Voice = null);
                try { LocalSpeech.Remove(m); }
                catch (IOException) { System.Windows.MessageBox.Show(this, "The voice is in use. Try again in a moment.", "Remove voice"); }
                Refresh();
            }, ControlAppearance.Transparent));
        body.Children.Add(buttons);
        return Ui.Card(body);
    }

    /// <summary>One row per on-device model: download (with progress, pause and resume), use, or remove.</summary>
    private StackPanel ModelList()
    {
        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _progressViews.Clear();
        var active = _engine.ActiveLocalModel;
        foreach (var m in SpeechModels.All)
        {
            var installed = LocalSpeech.IsInstalled(m);
            if (m.Legacy && !installed) continue;
            var job = _engine.Downloads.Running(m);
            var partial = LocalSpeech.PartialBytes(m);
            var isActive = installed && active?.Id == m.Id;

            var title = Ui.Horizontal(Ui.Text(m.Name, strong: true));
            if (m == SpeechModels.Recommended(S.SpeechLanguage)) title.Children.Add(Tag("Recommended"));
            if (isActive) title.Children.Add(Tag("In use"));
            var body = Ui.Vertical(title, Ui.Caption($"{m.Blurb} {m.Size}."));

            string status;
            string tone;
            if (job is not null) { status = $"Downloading… {job.Progress:P0} of {m.Size}"; tone = "Info"; }
            else if (_engine.Downloads.LastError(m) is { } err) { status = err; tone = "Bad"; }
            else if (isActive) { status = _engine.LocalAccelerator is { } a ? $"In use, running on the {a}." : "In use. It loads the first time you talk."; tone = "Good"; }
            else if (installed) { status = "Downloaded."; tone = "Good"; }
            else if (partial > 0) { status = $"Paused at {(double)partial / m.Bytes:P0}."; tone = "Warn"; }
            else { status = "Not downloaded."; tone = "Muted"; }
            body.Children.Add(Ui.Status(status, tone));

            if (job is not null)
            {
                var bar = new ProgressBar { Value = job.Progress * 100, Height = 4, Margin = new Thickness(0, 8, 0, 0), Width = 420, HorizontalAlignment = HorizontalAlignment.Left };
                System.Windows.Automation.AutomationProperties.SetName(bar, $"{m.Name} download");
                body.Children.Add(bar);
                var statusText = ((Grid)body.Children[^2]).Children.OfType<TextBlock>().First();
                _progressViews[m.Id] = p =>
                {
                    bar.Value = p * 100;
                    statusText.Text = $"Downloading… {p:P0} of {m.Size}";
                };
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            if (job is not null) buttons.Children.Add(Ui.Button("Pause", () => _engine.Downloads.Pause(m)));
            else if (!installed) buttons.Children.Add(Ui.Button(partial > 0 ? "Resume download" : $"Download ({m.Size})", () => _engine.Downloads.Start(m), ControlAppearance.Primary, SymbolRegular.ArrowDownload16));
            else
            {
                if (!isActive) buttons.Children.Add(Ui.Button("Use this model", () => { _engine.UseLocalModel(m.Id); Refresh(); }, ControlAppearance.Primary));
                buttons.Children.Add(Ui.Button("Remove", () =>
                {
                    if (isActive) _engine.ResetLocalSpeech();
                    try { LocalSpeech.Remove(m); }
                    catch (IOException) { System.Windows.MessageBox.Show(this, "The model is in use. Try again in a moment.", "Remove model"); }
                    Refresh();
                }, ControlAppearance.Transparent));
            }
            body.Children.Add(buttons);
            list.Children.Add(Ui.Card(body));
        }
        return list;
    }

    private static Border Tag(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Sky.AccentText");
        var b = new Border { Child = t, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "Sky.AccentTint");
        return b;
    }

    private System.Windows.Controls.TextBox LanguageBox()
    {
        var box = Ui.Input(S.SpeechLanguage, 120);
        box.LostFocus += (_, _) => Save(s => s.SpeechLanguage = string.IsNullOrWhiteSpace(box.Text) ? "auto" : box.Text.Trim().ToLowerInvariant());
        return box;
    }

    private UIElement Safety()
    {
        var seconds = new Slider { Minimum = 10, Maximum = 90, Value = S.ConfirmSeconds, Width = 200, TickFrequency = 5, IsSnapToTickEnabled = true };
        var secondsText = Ui.Caption($"{S.ConfirmSeconds} s");
        seconds.ValueChanged += (_, e) =>
        {
            secondsText.Text = $"{(int)e.NewValue} s";
            Save(s => s.ConfirmSeconds = (int)e.NewValue);
        };
        return Ui.Vertical(
            Ui.Title("Safety"),
            Ui.Card(Ui.Status("Esc twice stops everything, in every mode. It can't be turned off.", "Good"),
                Ui.Status("Skyfall never types commands that delete files, run downloaded code or switch off Windows Defender.", "Good"),
                Ui.Status("Password fields are blacked out of screenshots and never read.", "Good")),
            Ui.Row("Ask before risky steps", "Only destructive or sensitive steps wait for your Allow: sending, paying, deleting, installing, system changes, passwords and signing in. Everything else just runs. Commands that delete, install or change the system always ask.",
                Ui.Toggle(S.ConfirmationsEnabled, v => Save(s => s.ConfirmationsEnabled = v))),
            Ui.Row("Time to decide", "For steps that wait for your Allow. If you don't answer, the answer is no.", Ui.Horizontal(seconds, secondsText)),
            Ui.Row("Allow Drive mode", "Lets Skyfall use your real mouse and keyboard. Moving the mouse or typing takes over.", Ui.Toggle(S.AllowDrive, v => Save(s => s.AllowDrive = v))),
            Ui.Row("What counts as taking over", "Assistive ignores small pointer drift (head pointers, gamepads).",
                Ui.Combo([("Sensitive", PointerTolerance.Sensitive), ("Standard", PointerTolerance.Standard), ("Assistive", PointerTolerance.Assistive)], S.Tolerance, v => Save(s => s.Tolerance = v))),
            Ui.Row("Double-check finished tasks", "Before saying done, a quick look confirms the screen shows the result.", Ui.Toggle(S.VerifyDone, v => Save(s => s.VerifyDone = v))));
    }

    private UIElement Privacy()
    {
        var apps = WindowFacts.RunningApps();
        var appChoices = new[] { ("Whole screen", (string?)null) }.Concat(apps.Select(a => ($"Only {a.DisplayName}", (string?)a.ProcessName))).ToList();
        if (S.SharedApp is { } shared && appChoices.All(a => a.Item2 != shared)) appChoices.Add(($"Only {shared} (not open now)", shared));
        var panel = Ui.Vertical(
            Ui.Title("Privacy & memory"),
            Ui.Caption("Nothing is captured or sent while Skyfall is idle. While a request runs, the model you picked gets a screenshot, the app's list of buttons and fields, and your request."),
            Ui.Section("What Skyfall sees"),
            Ui.Row("Share", "One app: only that app's windows are captured; everything else is black, and Skyfall acts only there.",
                Ui.Combo(appChoices, S.Share == ShareScope.OneApp ? S.SharedApp : null, v => Save(s =>
                {
                    s.Share = v is null ? ShareScope.WholeScreen : ShareScope.OneApp;
                    s.SharedApp = v;
                }), 300)));

        panel.Children.Add(Ui.Section("Who you've agreed to share with"));
        if (S.ConsentedCompanies.Count == 0) panel.Children.Add(Ui.Caption("Nobody yet."));
        foreach (var company in S.ConsentedCompanies.ToList())
            panel.Children.Add(Ui.Row(company, "Skyfall asks again before sending anything to them.", Ui.Button("Withdraw", () => { Save(s => s.ConsentedCompanies.Remove(company)); Refresh(); })));

        panel.Children.Add(Ui.Section("Things to remember"));
        panel.Children.Add(Ui.Row("Use memory", "Short facts you add here go with every request (never passwords or numbers).", Ui.Toggle(S.MemoryEnabled, v => Save(s => s.MemoryEnabled = v))));
        var memoryBox = Ui.Input("", 360, "e.g. I prefer dark mode; my team channel is #design");
        var memoryResult = Ui.Caption("");
        panel.Children.Add(Ui.Card(Ui.Horizontal(memoryBox, new Border { Width = 8 }, Ui.Button("Add", () =>
        {
            memoryResult.Text = _engine.Memory.Add(memoryBox.Text) ?? "";
            if (memoryResult.Text.Length == 0) Refresh();
        }, ControlAppearance.Primary)), memoryResult));
        foreach (var item in _engine.Memory.Items)
            panel.Children.Add(Ui.Row(item.Text, $"Added {item.Added:d MMM}", Ui.Button("Delete", () => { _engine.Memory.Remove(item.Id); Refresh(); }, ControlAppearance.Transparent)));

        panel.Children.Add(Ui.Section("Notes for one app"));
        panel.Children.Add(Ui.Row("Use app notes", "Sent only while that app is the one Skyfall works in.", Ui.Toggle(S.AppNotesEnabled, v => Save(s => s.AppNotesEnabled = v))));
        string? noteApp = apps.FirstOrDefault()?.ProcessName;
        var appCombo = Ui.Combo(apps.Select(a => (a.DisplayName, (string?)a.ProcessName)), noteApp, v => noteApp = v, 180);
        var noteBox = Ui.Input("", 280, "e.g. Sign emails with 'Best, Sam'");
        var noteResult = Ui.Caption("");
        panel.Children.Add(Ui.Card(Ui.Horizontal(appCombo, new Border { Width = 8 }, noteBox, new Border { Width = 8 }, Ui.Button("Add note", () =>
        {
            noteResult.Text = noteApp is null ? "Pick an app" : _engine.AppNotes.Add(noteApp, noteBox.Text) ?? "";
            if (noteResult.Text.Length == 0) Refresh();
        }, ControlAppearance.Primary)), noteResult));
        foreach (var note in _engine.AppNotes.All)
            panel.Children.Add(Ui.Row(note.Text, note.App, Ui.Button("Delete", () => { _engine.AppNotes.Remove(note.Id); Refresh(); }, ControlAppearance.Transparent)));

        panel.Children.Add(Ui.Section("History"));
        panel.Children.Add(Ui.Row("Keep a history of requests", "Stored on this PC only. Searchable from the History window.", Ui.Toggle(S.RememberHistory, v => Save(s => s.RememberHistory = v))));
        panel.Children.Add(Ui.Row("Delete all history", null, Ui.Button("Delete all", () =>
        {
            if (System.Windows.MessageBox.Show(this, "Delete every saved request? This can't be undone.", "Delete history", System.Windows.MessageBoxButton.YesNo) == System.Windows.MessageBoxResult.Yes)
                _engine.History.Clear();
        })));
        return panel;
    }

    private UIElement Shortcuts()
    {
        var current = Ui.Text(Pretty(S.TalkShortcut), strong: true);
        var message = Ui.Caption("");
        var change = Ui.Button("Change", () => { }, ControlAppearance.Primary);
        change.Click += (_, _) =>
        {
            change.Content = "Press the new keys…";
            message.Text = "Esc cancels.";
            void Recorded(string chord)
            {
                _engine.Monitor.ChordRecorded -= Recorded;
                Dispatcher.BeginInvoke(() =>
                {
                    change.Content = "Change";
                    if (chord.EndsWith("esc", StringComparison.Ordinal)) { message.Text = "Kept the old shortcut."; return; }
                    if (ShortcutRules.Refusal(chord) is { } no) { message.Text = no; return; }
                    Save(s => s.TalkShortcut = chord);
                    current.Text = Pretty(chord);
                    message.Text = ShortcutRules.Warning(chord) ?? "Saved.";
                });
            }
            _engine.Monitor.ChordRecorded += Recorded;
            _engine.Monitor.RecordNextChord();
        };
        return Ui.Vertical(
            Ui.Title("Shortcuts"),
            Ui.Row("Talk and open", "Hold to talk. Tap to open or close the palette.", Ui.Horizontal(current, new Border { Width = 12 }, change,
                Ui.Button("Restore default", () => { Save(s => s.TalkShortcut = "ctrl+alt+space"); Refresh(); }, ControlAppearance.Transparent))),
            message,
            Ui.Row("Stop everything", "Press Esc twice within a second. Works in every mode and can't be changed.", Ui.Text("Esc Esc")),
            Ui.Row("Clear drawings and stop speech", null, Ui.Text("Esc")));
    }

    private UIElement Checkup()
    {
        var panel = Ui.Vertical(Ui.Title("Check-up"), Ui.Caption("What Skyfall needs, and how to fix anything missing."));
        void Check(string title, bool ok, string detail, string? fixLabel = null, Action? fix = null)
        {
            var row = Ui.Vertical(Ui.Status(title, ok ? "Good" : "Warn"), Ui.Caption(detail));
            if (!ok && fix is not null) row.Children.Add(Ui.Horizontal(Ui.Button(fixLabel ?? "Fix it", fix, ControlAppearance.Primary)));
            panel.Children.Add(Ui.Card(row));
        }
        var spec = _engine.PlannerSpec;
        var keyOk = spec.Vendor.KeyName is not { } kn || _engine.Keys.Get(kn) is not null;
        Check($"Model: {spec.Vendor.DisplayName} · {spec.Model}", keyOk, keyOk ? "Ready." : $"No {spec.Vendor.DisplayName} key is saved.", "Add a key", () => Navigate("models"));
        var missing = _engine.MissingConsent();
        Check("Sharing agreed", missing.Count == 0, missing.Count == 0 ? "You've agreed to share with the services in use." : $"Waiting for your OK to share with {string.Join(", ", missing)}. You'll be asked on the first request.");
        Check("Keyboard watcher", _engine.Monitor.Healthy, _engine.Monitor.Healthy ? "Esc-twice and the talk shortcut work everywhere (except in windows running as administrator)." : "Skyfall couldn't install its keyboard watcher. Restart Skyfall.");
        var mics = Microphone.List();
        Check("Microphone", mics.Count > 0, mics.Count > 0 ? $"{mics.Count} found." : "No microphone found, or Windows blocks desktop apps from using it.",
            "Open microphone privacy settings", () => Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true }));
        var speech = _engine.SpeechEngineChoice();
        Check("Speech recognition", speech.Engine is not null, speech.Engine?.Name ?? speech.Problem ?? "", "Set up voice", () => Navigate("voice"));
        var target = _engine.Screen.TargetApp();
        if (target is not null)
        {
            var elevated = WindowFacts.IsElevatedAboveUs(target.Window);
            Check($"Working in {target.DisplayName}", !elevated, elevated ? "This app runs as administrator, so Windows blocks Skyfall from controlling it. Run Skyfall as administrator to work with it." : "Skyfall can work in it.");
        }
        Check("Drive mode", S.AllowDrive, S.AllowDrive ? "Allowed." : "Off: Skyfall works in Background mode and never moves your mouse.", "Allow Drive", () => { Save(s => s.AllowDrive = true); Refresh(); });
        return panel;
    }

    private UIElement About()
    {
        var version = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        return Ui.Vertical(
            Ui.Title("About Skyfall"),
            Ui.Text($"Version {version}"),
            Ui.Caption("A voice and screen agent for Windows. Talk or type; it works in your apps, asks before anything you can't undo, and stops the moment you press Esc twice."),
            Ui.Section("Your data"),
            Ui.Row("Data folder", SkyfallPaths.Root, Ui.Button("Open", () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SkyfallPaths.Root}\"")))),
            Ui.Row("Diagnostic report", "Copies versions, settings and recent errors. No keys, no requests, nothing from your screen.", Ui.Button("Copy report", CopyReport)));
    }

    private void CopyReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Skyfall {typeof(SettingsWindow).Assembly.GetName().Version}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version} · .NET {Environment.Version}");
        sb.AppendLine($"Model: {_engine.PlannerSpec} · decider: {_engine.DeciderSpec()?.ToString() ?? "offline"}");
        sb.AppendLine($"Key saved: {(_engine.PlannerSpec.Vendor.KeyName is { } k ? _engine.Keys.Get(k) is not null : true)}");
        sb.AppendLine($"Mode: {S.DefaultMode} · drive allowed: {S.AllowDrive} · share: {S.Share} · confirmations: {S.ConfirmationsEnabled}");
        sb.AppendLine($"Speech: {_engine.SpeechEngineChoice().Engine?.Name ?? "none"} · hooks: {_engine.Monitor.Healthy}");
        var log = Path.Combine(SkyfallPaths.Logs, "skyfall.log");
        if (File.Exists(log))
        {
            sb.AppendLine("Recent errors:");
            foreach (var line in File.ReadLines(log).TakeLast(15))
                sb.AppendLine(Http.Scrub(line.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~")));
        }
        try
        {
            Clipboard.SetText(sb.ToString());
            _shell.Notify("Report copied", "Paste it into your bug report.");
        }
        catch { /* clipboard busy */ }
    }

    private static string Pretty(string chord) =>
        Skyfall.Core.Commands.KeyChord.TryParse(chord, out var c) ? c.Display : chord;
}
