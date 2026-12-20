using System.Text.Json;
using System.Text.Json.Serialization;
using Skyfall.Core.Agent;
using Skyfall.Core.Providers;

namespace Skyfall.Core.Data;

public static class SkyfallPaths
{
    private static string? _root;

    /// <summary>%LOCALAPPDATA%\Skyfall, or an override for tests.</summary>
    public static string Root
    {
        get => _root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skyfall");
        set => _root = value;
    }

    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Database => Path.Combine(Root, "skyfall.db");
    public static string AppNotes => Path.Combine(Root, "app-notes.json");
    public static string Memory => Path.Combine(Root, "memory.json");
    public static string Models => Path.Combine(Root, "models");
    public static string Logs => Path.Combine(Root, "logs");

    public static void Ensure() => Directory.CreateDirectory(Root);
}

public enum ShareScope { WholeScreen, OneApp }
public enum SpeechEngine { Auto, Cloud, OnThisPc, Off }
public enum PointerTolerance { Sensitive, Standard, Assistive }
public enum CompanionSpeed { Slow, Normal, Fast }

public sealed class SkyfallSettings
{
    // Model
    public string Planner { get; set; } = "demo:scripted";
    /// <summary>Null means the planner vendor's default decision model (or offline heuristics with no key).</summary>
    public string? Decider { get; set; }
    public Effort Effort { get; set; } = Effort.Balanced; // Fast cut corners on multi-step jobs
    public Dictionary<string, string> BaseUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Behaviour
    public AgentMode DefaultMode { get; set; } = AgentMode.Background;
    public bool AllowDrive { get; set; }
    public bool ConfirmationsEnabled { get; set; } = true;
    /// <summary>How long a critical approval (send, delete, pay, sign in, close) waits for Allow before it counts as no.</summary>
    public int ConfirmSeconds { get; set; } = 60;
    public bool VerifyDone { get; set; } = true;
    public PointerTolerance Tolerance { get; set; } = PointerTolerance.Standard;

    // Privacy
    public ShareScope Share { get; set; } = ShareScope.WholeScreen;
    public string? SharedApp { get; set; }
    public HashSet<string> ConsentedCompanies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool RememberHistory { get; set; } = true;
    public bool MemoryEnabled { get; set; } = true;
    public bool AppNotesEnabled { get; set; } = true;

    // Voice
    public string TalkShortcut { get; set; } = "ctrl+alt+space";
    public SpeechEngine Speech { get; set; } = SpeechEngine.Off; // voice is opt-in: typing at the pointer is the default
    public string LocalSpeechModel { get; set; } = "large-v3-turbo";
    /// <summary>GPU index for on-device speech; -1 picks automatically (discrete over integrated) and remembers it.</summary>
    public int SpeechGpuDevice { get; set; } = -1;
    public string? Microphone { get; set; }
    public string SpeechLanguage { get; set; } = "auto";
    public bool SpeakReplies { get; set; }
    public string? Voice { get; set; }
    public int SpeechRate { get; set; }

    // Companion
    public bool ShowCompanion { get; set; } = true;
    public bool CompanionFollowsCursor { get; set; }
    public CompanionSpeed CompanionSpeed { get; set; } = CompanionSpeed.Normal;
    public bool AllowDrawing { get; set; } = true;

    // App
    public bool StartAtLogin { get; set; }
    public bool OnboardingDone { get; set; }
    public bool CollapseWhileWorking { get; set; } = true;
    public int MonitorIndex { get; set; } = -1;

    // AI tools (MCP). Off until the user turns it on; listens on 127.0.0.1 only.
    public bool AllowAiTools { get; set; }
    public int AiToolsPort { get; set; } = 47615;

    public ProviderSpec PlannerSpec()
    {
        try { return ProviderSpec.Parse(Planner); }
        catch (FormatException) { return new ProviderSpec(Vendors.Demo, "scripted"); }
    }

    public string? BaseUrlFor(string vendorId) => BaseUrls.TryGetValue(vendorId, out var u) && u.Length > 0 ? u : null;
}

/// <summary>Loads and saves settings as JSON; writes are atomic so a crash never leaves half a file.</summary>
public sealed class SettingsStore : IConsentChecker
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly object _lock = new();

    public SettingsStore(string? path = null)
    {
        _path = path ?? SkyfallPaths.Settings;
        Current = Load();
    }

    public SkyfallSettings Current { get; private set; }

    public event Action<SkyfallSettings>? Changed;

    private SkyfallSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<SkyfallSettings>(File.ReadAllText(_path), Json) ?? new SkyfallSettings();
                // JSON loses the case-insensitive comparers; put them back.
                loaded.ConsentedCompanies = new HashSet<string>(loaded.ConsentedCompanies, StringComparer.OrdinalIgnoreCase);
                loaded.BaseUrls = new Dictionary<string, string>(loaded.BaseUrls, StringComparer.OrdinalIgnoreCase);
                return loaded;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // A corrupt settings file must not stop the app; keep a copy and start fresh.
            try { File.Copy(_path, _path + ".broken", overwrite: true); } catch { /* ignore */ }
        }
        return new SkyfallSettings();
    }

    public void Update(Action<SkyfallSettings> change)
    {
        lock (_lock)
        {
            change(Current);
            Save();
        }
        Changed?.Invoke(Current);
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    public bool HasConsent(string company) => Current.ConsentedCompanies.Contains(company);

    /// <summary>The companies that would receive data with the current settings, for the consent screen.</summary>
    public IReadOnlyList<string> RecipientsFor(SkyfallSettings s)
    {
        var list = new List<string>();
        void Add(string? c)
        {
            if (c is not null && !list.Contains(c, StringComparer.OrdinalIgnoreCase)) list.Add(c);
        }
        Add(s.PlannerSpec().Vendor.Company);
        if (s.Decider is { } d)
        {
            try { Add(ProviderSpec.Parse(d).Vendor.Company); } catch (FormatException) { }
        }
        return list;
    }
}
