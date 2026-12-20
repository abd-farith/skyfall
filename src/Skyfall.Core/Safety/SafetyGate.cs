using System.Text;
using Skyfall.Core.Agent;
using Skyfall.Core.Commands;
using Skyfall.Core.Screen;

namespace Skyfall.Core.Safety;

public enum Verdict { Allow, Confirm, Deny }

/// <summary>
/// What the gate decided for one command, and why (in plain words).
/// <para><see cref="AlwaysAsk"/>: asks even when approvals are turned off (closing, quitting, risky commands).</para>
/// <para><see cref="Critical"/>: an ask that waits for an explicit Allow (sending, deleting, paying, signing in,
/// closing, passwords and sensitive fields, risky dialogs, risky commands). Other asks go ahead when a short
/// countdown ends unless you cancel.</para>
/// </summary>
public sealed record GateDecision(Verdict Verdict, string Reason, string Rule, double? Risk = null, bool AlwaysAsk = false, bool Critical = false)
{
    public static GateDecision Allow(string rule, string reason = "") => new(Verdict.Allow, reason, rule);
    public static GateDecision Ask(string rule, string reason, bool always = false, double? risk = null, bool critical = false) =>
        new(Verdict.Confirm, reason, rule, risk, always, critical || always);
    public static GateDecision Refuse(string rule, string reason) => new(Verdict.Deny, reason, rule);
}

/// <summary>What the gate knows when it judges a command.</summary>
public sealed record GateContext(
    AgentMode Mode,
    string TaskText,
    ScreenSnapshot? Snapshot,
    bool ConfirmationsEnabled = true);

/// <summary>State carried across commands in the order they run.</summary>
public sealed class GateOrderState
{
    public HashSet<string> HeldKeys { get; } = new(StringComparer.Ordinal);
    public StringBuilder TypedSinceEnter { get; } = new();
    /// <summary>What the last click (or press, or focus) landed on: where typed text goes next.</summary>
    public ElementInfo? Clicked { get; set; }

    public void Reset()
    {
        HeldKeys.Clear();
        TypedSinceEnter.Clear();
        Clicked = null;
    }
}

public sealed record SafetyOptions
{
    /// <summary>Decider risk at or above this asks first.</summary>
    /// <summary>Decider risk at or above this asks. High on purpose: only important actions should interrupt.</summary>
    public double RiskThreshold { get; init; } = 0.8;
    public TimeSpan DeciderTimeout { get; init; } = TimeSpan.FromSeconds(2.5);
}

/// <summary>
/// Judges every command before it runs. Order of checks:
/// mode limits → never-type rules → always-ask keys → element floor → fast path → decider risk score.
/// <see cref="AssessAsync"/> may run concurrently for lines of one reply; <see cref="CheckInOrder"/>
/// runs as each command is about to execute, with the keys held at that moment.
/// </summary>
public sealed class SafetyGate(IDecider decider, IDecider fallback, SafetyOptions? options = null)
{
    private readonly SafetyOptions _options = options ?? new SafetyOptions();

    // Chords that always ask, even when confirmations are turned off: they close or quit things.
    private static readonly string[] CloseChords = ["alt+f4", "ctrl+w", "ctrl+f4", "ctrl+q", "ctrl+shift+w", "ctrl+shift+q"];
    private static readonly string[] SendChords = ["ctrl+enter", "ctrl+shift+enter", "alt+s", "ctrl+shift+s+enter"];
    private static readonly string[] SystemChords = ["win+r", "win+l", "win+x", "ctrl+shift+esc", "win+i"];
    private static readonly string[] DeleteChords = ["shift+delete"];
    private static readonly string[] Impossible = ["ctrl+alt+delete"];

    // Keys and chords that only move around or look; they never need a risk check.
    private static readonly HashSet<string> NavigationKeys = new(StringComparer.Ordinal)
    {
        "tab", "esc", "up", "down", "left", "right", "home", "end", "pageup", "pagedown",
    };
    // Saving is one of the important actions the user wants to approve.
    private static readonly string[] SaveChords = ["ctrl+s", "ctrl+shift+s"];

