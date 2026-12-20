using Skyfall.Core.Providers;

namespace Skyfall.Core.Voice;

/// <summary>Which engine speaks replies.</summary>
public enum VoiceEngine { Windows, Supertonic, Gemini, Groq }

/// <summary>
/// The spoken-reply voice as stored in settings: null or a plain name is a Windows voice (as older versions
/// stored it); "supertonic:F1" is the on-device voice; "gemini:Kore" and "groq:troy" name a cloud voice.
/// </summary>
public sealed record VoiceId(VoiceEngine Engine, string? Name)
{
    public static readonly VoiceId WindowsDefault = new(VoiceEngine.Windows, null);

    private static readonly (string Prefix, VoiceEngine Engine)[] Prefixes =
    [
        ("supertonic:", VoiceEngine.Supertonic),
        ("gemini:", VoiceEngine.Gemini),
        ("groq:", VoiceEngine.Groq),
    ];

    public static VoiceId Parse(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting)) return WindowsDefault;
        foreach (var (prefix, engine) in Prefixes)
            if (setting.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return new VoiceId(engine, setting[prefix.Length..]);
        return new VoiceId(VoiceEngine.Windows, setting);
    }

    /// <summary>The settings value: null for the Windows default.</summary>
    public string? Setting => Engine switch
    {
        VoiceEngine.Windows => Name,
        _ => $"{Engine.ToString().ToLowerInvariant()}:{Name}",
    };
}

/// <summary>One choice in the voice picker.</summary>
public sealed record VoiceOption(string? Setting, string Label, string Group);

/// <summary>A cloud voice Skyfall offers, with a word that describes it.</summary>
public sealed record CloudVoice(string Name, string Description);

/// <summary>The voices Skyfall offers for spoken replies and which one is used.</summary>
public static class VoiceCatalogue
{
    /// <summary>A short list of Gemini's 30 prebuilt voices, with Google's own one-word descriptions.</summary>
    public static readonly IReadOnlyList<CloudVoice> Gemini =
    [
        new("Kore", "firm"), new("Puck", "upbeat"), new("Charon", "informative"), new("Aoede", "breezy"),
        new("Achird", "friendly"), new("Sulafat", "warm"), new("Iapetus", "clear"), new("Vindemiatrix", "gentle"),
    ];

    /// <summary>Groq's English Orpheus voices.</summary>
    public static readonly IReadOnlyList<CloudVoice> Groq =
    [
        new("troy", "male"), new("austin", "male"), new("daniel", "male"),
        new("hannah", "female"), new("diana", "female"), new("autumn", "female"),
    ];

    public const string WindowsGroup = "Windows";

    /// <summary>
    /// The picker's choices: Windows voices always; Supertonic once downloaded; a cloud company's voices only
    /// when its key is saved. The current choice is kept (marked unavailable) so the picker never silently
    /// shows another voice.
    /// </summary>
    public static IReadOnlyList<VoiceOption> Options(IReadOnlyList<string> windowsVoices, IKeyStore keys, bool supertonicInstalled, string? current)
    {
        var list = new List<VoiceOption> { new(null, "Windows default", WindowsGroup) };
        list.AddRange(windowsVoices.Select(v => new VoiceOption(v, v, WindowsGroup)));
        if (supertonicInstalled)
            list.AddRange(VoiceModels.SupertonicVoices.Select(v => new VoiceOption(new VoiceId(VoiceEngine.Supertonic, v).Setting, $"Supertonic · {VoiceModels.SupertonicLabel(v)} (on this PC)", "On this PC")));
        if (keys.Get(Vendors.Gemini.KeyName!) is not null)
            list.AddRange(Gemini.Select(v => new VoiceOption(new VoiceId(VoiceEngine.Gemini, v.Name).Setting, $"Gemini · {v.Name}, {v.Description}", "Gemini (Google)")));
        if (keys.Get(Vendors.Groq.KeyName!) is not null)
            list.AddRange(Groq.Select(v => new VoiceOption(new VoiceId(VoiceEngine.Groq, v.Name).Setting, $"Groq · {Title(v.Name)}, {v.Description}", "Groq")));
        if (current is not null && list.All(o => !string.Equals(o.Setting, current, StringComparison.OrdinalIgnoreCase)))
            list.Add(new VoiceOption(current, $"{Label(VoiceId.Parse(current))} (not available)", "Unavailable"));
        return list;
    }

    public static string Label(VoiceId id) => id.Engine switch
    {
        VoiceEngine.Supertonic => $"Supertonic · {VoiceModels.SupertonicLabel(id.Name ?? "")}",
        VoiceEngine.Gemini => $"Gemini · {id.Name}",
        VoiceEngine.Groq => $"Groq · {Title(id.Name ?? "")}",
        _ => id.Name ?? "Windows default",
    };

    /// <summary>The company that hears replies spoken with this voice; null when it stays on this PC.</summary>
    public static string? CompanyOf(VoiceId id) => id.Engine switch
    {
        VoiceEngine.Gemini => Vendors.Gemini.Company,
        VoiceEngine.Groq => Vendors.Groq.Company,
        _ => null,
    };

    /// <summary>
    /// The voice that will actually speak: the chosen one when it can, otherwise the Windows default with
    /// the reason in plain words (no key, not agreed to share yet, or a voice that no longer exists).
    /// </summary>
    public static VoicePick Pick(string? setting, IKeyStore keys, Func<string, bool> hasConsent, bool supertonicInstalled)
    {
        var id = VoiceId.Parse(setting);
        switch (id.Engine)
        {
            case VoiceEngine.Windows:
                return new VoicePick(id, null, null);
            case VoiceEngine.Supertonic:
            {
                var known = VoiceModels.SupertonicVoices.FirstOrDefault(v => string.Equals(v, id.Name, StringComparison.OrdinalIgnoreCase));
                if (known is null) return Fallback("That Supertonic voice doesn't exist, so Windows' voice is used. Pick another in Settings › Voice.");
                if (!supertonicInstalled) return Fallback("Supertonic isn't downloaded (Settings › Voice), so Windows' voice is used.");
                return new VoicePick(id with { Name = known }, null, null);
            }
            case VoiceEngine.Gemini or VoiceEngine.Groq:
            {
                var (vendor, voices) = id.Engine == VoiceEngine.Gemini ? (Vendors.Gemini, Gemini) : (Vendors.Groq, Groq);
                var known = voices.FirstOrDefault(v => string.Equals(v.Name, id.Name, StringComparison.OrdinalIgnoreCase));
                if (known is null)
                    return Fallback($"That {vendor.Company} voice isn't offered any more, so Windows' voice is used. Pick another in Settings › Voice.");
                if (keys.Get(vendor.KeyName!) is null)
                    return Fallback($"{Label(id)} needs a {vendor.Company} key (Settings › Model & keys), so Windows' voice is used.");
                if (!hasConsent(vendor.Company!))
                    return Fallback($"{Label(id)} sends your replies' text to {vendor.Company}. Agree to share with {vendor.Company} first; until then Windows' voice is used.");
                return new VoicePick(id with { Name = known.Name }, vendor.Company, null);
            }
            default:
                return Fallback("Unknown voice, so Windows' voice is used.");
        }
    }

    private static VoicePick Fallback(string problem) => new(VoiceId.WindowsDefault, null, problem);

    private static string Title(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
}

/// <summary>The voice to speak with, who hears the text (null: nobody, it stays on this PC), and why the choice fell back, if it did.</summary>
public sealed record VoicePick(VoiceId Voice, string? Company, string? Problem);
