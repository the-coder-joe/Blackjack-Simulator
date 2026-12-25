using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;
using static Blackjack.Desktop.Views.Setup.EditorParts;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class CountEditor
{
    // The deviations page shows them over the edited player's strategy.
    readonly BasicStrategy strategy;
    readonly StrategyChart stands, hits;
    readonly ChartGrid chart;
    readonly ChartPage page;

    PlayAction action = PlayAction.Stand;
    bool erasing, atMost;
    int? at = 4;

    readonly HandCards cards = new();
    readonly TextBlock squareName = Text("heading"), otherwise = Text("dim"), stripHeading = Text("label"),
        noDeviations = Text("dim", "No deviations on this square."),
        eraserNote = Text("dim", "The eraser removes a square’s deviations."), atHeading = Text("label", "Starting at count");
    readonly StackPanel list = new();
    readonly TextBox atBox = new() { Text = "4" };
    readonly Button add = EditorButton("Add at this count");
    readonly Border skipNote = Note("Only pairs can split. Squares are skipped."),
        atNote = Note("Enter a whole-number count."),
        clashNote = Note("These ranges overlap. An “or higher” number must be above every “or lower” number, and numbers cannot repeat.");
    readonly StackPanel entry = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    StackPanel head = null!, stripGroup = null!, listGroup = null!, atGroup = null!;
    CountStrip strip = null!;
    Pills pills = null!;
    RadioButton eraser = null!, higher = null!, lower = null!;
    Border direction = null!;
    ScopeChoice scope = null!;
    (Deviation, bool)[] listed = [];

    bool HitSoft17 => page?.HitSoft17 ?? model.Setup.Game.HitSoft17;
    StrategyChart Basic => HitSoft17 ? hits : stands;
    internal ChartGrid ChartView => chart;

    void BuildDeviations()
    {
        Legend(chart.Legend, "S+4", "a-S", "Stand at +4 or higher");
        Legend(chart.Legend, "H≤0", "a-H", "Hit at 0 or lower");
        chart.Legend.Children.Add(Text("legend", $"Dim letters: {strategy.Name}"));
        chart.Notice.Content = StaleNote(visible => chart.Notice.IsVisible = visible);
        chart.Notice.Margin = new(0, 6, 0, 0);

        head = new() { Spacing = 10, Children = { cards, new StackPanel { Children = { squareName, otherwise } } } };
        strip = new(PickCount);
        stripGroup = new() { Spacing = 5, Children = { stripHeading, strip } };
        clashNote.Classes.Add("error");
        AutomationProperties.SetLiveSetting(clashNote, AutomationLiveSetting.Polite);
        listGroup = new() { Spacing = 6, Children = { list, noDeviations, clashNote } };
        pills = new("Add: play",
            [PlayAction.Hit, PlayAction.Stand, PlayAction.Double, PlayAction.Surrender, PlayAction.Split], value =>
            {
                action = value!.Value;
                erasing = false;
                RefreshSide();
            });
        eraser = Pill("Eraser", "Eraser", null, () =>
        {
            erasing = true;
            RefreshSide();
        });
        pills.Panel.Children.Add(eraser);
        var row = SegmentRow();
        higher = Segment(row, "And higher", "Direction: And higher", () => Direction(false));
        lower = Segment(row, "And lower", "Direction: And lower", () => Direction(true));
        direction = Segments(row);
        AutomationProperties.SetName(atBox, "Count");
        atBox.TextChanging += (_, _) =>
        {
            at = int.TryParse(atBox.Text, out var value) ? value : null;
            RefreshSide();
        };
        add.Click += (_, _) => { if (at is { } value) Add(value); };
        atGroup = new() { Spacing = 5, Children = { atHeading, entry, atNote } };
        scope = new(RefreshSide);
        ArrangeSide();

        page.RuleChanged += Refresh;
        page.PaintChanged += () =>
        {
            ArrangeSide();
            RefreshSide();
        };
        chart.SelectionChanged += RefreshSide;
        chart.StrokeStarted += BeginStroke;
        chart.Stroked += PaintSquares;
        chart.StrokeEnded += EndStroke;
        // Enter on a square moves to its plays.
        chart.Activated += pills.Focus;
    }

    // While painting, the brush comes first and the square under it last.
    void ArrangeSide()
    {
        var painting = chart.Painting;
        var details = page.Details.Children;
        details.Clear();
        entry.Children.Clear();
        entry.Children.AddRange([atBox, painting ? direction : add]);
        details.AddRange(painting
            ? [page.PaintingNote, pills.Group, eraserNote, skipNote, atGroup, scope, stripGroup, listGroup, head]
            : [page.PaintingNote, head, stripGroup, listGroup, pills.Group, eraserNote, skipNote, direction, atGroup, scope]);
    }

    static string Short(Deviation item) =>
        $"{Letter(item.Action)}{(item.AtMost ? "≤" : item.Threshold <= 0 ? "≥" : "")}{Signed(item.Threshold)}";

    static string Long(Deviation item) => $"{item.Action} at {Signed(item.Threshold)} or {(item.AtMost ? "lower" : "higher")}";

    ChartCell Describe(StrategySquare square)
    {
        var on = StrategyPlays.On(draft, square, HitSoft17);
        var basic = Basic[square];
        var name = $"{SquareName(square)}: {Plays(basic)}";
        if (on.IsEmpty) return new(Letter(basic.IsEmpty ? null : basic[0]), "a-F", false, name);
        var colour = StrategyPlays.Overlap(on) ? "a-X" : Colour(on.Count > 2 ? null : on[0].Action);
        return new(on.Count > 2 ? $"{on.Count} plays" : string.Join(' ', on.Select(Short)), colour, false,
            $"{name}. Deviations: {string.Join("; ", on.Select(Long))}", Outlined: true);
    }

    void Direction(bool value)
    {
        atMost = value;
        RefreshSide();
    }

    void PickCount(int count)
    {
        if (chart.Painting) atBox.Text = count.ToString();
        else Add(count);
    }

    void Add(int count)
    {
        var square = chart.CursorSquare;
        if (StrategyPlays.ValidDeviation(square, action))
            Change(() => draft = SetupEditing.PutDeviation(draft, new(square, action, count, atMost, scope.Value)));
    }

    void PaintSquares(IReadOnlyList<StrategySquare> squares)
    {
        if (erasing) draft = SetupEditing.EraseDeviations(draft, squares, scope.Value);
        else if (at is { } count)
            foreach (var square in squares.Where(square => StrategyPlays.ValidDeviation(square, action)))
                draft = SetupEditing.PutDeviation(draft, new(square, action, count, atMost, scope.Value));
        // Only what a pointer move can change, to keep up with it. The rest follows when the stroke ends.
        chart.Refresh(squares);
        ShowChanges();
        RefreshSide();
    }

    void RefreshSide()
    {
        if (scope == null) return;
        var painting = chart.Painting;
        var erase = painting && erasing;
        var square = chart.CursorSquare;
        cards.Show(square);
        squareName.Text = SquareName(square);
        otherwise.Text = $"Otherwise: {Plays(Basic[square])}";

        var on = StrategyPlays.On(draft, square, HitSoft17);
        var counts = StrategyPlays.StripCounts(on);
        var plays = StrategyPlays.AtCounts(square, Basic, draft, HitSoft17, counts);
        stripHeading.Text = $"Play by count · click to {(painting ? "set the paint count" : "add there")}";
        stripGroup.IsVisible = plays != null;
        if (plays != null) strip.Show(counts, plays, at);
        ShowList(square, on);

        var offered = StrategyPlays.Choices(chart.Hand).Where(value => value != null).ToImmutableList();
        if (!offered.Contains(action)) offered = offered.Add(action);
        pills.Show(painting ? "Paint with" : "Add: play", offered, (false, action), !erase);
        eraser.IsVisible = painting;
        eraser.IsChecked = erasing;
        eraserNote.IsVisible = erase;
        var playable = StrategyPlays.ValidDeviation(square, action);
        skipNote.IsVisible = !erase && !playable;
        direction.IsVisible = atGroup.IsVisible = !erase;
        atHeading.IsVisible = painting;
        atNote.IsVisible = at == null;
        add.IsEnabled = at != null && playable;
        higher.IsChecked = !atMost;
        lower.IsChecked = atMost;
        scope.Show(HitSoft17);
    }

    // Every deviation on the square is listed, whichever rule the chart shows.
    void ShowList(StrategySquare square, ImmutableList<Deviation> shown)
    {
        var here = draft.Deviations.Where(item => item.Square == square).ToArray();
        noDeviations.IsVisible = here.Length == 0;
        clashNote.IsVisible = new[] { false, true }.Any(rule => StrategyPlays.Overlap(StrategyPlays.On(draft, square, rule)));
        var items = here.Select(item => (item, shown.Contains(item) && StrategyPlays.NoEffect(item, shown, Basic[square])))
            .ToArray();
        if (items.SequenceEqual(listed)) return;
        listed = items;
        list.Children.Clear();
        foreach (var (item, idle) in items)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = Long(item), FontSize = 12.5, FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap });
            text.Children.Add(Text("dim", item.When switch
            {
                Soft17.DealerStands => "Stands on soft 17", Soft17.DealerHits => "Hits soft 17", _ => "Both soft 17 rules"
            }));
            if (idle) text.Children.Add(Text("effect", "No effect with this strategy"));
            var remove = EditorButton("Remove", $"Remove {Long(item)}");
            remove.Click += (_, _) =>
            {
                Change(() => draft = SetupEditing.RemoveDeviation(draft, item));
                if (add.IsEffectivelyVisible && add.IsEffectivelyEnabled) add.Focus(NavigationMethod.Tab);
                else chart.FocusCursor(NavigationMethod.Tab);
            };
            var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(new ContentControl { Classes = { "dot", Colour(item.Action) } });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            list.Children.Add(new Border { Child = row, Classes = { "deviation" } });
        }
    }

    /// <summary>The play at each count, twelve to a row. An ellipsis marks skipped counts.</summary>
    sealed class CountStrip : WrapPanel
    {
        readonly Action<int> pick;
        readonly List<Button> buttons = [];
        ImmutableList<int> shown = [];

        public CountStrip(Action<int> pick)
        {
            this.pick = pick;
            ItemSpacing = LineSpacing = 3;
            AutomationProperties.SetName(this, "Play at each count");
            SizeChanged += (_, _) => Fit();
        }

        public void Show(ImmutableList<int> counts, ImmutableList<PlayAction?> plays, int? current)
        {
            if (!counts.SequenceEqual(shown)) Build(counts);
            for (var index = 0; index < counts.Count; index++)
            {
                var button = buttons[index];
                var colour = Colour(plays[index]);
                if (!button.Classes.Contains(colour))
                {
                    button.Classes.RemoveAll(button.Classes.Where(c => c.StartsWith("a-")).ToArray());
                    button.Classes.Add(colour);
                }
                var marked = counts[index] == current;
                button.Classes.Set("current", marked);
                AutomationProperties.SetItemStatus(button, marked ? "Current" : "");
                ((TextBlock)((StackPanel)button.Content!).Children[0]).Text = Letter(plays[index]);
                AutomationProperties.SetName(button, $"Count {Signed(counts[index])}: {Label(plays[index])}");
            }
        }

        void Build(ImmutableList<int> counts)
        {
            var focused = buttons.FindIndex(b => b.IsFocused);
            int? count = focused < 0 ? null : shown[focused];
            shown = counts;
            buttons.Clear();
            Children.Clear();
            for (var index = 0; index < counts.Count; index++)
            {
                var value = counts[index];
                if (index > 0 && value - (long)counts[index - 1] > 1)
                    Children.Add(new TextBlock { Text = "…", Width = 12, FontSize = 11, TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center });
                var letter = new TextBlock { FontSize = 12.5, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
                var number = new TextBlock { Text = Signed(value), FontSize = 9.5, FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center };
                var button = new Button { Classes = { "count" }, Content = new StackPanel { Children = { letter, number } } };
                button.Click += (_, _) => pick(value);
                buttons.Add(button);
                Children.Add(button);
            }
            Fit();
            if (count is { } held && counts.IndexOf(held) is var at && at >= 0) buttons[at].Focus(NavigationMethod.Tab);
        }

        void Fit()
        {
            var width = Math.Floor((Bounds.Width - 11 * ItemSpacing) / 12 * 10) / 10;
            if (width > 0) foreach (var button in buttons) button.Width = width;
        }
    }
}