    private static readonly string[] SafeChords =
    [
        "ctrl+c", "ctrl+a", "ctrl+z", "ctrl+y", "ctrl+f", "ctrl+t", "ctrl+l", "ctrl+tab", "ctrl+shift+tab", "ctrl+plus",
        "ctrl+equals", "ctrl+minus", "ctrl+0", "ctrl+home", "ctrl+end", "alt+left", "alt+right", "f5", "ctrl+r", "ctrl+n",
        "ctrl+b", "ctrl+i", "ctrl+u", "ctrl+shift+t", "ctrl+left", "ctrl+right", "shift+tab", "ctrl+pageup",
        "ctrl+pagedown", "f3", "shift+f3", "ctrl+g", "ctrl+h", "f2", "f11", "ctrl+shift+n", "alt+d", "f6",
        "shift+up", "shift+down", "shift+left", "shift+right", "shift+home", "shift+end", "ctrl+shift+left", "ctrl+shift+right",
    ];

    // Chords that would act outside the target app. Background mode keeps to one app.
    private static bool IsGlobalChord(KeyChord c) =>
        c.Has("win") || c.Is("alt+tab") || c.Is("alt+shift+tab") || c.Is("alt+esc") || c.Is("ctrl+esc") || c.Is("ctrl+alt+tab");

    public async Task<GateDecision> AssessAsync(Command command, GateContext ctx, CancellationToken ct)
    {
        var quick = AssessRules(command, ctx);
        if (quick is not null) return Finalize(quick, ctx);

        // Needs a judgement: ask the decider, fall back to the offline heuristic.
        var question = RiskQuestion.For(command, ctx);
        double risk;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.DeciderTimeout);
            risk = await decider.RiskAsync(question, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            risk = await fallback.RiskAsync(question, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            risk = await fallback.RiskAsync(question, ct).ConfigureAwait(false);
        }

        var decision = risk >= _options.RiskThreshold
            ? GateDecision.Ask("risk-score", $"This might be hard to undo (risk {risk:0.00})", risk: risk)
            : new GateDecision(Verdict.Allow, "", "risk-score", risk);
        return Finalize(decision, ctx);
    }

