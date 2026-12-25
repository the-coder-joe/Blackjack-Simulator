using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Blackjack.Desktop.Views;

/// <summary>Every color in the app, named by purpose, with its light and dark value.
/// Switching changes the shared brushes in place, so whatever uses them follows, custom drawing included.</summary>
public static class Palette
{
    static readonly List<(SolidColorBrush Brush, Color Light, Color Dark)> Brushes = [];

    // Pages and panels
    public static readonly SolidColorBrush Page = Make("#EEF3EF", "#0E1714");
    public static readonly SolidColorBrush Panel = Make("#FFFFFF", "#15211D");
    public static readonly SolidColorBrush Side = Make("#F4F8F5", "#101A17");
    public static readonly SolidColorBrush Popup = Make("#FFFFFF", "#1A2924");
    public static readonly SolidColorBrush PopupLine = Make("#B9D0C3", "#456055");
    public static readonly SolidColorBrush Notice = Make("#E1E9F3", "#1B2A25");
    public static readonly SolidColorBrush Hero = Make("#ECF7EE", "#1B352B");
    public static readonly SolidColorBrush HeroLine = Make("#B7D5C2", "#456055");
    public static readonly SolidColorBrush Line = Make("#DCE7E0", "#293C35");
    public static readonly SolidColorBrush Ink = Make("#15322B", "#E6F0EB");
    public static readonly SolidColorBrush Muted = Make("#526860", "#A1B6AC");

    // Controls. The dark accent needs two greens: one to fill, and a lighter one for text and lines.
    public static readonly SolidColorBrush Raised = Make("#FFFFFF", "#20302A");
    public static readonly SolidColorBrush Hover = Make("#E9F5ED", "#2A3F37");
    public static readonly SolidColorBrush Selected = Make("#FFFFFF", "#2A4038");
    public static readonly SolidColorBrush Field = Make("#FFFFFF", "#0F1916");
    public static readonly SolidColorBrush Track = Make("#EDF3EF", "#0F1916");
    public static readonly SolidColorBrush Badge = Make("#E4ECE7", "#20302A");
    public static readonly SolidColorBrush Edge = Make("#CEDEDA", "#456055");
    public static readonly SolidColorBrush EdgeHover = Make("#88AB98", "#7FA292");
    public static readonly SolidColorBrush CheckLine = Make("#777777", "#6B877B");
    public static readonly SolidColorBrush SwitchOff = Make("#8FA69B", "#5D7D72");
    public static readonly SolidColorBrush Accent = Make("#006B53", "#66D1AC");
    public static readonly SolidColorBrush AccentFill = Make("#006B53", "#0B7A5F");
    public static readonly SolidColorBrush AccentFillHover = Make("#00553F", "#086650");

    // Messages
    public static readonly SolidColorBrush Loss = Make("#A74234", "#F29A8A");
    public static readonly SolidColorBrush Warning = Make("#7A5200", "#F0C96D");
    public static readonly SolidColorBrush WarningFill = Make("#FDF3DA", "#322A12");
    public static readonly SolidColorBrush WarningLine = Make("#EAD49A", "#665321");
    public static readonly SolidColorBrush Error = Make("#7D2B20", "#F7B9AD");
    public static readonly SolidColorBrush ErrorFill = Make("#FBEAE7", "#3A1F1A");
    public static readonly SolidColorBrush ErrorLine = Make("#E9C1BA", "#74392F");
    public static readonly SolidColorBrush Toast = Make("#173730", "#E6F0EB");
    public static readonly SolidColorBrush ToastText = Make("#F2FAF4", "#15322B");

    // Top bar
    public static readonly SolidColorBrush Mast = Make("#173730", "#0A1210");
    public static readonly SolidColorBrush MastLine = Make("#173730", "#293C35");
    public static readonly SolidColorBrush MastTitle = Make("#F2FAF4");
    public static readonly SolidColorBrush MastText = Make("#C9DED2");
    public static readonly SolidColorBrush MastMark = Make("#A2D9BE");
    public static readonly SolidColorBrush MastHover = Make("#24483F");
    public static readonly SolidColorBrush MastSelected = Make("#F2FAF4", "#24483F");
    public static readonly SolidColorBrush MastSelectedText = Make("#173730", "#F2FAF4");

