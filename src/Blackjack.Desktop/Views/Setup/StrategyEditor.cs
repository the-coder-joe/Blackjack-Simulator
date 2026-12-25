using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Blackjack.Application;
using static Blackjack.Desktop.Views.Setup.EditorParts;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>The basic strategy chart editor. It changes a draft; Save writes it to the library.</summary>
public sealed class StrategyEditor : ItemEditor<BasicStrategy>
{
    readonly StrategyChart standsBuiltIn, hitsBuiltIn;
    StrategyChart shown;
    PlayAction? brushFirst = PlayAction.Stand, brushSecond = PlayAction.Hit, brushThird = PlayAction.Hit;
    bool erasing;

    readonly ChartGrid chart;
    readonly ChartPage page;
    readonly Button resetSquare = EditorButton("Reset square"), resetAll = EditorButton("Reset all");
    readonly ScopeChoice scope;
    readonly Border skipNote;
    readonly StackPanel head = new() { Spacing = 10 };
    readonly HandCards cards = new();
    readonly TextBlock squareName = Text("heading"), play = Text("big"), builtInPlay = Text("dim"),
        several = Text("dim", "A choice applies to every selected square."),
        eraserNote = Text("dim", "The eraser puts squares back to the built-in play."), changedCount = Text("dim");
    readonly TextBlock skipText = new();
    readonly Pills first, second, third;
    readonly RadioButton eraser;
    readonly Control totalKey;

    public StrategyEditor(SetupViewModel model, Guid playerId, BasicStrategy strategy) : base(model, playerId, strategy)
    {
        var game = model.Setup.Game;
        standsBuiltIn = StrategyChart.BuiltIn(game.Decks, false, game.DoubleAfterSplit);
        hitsBuiltIn = StrategyChart.BuiltIn(game.Decks, true, game.DoubleAfterSplit);
        shown = Chart(game.HitSoft17);
        chart = new(Describe);
        page = new(chart, game.HitSoft17, NewUndo(), "Edit squares");

        foreach (var action in new[] { PlayAction.Hit, PlayAction.Stand, PlayAction.Double, PlayAction.Split, PlayAction.Surrender })
            Legend(chart.Legend, Letter(action), Colour(action), Label(action));
        totalKey = Legend(chart.Legend, "–", "a-T", "Play as its total");
        var mark = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        mark.Children.Add(new Border { Classes = { "mark" } });
        mark.Children.Add(Text("legend", "Changed"));
        chart.Legend.Children.Add(mark);
        chart.Legend.Children.Add(Text("legend",
            $"{game.Decks} deck{(game.Decks == 1 ? "" : "s")} · {(game.DoubleAfterSplit ? "double after split" : "no double after split")}"));

        // Side panel
        head.Children.Add(cards);
        head.Children.Add(new StackPanel { Children = { squareName, play, builtInPlay, several } });
        first = new("Play", [.. StrategyPlays.Choices(HandKind.Pair)], value => Pick(0, value));
        eraser = Pill("Eraser", "Eraser", null, () => { erasing = true; Refresh(); });
        first.Panel.Children.Add(eraser);
        second = new("If that is not allowed",
            [null, PlayAction.Hit, PlayAction.Stand, PlayAction.Double, PlayAction.Split], value => Pick(1, value));
        third = new("Then", [null, PlayAction.Hit, PlayAction.Stand], value => Pick(2, value));
        skipNote = Note(skipText);
        scope = new(RefreshSide);
        var resets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { resetSquare, resetAll } };
        foreach (var control in new Control[]
            { page.PaintingNote, head, first.Group, second.Group, third.Group, eraserNote, skipNote, scope, resets, changedCount })
            page.Details.Children.Add(control);
        Body = page;

        resetSquare.Click += (_, _) =>
        {
            Change(() => draft = SetupEditing.ResetSquares(draft, chart.Selection, scope.Value));
            chart.FocusCursor(NavigationMethod.Tab);
        };
        resetAll.Click += async (_, _) =>
        {
            var answer = await AskAsync("Reset all squares?",
                Paragraph("Every changed square returns to the built-in play. Nothing is saved until you save."),
                ("Cancel", 0, null), ("Reset all", 1, "primary"));
            if (answer == 1) Change(() => draft = SetupEditing.ResetAll(draft));
        };

