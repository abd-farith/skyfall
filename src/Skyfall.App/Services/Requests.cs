using System.Text;
using Skyfall.Core.Agent;

namespace Skyfall.App.Services;

/// <summary>
/// Everything about asking Skyfall for something, apart from any window: the current mode, the
/// checks that would stop a request (busy, sharing not agreed), the short conversation used for
/// follow-ups, and running the request. The command bar, voice and Activity all go through here.
/// </summary>
public sealed class Requests(Engine engine)
{
    private readonly List<(string Asked, string Reply)> _turns = [];
    private readonly List<string> _recall = [];
    private AgentMode _mode = engine.Settings.Current.DefaultMode;

    /// <summary>The order used everywhere: the mode switch, Ctrl+1 to Ctrl+4 and Tab.</summary>
    public static readonly AgentMode[] Order = [AgentMode.Background, AgentMode.Guide, AgentMode.Drive, AgentMode.DryRun];

    public AgentMode Mode => _mode;
    public IReadOnlyList<string> Recall => _recall;

    public event Action<AgentMode>? ModeChanged;
    /// <summary>A request is about to run (text, mode, spoken).</summary>
    public event Action<string, AgentMode, bool>? Starting;
    public event Action<string, AgentMode, TaskResult>? Finished;

    /// <summary>Switches mode. Drive needs the user's go-ahead first: returns false until it is allowed.</summary>
    public bool SetMode(AgentMode mode)
    {
        if (mode == AgentMode.Drive && !engine.Settings.Current.AllowDrive) return false;
        _mode = mode;
        if (engine.Settings.Current.DefaultMode != mode) engine.Settings.Update(s => s.DefaultMode = mode);
        ModeChanged?.Invoke(mode);
        return true;
    }

    public void AllowDrive() => engine.Settings.Update(s => s.AllowDrive = true);

    /// <summary>The next mode in <see cref="Order"/>, skipping Drive while it isn't allowed.</summary>
    public AgentMode Next(int step = 1)
    {
        var i = Array.IndexOf(Order, _mode);
        for (var n = 0; n < Order.Length; n++)
        {
            i = (i + step + Order.Length) % Order.Length;
            if (Order[i] != AgentMode.Drive || engine.Settings.Current.AllowDrive) return Order[i];
        }
        return _mode;
    }

    /// <summary>Instant commands run on this PC with no model, so they need no key and no sharing consent.</summary>
    public bool IsInstant(string text)
    {
        var target = engine.Screen.TargetApp();
        var ctx = new InstantContext(1280, 720, new Skyfall.Core.Commands.PixelPoint(640, 360), target, DateTimeOffset.Now);
        return new InstantCommands().Match(text, ctx) is not null || RepeatWords.Contains(text.Trim().ToLowerInvariant().TrimEnd('.', '!'));
    }

    private static readonly HashSet<string> RepeatWords = ["again", "more", "a little more", "a bit more", "keep going", "once more"];

    /// <summary>Companies the user still has to agree to share with before this request can run (empty if none).</summary>
    public IReadOnlyList<string> ConsentNeeded(string text) =>
        engine.PlannerSpec.Vendor.Company is not null && !IsInstant(text) ? engine.MissingConsent() : [];

    public string ConsentSentence(IReadOnlyList<string> companies)
    {
        var scope = engine.Settings.Current.Share == Skyfall.Core.Data.ShareScope.OneApp
            ? $"the windows of {engine.Settings.Current.SharedApp ?? "the app you picked"}"
            : "a screenshot";
        return $"To do this, Skyfall sends {scope}, the app's controls and your request (and your voice, if you talk{(engine.ReplyVoiceCompany() is { } r && companies.Contains(r) ? ", and the replies it reads aloud" : "")}) to {string.Join(" and ", companies)} while it works. Password fields are hidden; nothing is sent while it's idle.";
    }

    public void Agree(IReadOnlyList<string> companies) =>
        engine.Settings.Update(s => { foreach (var c in companies) s.ConsentedCompanies.Add(c); });

    /// <summary>Runs a request in the current mode. Callers check <see cref="ConsentNeeded"/> and busy first.</summary>
    public async Task<TaskResult> RunAsync(string text, bool spoken, Skyfall.Core.Screen.ScreenRect? region = null, AgentMode? modeOverride = null)
    {
        _recall.Remove(text);
        _recall.Add(text);
        // The wording can pick the mode for this one request ("how do I…" → Guide); the chosen mode stays as it is.
        var mode = modeOverride ?? ModeIntent.For(text, _mode) ?? _mode;
        var conversation = Conversation();
        Starting?.Invoke(text, mode, spoken);
        var result = await engine.RunAsync(text, mode, spoken ? RequestOrigin.Voice : RequestOrigin.User, region, conversation: conversation);
        _turns.Add((text, result.Answer is { Length: > 0 } a ? a : result.Summary));
        if (_turns.Count > 4) _turns.RemoveAt(0);
        Finished?.Invoke(text, mode, result);
        return result;
    }

    /// <summary>
    /// Runs a request from an AI tool (MCP). Same path as the user's own requests, so the gate and the
    /// approval card apply, but with <see cref="RequestOrigin.Automation"/>: never Drive, and it stays
    /// out of the user's follow-up conversation and recall list.
    /// </summary>
    public async Task<TaskResult> RunAutomationAsync(string text, AgentMode mode, IReadOnlyList<string>? lines = null)
    {
        if (mode == AgentMode.Drive)
            return new TaskResult(TaskOutcome.Refused, Skyfall.Core.Automation.AutomationBridge.DriveRefusal, [], TimeSpan.Zero);
        if (engine.IsBusy)
            return new TaskResult(TaskOutcome.Refused, Skyfall.Core.Automation.AutomationBridge.BusyReply, [], TimeSpan.Zero);
        Starting?.Invoke(text, mode, false);
        var result = await engine.RunAsync(text, mode, RequestOrigin.Automation, lines: lines);
        Finished?.Invoke(text, mode, result);
        return result;
    }

    /// <summary>Types text into the app the user was working in (the answer card's "Type it").</summary>
    public async Task<TaskResult?> InsertTextAsync(string text)
    {
        if (engine.IsBusy) return null;
        var escaped = text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
        var mode = _mode is AgentMode.Drive ? AgentMode.Drive : AgentMode.Background;
        return await engine.RunAsync("Type the answer", mode, RequestOrigin.User, lines: [$"type \"{escaped}\""]);
    }

    private string? Conversation()
    {
        if (_turns.Count == 0) return null;
        var sb = new StringBuilder();
        foreach (var (asked, reply) in _turns)
        {
            sb.AppendLine($"User asked: {asked}");
            sb.AppendLine($"Skyfall: {reply}");
        }
        return sb.ToString();
    }
}