    // Results graph and bets
    public static readonly SolidColorBrush PlotBand = Make("#DCEFE4", "#24483B");
    public static readonly SolidColorBrush PlotZero = Make("#8DAC9C", "#6F9484");
    public static readonly SolidColorBrush BetBar = Make("#80B99D", "#3F7D66");
    public static readonly SolidColorBrush MainBetField = Make("#EEF8F1", "#1B352B");
    public static readonly SolidColorBrush MainBetLine = Make("#6CA78B", "#54A98B");

    // Felt. Its colors hold in both modes, but outlines soften in the dark.
    public static readonly SolidColorBrush FeltText = Make("#F2F7F4");
    public static readonly SolidColorBrush FeltSoft = Make("#CFE2DA");
    public static readonly SolidColorBrush FeltDim = Make("#C0D8CE");
    public static readonly SolidColorBrush FeltTitle = Make("#F6EAC4");
    public static readonly SolidColorBrush FeltPrint = Make("#E8D7A6");
    public static readonly SolidColorBrush FeltWarning = Make("#FFD98A");
    public static readonly SolidColorBrush FeltSide = Make("#CC06211A");
    public static readonly SolidColorBrush FeltSideLine = Make("#55DCC68C");
    public static readonly SolidColorBrush FeltPanel = Make("#9906211A");
    public static readonly SolidColorBrush FeltLine = Make("#22FFFFFF");
    public static readonly SolidColorBrush FeltHover = Make("#1FFFFFFF");
    public static readonly SolidColorBrush FeltTrack = Make("#38000000");
    public static readonly SolidColorBrush FeltTrackLine = Make("#26FFFFFF");
    public static readonly SolidColorBrush FeltPill = Make("#14FFFFFF");
    public static readonly SolidColorBrush FeltPillLine = Make("#30FFFFFF", "#26FFFFFF");
    public static readonly SolidColorBrush FeltPillHoverLine = Make("#FFFFFF", "#B3FFFFFF");
    public static readonly SolidColorBrush FeltButtonLine = Make("#55FFFFFF", "#43FFFFFF");
    public static readonly SolidColorBrush FeltField = Make("#FFFFFF", "#06211A");
    public static readonly SolidColorBrush FeltFieldLine = Make("#CEDEDA", "#668478");
    public static readonly SolidColorBrush FeltSwitchOff = Make("#5D7D72");
    public static readonly SolidColorBrush FeltSwitchOn = Make("#E2C46F");
    public static readonly SolidColorBrush FeltOutline = Make("#E2C46F", "#CEB882");
    public static readonly SolidColorBrush FeltRing = Make("#F3DFA9", "#CEB882");
    public static readonly SolidColorBrush FeltRingGap = Make("#0B3A2F");
    public static readonly SolidColorBrush FeltRim = Make("#8CDCC68C");
    public static readonly SolidColorBrush FeltLink = Make("#80F3DFA9");
    public static readonly SolidColorBrush Gold = Make("#F0D999");
    public static readonly SolidColorBrush OnGold = Make("#2A2208");
    public static readonly SolidColorBrush Token = Make("#06271F");
    public static readonly SolidColorBrush TokenHover = Make("#0E4436");
    public static readonly SolidColorBrush TokenLine = Make("#DCC68C", "#C2AB73");
    public static readonly SolidColorBrush EmptyToken = Make("#0AFFFFFF");
    public static readonly SolidColorBrush EmptyTokenLine = Make("#66FFFFFF", "#53FFFFFF");
    public static readonly SolidColorBrush AnalyzedTokenLine = Make("#F7E9BF", "#E8D7A6");
    public static readonly SolidColorBrush ModifiedChip = Make("#3DE9B954");

    public static readonly IBrush TableCloth = Radial(.5, .12, .95, .95, ("#17715A", 0), ("#0C4A3B", .55), ("#072C23", 1));
    public static readonly IBrush TableSurround = Radial(.5, .1, .8, .9, ("#163A32", 0), ("#081815", 1));
    public static readonly IBrush EditorCloth = Radial(.4, 0, .8, .9, ("#17604D", 0), ("#0A3328", .55), ("#071F19", 1));
    public static readonly IBrush AnalyzedToken = new LinearGradientBrush
    {
        StartPoint = new(.25, .07, RelativeUnit.Relative), EndPoint = new(.75, .93, RelativeUnit.Relative),
        GradientStops = Stops(("#F3DFA9", 0), ("#C9A657", 1))
    };

