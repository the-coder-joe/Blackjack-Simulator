using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>Small controls and wording the editors share. Colours are in EditorStyles.</summary>
static class EditorParts
{
    public static Button EditorButton(string text, string? name = null)
    {
        var button = new Button { Content = text };
        AutomationProperties.SetName(button, name ?? text);
        return button;
    }

    public static TextBlock Text(string style, string text = "") => new() { Text = text, Classes = { style } };

    public static Border Note(string text) => Note(new TextBlock { Text = text });

    public static Border Note(TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        return new() { Child = text, Classes = { "warn" } };
    }

    public static RadioButton Segment(Panel parent, string text, string name, Action click)
    {
        var button = new RadioButton { Content = text, Classes = { "segment" } };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        parent.Children.Add(button);
        return button;
    }

    public static StackPanel SegmentRow() => new() { Orientation = Orientation.Horizontal, Spacing = 2 };

    public static Border Segments(StackPanel row) =>
        new() { Child = row, Classes = { "segments" }, HorizontalAlignment = HorizontalAlignment.Left };

    public static RadioButton Pill(string text, string name, string? colour, Action click)
    {
        var button = new RadioButton { Content = text, Classes = { "pill" } };
        if (colour != null) button.Classes.Add(colour);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    public static Control Legend(Panel parent, string letter, string colour, string text)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        item.Children.Add(new ContentControl { Content = letter, Classes = { "swatch", colour } });
        item.Children.Add(Text("legend", text));
        parent.Children.Add(item);
        return item;
    }

    public static string Card(int value) => value == 1 ? "A" : value.ToString();

    public static string SquareName(StrategySquare square) => (square.Hand switch
    {
        HandKind.Hard => $"Hard {square.Row}",
        HandKind.Soft => $"Soft {square.Row}",
        _ => $"Pair of {Card(square.Row)}s"
    }) + $" against {Card(square.Upcard)}";

    public static string Letter(PlayAction? action) => action switch
    {
        PlayAction.Hit => "H", PlayAction.Stand => "S", PlayAction.Double => "D", PlayAction.Split => "P",
        PlayAction.Surrender => "R", _ => "–"
    };

    public static string Colour(PlayAction? action) => action == null ? "a-T" : "a-" + Letter(action);
    public static string Label(PlayAction? action) => action?.ToString() ?? "Play as its total";

    public static string Plays(IReadOnlyList<PlayAction> actions) => actions.Count == 0 ? Label(null) :
        string.Join(", otherwise ", actions.Select((a, i) => i == 0 ? Label(a) : Label(a).ToLowerInvariant()));

    public static string Players(int count) => $"{count} player{(count == 1 ? "" : "s")}";
}

/// <summary>A titled row of plays, of which at most one is checked.</summary>
sealed class Pills
{
    readonly TextBlock heading = EditorParts.Text("label");
    readonly string title;
    readonly PlayAction?[] values;

    public Pills(string title, PlayAction?[] values, Action<PlayAction?> pick)
    {
        this.title = title;
        this.values = values;
        Buttons = [.. values.Select(value => EditorParts.Pill(EditorParts.Label(value),
            $"{title}: {EditorParts.Label(value)}", EditorParts.Colour(value), () => pick(value)))];
        Panel.Children.AddRange(Buttons);
        Group = new() { Spacing = 5, Children = { heading, Panel } };
    }

    public WrapPanel Panel { get; } = new() { ItemSpacing = 6, LineSpacing = 6, Margin = new(2, 0) };
    public StackPanel Group { get; }
    public RadioButton[] Buttons { get; }

    public void Show(string? name, ImmutableList<PlayAction?> offered, (bool Mixed, PlayAction? Value) current, bool mark = true)
    {
        var text = name ?? title;
        Group.IsVisible = !offered.IsEmpty;
        heading.Text = current.Mixed ? $"{text} · mixed" : text;
        foreach (var (button, value) in Buttons.Zip(values))
        {
            button.IsVisible = offered.Contains(value);
            button.IsChecked = mark && !current.Mixed && current.Value == value && button.IsVisible;
            AutomationProperties.SetName(button, $"{text}: {EditorParts.Label(value)}");
        }
    }

    public void Focus() => (Buttons.FirstOrDefault(b => b.IsVisible && b.IsChecked == true) ??
        Buttons.First(b => b.IsVisible)).Focus(NavigationMethod.Tab);
}

/// <summary>A square's hand and dealer card drawn as playing cards.</summary>
sealed class HandCards : StackPanel
{
    readonly TextBlock[] faces = new TextBlock[3];

    public HandCards()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 16;
        Children.Add(Pair(0, 1));
        Children.Add(EditorParts.Text("dim", "against"));
        Children.Add(Pair(2));
    }

    public void Show(StrategySquare square)
    {
        var (a, b) = Dealt(square);
        foreach (var (face, value) in faces.Zip([a, b, square.Upcard])) face.Text = EditorParts.Card(value);
        AutomationProperties.SetName(this,
            $"{EditorParts.Card(a)} and {EditorParts.Card(b)} against a dealer {EditorParts.Card(square.Upcard)}");
    }

    // Cards are numbered in the order they are added: the hand, then the dealer card.
    StackPanel Pair(params int[] indexes)
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var index in indexes)
        {
            var face = faces[index] = new TextBlock();
            var card = new Border { Child = face, Classes = { "playing" } };
            if (index > 0) card.Classes.Add("red");
            if (index == 1) card.Classes.Add("second");
            pair.Children.Add(card);
        }
        return pair;
    }

    // Two cards that make the hand.
    static (int, int) Dealt(StrategySquare square)
    {
        if (square.Hand == HandKind.Pair) return (square.Row, square.Row);
        if (square.Hand == HandKind.Soft) return (1, square.Row == 12 ? 1 : square.Row - 11);
        var high = Math.Min(10, square.Row - 2);
        // Avoid showing a pair for a hard total.
        if (high == square.Row - high && square.Row >= 6 && high < 10) high++;
        return (high, square.Row - high);
    }
}

