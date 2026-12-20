using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace Skyfall.App.Controls;

/// <summary>
/// Skyfall's colour system: "night sky and starlight". Ink-blue neutrals tinted toward the night sky,
/// one warm starlight accent reserved for actions, selection and focus, and plain state colours.
/// Light and dark are each composed (not inverted) and follow Windows. Values are written as
/// app-level resources so they win over the Fluent library's defaults, and re-applied when the
/// Windows theme changes.
/// </summary>
public static class ThemeTokens
{
    private sealed record Set(
        string Ground, string Rail, string Card, string CardHover, string Control, string ControlHover, string ControlPressed,
        string Input, string Stroke, string StrokeStrong,
        string Text1, string Text2, string Text3, string TextDisabled,
        string Accent, string AccentHover, string AccentPressed, string OnAccent, string AccentText, string AccentTint,
        string Bubble, string SubtleHover, string SubtlePressed,
        string Good, string Warn, string Bad, string Info);

    private static readonly Set Dark = new(
        Ground: "#0E1322", Rail: "#121A2C", Card: "#172038", CardHover: "#1C2642", Control: "#1B2440", ControlHover: "#222C4C", ControlPressed: "#18203A",
        Input: "#111829", Stroke: "#26304C", StrokeStrong: "#36415F",
        Text1: "#ECEFF7", Text2: "#A7B0C5", Text3: "#7D879E", TextDisabled: "#59627A",
        Accent: "#F4C15D", AccentHover: "#F7CD78", AccentPressed: "#E2AD44", OnAccent: "#1B1406", AccentText: "#F4C15D", AccentTint: "#26F4C15D",
        Bubble: "#1F2945", SubtleHover: "#1A2340", SubtlePressed: "#16203A",
        Good: "#4ADE80", Warn: "#FB923C", Bad: "#F87171", Info: "#7CB8F0");

    private static readonly Set Light = new(
        Ground: "#F4F5F9", Rail: "#EAECF3", Card: "#FFFFFF", CardHover: "#F8F9FC", Control: "#FFFFFF", ControlHover: "#F5F6FA", ControlPressed: "#ECEEF4",
        Input: "#FFFFFF", Stroke: "#D6DAE5", StrokeStrong: "#BFC6D6",
        Text1: "#121729", Text2: "#465068", Text3: "#5F6982", TextDisabled: "#9AA2B5",
        Accent: "#E8AA36", AccentHover: "#EDB64F", AccentPressed: "#D49A27", OnAccent: "#1B1406", AccentText: "#8A5800", AccentTint: "#33E8AA36",
        Bubble: "#E4E8F2", SubtleHover: "#E6E9F1", SubtlePressed: "#DDE1EB",
        Good: "#15803D", Warn: "#C2410C", Bad: "#B91C1C", Info: "#1D6FB8");

    /// <summary>The overlays (companion, drawings, approval card) float over any app, so they keep the night palette in both themes.</summary>
    public static class Night
    {
        public static readonly Color Ground = Hex("#0E1322");
        public static readonly Color Surface = Hex("#F2121A2C");
        public static readonly Color Stroke = Hex("#36415F");
        public static readonly Color Text = Hex("#ECEFF7");
        public static readonly Color TextMuted = Hex("#A7B0C5");
        public static readonly Color Starlight = Hex("#F4C15D");
        public static readonly Color StarlightSoft = Hex("#F7D58C");
        public static readonly Color Ember = Hex("#FB923C");
        public static readonly Color Good = Hex("#4ADE80");
        public static readonly Color Bad = Hex("#F87171");
        public static readonly Color OnStarlight = Hex("#1B1406");
    }

    public static bool IsDark { get; private set; } = true;

