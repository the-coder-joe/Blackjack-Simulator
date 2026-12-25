using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Blackjack.Desktop.Views;

/// <summary>A felt to choose in the Theme menu, with the light and dark values that differ from the green one.</summary>
public sealed record Felt(string Name, IReadOnlyDictionary<SolidColorBrush, (string Light, string Dark)> Colors);

/// <summary>Every color in the app, named by purpose, with its light and dark value on the green felt.
/// The other felts are listed at the end. Switching changes the shared brushes in place, so whatever uses
/// them follows, custom drawing included.</summary>
public static class Palette
{
    static readonly List<(SolidColorBrush Brush, string Light, string Dark)> Brushes = [];
    static readonly List<(GradientStop Stop, SolidColorBrush Source)> GradientColors = [];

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

    // Controls. The dark accent needs two shades: one to fill, and a lighter one for text and lines.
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

    public static readonly SolidColorBrush Focus = Make("#006B53", "#5BBD9B");

    // Parts of the standard controls that the app's own styles leave alone, used only in the dark.
    static readonly SolidColorBrush StandardText = Make("#C3D3CB");
    static readonly SolidColorBrush StandardFaint = Make("#5F786D");
    static readonly SolidColorBrush StandardDisabled = Make("#8CA79B");
    static readonly SolidColorBrush StandardPressed = Make("#344C43");

    // Messages. Gains stay green and losses red on every felt.
    public static readonly SolidColorBrush Gain = Make("#006B53", "#66D1AC");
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
    public static readonly SolidColorBrush Changed = Make("#FBE3A1", "#5C4A16");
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
    static readonly SolidColorBrush FeltDrop = Make("#8FE0BF", "#7AC2A5");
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

    static readonly SolidColorBrush ClothTop = Make("#17715A"), ClothMiddle = Make("#0C4A3B"), ClothEdge = Make("#072C23");
    static readonly SolidColorBrush SurroundTop = Make("#163A32"), SurroundEdge = Make("#081815");
    static readonly SolidColorBrush EditorTop = Make("#17604D"), EditorMiddle = Make("#0A3328"), EditorEdge = Make("#071F19");
    static readonly SolidColorBrush TokenLight = Make("#F3DFA9"), TokenDark = Make("#C9A657");
    public static readonly IBrush TableCloth = Radial(.5, .12, .95, .95, (ClothTop, 0), (ClothMiddle, .55), (ClothEdge, 1));
    public static readonly IBrush TableSurround = Radial(.5, .1, .8, .9, (SurroundTop, 0), (SurroundEdge, 1));
    public static readonly IBrush EditorCloth = Radial(.4, 0, .8, .9, (EditorTop, 0), (EditorMiddle, .55), (EditorEdge, 1));
    public static readonly IBrush AnalyzedToken = new LinearGradientBrush
    {
        StartPoint = new(.25, .07, RelativeUnit.Relative), EndPoint = new(.75, .93, RelativeUnit.Relative),
        GradientStops = Stops((TokenLight, 0), (TokenDark, 1))
    };

    // Playing cards
    public static readonly SolidColorBrush Card = Make("#FFFFFF");
    public static readonly SolidColorBrush CardInk = Make("#18302A");
    public static readonly SolidColorBrush CardRed = Make("#A52F22");
    static readonly SolidColorBrush CardBackLight = Make("#0B7A60"), CardBackDark = Make("#086A53");
    public static readonly IBrush CardBack = new LinearGradientBrush
    {
        StartPoint = new(0, 0, RelativeUnit.Absolute), EndPoint = new(4.24, 4.24, RelativeUnit.Absolute),
        SpreadMethod = GradientSpreadMethod.Repeat,
        GradientStops = Stops((CardBackLight, 0), (CardBackLight, .5), (CardBackDark, .5), (CardBackDark, 1))
    };

    // Strategy chart. The actions keep their colors on every felt; the neutral squares follow it.
    public static readonly SolidColorBrush Hit = Make("#8A4833"), HitText = Make("#FFE9DF");
    public static readonly SolidColorBrush Stand = Make("#24594A"), StandText = Make("#E0F1EA");
    public static readonly SolidColorBrush Double = Make("#D0A845"), DoubleText = Make("#231A02");
    public static readonly SolidColorBrush Split = Make("#12735A"), SplitText = Make("#F4FFFB");
    public static readonly SolidColorBrush Surrender = Make("#66529F"), SurrenderText = Make("#F4EFFF");
    public static readonly SolidColorBrush NoSplit = Make("#173F34"), NoSplitText = Make("#C3DAD1");
    public static readonly SolidColorBrush Faded = Make("#123B30"), FadedText = Make("#A9C5BA");
    public static readonly SolidColorBrush Clash = Make("#FBEAE7", "#5E261D"), ClashText = Make("#7D2B20", "#F7B9AD");
    public static readonly SolidColorBrush MarkEdge = Make("#12302A");