        page.RuleChanged += Refresh;
        page.PaintChanged += () =>
        {
            // While painting, the brush comes first and the square under it last.
            page.Details.Children.Remove(head);
            page.Details.Children.Insert(chart.Painting ? page.Details.Children.Count : 1, head);
            RefreshSide();
        };
        chart.SelectionChanged += RefreshSide;
        chart.StrokeStarted += BeginStroke;
        chart.Stroked += PaintSquares;
        chart.StrokeEnded += EndStroke;
        // Enter on a square moves to its plays.
        chart.Activated += first.Focus;

        chart.Select(new(HandKind.Hard, 16, 10));
        Refresh();
    }

    bool HitSoft17 => page?.HitSoft17 ?? model.Setup.Game.HitSoft17;
    internal ChartGrid ChartView => chart;
    internal BasicStrategy Draft => draft;

    protected override string Kind => "Basic strategy chart";
    protected override Guid IdOf(BasicStrategy item) => item.Id;
    protected override string NameOf(BasicStrategy item) => item.Name;
    protected override BasicStrategy Renamed(BasicStrategy item, string name) => item with { Name = name };
    protected override bool Same(BasicStrategy a, BasicStrategy b) => SetupEditing.SameStrategy(a, b);
    protected override ImmutableList<SetupUser> Users() => SetupEditing.StrategyUsers(model.Setup, model.Library, original.Id);
    protected override int Reach() => SetupEditing.Reach(model.Setup, model.Library, draft.Id);
    protected override SetupLibrary Stored(SetupLibrary library, BasicStrategy item) => library.Save(item);
    protected override (GameSetup, SetupLibrary) StoredAsNew(GameSetup setup, SetupLibrary library, string name) =>
        SetupEditing.SaveStrategyAsNew(setup, library, playerId, draft with { Id = Guid.NewGuid(), Name = name });
    protected override (Guid? Id, string Name)[] Replacements() =>
        [.. model.Library.Strategies.Prepend(SetupLibrary.Basic).Where(s => s.Id != original.Id).Select(s => ((Guid?)s.Id, s.Name))];
    protected override SetupDeleteResult Deleted(GameSetup setup, SetupLibrary library, Guid? replacement) =>
        SetupEditing.DeleteStrategy(setup, library, original.Id, replacement);
    protected override void FocusPage(NavigationMethod method) => chart.FocusCursor(method);
    protected override void Resized(bool narrow, bool low) => page.Resize(narrow, low);

    StrategyChart Chart(bool hits) => (hits ? hitsBuiltIn : standsBuiltIn).With(draft, hits);

    ChartCell Describe(StrategySquare square)
    {
        var actions = shown[square];
        var changed = !actions.SequenceEqual((HitSoft17 ? hitsBuiltIn : standsBuiltIn)[square]);
        PlayAction? head = actions.IsEmpty ? null : actions[0];
        return new(Letter(head), Colour(head), changed, $"{SquareName(square)}: {Plays(actions)}{(changed ? ", changed" : "")}");
    }

    void Pick(int level, PlayAction? value)
    {
        if (chart.Painting)
        {
            erasing = false;
            // Choosing a play resets what follows it.
            if (level == 0) (brushFirst, brushSecond, brushThird) =
                (value, value == PlayAction.Split ? null : PlayAction.Hit, PlayAction.Hit);
            else if (level == 1) (brushSecond, brushThird) = (value, value == PlayAction.Split ? null : PlayAction.Hit);
            else brushThird = value;
            RefreshSide();
            return;
        }
        Change(() =>
        {
            var current = Chart(scope.Value == Soft17.Any ? page.HitSoft17 : scope.Value == Soft17.DealerHits);
            foreach (var square in chart.Selection)
                draft = SetupEditing.SetPlays(draft, square, StrategyPlays.Choose(square, current[square], level, value),
                    scope.Value, standsBuiltIn, hitsBuiltIn);
        });
    }

    void PaintSquares(IReadOnlyList<StrategySquare> squares)
    {
        var actions = erasing ? null : StrategyPlays.Painted(chart.Hand, brushFirst, brushSecond, brushThird);
        if (erasing) draft = SetupEditing.ResetSquares(draft, squares, scope.Value);
        else if (actions != null)
            foreach (var square in squares)
                draft = SetupEditing.SetPlays(draft, square, actions, scope.Value, standsBuiltIn, hitsBuiltIn);
        // Only what a pointer move can change, to keep up with it. The rest follows when the stroke ends.
        shown = Chart(page.HitSoft17);
        chart.Refresh(squares);
        ShowChanges();
        RefreshSide();
    }

    public override void Escape()
    {
        if (!Asking && !page.StopPainting()) base.Escape();
    }

    protected override void ShowDraft()
    {
        shown = Chart(page.HitSoft17);
        chart.Refresh();
        RefreshSide();
    }

    void RefreshSide()
    {
        var painting = chart.Painting;
        var selected = chart.Selection;
        var one = selected.Count == 1;
        var cursor = chart.CursorSquare;
        var hand = chart.Hand;
        totalKey.IsVisible = hand == HandKind.Pair;

        // The square shown in words and cards: the selection, or the one under the brush.
        cards.IsVisible = one;
        squareName.Text = one ? SquareName(cursor) : $"{selected.Count} squares selected";
        play.IsVisible = one;
        var actions = shown[cursor];
        var builtIn = (page.HitSoft17 ? hitsBuiltIn : standsBuiltIn)[cursor];
        play.Text = Plays(actions);
        builtInPlay.IsVisible = one && !actions.SequenceEqual(builtIn);
        builtInPlay.Text = $"Built-in: {Plays(builtIn)}";
        several.IsVisible = !one;
        cards.Show(cursor);

        eraser.IsVisible = painting;
        eraserNote.IsVisible = painting && erasing;
        if (painting)
        {
            var choices = StrategyPlays.Choices(hand);
            if (!choices.Contains(brushFirst)) choices = choices.Add(brushFirst);
            var following = erasing ? [] : StrategyPlays.Backups(hand, brushFirst);
            var last = following.IsEmpty ? [] : StrategyPlays.Backups(hand, brushFirst, brushSecond);
            first.Show("Paint with", choices, (false, brushFirst), !erasing);
            eraser.IsChecked = erasing;
            second.Show(null, following, (false, brushSecond));
            third.Show(null, last, (false, brushThird));
        }
        else
        {
            // A level is shown only when the squares agree on everything before it.
            (bool Mixed, PlayAction? Value) Common(int level)
            {
                var values = selected.Select(s => shown[s].Count > level ? shown[s][level] : (PlayAction?)null).Distinct().ToArray();
                return values.Length == 1 ? (false, values[0]) : (true, null);
            }
            var head = Common(0);
            var next = Common(1);
            var following = head.Mixed ? [] : StrategyPlays.Backups(hand, head.Value);
            var last = following.IsEmpty || next.Mixed ? [] : StrategyPlays.Backups(hand, head.Value, next.Value);
            first.Show("Play", StrategyPlays.Choices(hand), head);
            second.Show(null, following, next);
            third.Show(null, last, Common(2));
        }
        var skipped = painting && !erasing && StrategyPlays.Painted(hand, brushFirst, brushSecond, brushThird) == null;
        skipNote.IsVisible = skipped;
        skipText.Text = $"{(hand == HandKind.Pair ? "Pairs" : hand.ToString())} hands cannot use this play. Squares are skipped.";

        scope.Show(page.HitSoft17);

        var edited = draft.Edits.Select(e => e.Square).ToHashSet();
        resetSquare.IsVisible = !painting;
        resetSquare.Content = one ? "Reset square" : "Reset squares";
        AutomationProperties.SetName(resetSquare, (string)resetSquare.Content);
        resetSquare.IsEnabled = selected.Any(edited.Contains);
        resetAll.IsEnabled = edited.Count > 0;
        changedCount.Text = $"{edited.Count} changed square{(edited.Count == 1 ? "" : "s")}." +
            (painting ? "" : " Drag or Shift-click to select several.");
    }
}