    /// <summary>The checks that need no model. Returns null when a decider judgement is needed.</summary>
    internal GateDecision? AssessRules(Command command, GateContext ctx)
    {
        var elements = ctx.Snapshot?.Elements ?? ElementTable.Empty;

        // Guide mode explains; it never acts.
        if (ctx.Mode == AgentMode.Guide && command.Acts)
            return GateDecision.Refuse("guide-no-act", "Guide mode only points and explains; it never clicks or types");

        switch (command)
        {
            case WaitCommand or SayCommand or NoteCommand or DoneCommand or TaskCommand or ZoomCommand
                or PointCommand or DrawCommand or MoveCommand or ScrollCommand:
                return GateDecision.Allow("no-effect");

            case OpenCommand open:
                return OpenTargetRules.Check(open.Target) is { } bad
                    ? GateDecision.Refuse("open-target", bad)
                    : GateDecision.Allow("open");

            case CopyRegionCommand:
                return GateDecision.Allow("copy-region");

            case RunCommand run:
            {
                if (ctx.Mode is not (AgentMode.Drive or AgentMode.DryRun))
                    return GateDecision.Refuse("run-drive-only", "Running commands is a Drive mode ability; do it through the app instead");
                if (ShellRules.Denied(run.Script) is { } hit)
                    return GateDecision.Refuse($"deny:{hit.Rule}", $"Skyfall never runs a command that {hit.Reason}");
                var judged = ShellRules.Judge(run.Script);
                return judged.Kind switch
                {
                    // Shown with the exact command, even when approvals are turned off.
                    ShellRules.Kind.AlwaysAsk => GateDecision.Ask("run-ask", $"Run a command that {judged.Reason}", always: true, critical: true),
                    ShellRules.Kind.ReadOnly => GateDecision.Allow("run-read-only", "The command only reads"),
                    _ => null,
                };
            }

            case TypeCommand type:
            {
                if (DenyRules.Denied(type.Text) is { } hit)
                    return GateDecision.Refuse($"deny:{hit.Rule}", $"Skyfall never types text that {hit.Reason}");
                var target = type.Element is { } n ? elements[n] : elements.Focused;
                if (type.Element is { } m && target is null)
                    return GateDecision.Refuse("element-missing", $"#{m} is not on screen any more");
                if (target is not null && target.Has(ElementFlags.Password))
                    return GateDecision.Ask("password-field", "Enter text into a password field", critical: true);
                if (target is not null && RiskVocabulary.HasSensitiveWord(target.Naming))
                    return GateDecision.Ask("sensitive-field", $"Fill in \"{target.Name}\", which holds sensitive details", critical: true);
                if (DenyRules.NeedsAsking(type.Text) is { } ask)
                    return GateDecision.Ask($"ask:{ask.Rule}", $"Type text that {ask.Reason}");
                // Line breaks in a document or a multi-line box are just lines (a list, a note); elsewhere one can send or run things.
                if (type.Text.Contains('\n'))
                    return target is not null && IsLineEditor(target)
                        ? GateDecision.Allow("document-lines", "Lines of text into a document")
                        : GateDecision.Ask("multiline", "Type several lines (a line break can send or run things)");
                if (target is not null && IsFastPathField(target))
                    return GateDecision.Allow("fast-path", "Plain text into a named field");
                return null;
            }

            case PressCommand press:
                return AssessChord(press.Chord, ctx, elements);

            case HoldKeyCommand hold:
                if (KeyChord.Modifiers.Contains(hold.Key) || NavigationKeys.Contains(hold.Key) || hold.Key == "shift")
                    return GateDecision.Allow("hold-key");
                return null;

            case ReleaseKeyCommand or ReleaseMouseCommand:
                return GateDecision.Allow("release");

            case ElementPressCommand ep:
            {
                var e = elements[ep.Element];
                if (e is null) return GateDecision.Refuse("element-missing", $"#{ep.Element} is not on screen any more");
                if (e.Has(ElementFlags.Disabled)) return GateDecision.Refuse("element-disabled", $"\"{e.Name}\" is disabled");
                // An ordinary control (no send/submit/save/pay/delete/sign-in words, no risky dialog) just runs.
                return ElementFloor(e) ?? GateDecision.Allow(IsHarmlessControl(e) ? "harmless-control" : "plain-control");
            }

            case FocusCommand f:
            {
                var e = elements[f.Element];
                return e is null
                    ? GateDecision.Refuse("element-missing", $"#{f.Element} is not on screen any more")
                    : GateDecision.Allow("focus");
            }

            case ClickCommand click:
            {
                if (click.Button == MouseButton.Right) return GateDecision.Allow("context-menu");
                var e = elements.HitTest(click.At);
                if (e is not null)
                {
                    if (ElementFloor(e) is { } floor) return floor;
                    return GateDecision.Allow(IsHarmlessControl(e) ? "harmless-control" : "plain-control");
                }
                return null;
            }

            case DragCommand:
            case HoldMouseCommand:
                return null;
        }
        return null;
    }