    /// <summary>The choices in the Theme menu. The first is the default.</summary>
    public static readonly IReadOnlyList<Felt> Felts =
    [
        new("Green", new Dictionary<SolidColorBrush, (string, string)>()),
        new("Blue", new Dictionary<SolidColorBrush, (string, string)>
        {
            [Page] = ("#EDF2F8", "#0F161E"),
            [Panel] = ("#FFFFFF", "#16202B"),
            [Side] = ("#F4F7FB", "#111922"),
            [Popup] = ("#FFFFFF", "#1B2836"),
            [PopupLine] = ("#B9CADC", "#48607A"),
            [Notice] = ("#E1E9F3", "#1B2836"),
            [Hero] = ("#EAF2FC", "#1A3049"),
            [HeroLine] = ("#B7CBE2", "#48607A"),
            [Line] = ("#DAE3EE", "#2A3A4B"),
            [Ink] = ("#17293C", "#E6EDF5"),
            [Muted] = ("#50627A", "#A3B4C6"),
            [Raised] = ("#FFFFFF", "#213040"),
            [Hover] = ("#E7EFFA", "#294259"),
            [Selected] = ("#FFFFFF", "#294259"),
            [Field] = ("#FFFFFF", "#101822"),
            [Track] = ("#ECF1F7", "#0F1720"),
            [Badge] = ("#E2E9F2", "#213040"),
            [Edge] = ("#CCD8E6", "#48607A"),
            [EdgeHover] = ("#88A5C4", "#7F9CBA"),
            [CheckLine] = ("#777777", "#6B8199"),
            [SwitchOff] = ("#8FA0B5", "#5D758E"),
            [Accent] = ("#1C5792", "#86BDF2"),
            [AccentFill] = ("#1C5792", "#2467A8"),
            [AccentFillHover] = ("#144474", "#1C5690"),
            [Focus] = ("#1C5792", "#5B93C9"),
            [StandardText] = Both("#C1CEDC"),
            [StandardFaint] = Both("#5F7388"),
            [StandardDisabled] = Both("#8CA0B5"),
            [StandardPressed] = Both("#344E69"),
            [Toast] = ("#17324D", "#E6EDF5"),
            [ToastText] = ("#F0F5FA", "#17293C"),
            [Mast] = ("#17324D", "#0A1118"),
            [MastLine] = ("#17324D", "#2A3A4B"),
            [MastTitle] = Both("#F0F5FA"),
            [MastText] = Both("#C8D8E8"),
            [MastMark] = Both("#A3C8EC"),
            [MastHover] = ("#26496B", "#24435F"),
            [MastSelected] = ("#F0F5FA", "#24435F"),
            [MastSelectedText] = ("#17324D", "#F0F5FA"),
            [PlotBand] = ("#DAE7F5", "#233F5C"),
            [PlotZero] = ("#8FA6BF", "#71899F"),
            [BetBar] = ("#85ABD3", "#44729F"),
            [MainBetField] = ("#EDF4FC", "#1A3049"),
            [MainBetLine] = ("#6B99C8", "#5B93C9"),
            [ClothTop] = Both("#1F5F97"),
            [ClothMiddle] = Both("#143F6B"),
            [ClothEdge] = Both("#0A2541"),
            [SurroundTop] = Both("#17324D"),
            [SurroundEdge] = Both("#08131F"),
            [EditorTop] = Both("#1B5284"),
            [EditorMiddle] = Both("#0F2F50"),
            [EditorEdge] = Both("#091C31"),
            [FeltText] = Both("#F0F5FA"),
            [FeltSoft] = Both("#CDDCEA"),
            [FeltDim] = Both("#BCCFE2"),
            [FeltSide] = Both("#CC081C30"),
            [FeltPanel] = Both("#99081C30"),
            [FeltField] = ("#FFFFFF", "#081C30"),
            [FeltFieldLine] = ("#CCD8E6", "#68839D"),
            [FeltSwitchOff] = Both("#5A7590"),
            [FeltRingGap] = Both("#0F3354"),
            [FeltDrop] = ("#A3C8EC", "#8DAECD"),
            [Token] = Both("#0A2036"),
            [TokenHover] = Both("#174468"),
            [CardBackLight] = Both("#1D5F9C"),
            [CardBackDark] = Both("#174E82"),
            [NoSplit] = Both("#1B3F60"),
            [NoSplitText] = Both("#CDDCEA"),
            [Faded] = Both("#16385A"),
            [FadedText] = Both("#A9C0D6"),
            [MarkEdge] = Both("#0F2A44"),
        }),
        new("Burgundy", new Dictionary<SolidColorBrush, (string, string)>
        {
            [Page] = ("#F6F0F0", "#191113"),
            [Panel] = ("#FFFFFF", "#241A1D"),
            [Side] = ("#FBF6F6", "#1C1416"),
            [Popup] = ("#FFFFFF", "#2D2024"),
            [PopupLine] = ("#D9BFC5", "#6B4C55"),
            [Notice] = ("#F3E4E7", "#2D2024"),
            [Hero] = ("#FBEFF1", "#40222B"),
            [HeroLine] = ("#DDBCC4", "#6B4C55"),
            [Line] = ("#ECDFE1", "#40303A"),
            [Ink] = ("#33191F", "#F4EAEC"),
            [Muted] = ("#705860", "#C2ABB0"),
            [Raised] = ("#FFFFFF", "#35262A"),
            [Hover] = ("#F8EBEE", "#4E303A"),
            [Selected] = ("#FFFFFF", "#4E303A"),
            [Field] = ("#FFFFFF", "#1A1214"),
            [Track] = ("#F5EEEF", "#191113"),
            [Badge] = ("#EFE3E5", "#35262A"),
            [Edge] = ("#E2D0D4", "#6B4C55"),
            [EdgeHover] = ("#BD929D", "#AD8791"),
            [CheckLine] = ("#777777", "#8C6C75"),
            [SwitchOff] = ("#AB8F96", "#85626C"),
            [Accent] = ("#8A2540", "#F0A3B4"),
            [AccentFill] = ("#8A2540", "#98304B"),
            [AccentFillHover] = ("#6D1A31", "#7F263D"),
            [Focus] = ("#8A2540", "#C97F91"),
            [StandardText] = Both("#DCC9CD"),
            [StandardFaint] = Both("#806870"),
            [StandardDisabled] = Both("#B0959C"),
            [StandardPressed] = Both("#5C3A45"),
            [Toast] = ("#42202A", "#F4EAEC"),
            [ToastText] = ("#FAF2F3", "#33191F"),
            [Mast] = ("#42202A", "#130C0E"),
            [MastLine] = ("#42202A", "#40303A"),
            [MastTitle] = Both("#FAF2F3"),
            [MastText] = Both("#ECD5DA"),
            [MastMark] = Both("#EAB0BD"),
            [MastHover] = ("#63323F", "#59303B"),
            [MastSelected] = ("#FAF2F3", "#59303B"),
            [MastSelectedText] = ("#42202A", "#FAF2F3"),
            [PlotBand] = ("#F3DFE3", "#50303A"),
            [PlotZero] = ("#BF9FA7", "#94757D"),
            [BetBar] = ("#CF96A4", "#93566A"),
            [MainBetField] = ("#FCF1F3", "#40222B"),
            [MainBetLine] = ("#C07C8D", "#C97F91"),
            [ClothTop] = Both("#84283F"),
            [ClothMiddle] = Both("#591A2B"),
            [ClothEdge] = Both("#320D18"),
            [SurroundTop] = Both("#42202A"),
            [SurroundEdge] = Both("#190A0F"),
            [EditorTop] = Both("#6F2236"),
            [EditorMiddle] = Both("#42131F"),
            [EditorEdge] = Both("#250A11"),
            [FeltText] = Both("#FAF2F3"),
            [FeltSoft] = Both("#ECD6DA"),
            [FeltDim] = Both("#DFC5CA"),
            [FeltSide] = Both("#CC270B12"),
            [FeltPanel] = Both("#99270B12"),
            [FeltField] = ("#FFFFFF", "#270B12"),
            [FeltFieldLine] = ("#E2D0D4", "#96727B"),
            [FeltSwitchOff] = Both("#8F6670"),
            [FeltRingGap] = Both("#4A1622"),
            [FeltDrop] = ("#EAB0BD", "#CB98A3"),
            [Token] = Both("#2C0C15"),
            [TokenHover] = Both("#631F31"),
            [CardBackLight] = Both("#96304A"),
            [CardBackDark] = Both("#7D263C"),
            [NoSplit] = Both("#55303A"),
            [NoSplitText] = Both("#ECD6DA"),
            [Faded] = Both("#50202D"),
            [FadedText] = Both("#D3B0B8"),
            [MarkEdge] = Both("#3A121C"),
        }),
    ];