/// <summary>Which soft 17 rules a change applies to, with a warning when the chart shows the other one.</summary>
sealed class ScopeChoice : StackPanel
{
    static readonly Soft17[] Values = [Soft17.Any, Soft17.DealerStands, Soft17.DealerHits];
    readonly RadioButton[] buttons;
    readonly TextBlock warning = new();
    readonly Border note;

    public ScopeChoice(Action changed)
    {
        Spacing = 10;
        var row = EditorParts.SegmentRow();
        buttons = [.. Values.Zip(["Both rules", "Stands on 17", "Hits soft 17"], (value, label) =>
            EditorParts.Segment(row, label, $"Applies to: {label}", () => { Value = value; changed(); }))];
        Children.Add(new StackPanel { Spacing = 5,
            Children = { EditorParts.Text("label", "A change applies to"), EditorParts.Segments(row) } });
        note = EditorParts.Note(warning);
        Children.Add(note);
    }

    public Soft17 Value { get; private set; } = Soft17.Any;

    public void Show(bool viewingHits)
    {
        foreach (var (button, value) in buttons.Zip(Values)) button.IsChecked = Value == value;
        note.IsVisible = Value != Soft17.Any && (Value == Soft17.DealerHits) != viewingHits;
        warning.Text = $"You are viewing “{(viewingHits ? "Hits soft 17" : "Stands on 17")}”, so these changes will not show here.";
    }
}

/// <summary>A chart editor's page: the grid with its soft 17 preview and paint switch, and the side panel.</summary>
sealed class ChartPage : Grid
{
    readonly ChartGrid chart;
    readonly bool tableHits;
    readonly RadioButton stands, hits;
    readonly CheckBox paint = new() { Content = "Paint", Classes = { "switch" } };
    readonly Border preview, frame;

    public ChartPage(ChartGrid chart, bool tableHitsSoft17, Button undo, string sideName)
    {
        this.chart = chart;
        HitSoft17 = tableHits = tableHitsSoft17;
        var rule = EditorParts.SegmentRow();
        stands = EditorParts.Segment(rule, "Stands on 17", "Show dealer: Stands on 17", () => Preview(false));
        hits = EditorParts.Segment(rule, "Hits soft 17", "Show dealer: Hits soft 17", () => Preview(true));
        chart.Tools.Children.Add(EditorParts.Segments(rule));
        preview = EditorParts.Note("Preview · not this table’s rule");
        chart.Tools.Children.Add(preview);
        AutomationProperties.SetName(paint, "Paint");
        paint.Click += (_, _) => SetPaint(paint.IsChecked == true);
        chart.EndTools.Children.Add(paint);
        chart.EndTools.Children.Add(undo);

        var note = new StackPanel();
        note.Children.Add(new TextBlock { Text = "Painting is on", FontWeight = FontWeight.Bold, FontSize = 13 });
        note.Children.Add(new TextBlock { Text = "Click or drag across squares. Esc stops.", FontSize = 11.5 });
        PaintingNote = new() { Classes = { "painting" }, Child = note, IsVisible = false };
        AutomationProperties.SetLiveSetting(PaintingNote, AutomationLiveSetting.Polite);
        var side = new Border
        {
            Child = new ScrollViewer { Content = Details, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            Classes = { "felt-side" }
        };
        AutomationProperties.SetName(side, sideName);

        ColumnDefinitions = new("*,320");
        frame = new() { Classes = { "brushing" }, IsHitTestVisible = false, IsVisible = false };
        Children.Add(new Panel { Children = { chart, frame } });
        SetColumn(side, 1);
        Children.Add(side);
        ShowRule();
    }

    public bool HitSoft17 { get; private set; }
    public StackPanel Details { get; } = new() { Spacing = 10 };
    public Border PaintingNote { get; }
    public event Action? RuleChanged;
    public event Action? PaintChanged;

    void Preview(bool hitSoft17)
    {
        HitSoft17 = hitSoft17;
        ShowRule();
        RuleChanged?.Invoke();
    }

    void ShowRule()
    {
        stands.IsChecked = !HitSoft17;
        hits.IsChecked = HitSoft17;
        preview.IsVisible = HitSoft17 != tableHits;
    }

    public void SetPaint(bool on)
    {
        chart.Painting = on;
        paint.IsChecked = on;
        frame.IsVisible = on;
        PaintingNote.IsVisible = on;
        PaintChanged?.Invoke();
    }

    /// <summary>Turns painting off if it is on, keeping the focus somewhere visible.</summary>
    public bool StopPainting()
    {
        if (!chart.Painting) return false;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        SetPaint(false);
        if (focused is not { IsEffectivelyVisible: true }) chart.FocusCursor(NavigationMethod.Tab);
        return true;
    }

    public void Resize(bool narrow, bool low)
    {
        ColumnDefinitions[1].Width = new(narrow ? 292 : 320);
        Details.Margin = new(narrow ? 13 : 16, low ? 9 : 12);
        Details.Spacing = low ? 8 : 10;
        chart.Margin = low ? new(16, 8, 16, 6) : new(16, 10, 16, 9);
    }
}