    // Playing cards
    public static readonly SolidColorBrush Card = Make("#FFFFFF");
    public static readonly SolidColorBrush CardInk = Make("#18302A");
    public static readonly SolidColorBrush CardRed = Make("#A52F22");
    public static readonly IBrush CardBack = new LinearGradientBrush
    {
        StartPoint = new(0, 0, RelativeUnit.Absolute), EndPoint = new(4.24, 4.24, RelativeUnit.Absolute),
        SpreadMethod = GradientSpreadMethod.Repeat,
        GradientStops = Stops(("#0B7A60", 0), ("#0B7A60", .5), ("#086A53", .5), ("#086A53", 1))
    };

    // Strategy chart actions
    public static readonly SolidColorBrush Hit = Make("#8A4833"), HitText = Make("#FFE9DF");
    public static readonly SolidColorBrush Stand = Make("#24594A"), StandText = Make("#E0F1EA");
    public static readonly SolidColorBrush Double = Make("#D0A845"), DoubleText = Make("#231A02");
    public static readonly SolidColorBrush Split = Make("#12735A"), SplitText = Make("#F4FFFB");
    public static readonly SolidColorBrush Surrender = Make("#66529F"), SurrenderText = Make("#F4EFFF");
    public static readonly SolidColorBrush NoSplit = Make("#173F34"), NoSplitText = Make("#C3DAD1");
    public static readonly SolidColorBrush Faded = Make("#123B30"), FadedText = Make("#A9C5BA");
    public static readonly SolidColorBrush Clash = Make("#FBEAE7", "#5E261D"), ClashText = Make("#7D2B20", "#F7B9AD");
    public static readonly SolidColorBrush MarkEdge = Make("#12302A");

    // Shadows cannot be changed in place, so styles look these up as resources.
    static readonly (string Key, string Light, string Dark)[] Shadows =
    [
        ("FocusRing", "0 0 0 2 #006B53", "0 0 0 2 #5BBD9B"),
        ("PrimaryFocusRing", "0 0 0 4 #006B53, 0 0 0 2 #FFFFFF", "0 0 0 4 #5BBD9B, 0 0 0 2 #15211D"),
        ("InnerFocusRing", "inset 0 0 0 2 #006B53", "inset 0 0 0 2 #5BBD9B"),
        ("FieldFocusRing", "0 0 0 1 #006B53", "0 0 0 1 #5BBD9B"),
        ("MastFocusRing", "0 0 0 2 #A2D9BE", "0 0 0 2 #5BBD9B"),
        ("FeltFocusRing", "0 0 0 2 #F3DFA9", "0 0 0 2 #CEB882"),
        ("FeltFieldFocusRing", "0 0 0 1 #F3DFA9", "0 0 0 1 #CEB882"),
        // Unlike CSS, the last shadow is drawn on top.
        ("PillRing", "0 0 0 4 #F3DFA9, 0 0 0 2 #0B3A2F", "0 0 0 3.5 #CEB882, 0 0 0 1.75 #0B3A2F"),
        ("CountRing", "inset 0 0 0 2 #F3DFA9", "inset 0 0 0 2 #CEB882"),
        ("CountFocusRing", "inset 0 0 0 2 #F3DFA9, 0 0 0 2 #FFFFFF", "inset 0 0 0 2 #CEB882, 0 0 0 2 #B3FFFFFF"),
        ("TokenGlow", "0 0 30 0 #66E6C97A", "0 0 26 0 #4DE6C97A"),
        ("TokenRing", "0 0 0 5 #F3DFA9, 0 0 0 3 #0B3A2F", "0 0 0 4.25 #CEB882, 0 0 0 2.5 #0B3A2F"),
        ("TokenFocusRing", "0 0 0 6 #F3DFA9, 0 0 0 4 #0B3A2F", "0 0 0 5.5 #CEB882, 0 0 0 3.5 #0B3A2F"),
        ("TokenDropRing", "0 0 0 7 #8FE0BF, 0 0 0 4 #0B3A2F", "0 0 0 6 #7AC2A5, 0 0 0 3.5 #0B3A2F"),
        ("SelectedShadow", "0 1 3 #26173730", "0 1 3 #40000000"),
        ("PanelShadow", "-14 0 30 -18 #88173730", "-14 0 30 -18 #CC000000"),
        ("PopupShadow", "0 12 34 -10 #66173730", "0 12 34 -10 #CC000000"),
    ];