    private GateDecision? AssessChord(KeyChord chord, GateContext ctx, ElementTable elements)
    {
        var s = chord.ToString();
        if (Impossible.Contains(s)) return GateDecision.Refuse("impossible-chord", "Windows does not let apps press Ctrl+Alt+Delete");
        if (ctx.Mode == AgentMode.Background && IsGlobalChord(chord))
            return GateDecision.Refuse("background-global", $"{chord.Display} would act outside the app; switch to Drive mode for that");
        if (CloseChords.Any(chord.Is)) return GateDecision.Ask("close", $"{chord.Display} closes a window or quits an app", always: true, critical: true);
        if (SendChords.Any(chord.Is)) return GateDecision.Ask("send-chord", $"{chord.Display} usually sends", critical: true);
        if (SystemChords.Any(chord.Is)) return GateDecision.Ask("system-chord", $"{chord.Display} opens a system tool");
        if (DeleteChords.Any(chord.Is)) return GateDecision.Ask("delete-chord", $"{chord.Display} deletes without the Recycle Bin", critical: true);

        var app = ctx.Snapshot?.App;
        if (app?.IsFileManager == true && (chord.Is("delete") || chord.Is("ctrl+d")))
            return GateDecision.Ask("delete-files", "Delete the selected files", critical: true);

        if (chord.MainKey is "enter" or "space" && chord.ModifierKeys.All(m => m == "shift"))
        {
            var focus = elements.Focused;
            if (focus is null)
                return ctx.Snapshot is null || elements.Count == 0
                    ? null // nothing to judge by: let the decider look at the picture
                    : GateDecision.Ask("focus-unknown", $"Press {chord.Display} without knowing what has focus");
            if (ElementFloor(focus) is { } floor) return floor;
            if (chord.MainKey == "enter" && focus.Has(ElementFlags.TextInput)
                && !focus.Has(ElementFlags.Search) && !focus.Has(ElementFlags.AddressBar)
                && focus.Role is not "document" && !IsLineEditor(focus))
            {
                return GateDecision.Ask("enter-in-field", $"Press Enter in \"{focus.Name}\" (this may send it)");
            }
            return IsHarmlessControl(focus) || focus.Has(ElementFlags.Search) || focus.Has(ElementFlags.AddressBar)
                ? GateDecision.Allow("enter-safe")
                : null;
        }

        if (chord.IsModifierOnly) return GateDecision.Allow("modifier-only");
        if (chord.ModifierKeys.Any() is false && (NavigationKeys.Contains(chord.MainKey!) || chord.MainKey!.StartsWith('f')))
            return GateDecision.Allow("navigation");
        if (SaveChords.Any(chord.Is)) return GateDecision.Ask("save-chord", $"{chord.Display} saves", critical: true);
        if (SafeChords.Any(chord.Is)) return GateDecision.Allow("safe-chord");
        if (!chord.ModifierKeys.Any() && chord.MainKey!.Length == 1) return GateDecision.Allow("single-key");
        if (chord.Is("backspace") || chord.Is("delete")) return GateDecision.Allow("edit-key");
        return null;
    }

    // Roles whose names are content (an email's subject and preview, a file name, a tab title), not a command.
    private static readonly HashSet<string> ContentRoles =
        ["listitem", "dataitem", "treeitem", "tab", "tabitem", "headeritem", "row", "cell", "option", "document", "text", "image", "group", "pane"];

    /// <summary>
    /// True when the element's name reads like an action label ("Send", "Delete conversation", "Pay now"),
    /// so risky words in it mean the click commits something. False for content: an inbox row named
    /// "Payment received — Confirm your invite…" is opened to be read, not a payment or a confirmation.
    /// Short names still count on content roles too, so a list item that is just "Delete" asks.
    /// </summary>
    public static bool NamesAnAction(ElementInfo e)
    {
        if (e.Role is "button" or "menuitem" or "checkbox" or "radio") return true; // always commands, however long the label
        var words = e.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return ContentRoles.Contains(e.Role) ? words <= 2 : words <= 6;
    }