    public static void Apply(ApplicationTheme theme)
    {
        IsDark = theme != ApplicationTheme.Light;
        var s = IsDark ? Dark : Light;
        var r = Application.Current.Resources;

        void Brush(string key, string hex) => r[key] = Frozen(hex);
        void Color(string key, string hex) => r[key] = Hex(hex);

        // Skyfall's own roles.
        Brush("Sky.Ground", s.Ground);
        Brush("Sky.Rail", s.Rail);
        Brush("Sky.Card", s.Card);
        Brush("Sky.CardHover", s.CardHover);
        Brush("Sky.Stroke", s.Stroke);
        Brush("Sky.StrokeStrong", s.StrokeStrong);
        Brush("Sky.Text1", s.Text1);
        Brush("Sky.Text2", s.Text2);
        Brush("Sky.Text3", s.Text3);
        Brush("Sky.Accent", s.Accent);
        Brush("Sky.AccentText", s.AccentText);
        Brush("Sky.OnAccent", s.OnAccent);
        Brush("Sky.AccentTint", s.AccentTint);
        Brush("Sky.Bubble", s.Bubble);
        Brush("Sky.SubtleHover", s.SubtleHover);
        Brush("Tone.Good", s.Good);
        Brush("Tone.Warn", s.Warn);
        Brush("Tone.Bad", s.Bad);
        Brush("Tone.Info", s.Info);
        Brush("Tone.Accent", s.AccentText);
        Brush("Tone.Muted", s.Text3);

        // The Fluent library's roles, so every standard control speaks the same palette.
        Color("ApplicationBackgroundColor", s.Ground);
        Brush("ApplicationBackgroundBrush", s.Ground);
        Brush("SolidBackgroundFillColorBaseBrush", s.Ground);
        Brush("SolidBackgroundFillColorBaseAltBrush", s.Rail);
        Brush("SolidBackgroundFillColorSecondaryBrush", s.Rail);
        Brush("SolidBackgroundFillColorTertiaryBrush", s.Card);
        Brush("SolidBackgroundFillColorQuarternaryBrush", s.CardHover);
        Brush("LayerFillColorDefaultBrush", s.Rail);
        Brush("LayerFillColorAltBrush", s.Card);
        Brush("CardBackgroundFillColorDefaultBrush", s.Card);
        Brush("CardBackgroundFillColorSecondaryBrush", s.Rail);
        Brush("CardStrokeColorDefaultBrush", s.Stroke);
        Brush("CardStrokeColorDefaultSolidBrush", s.Stroke);
        Brush("ControlFillColorDefaultBrush", s.Control);
        Brush("ControlFillColorSecondaryBrush", s.ControlHover);
        Brush("ControlFillColorTertiaryBrush", s.ControlPressed);
        Brush("ControlFillColorInputActiveBrush", s.Input);
        Brush("ControlStrokeColorDefaultBrush", s.Stroke);
        Brush("ControlStrokeColorSecondaryBrush", s.StrokeStrong);
        Brush("ControlElevationBorderBrush", s.Stroke);
        Brush("TextControlElevationBorderBrush", s.StrokeStrong);
        Brush("SubtleFillColorSecondaryBrush", s.SubtleHover);
        Brush("SubtleFillColorTertiaryBrush", s.SubtlePressed);
        Brush("TextFillColorPrimaryBrush", s.Text1);
        Brush("TextFillColorSecondaryBrush", s.Text2);
        Brush("TextFillColorTertiaryBrush", s.Text3);
        Brush("TextFillColorDisabledBrush", s.TextDisabled);
        Color("SystemAccentColor", s.Accent);
        Color("SystemAccentColorPrimary", s.Accent);
        Color("SystemAccentColorSecondary", s.Accent);
        Color("SystemAccentColorTertiary", s.AccentPressed);
        Brush("SystemAccentColorPrimaryBrush", s.Accent);
        Brush("SystemAccentColorSecondaryBrush", s.Accent);
        Brush("SystemAccentColorTertiaryBrush", s.AccentPressed);
        Brush("AccentFillColorDefaultBrush", s.Accent);
        Brush("AccentFillColorSecondaryBrush", s.AccentHover);
        Brush("AccentFillColorTertiaryBrush", s.AccentPressed);
        Brush("AccentFillColorSelectedTextBackgroundBrush", s.AccentPressed);
        Brush("AccentControlElevationBorderBrush", s.AccentPressed);
        Brush("AccentTextFillColorPrimaryBrush", s.AccentText);
        Brush("AccentTextFillColorSecondaryBrush", s.AccentText);
        Brush("AccentTextFillColorTertiaryBrush", s.AccentText);
        Brush("TextOnAccentFillColorPrimaryBrush", s.OnAccent);
        Brush("TextOnAccentFillColorSecondaryBrush", s.OnAccent);
        Brush("TextOnAccentFillColorSelectedTextBrush", s.OnAccent);
        // Colour forms of the accent roles, and the primary button and text box keys that read them.
        Color("AccentFillColorDefault", s.Accent);
        Color("AccentFillColorSecondary", s.AccentHover);
        Color("AccentFillColorTertiary", s.AccentPressed);
        Color("TextOnAccentFillColorPrimary", s.OnAccent);
        Color("TextOnAccentFillColorSecondary", s.OnAccent);
        Color("AccentTextFillColorPrimary", s.AccentText);
        Brush("AccentButtonBackground", s.Accent);
        Brush("AccentButtonBackgroundPointerOver", s.AccentHover);
        Brush("AccentButtonBackgroundPressed", s.AccentPressed);
        Brush("AccentButtonBorderBrushPressed", s.AccentPressed);
        Brush("AccentButtonForeground", s.OnAccent);
        Brush("AccentButtonForegroundPointerOver", s.OnAccent);
        Brush("AccentButtonForegroundPressed", s.OnAccent);
        Brush("TextControlFocusedBorderBrush", s.Accent);
        Brush("TextControlBackgroundFocused", s.Input);
        Brush("FocusStrokeColorOuterBrush", s.Accent);
        Brush("FocusStrokeColorInnerBrush", s.Ground);
        Brush("SystemFillColorSuccessBrush", s.Good);
        Brush("SystemFillColorCautionBrush", s.Warn);
        Brush("SystemFillColorCriticalBrush", s.Bad);
        Brush("SystemFillColorAttentionBrush", s.Info);
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush(Hex(hex));
        b.Freeze();
        return b;
    }

    public static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
