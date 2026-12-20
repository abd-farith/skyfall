using System.Threading;
using System.Windows;
using Skyfall.App.Services;
using Skyfall.Core.Data;
using Velopack;
using Wpf.Ui.Appearance;

namespace Skyfall.App;

public partial class App : Application
{
    private const string InstanceName = "Skyfall.SingleInstance.v1";
    private Mutex? _single;
    private EventWaitHandle? _wake;
    private Shell? _shell;
    private McpHost? _mcp;

    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack first: Setup, updates and uninstall start Skyfall with hook arguments, and it handles and exits
        // for those here, before any window. It also installs a downloaded update on a normal start.
        // Not for --mcp-stdio: stdout must stay pure protocol, and an AI tool's bridge launch must never restart.
        // A second launch (it only wakes the running Skyfall) must not install a waiting update either: Velopack
        // would stop the running one, mid-task, to do it.
        if (!args.Contains("--mcp-stdio"))
        {
            var alreadyRunning = Mutex.TryOpenExisting(InstanceName, out var running);
            running?.Dispose();
            VelopackApp.Build()
                .SetAutoApplyOnStartup(!alreadyRunning)
                .OnBeforeUninstallFastCallback(_ => LoginItem.Remove())
                .Run();
        }

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // An AI tool started Skyfall as its stdio MCP server: bridge to the running instance and leave.
        // This must come before the single-instance check, and must write nothing but protocol to stdout.
        if (e.Args.Contains("--mcp-stdio"))
        {
            Shutdown(McpStdio.Run());
            return;
        }

        // One Skyfall at a time; a second launch just opens the palette of the first.
        _single = new Mutex(true, InstanceName, out var first);
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".wake");
        if (!first)
        {
            // This launch has the user's permission to come to the front; pass it on so the bar can take focus.
            AllowSetForegroundWindow(-1);
            _wake.Set();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log("UI error: " + args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log("Fatal: " + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log("Background error: " + args.Exception);
            args.SetObserved();
        };

        // Follow Windows light/dark, then lay Skyfall's night-sky palette over the Fluent defaults.
        // The library re-applies its own colours on every theme change, so re-apply ours after it.
        // SKYFALL_THEME=light|dark forces a theme (for screenshots and testing); otherwise follow Windows.
        var forced = Environment.GetEnvironmentVariable("SKYFALL_THEME")?.ToLowerInvariant();
        if (forced is "light" or "dark")
            ApplicationThemeManager.Apply(forced == "light" ? ApplicationTheme.Light : ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);
        else
            ApplicationThemeManager.ApplySystemTheme();
        Skyfall.App.Controls.ThemeTokens.Apply(ApplicationThemeManager.GetAppTheme());
        ApplicationThemeManager.Changed += (theme, _) => Dispatcher.BeginInvoke(() => Skyfall.App.Controls.ThemeTokens.Apply(theme));
        _shell = new Shell(this);
        _shell.Start(startHidden: e.Args.Contains("--background"));
        // Off until the user turns on "Let AI tools use Skyfall"; it starts and stops with that setting.
        _mcp = new McpHost(_shell.Engine, _shell.Requests, Dispatcher);

        var wake = _wake;
        new Thread(() =>
        {
            while (wake.WaitOne())
                Dispatcher.BeginInvoke(() => _shell?.ShowBar());
        }) { IsBackground = true, Name = "Skyfall wake" }.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    protected override void OnExit(ExitEventArgs e)
    {
        _mcp?.Dispose();
        _shell?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(SkyfallPaths.Logs);
            File.AppendAllText(Path.Combine(SkyfallPaths.Logs, "skyfall.log"),
                $"{DateTimeOffset.Now:O} {Skyfall.Core.Providers.Http.Scrub(message)}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }
}