    /// <summary>
    /// Asks regardless of any risk score when the element itself says the action is risky. Words that send,
    /// delete, pay, sign in or close something for good are critical; milder ones ("Confirm", "Accept") are
    /// critical only inside a dialog about something risky.
    /// </summary>
    private static GateDecision? ElementFloor(ElementInfo e)
    {
        if (NamesAnAction(e) && RiskVocabulary.FirstRiskWord(e.Naming) is { } word && !RiskVocabulary.IsBackOut(e.Name))
        {
            var critical = RiskVocabulary.HasCriticalWord(e.Naming)
                || (e.Has(ElementFlags.InDialog) && RiskVocabulary.HasRiskWord(e.DialogText));
            return GateDecision.Ask("risky-element", $"\"{Short(e.Name)}\" looks like it {Explain(word)}", critical: critical);
        }
        if (e.Has(ElementFlags.InDialog) && !RiskVocabulary.IsBackOut(e.Name)
            && RiskVocabulary.FirstRiskWord(e.DialogText) is { } dword)
            return GateDecision.Ask("risky-dialog", $"Answer a dialog about \"{dword}\" with \"{Short(e.Name)}\"", critical: true);
        return null;
    }

    /// <summary>A text editor where Enter starts a new line: a document, or a multi-line box that isn't a chat or message composer.</summary>
    internal static bool IsLineEditor(ElementInfo e) =>
        (e.Role == "document" || (e.Has(ElementFlags.TextInput) && e.Has(ElementFlags.MultiLine)))
        && !e.Has(ElementFlags.ReadOnly)
        && !RiskVocabulary.HasSensitiveWord(e.Naming)
        && !LooksLikeComposer(e.Naming);

    private static bool LooksLikeComposer(string naming)
    {
        var n = naming.ToLowerInvariant();
        return n.Contains("message") || n.Contains("reply") || n.Contains("chat") || n.Contains("comment") || n.Contains("prompt");
    }

    private static bool IsFastPathField(ElementInfo e) =>
        e.Has(ElementFlags.TextInput) && !e.Has(ElementFlags.Password) && !e.Has(ElementFlags.InDialog)
        && !e.Has(ElementFlags.ReadOnly) && e.Name.Length > 0
        && !RiskVocabulary.HasRiskWord(e.Naming) && !RiskVocabulary.HasSensitiveWord(e.Naming);

    private static bool IsHarmlessControl(ElementInfo e) =>
        e.Role is "tab" or "tabitem" or "menuitem" or "menu" or "treeitem" or "listitem" or "expander" or "combobox"
            or "edit" or "textbox" or "search" or "scrollbar" or "slider" or "spinner" or "header" or "headeritem"
            or "dataitem" or "row" or "cell" or "option"
        && !e.Has(ElementFlags.InDialog);

    private static string Explain(string word) => RiskVocabulary.KindOf(word) switch
    {
        RiskVocabulary.RiskKind.Sends => "sends something",
        RiskVocabulary.RiskKind.Deletes => "deletes something",
        RiskVocabulary.RiskKind.Spends => "spends money",
        RiskVocabulary.RiskKind.SignsIn => "signs in or grants access",
        RiskVocabulary.RiskKind.Ends => "closes or ends something",
        RiskVocabulary.RiskKind.Saves => "saves something",
        _ => $"commits something (\"{word}\")",
    };

    private static string Short(string s) => s.Length <= 40 ? s : s[..40] + "…";

    private static GateDecision Finalize(GateDecision d, GateContext ctx)
    {
        if (d.Verdict == Verdict.Confirm && !d.AlwaysAsk && !ctx.ConfirmationsEnabled)
            return d with { Verdict = Verdict.Allow, Reason = d.Reason + " (asking is turned off)" };
        return d;
    }