    public static bool Dark { get; private set; }

    /// <summary>Text and the fill behind it that must stay readable in both modes.</summary>
    static (string Name, SolidColorBrush Ink, SolidColorBrush Fill)[] ReadablePairs =>
    [
        ("text on panels", Ink, Panel), ("text on pages", Ink, Page), ("text on buttons", Ink, Raised), ("text in fields", Ink, Field),
        ("muted text on panels", Muted, Panel), ("muted text on pages", Muted, Page), ("muted text on the summary", Muted, Hero),
        ("muted text in choices", Muted, Track), ("accent text on panels", Accent, Panel), ("selected choices", Accent, Selected),
        ("filled buttons", Card, AccentFill), ("losses", Loss, Panel), ("warnings", Warning, WarningFill), ("errors", Error, ErrorFill),
        ("messages", ToastText, Toast), ("top bar", MastText, Mast), ("selected page", MastSelectedText, MastSelected),
        ("fields on the felt", Ink, FeltField), ("overlapping deviations", ClashText, Clash),
    ];

    public static void Apply(bool dark)
    {
        Dark = dark;
        foreach (var (brush, light, night) in Brushes) brush.Color = dark ? night : light;
        var app = Avalonia.Application.Current!;
        foreach (var (key, light, night) in Shadows) app.Resources[key] = BoxShadows.Parse(dark ? night : light);
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    sealed record Preferences(string? Appearance);

    static string FileIn(string folder) => Path.Combine(folder, "preferences.json");

    /// <summary>Uses the saved choice. A missing or damaged file means light.</summary>
    public static void Load(string folder)
    {
        var dark = false;
        try { dark = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileIn(folder)))?.Appearance == "Dark"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        Apply(dark);
    }

    public static void Save(string folder)
    {
        var file = FileIn(folder);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Preferences(Dark ? "Dark" : "Light")));
        File.Move(file + ".tmp", file, true);
    }

    /// <summary>The first pair whose contrast is under 4.5 in either mode, or null.</summary>
    internal static string? UnreadablePair()
    {
        static double Light(Color color)
        {
            static double Part(byte value)
            {
                var part = value / 255d;
                return part <= .04045 ? part / 12.92 : Math.Pow((part + .055) / 1.055, 2.4);
            }
            return .2126 * Part(color.R) + .7152 * Part(color.G) + .0722 * Part(color.B);
        }
        foreach (var dark in new[] { false, true })
            foreach (var (name, ink, fill) in ReadablePairs)
            {
                double Value(SolidColorBrush brush)
                {
                    var entry = Brushes.Find(item => item.Brush == brush);
                    return Light(dark ? entry.Dark : entry.Light);
                }
                var (a, b) = (Value(ink), Value(fill));
                var contrast = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                if (contrast < 4.5) return $"{name} in {(dark ? "dark" : "light")} ({contrast:0.00})";
            }
        return null;
    }

    static SolidColorBrush Make(string light, string? dark = null)
    {
        var color = Color.Parse(light);
        var brush = new SolidColorBrush(color);
        Brushes.Add((brush, color, dark == null ? color : Color.Parse(dark)));
        return brush;
    }

    static RadialGradientBrush Radial(double x, double y, double radiusX, double radiusY, params (string Color, double Offset)[] stops) => new()
    {
        Center = new(x, y, RelativeUnit.Relative), GradientOrigin = new(x, y, RelativeUnit.Relative),
        RadiusX = new(radiusX, RelativeUnit.Relative), RadiusY = new(radiusY, RelativeUnit.Relative), GradientStops = Stops(stops)
    };

    static GradientStops Stops(params (string Color, double Offset)[] stops)
    {
        var result = new GradientStops();
        foreach (var (color, offset) in stops) result.Add(new(Color.Parse(color), offset));
        return result;
    }
}