    static (string, string) Both(string color) => (color, color);

    /// <summary>Shadows cannot be changed in place, so styles look these up as resources.
    /// Unlike CSS, the last shadow is drawn on top.</summary>
    static (string Key, string Shadow)[] Shadows(bool dark)
    {
        static string Tint(string alpha, SolidColorBrush brush) => $"#{alpha}{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}";
        static string Solid(SolidColorBrush brush) => Tint("FF", brush);
        string focus = Solid(Focus), ring = Solid(FeltRing), gap = Solid(FeltRingGap);
        return
        [
            ("FocusRing", $"0 0 0 2 {focus}"),
            ("PrimaryFocusRing", $"0 0 0 4 {focus}, 0 0 0 2 {Solid(Panel)}"),
            ("InnerFocusRing", $"inset 0 0 0 2 {focus}"),
            ("FieldFocusRing", $"0 0 0 1 {focus}"),
            ("MastFocusRing", $"0 0 0 2 {(dark ? focus : Solid(MastMark))}"),
            ("FeltFocusRing", $"0 0 0 2 {ring}"),
            ("FeltFieldFocusRing", $"0 0 0 1 {ring}"),
            ("PillRing", dark ? $"0 0 0 3.5 {ring}, 0 0 0 1.75 {gap}" : $"0 0 0 4 {ring}, 0 0 0 2 {gap}"),
            ("CountRing", $"inset 0 0 0 2 {ring}"),
            ("CountFocusRing", $"inset 0 0 0 2 {ring}, 0 0 0 2 {(dark ? "#B3FFFFFF" : "#FFFFFF")}"),
            ("TokenGlow", dark ? "0 0 26 0 #4DE6C97A" : "0 0 30 0 #66E6C97A"),
            ("TokenRing", dark ? $"0 0 0 4.25 {ring}, 0 0 0 2.5 {gap}" : $"0 0 0 5 {ring}, 0 0 0 3 {gap}"),
            ("TokenFocusRing", dark ? $"0 0 0 5.5 {ring}, 0 0 0 3.5 {gap}" : $"0 0 0 6 {ring}, 0 0 0 4 {gap}"),
            ("TokenDropRing", dark ? $"0 0 0 6 {Solid(FeltDrop)}, 0 0 0 3.5 {gap}" : $"0 0 0 7 {Solid(FeltDrop)}, 0 0 0 4 {gap}"),
            ("SelectedShadow", $"0 1 3 {(dark ? "#40000000" : Tint("26", Mast))}"),
            ("PanelShadow", $"-14 0 30 -18 {(dark ? "#CC000000" : Tint("88", Mast))}"),
            ("PopupShadow", $"0 12 34 -10 {(dark ? "#CC000000" : Tint("66", Mast))}"),
        ];
    }

    public static bool Dark { get; private set; }
    public static Felt Felt { get; private set; } = Felts[0];

    /// <summary>Text and the fill behind it that must stay readable on every felt, in light and dark.</summary>
    static (string Name, SolidColorBrush Ink, SolidColorBrush Fill)[] ReadablePairs =>
    [
        ("text on panels", Ink, Panel), ("text on pages", Ink, Page), ("text on buttons", Ink, Raised), ("text in fields", Ink, Field),
        ("muted text on panels", Muted, Panel), ("muted text on pages", Muted, Page), ("muted text on the summary", Muted, Hero),
        ("muted text in choices", Muted, Track), ("accent text on panels", Accent, Panel), ("selected choices", Accent, Selected),
        ("filled buttons", Card, AccentFill), ("gains", Gain, Panel), ("losses", Loss, Panel), ("warnings", Warning, WarningFill), ("errors", Error, ErrorFill),
        ("messages", ToastText, Toast), ("top bar", MastText, Mast), ("selected page", MastSelectedText, MastSelected),
        ("fields on the felt", Ink, FeltField), ("overlapping deviations", ClashText, Clash),
        ("text on the table", FeltText, ClothTop), ("quiet text on the table", FeltDim, ClothMiddle), ("text in the editor", FeltSoft, EditorTop),
        ("seat numbers", FeltTitle, TokenHover), ("neutral squares", NoSplitText, NoSplit), ("faded squares", FadedText, Faded),
    ];

    static Color Value((SolidColorBrush Brush, string Light, string Dark) entry, bool dark, Felt felt)
    {
        var (light, night) = felt.Colors.TryGetValue(entry.Brush, out var own) ? own : (entry.Light, entry.Dark);
        return Color.Parse(dark ? night : light);
    }

    public static void Apply(bool dark, Felt? felt = null)
    {
        Dark = dark;
        Felt = felt ?? Felt;
        foreach (var entry in Brushes) entry.Brush.Color = Value(entry, dark, Felt);
        foreach (var (stop, source) in GradientColors) stop.Color = source.Color;
        var app = Avalonia.Application.Current!;
        if (dark && standardFelt != Felt) ApplyToStandardControls(app);
        foreach (var (key, shadow) in Shadows(dark)) app.Resources[key] = BoxShadows.Parse(shadow);
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    static Felt? standardFelt;

    static void ApplyToStandardControls(Avalonia.Application app)
    {
        // The standard borders are close to white in the dark.
        app.Resources.ThemeDictionaries.TryAdd(ThemeVariant.Dark, new ResourceDictionary
        {
            ["TextControlBorderBrush"] = Edge, ["TextControlBorderBrushPointerOver"] = EdgeHover, ["TextControlBorderBrushFocused"] = Focus
        });
        // These controls keep the first dark colors they load, so another felt needs a fresh copy of their styles.
        app.Styles[app.Styles.IndexOf(app.Styles.OfType<FluentTheme>().Single())] = new FluentTheme
        {
            Palettes =
            {
                [ThemeVariant.Dark] = new()
                {
                    Accent = AccentFill.Color, RegionColor = Panel.Color, ErrorText = Loss.Color,
                    AltHigh = Field.Color, AltMediumHigh = Field.Color, AltMedium = Field.Color, AltMediumLow = Field.Color, AltLow = Field.Color,
                    BaseHigh = Ink.Color, BaseMediumHigh = StandardText.Color, BaseMedium = Muted.Color, BaseMediumLow = StandardFaint.Color, BaseLow = Line.Color,
                    ChromeHigh = Edge.Color, ChromeMedium = Popup.Color, ChromeMediumLow = Popup.Color, ChromeLow = Side.Color,
                    ChromeDisabledHigh = Line.Color, ChromeDisabledLow = StandardDisabled.Color, ListLow = Hover.Color, ListMedium = StandardPressed.Color
                }
            }
        };
        standardFelt = Felt;
    }

    sealed record Preferences(string? Appearance, string? Felt);

    static string FileIn(string folder) => Path.Combine(folder, "preferences.json");

    /// <summary>Uses the saved choice. A missing or damaged file means light on green.</summary>
    public static void Load(string folder)
    {
        Preferences? saved = null;
        try { saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileIn(folder))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        Apply(saved?.Appearance == "Dark", Felts.FirstOrDefault(felt => felt.Name == saved?.Felt) ?? Felts[0]);
    }

    public static void Save(string folder)
    {
        var file = FileIn(folder);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Preferences(Dark ? "Dark" : "Light", Felt.Name)));
        File.Move(file + ".tmp", file, true);
    }

    /// <summary>The first pair whose contrast is under 4.5 on any felt, in light or dark, or null.</summary>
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
        foreach (var felt in Felts)
            foreach (var dark in new[] { false, true })
                foreach (var (name, ink, fill) in ReadablePairs)
                {
                    double Lightness(SolidColorBrush brush) => Light(Value(Brushes.Find(item => item.Brush == brush), dark, felt));
                    var (a, b) = (Lightness(ink), Lightness(fill));
                    var contrast = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                    if (contrast < 4.5) return $"{name} on {felt.Name} in {(dark ? "dark" : "light")} ({contrast:0.00})";
                }
        return null;
    }

    static SolidColorBrush Make(string light, string? dark = null)
    {
        var brush = new SolidColorBrush(Color.Parse(light));
        Brushes.Add((brush, light, dark ?? light));
        return brush;
    }

    static RadialGradientBrush Radial(double x, double y, double radiusX, double radiusY, params (SolidColorBrush Color, double Offset)[] stops) => new()
    {
        Center = new(x, y, RelativeUnit.Relative), GradientOrigin = new(x, y, RelativeUnit.Relative),
        RadiusX = new(radiusX, RelativeUnit.Relative), RadiusY = new(radiusY, RelativeUnit.Relative), GradientStops = Stops(stops)
    };

    static GradientStops Stops(params (SolidColorBrush Color, double Offset)[] stops)
    {
        var result = new GradientStops();
        foreach (var (color, offset) in stops)
        {
            var stop = new GradientStop(color.Color, offset);
            GradientColors.Add((stop, color));
            result.Add(stop);
        }
        return result;
    }
}