    /// <summary>
    /// Runs as each command is about to execute, in order. Catches what only shows up in sequence:
    /// a held modifier turning a key into a dangerous chord, and a line of typed text that becomes
    /// dangerous as a whole when Enter is pressed.
    /// </summary>
    public GateDecision CheckInOrder(Command command, GateDecision assessed, GateContext ctx, GateOrderState state)
    {
        if (assessed.Verdict == Verdict.Deny) return assessed;

        // Lines typed (or Enter pressed) right after clicking into a document: the screen read before the click
        // didn't know where focus would be, but the click did. A document takes line breaks as lines.
        if (assessed is { Verdict: Verdict.Confirm, Rule: "multiline" or "focus-unknown" or "enter-in-field" }
            && state.Clicked is { } clicked && IsLineEditor(clicked)
            && (command is TypeCommand { Element: null } || command is PressCommand { Chord.MainKey: "enter" }))
            assessed = GateDecision.Allow("document-lines", "Lines of text into a document");

        var elements = ctx.Snapshot?.Elements ?? ElementTable.Empty;
        switch (command)
        {
            case ClickCommand click:
                state.Clicked = elements.HitTest(click.At);
                break;
            case ElementPressCommand press:
                state.Clicked = elements[press.Element];
                break;
            case FocusCommand focus:
                state.Clicked = elements[focus.Element];
                break;
            case TypeCommand { Element: { } into }:
                state.Clicked = elements[into];
                break;
            case PressCommand { Chord.MainKey: not "enter" } other when !other.Chord.IsModifierOnly && other.Chord.MainKey is "tab" or "escape":
                state.Clicked = null; // focus moved somewhere else
                break;
        }

        switch (command)
        {
            case HoldKeyCommand hold:
                state.HeldKeys.Add(hold.Key);
                break;
            case ReleaseKeyCommand rel:
                state.HeldKeys.Remove(rel.Key);
                break;
            case PressCommand press when state.HeldKeys.Count > 0:
            {
                var combined = string.Join("+", state.HeldKeys.Concat(press.Chord.Keys));
                if (KeyChord.TryParse(combined, out var chord) && !chord.Equals(press.Chord))
                {
                    var again = AssessChord(chord, ctx, ctx.Snapshot?.Elements ?? ElementTable.Empty);
                    if (again is { Verdict: not Verdict.Allow }) return Finalize(again, ctx);
                }
                break;
            }
            case TypeCommand type:
            {
                if (state.HeldKeys.Overlaps(["ctrl", "alt", "win"]))
                    return GateDecision.Refuse("type-with-modifier", "Typing while Ctrl, Alt or Win is held would trigger shortcuts");
                foreach (var ch in type.Text)
                {
                    if (ch == '\n') state.TypedSinceEnter.Clear();
                    else if (state.TypedSinceEnter.Length < 4000) state.TypedSinceEnter.Append(ch);
                }
                if (DenyRules.Denied(state.TypedSinceEnter.ToString()) is { } hit)
                    return GateDecision.Refuse($"deny-line:{hit.Rule}", $"Together, the typed line {hit.Reason}");
                break;
            }
        }

        if (command is PressCommand { Chord.MainKey: "enter" })
        {
            var line = state.TypedSinceEnter.ToString();
            state.TypedSinceEnter.Clear();
            if (DenyRules.Denied(line) is { } hit)
                return GateDecision.Refuse($"deny-line:{hit.Rule}", $"Pressing Enter would run a line that {hit.Reason}");
        }
        return assessed;
    }
}

/// <summary>Checks what <c>open</c> may open: apps, folders, and web or mail links only.</summary>
public static class OpenTargetRules
{
    /// <returns>A reason to refuse, or null when the target is fine.</returns>
    public static string? Check(string target)
    {
        var t = target.Trim();
        if (t.Length == 0) return "Nothing to open";
        if (t.Length > 2048) return "That address is too long";
        var colon = t.IndexOf(':');
        if (colon > 1 && !t.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var scheme = t[..colon].ToLowerInvariant();
            if (scheme is "http" or "https" or "mailto") return null;
            if (scheme.Length == 1) return null; // a drive letter: C:\Users
            return $"Skyfall opens apps, folders and http/https/mailto links only, not \"{scheme}:\" links";
        }
        var lower = t.ToLowerInvariant();
        string[] blocked = [".exe", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".scr", ".hta", ".lnk", ".reg", ".com", ".pif"];
        if (blocked.Any(lower.EndsWith) && (t.Contains('\\') || t.Contains('/')))
            return "Skyfall opens apps by name, not by running program files";
        return null;
    }
}
