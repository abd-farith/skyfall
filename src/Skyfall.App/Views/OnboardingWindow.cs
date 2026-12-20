using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Skyfall.App.Controls;
using Skyfall.App.Services;
using Skyfall.Core.Agent;
using Skyfall.Core.Data;
using Skyfall.Core.Providers;
using Skyfall.Core.Voice;
using Skyfall.Windows.Platform;
using Skyfall.Windows.Voice;
using Wpf.Ui.Controls;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Skyfall.App.Views;

/// <summary>
/// Four short steps: try it with no key, pick a model, agree to what's shared, set up voice.
/// Windows needs no permission prompts, so that's all there is.
/// </summary>
public sealed class OnboardingWindow : FluentWindow
{
    private readonly Engine _engine;
    private readonly Shell _shell;
    private readonly ContentControl _page = new();
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Wpf.Ui.Controls.Button _back;
    private readonly Wpf.Ui.Controls.Button _next;
    private int _step;
    private VendorInfo _vendor;
    private const int Steps = 2;

    public OnboardingWindow(Engine engine, Shell shell)
    {
        _engine = engine;
        _shell = shell;
        _vendor = engine.PlannerSpec.Vendor.Id == "demo" ? DetectVendor() : engine.PlannerSpec.Vendor;
        Title = "Welcome to Skyfall";
        Width = 760;
        Height = 640;
        WindowBackdropType = WindowBackdropType.None;
        SetResourceReference(BackgroundProperty, "Sky.Ground");
        Ui.FollowTheme(this);
        ExtendsContentIntoTitleBar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/skyfall.ico"));

        _back = Ui.Button("Back", () => Go(_step - 1), ControlAppearance.Transparent);
        _next = Ui.Button("Continue", () => Go(_step + 1), ControlAppearance.Primary);
        var nav = new Grid { Margin = new Thickness(28, 0, 28, 22) };
        nav.Children.Add(_back);
        _back.HorizontalAlignment = HorizontalAlignment.Left;
        nav.Children.Add(_dots);
        _next.HorizontalAlignment = HorizontalAlignment.Right;
        nav.Children.Add(_next);

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "Sky.Ground");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new TitleBar { Title = "Skyfall" });
        var scroll = new ScrollViewer { Content = _page, Padding = new Thickness(40, 10, 40, 10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Grid.SetRow(nav, 2);
        root.Children.Add(nav);
        Content = root;
        Go(0);
    }

    private VendorInfo DetectVendor()
    {
        foreach (var v in new[] { Vendors.Anthropic, Vendors.OpenAI, Vendors.Gemini, Vendors.OpenRouter })
            if (_engine.Keys.Get(v.KeyName!) is not null) return v;
        return Vendors.Anthropic;
    }

    private void Go(int step)
    {
        if (step < 0) return;
        if (step >= Steps)
        {
            _engine.Settings.Update(s => s.OnboardingDone = true);
            Close();
            _shell.ShowBar("Say or type what you want done. Skyfall does it in the app under your pointer.");
            return;
        }
        _step = step;
        _back.Visibility = step == 0 ? Visibility.Hidden : Visibility.Visible;
        _next.Content = step == Steps - 1 ? "Start using Skyfall" : "Continue";
        _next.IsEnabled = true;
        _dots.Children.Clear();
        for (var i = 0; i < Steps; i++)
        {
            var dot = new Border { Width = i == step ? 24 : 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(3, 0, 3, 0) };
            dot.SetResourceReference(Border.BackgroundProperty, i <= step ? "Sky.Accent" : "Sky.StrokeStrong");
            _dots.Children.Add(dot);
        }
        System.Windows.Automation.AutomationProperties.SetName(_dots, $"Step {step + 1} of {Steps}");
        _page.Content = step switch
        {
            0 => PickModel(),
            _ => VoiceAndShortcut(),
        };
    }

    private UIElement PickModel()
    {
        var detail = new ContentControl();
        var panel = Ui.Vertical(
            Ui.Title("Talk or type. Skyfall does it."),
            Ui.Caption("Pick the AI model that plans the steps. Skyfall asks before sharing anything with it, and you can change it any time in Settings."));
        var choices = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
        var options = new (VendorInfo Vendor, string Blurb)[]
        {
            (Vendors.Anthropic, "Claude — careful and accurate. Recommended."),
            (Vendors.OpenAI, "GPT models from OpenAI."),
            (Vendors.Gemini, "Google Gemini — fast, reads screens well."),
            (Vendors.OpenRouter, "One key for hundreds of models."),
            (Vendors.Ollama, "A model running on this PC. Nothing leaves it."),
            (Vendors.Demo, "Offline demo. No key; does simple things only."),
        };
        void Render()
        {
            choices.Children.Clear();
            foreach (var (vendor, blurb) in options)
            {
                var selected = vendor == _vendor;
                var card = new Border
                {
                    Width = 216, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(selected ? 2 : 1), Cursor = System.Windows.Input.Cursors.Hand,
                    Child = Ui.Vertical(Ui.Text(vendor.DisplayName, strong: true), Ui.Caption(blurb)),
                };
                card.SetResourceReference(Border.BackgroundProperty, selected ? "Sky.CardHover" : "Sky.Card");
                card.SetResourceReference(Border.BorderBrushProperty, selected ? "Sky.Accent" : "Sky.Stroke");
                System.Windows.Automation.AutomationProperties.SetName(card, vendor.DisplayName + (selected ? ", selected" : ""));
                void Choose()
                {
                    _vendor = vendor;
                    _engine.Settings.Update(s => s.Planner = $"{vendor.Id}:{vendor.DefaultPlanner}");
                    Render();
                    // Keep keyboard focus on the card that was just chosen.
                    choices.Children.OfType<Border>().ElementAtOrDefault(Array.FindIndex(options, o => o.Vendor == vendor))?.Focus();
                }
                card.Focusable = true;
                card.FocusVisualStyle = (Style)FindResource("Sky.FocusVisual");
                card.MouseLeftButtonUp += (_, _) => Choose();
                card.KeyDown += (_, e) =>
                {
                    if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)
                    {
                        Choose();
                        e.Handled = true;
                    }
                };
                choices.Children.Add(card);
            }
            detail.Content = KeyEntry(_vendor);
        }
        Render();
        panel.Children.Add(choices);
        panel.Children.Add(detail);
        _engine.Settings.Update(s => s.Planner = $"{_vendor.Id}:{_vendor.DefaultPlanner}");
        return panel;
    }

    private UIElement KeyEntry(VendorInfo vendor)
    {
        if (vendor.KeyName is not { } keyName)
            return Ui.Card(Ui.Text(vendor == Vendors.Demo
                ? "The demo plans with simple rules on this PC. It can search, press named buttons and scroll — enough to see how Skyfall works."
                : $"Skyfall will talk to {vendor.DisplayName} at {vendor.DefaultBaseUrl}. Install it and pull a vision model first (for example: ollama pull {vendor.DefaultPlanner})."));

        if (_engine.Keys.Get(keyName) is not null)
            return Ui.Card(Ui.Status(_engine.Keys.IsSaved(keyName) ? $"Your {vendor.DisplayName} key is saved." : $"Found {keyName} in your environment — Skyfall will use it.", "Good"));

        var box = new PasswordBox { Padding = new Thickness(8, 6, 8, 6) };
        System.Windows.Automation.AutomationProperties.SetName(box, $"{vendor.DisplayName} API key");
        var result = Ui.Caption("Stored in Windows Credential Manager, encrypted for your account. Never shown again or written to a file.");
        var save = Ui.Button("Check and save", () => { }, ControlAppearance.Primary);
        save.Click += async (_, _) =>
        {
            var key = box.Password.Trim();
            if (key.Length < 8) { result.Text = "That key looks too short."; return; }
            save.IsEnabled = false;
            result.Text = "Checking with one small request…";
            var outcome = await KeyCheck.CheckAsync(_engine, vendor, key);
            save.IsEnabled = true;
            if (outcome.Ok || !outcome.BadKey)
            {
                _engine.Keys.Set(keyName, key);
                _page.Content = PickModel();
            }
            else result.Text = outcome.Message;
        };
        var link = new HyperlinkButton { Content = $"Get your {vendor.DisplayName.Split(' ')[0]} key", NavigateUri = vendor.KeyHelpUrl };
        return Ui.Card(
            new TextBlock { Text = $"Paste your {vendor.DisplayName} API key", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) },
            Ui.FieldRow(box, save),
            result,
            link,
            Ui.Caption("No key yet? You can continue: instant commands work without one, and you can add a key later in Settings."));
    }

    private UIElement VoiceAndShortcut()
    {
        var s = _engine.Settings.Current;
        var shortcut = Skyfall.Core.Commands.KeyChord.TryParse(s.TalkShortcut, out var c) ? c.Display : s.TalkShortcut;
        var choice = _engine.SpeechEngineChoice();
        var model = SpeechModels.Recommended(s.SpeechLanguage);
        var downloads = _engine.Downloads;
        var progress = new ProgressBar { Width = 320, Height = 4, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        var status = Ui.Caption(choice.Engine is { } e ? $"Voice is ready: {e.Name}." : "");
        var download = Ui.Button($"Download {model.Name} ({model.Size})", () => downloads.Start(model), ControlAppearance.Primary, SymbolRegular.ArrowDownload16);
        void Show()
        {
            var job = downloads.Running(model);
            var installed = LocalSpeech.IsInstalled(model);
            download.Visibility = installed || job is not null ? Visibility.Collapsed : Visibility.Visible;
            progress.Visibility = job is not null ? Visibility.Visible : Visibility.Collapsed;
            if (job is not null)
            {
                progress.Value = job.Progress * 100;
                status.Text = $"Downloading… {job.Progress:P0} of {model.Size}. You can finish setup; it keeps going in the background.";
            }
            else if (installed) status.Text = "Downloaded. Your voice stays on this PC.";
            else if (downloads.LastError(model) is { } err) status.Text = err;
            else if (LocalSpeech.PartialBytes(model) > 0) download.Content = "Resume download";
        }
        void OnChanged(SpeechModel m) { if (m == model) Show(); }
        downloads.Changed += OnChanged;
        Closed += (_, _) => downloads.Changed -= OnChanged;
        Show();
        return Ui.Vertical(
            Ui.Title("Talk or type"),
            Ui.Status($"Hold {shortcut}, say what you want, let go.", "Info"),
            Ui.Status($"Or tap {shortcut} and type it. Tab switches mode.", "Info"),
            Ui.Status("Esc twice stops everything.", "Good"),
            Ui.Section("Voice"),
            Ui.Caption($"{model.Name} runs on this PC: free, private, {model.Languages}. It downloads in the background."),
            Ui.Horizontal(download), progress, status);
    }
}
