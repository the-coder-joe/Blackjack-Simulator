using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>The basic strategy chart editor. It changes a draft; Save writes it to the library.</summary>
public sealed class StrategyEditor : SetupEditor
{
    readonly SetupViewModel model;
    readonly Guid playerId;
    readonly BasicStrategy original;
    readonly StrategyChart standsBuiltIn, hitsBuiltIn;
    readonly Stack<BasicStrategy> history = new();
    BasicStrategy draft;
    BasicStrategy? beforeStroke;
    StrategyChart shown;
    bool hitSoft17;
    Soft17 scope = Soft17.Any;
    PlayAction? brushFirst = PlayAction.Stand, brushSecond = PlayAction.Hit, brushThird = PlayAction.Hit;
    bool erasing;

    readonly ChartGrid chart;
    readonly Button back = Action("← Back", "Back"), rename = Action("Rename"), delete = Action("Delete"),
        saveAs = Action("Save as new"), save = Action("Save"), undo = Action("↶ Undo", "Undo"),
        resetSquare = Action("Reset square"), resetAll = Action("Reset all");
    readonly TextBlock title = new() { FontSize = 17, FontWeight = FontWeight.Bold, LineHeight = 20,
        TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock unsaved = Text("small", "Unsaved changes · "), reach = Text("small");
    readonly CheckBox paint = new() { Content = "Paint", Classes = { "switch" } };
    readonly RadioButton showStands, showHits;
    readonly RadioButton[] scopes;
    readonly Border preview, frame, side, paintingNote, skipNote, scopeNote;
    readonly StackPanel details = new() { Spacing = 10 };
    readonly StackPanel head = new() { Spacing = 10 };
    readonly StackPanel cards = new() { Orientation = Orientation.Horizontal, Spacing = 16 };
    readonly TextBlock[] cardFaces = new TextBlock[3];
    readonly TextBlock squareName = Text("heading"), play = Text("big"), builtInPlay = Text("dim"),
        several = Text("dim", "A choice applies to every selected square."),
        eraserNote = Text("dim", "The eraser puts squares back to the built-in play."), changedCount = Text("dim");
    readonly TextBlock skipText = new(), scopeText = new();
    readonly Pills first, second, third;
    readonly RadioButton eraser;
    readonly Control totalKey;

    public StrategyEditor(SetupViewModel model, Guid playerId, BasicStrategy strategy)
    {
        this.model = model;
        this.playerId = playerId;
        original = draft = strategy;
        var game = model.Setup.Game;
        standsBuiltIn = StrategyChart.BuiltIn(game.Decks, false, game.DoubleAfterSplit);
        hitsBuiltIn = StrategyChart.BuiltIn(game.Decks, true, game.DoubleAfterSplit);
        hitSoft17 = game.HitSoft17;
        shown = Chart(hitSoft17);
        chart = new(Describe);

        var rule = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        showStands = Segment(rule, "Stands on 17", "Show dealer: Stands on 17", () => Preview(false));
        showHits = Segment(rule, "Hits soft 17", "Show dealer: Hits soft 17", () => Preview(true));
        chart.Tools.Children.Add(new Border { Child = rule, Classes = { "segments" } });
        preview = Note("Preview · not this table’s rule");
        chart.Tools.Children.Add(preview);
        AutomationProperties.SetName(paint, "Paint");
        chart.EndTools.Children.Add(paint);
        chart.EndTools.Children.Add(undo);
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
        paintingNote = new() { Classes = { "painting" }, Child = new StackPanel() };
        var painting = (StackPanel)paintingNote.Child;
        painting.Children.Add(new TextBlock { Text = "Painting is on", FontWeight = FontWeight.Bold, FontSize = 13 });
        painting.Children.Add(new TextBlock { Text = "Click or drag across squares. Esc stops.", FontSize = 11.5 });
        AutomationProperties.SetLiveSetting(paintingNote, Avalonia.Automation.AutomationLiveSetting.Polite);
        cards.Children.Add(CardPair(0, 1));
        cards.Children.Add(Text("dim", "against"));
        cards.Children.Add(CardPair(2));
        head.Children.Add(cards);
        head.Children.Add(new StackPanel { Children = { squareName, play, builtInPlay, several } });
        first = new("Play", [.. StrategyPlays.Choices(HandKind.Pair)], value => Pick(0, value));
        eraser = Pill("Eraser", "Eraser", null, () => { erasing = true; Refresh(); });
        first.Panel.Children.Add(eraser);
        second = new("If that is not allowed",
            [null, PlayAction.Hit, PlayAction.Stand, PlayAction.Double, PlayAction.Split], value => Pick(1, value));
        third = new("Then", [null, PlayAction.Hit, PlayAction.Stand], value => Pick(2, value));
        skipNote = Note(skipText);
        var scopeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        scopes =
        [
            Segment(scopeRow, "Both rules", "Applies to: Both rules", () => Scope(Soft17.Any)),
            Segment(scopeRow, "Stands on 17", "Applies to: Stands on 17", () => Scope(Soft17.DealerStands)),
            Segment(scopeRow, "Hits soft 17", "Applies to: Hits soft 17", () => Scope(Soft17.DealerHits))
        ];
        scopeNote = Note(scopeText);
        var scopeGroup = new StackPanel { Spacing = 5 };
        scopeGroup.Children.Add(Text("label", "A change applies to"));
        scopeGroup.Children.Add(new Border { Child = scopeRow, Classes = { "segments" }, HorizontalAlignment = HorizontalAlignment.Left });
        var resets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { resetSquare, resetAll } };
        foreach (var control in new Control[]
            { paintingNote, head, first.Group, second.Group, third.Group, eraserNote, skipNote, scopeGroup, scopeNote, resets, changedCount })
            details.Children.Add(control);
        var scroll = new ScrollViewer { Content = details, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        side = new() { Child = scroll, Classes = { "felt-side" } };
        AutomationProperties.SetName(side, "Edit squares");

        var body = new Grid { ColumnDefinitions = new("*,320") };
        frame = new() { Classes = { "brushing" }, IsHitTestVisible = false, IsVisible = false };
        var main = new Panel { Children = { chart, frame } };
        body.Children.Add(main);
        Grid.SetColumn(side, 1);
        body.Children.Add(side);

        var header = BuildHeader(out var actions);
        var page = new Grid { RowDefinitions = new("Auto,*") };
        page.Children.Add(header);
        var felt = new Border { Child = body, Classes = { "felt" } };
        Grid.SetRow(felt, 1);
        page.Children.Add(felt);
        Content = page;

        SizeChanged += (_, _) =>
        {
            var narrow = Bounds.Width < 1180;
            var low = Bounds.Height < 600;
            body.ColumnDefinitions[1].Width = new(narrow ? 292 : 320);
            details.Margin = new(narrow ? 13 : 16, low ? 9 : 12);
            details.Spacing = low ? 8 : 10;
            chart.Margin = low ? new(16, 8, 16, 6) : new(16, 10, 16, 9);
            actions.Spacing = narrow ? 7 : 10;
            header.Padding = new(14, low ? 6 : 8);
        };

        back.Click += (_, _) => _ = LeaveAsync();
        rename.Click += async (_, _) =>
        {
            if (await AskNameAsync("Rename", draft.Name, "Rename") is { } name) Change(() => draft = draft with { Name = name });
        };
        delete.Click += (_, _) => _ = DeleteAsync();
        saveAs.Click += async (_, _) =>
        {
            if (await AskNameAsync("Save as new", $"{draft.Name} copy", "Save") is { } name) SaveAsNew(name);
        };
        save.Click += (_, _) => Save();
        undo.Click += (_, _) =>
        {
            if (history.Count == 0) return;
            draft = history.Pop();
            Refresh();
            if (history.Count == 0) chart.FocusCursor(NavigationMethod.Tab);
        };
        paint.Click += (_, _) => SetPaint(paint.IsChecked == true);
        resetSquare.Click += (_, _) =>
        {
            Change(() => draft = SetupEditing.ResetSquares(draft, chart.Selection, scope));
            chart.FocusCursor(NavigationMethod.Tab);
        };
        resetAll.Click += async (_, _) =>
        {
            var answer = await AskAsync("Reset all squares?",
                Paragraph("Every changed square returns to the built-in play. Nothing is saved until you save."),
                ("Cancel", 0, null), ("Reset all", 1, "primary"));
            if (answer == 1) Change(() => draft = SetupEditing.ResetAll(draft));
        };

        chart.SelectionChanged += RefreshSide;
        chart.StrokeStarted += () => beforeStroke = draft;
        chart.Stroked += PaintSquares;
        chart.StrokeEnded += () =>
        {
            if (beforeStroke != null && !SetupEditing.SameStrategy(beforeStroke, draft)) history.Push(beforeStroke);
            beforeStroke = null;
            Refresh();
        };
        // Enter on a square moves to its plays.
        chart.Activated += () => (first.Buttons.FirstOrDefault(b => b.IsVisible && b.IsChecked == true) ??
            first.Buttons.First(b => b.IsVisible)).Focus(NavigationMethod.Tab);

        chart.Select(new(HandKind.Hard, 16, 10));
        Refresh();
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => chart.FocusCursor(),
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    internal ChartGrid ChartView => chart;
    internal BasicStrategy Draft => draft;

    Border BuildHeader(out StackPanel actions)
    {
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 10 };
        row.Children.Add(back);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var line = new DockPanel();
        DockPanel.SetDock(unsaved, Dock.Left);
        unsaved.FontWeight = FontWeight.Bold;
        reach.TextTrimming = TextTrimming.CharacterEllipsis;
        reach.TextWrapping = unsaved.TextWrapping = TextWrapping.NoWrap;
        line.Children.Add(unsaved);
        line.Children.Add(reach);
        titles.Children.Add(title);
        titles.Children.Add(line);
        var player = model.Setup.Players.Find(p => p.Id == playerId)!.Name;
        ToolTip.SetTip(line, $"Editing for {player}");
        Grid.SetColumn(titles, 1);
        row.Children.Add(titles);
        actions = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
        var builtIn = SetupLibrary.IsBuiltIn(original.Id);
        rename.Classes.Add("quiet");
        delete.Classes.AddRange(["quiet", "danger"]);
        save.Classes.Add("primary");
        rename.IsVisible = delete.IsVisible = save.IsVisible = !builtIn;
        actions.Children.AddRange([rename, delete, saveAs, save]);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return new() { Child = row, Classes = { "editor-head" } };
    }

    StrategyChart Chart(bool hits) => (hits ? hitsBuiltIn : standsBuiltIn).With(draft, hits);

    ChartCell Describe(StrategySquare square)
    {
        var actions = shown[square];
        var changed = !actions.SequenceEqual((hitSoft17 ? hitsBuiltIn : standsBuiltIn)[square]);
        PlayAction? head = actions.IsEmpty ? null : actions[0];
        return new(Letter(head), Colour(head), changed, $"{SquareName(square)}: {Plays(actions)}{(changed ? ", changed" : "")}");
    }

    static string Card(int value) => value == 1 ? "A" : value.ToString();

    static string SquareName(StrategySquare square) => (square.Hand switch
    {
        HandKind.Hard => $"Hard {square.Row}",
        HandKind.Soft => $"Soft {square.Row}",
        _ => $"Pair of {Card(square.Row)}s"
    }) + $" against {Card(square.Upcard)}";

    static string Letter(PlayAction? action) => action switch
    {
        PlayAction.Hit => "H", PlayAction.Stand => "S", PlayAction.Double => "D", PlayAction.Split => "P",
        PlayAction.Surrender => "R", _ => "–"
    };

    static string Colour(PlayAction? action) => action == null ? "a-T" : "a-" + Letter(action);
    static string Label(PlayAction? action) => action?.ToString() ?? "Play as its total";

    static string Plays(IReadOnlyList<PlayAction> actions) => actions.Count == 0 ? Label(null) :
        string.Join(", otherwise ", actions.Select((a, i) => i == 0 ? Label(a) : Label(a).ToLowerInvariant()));

    void Preview(bool hits)
    {
        hitSoft17 = hits;
        Refresh();
    }

    void Scope(Soft17 value)
    {
        scope = value;
        RefreshSide();
    }

    void Change(Action edit)
    {
        var before = draft;
        edit();
        if (SetupEditing.SameStrategy(before, draft)) draft = before;
        else history.Push(before);
        Refresh();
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
            var current = Chart(scope == Soft17.Any ? hitSoft17 : scope == Soft17.DealerHits);
            foreach (var square in chart.Selection)
                draft = SetupEditing.SetPlays(draft, square, StrategyPlays.Choose(square, current[square], level, value),
                    scope, standsBuiltIn, hitsBuiltIn);
        });
    }

    void PaintSquares(IReadOnlyList<StrategySquare> squares)
    {
        var actions = erasing ? null : StrategyPlays.Painted(chart.Hand, brushFirst, brushSecond, brushThird);
        if (erasing) draft = SetupEditing.ResetSquares(draft, squares, scope);
        else if (actions != null)
            foreach (var square in squares)
                draft = SetupEditing.SetPlays(draft, square, actions, scope, standsBuiltIn, hitsBuiltIn);
        // Only what a pointer move can change, to keep up with it. The rest follows when the stroke ends.
        shown = Chart(hitSoft17);
        chart.Refresh(squares);
        ShowChanges();
        RefreshSide();
    }

    void ShowChanges()
    {
        SetChanges(!SetupEditing.SameStrategy(original, draft));
        unsaved.IsVisible = HasChanges;
    }

    void SetPaint(bool on)
    {
        chart.Painting = on;
        paint.IsChecked = on;
        frame.IsVisible = on;
        // While painting, the brush comes first and the square under it last.
        details.Children.Remove(head);
        details.Children.Insert(on ? details.Children.Count : 1, head);
        RefreshSide();
    }

    public override void Escape()
    {
        if (Asking) return;
        if (!chart.Painting)
        {
            base.Escape();
            return;
        }
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        SetPaint(false);
        if (focused is not { IsEffectivelyVisible: true }) chart.FocusCursor(NavigationMethod.Tab);
    }

    void Refresh()
    {
        shown = Chart(hitSoft17);
        chart.Refresh();
        ShowChanges();
        title.Text = draft.Name;
        AutomationProperties.SetName(title, $"{draft.Name} · Basic strategy chart");
        var users = SetupEditing.StrategyUsers(model.Setup, model.Library, original.Id);
        var placed = users.Count(u => !u.IsSavedPlayer);
        var total = SetupEditing.Reach(model.Setup, model.Library, original.Id);
        reach.Text = SetupLibrary.IsBuiltIn(original.Id) ? "Built-in: save as new to keep changes" :
            $"Basic strategy chart · {Players(placed)} here{(total > placed ? $", {total - placed} saved" : "")}";
        var label = $"Save (used by {Players(total)})";
        save.Content = label;
        AutomationProperties.SetName(save, label);
        save.IsEnabled = HasChanges;
        undo.IsEnabled = history.Count > 0 && beforeStroke == null;
        showStands.IsChecked = !hitSoft17;
        showHits.IsChecked = hitSoft17;
        preview.IsVisible = hitSoft17 != model.Setup.Game.HitSoft17;
        RefreshSide();
    }

    static string Players(int count) => $"{count} player{(count == 1 ? "" : "s")}";

    void RefreshSide()
    {
        var painting = chart.Painting;
        var selected = chart.Selection;
        var one = selected.Count == 1;
        var cursor = chart.CursorSquare;
        var hand = chart.Hand;
        paintingNote.IsVisible = painting;
        totalKey.IsVisible = hand == HandKind.Pair;

        // The square shown in words and cards: the selection, or the one under the brush.
        cards.IsVisible = one;
        squareName.Text = one ? SquareName(cursor) : $"{selected.Count} squares selected";
        play.IsVisible = one;
        var actions = shown[cursor];
        var builtIn = (hitSoft17 ? hitsBuiltIn : standsBuiltIn)[cursor];
        play.Text = Plays(actions);
        builtInPlay.IsVisible = one && !actions.SequenceEqual(builtIn);
        builtInPlay.Text = $"Built-in: {Plays(builtIn)}";
        several.IsVisible = !one;
        var (a, b) = Dealt(cursor);
        foreach (var (face, value) in cardFaces.Zip([a, b, cursor.Upcard])) face.Text = Card(value);
        AutomationProperties.SetName(cards, $"{Card(a)} and {Card(b)} against a dealer {Card(cursor.Upcard)}");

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

        foreach (var (button, value) in scopes.Zip([Soft17.Any, Soft17.DealerStands, Soft17.DealerHits]))
            button.IsChecked = scope == value;
        scopeNote.IsVisible = scope != Soft17.Any && (scope == Soft17.DealerHits) != hitSoft17;
        scopeText.Text = $"You are viewing “{(hitSoft17 ? "Hits soft 17" : "Stands on 17")}”, so these changes will not show here.";

        var edited = draft.Edits.Select(e => e.Square).ToHashSet();
        resetSquare.IsVisible = !painting;
        resetSquare.Content = one ? "Reset square" : "Reset squares";
        AutomationProperties.SetName(resetSquare, (string)resetSquare.Content);
        resetSquare.IsEnabled = selected.Any(edited.Contains);
        resetAll.IsEnabled = edited.Count > 0;
        changedCount.Text = $"{edited.Count} changed square{(edited.Count == 1 ? "" : "s")}." +
            (painting ? "" : " Drag or Shift-click to select several.");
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

    public override async Task<Action?> AskLeaveAsync()
    {
        if (Asking) return null;
        if (!HasChanges) return () => Close();
        var builtIn = SetupLibrary.IsBuiltIn(original.Id);
        var answer = await AskAsync("Save changes?", Paragraph($"Your changes to “{draft.Name}” are not saved."),
            ("Keep editing", 0, null), ("Discard changes", 2, "danger"),
            (builtIn ? "Save as new" : (string)save.Content!, 1, "primary"));
        if (answer == 2) return () => Close();
        if (answer != 1) return null;
        if (!builtIn) return Save;
        return await AskNameAsync("Save as new", $"{draft.Name} copy", "Save") is { } name ? () => SaveAsNew(name) : null;
    }

    void Save()
    {
        if (!HasChanges) return;
        var item = draft;
        model.UpdateLibrary(library => library.Save(item));
        var total = SetupEditing.Reach(model.Setup, model.Library, item.Id);
        Close($"Saved “{item.Name}”, used by {Players(total)}.");
    }

    void SaveAsNew(string name)
    {
        var item = draft with { Id = Guid.NewGuid(), Name = name };
        model.Update((setup, library) => SetupEditing.SaveStrategyAsNew(setup, library, playerId, item));
        var player = model.Setup.Players.Find(p => p.Id == playerId)!.Name;
        Close($"{player} now uses “{name}”. Other players are unchanged.");
    }

    async Task DeleteAsync()
    {
        var users = SetupEditing.StrategyUsers(model.Setup, model.Library, original.Id);
        var list = new StackPanel { Spacing = 2 };
        foreach (var user in users)
        {
            var seats = model.Setup.Seats.Where(s => s.PlayerId == user.Id).Select(s => s.Position).Order();
            list.Children.Add(Paragraph(user.IsSavedPlayer ? $"Saved player · {user.Name}" :
                $"Seat {string.Join(" + ", seats)} · {user.Name}"));
        }
        var others = model.Library.Strategies.Where(s => s.Id != original.Id).Prepend(SetupLibrary.Basic).ToArray();
        var replacement = new ComboBox { ItemsSource = others.Select(s => s.Name).ToArray(), SelectedIndex = 0, Width = 240 };
        AutomationProperties.SetName(replacement, "Replace with");
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new Border { Classes = { "users" }, Child = new ScrollViewer { Content = list, MaxHeight = 130 } },
                Paragraph("Replace with"), replacement
            }
        };
        var answer = await AskAsync($"“{original.Name}” is in use", body,
            ("Cancel", 0, null), ("Replace and delete", 1, "primary"));
        if (answer != 1) return;
        var target = others[Math.Max(0, replacement.SelectedIndex)].Id;
        model.Update((setup, library) =>
        {
            var deleted = SetupEditing.DeleteStrategy(setup, library, original.Id, target);
            return (deleted.Setup, deleted.Library);
        });
        Close($"Deleted “{original.Name}”.");
    }

    static Button Action(string text, string? name = null)
    {
        var button = new Button { Content = text };
        AutomationProperties.SetName(button, name ?? text);
        return button;
    }

    static TextBlock Text(string style, string text = "") => new() { Text = text, Classes = { style } };

    static Border Note(string text) => Note(new TextBlock { Text = text });

    static Border Note(TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        return new() { Child = text, Classes = { "warn" } };
    }

    static RadioButton Segment(Panel parent, string text, string name, Action click)
    {
        var button = new RadioButton { Content = text, Classes = { "segment" } };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        parent.Children.Add(button);
        return button;
    }

    static RadioButton Pill(string text, string name, string? colour, Action click)
    {
        var button = new RadioButton { Content = text, Classes = { "pill" } };
        if (colour != null) button.Classes.Add(colour);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    static Control Legend(Panel parent, string letter, string colour, string text)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        item.Children.Add(new ContentControl { Content = letter, Classes = { "swatch", colour } });
        item.Children.Add(Text("legend", text));
        parent.Children.Add(item);
        return item;
    }

    // Card faces are numbered in the order they are added: the hand, then the dealer card.
    Panel CardPair(params int[] indexes)
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var index in indexes)
        {
            var face = cardFaces[index] = new TextBlock();
            var card = new Border { Child = face, Classes = { "playing" } };
            if (index > 0) card.Classes.Add("red");
            if (index == 1) card.Classes.Add("second");
            pair.Children.Add(card);
        }
        return pair;
    }

    /// <summary>A titled row of plays, of which at most one is checked.</summary>
    sealed class Pills
    {
        readonly TextBlock heading = Text("label");
        readonly string title;
        readonly PlayAction?[] values;

        public Pills(string title, PlayAction?[] values, Action<PlayAction?> pick)
        {
            this.title = title;
            this.values = values;
            Buttons = [.. values.Select(value => Pill(Label(value), $"{title}: {Label(value)}", Colour(value), () => pick(value)))];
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
                AutomationProperties.SetName(button, $"{text}: {Label(value)}");
            }
        }
    }
}
