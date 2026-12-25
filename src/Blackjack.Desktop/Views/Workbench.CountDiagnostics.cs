using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughCount()
    {
        var driver = new EditorDriver(this, "count");
        void Check(bool ok, string message) => driver.Check(ok, message);
        Task Section(string name, Func<Task> body) => driver.Section(name, body);
        Task Click(string name, Window? window = null) => driver.Click(name, window);
        Task Key(Avalonia.Input.Key key, Window? window = null) => driver.Key(key, RawInputModifiers.None, window);
        Task Answer(string choice) => driver.Answer(choice);
        Task Closed() => driver.Closed();
        Control Named(string name, Window? window = null) => driver.Named(name, window);
        bool Shown(string name) => driver.Shown(name);
        bool Says(string text, Window? window = null) => driver.Says(text, window);
        bool Checked(string name) => driver.Checked(name);

        // ---- Fixture ----
        var mine = new BasicStrategy(Guid.NewGuid(), "My basic strategy")
            { Edits = [new(new(HandKind.Hard, 16, 10), [PlayAction.Stand])] };
        var counting = SetupLibrary.HiLo with
        {
            Id = Guid.NewGuid(), Name = "My Hi-Lo",
            Deviations =
            [
                new(new(HandKind.Hard, 16, 10), PlayAction.Stand, 0), new(new(HandKind.Hard, 15, 10), PlayAction.Stand, 4),
                new(new(HandKind.Hard, 12, 3), PlayAction.Stand, 2)
            ]
        };
        TablePlayer Player(string name, Guid strategy, Guid count) => new(Guid.NewGuid(), name, Overrides: new(strategy, count));
        var one = Player("Player 1", SetupLibrary.BasicId, SetupLibrary.HiLoId) with { Record = CollectionFlags.Standard };
        var two = Player("Counter", mine.Id, counting.Id);
        var three = Player("Two-spot counter", mine.Id, counting.Id);
        void Reset() => setup.Update((s, l) => (s with
        {
            Game = new(), Players = [one, two, three], Seats = [new(1, one.Id), new(3, two.Id), new(5, three.Id), new(6, three.Id, 2)],
            FocalPlayerId = one.Id, Target = new(SimulationTargetKind.MinimumDealerRounds, 100_000_000)
        }, new SetupLibrary().Save(mine).Save(counting).Save(new SavedPlayer(Guid.NewGuid(), "Saved counter", new(mine.Id, counting.Id)))));

        CountingSystem? CountOf(TablePlayer player) => setup.Library.Settings(setup.Setup.Players.First(p => p.Id == player.Id))!
            .CountId is { } id ? setup.Library.Count(id) : null;

        // ---- Driving the editor ----
        CountEditor Editor() => (CountEditor)(setupView.OpenedEditor ?? throw new InvalidOperationException("No editor is open"));
        ChartSquare Square(int row, int up, HandKind hand = HandKind.Hard) => Editor().ChartView.SquareFor(new(hand, row, up));
        string Name(int row, int up, HandKind hand = HandKind.Hard) => AutomationProperties.GetName(Square(row, up, hand))!;
        string Cell(int row, int up) => Square(row, up).Cell!.Text;
        Point At(int row, int up) => Centre(Square(row, up), this);
        TextBox Box(string name) => (TextBox)Named(name);
        async Task Type(string name, string text)
        {
            var box = Box(name);
            box.Focus();
            box.Text = text;
            await Settle();
        }
        async Task Open(TablePlayer player)
        {
            if (!GameSetupHost.IsVisible) await Click("Game setup");
            await Click("Players");
            setupView.EditCount(player.Id);
            await Settle();
            UpdateLayout();
            _ = Editor();
        }
        async Task Deviations()
        {
            await Click("Deviations tab");
            UpdateLayout();
        }
        async Task UndoAll()
        {
            for (var step = 0; step < 30 && Named("Undo").IsEffectivelyEnabled; step++) await Click("Undo");
        }
        async Task NameIt(string name, string action)
        {
            await WaitForOutlook(() => driver.Dialog(this) != null);
            await Settle();
            var dialog = driver.Dialog(this)!;
            Send.Text(dialog, name);
            await Settle();
            await Answer(action);
        }
        void Fits(string state)
        {
            UpdateLayout();
            var squares = Editor().GetVisualDescendants().OfType<ChartSquare>().Where(s => s.IsEffectivelyVisible).ToArray();
            var board = squares[0].Parent as Control;
            var side = Editor().GetVisualDescendants().OfType<ScrollViewer>().First(s => s.IsEffectivelyVisible);
            var outside = squares.Count(s => !new Rect(board!.Bounds.Size).Contains(s.Bounds) || s.Bounds.Height < 17);
            Check(outside == 0, $"{state} {ClientSize.Width:0}x{ClientSize.Height:0}: {squares.Length} squares fit, {outside} outside, " +
                $"square {squares[0].Bounds.Width:F0}x{squares[0].Bounds.Height:F1}, side panel overflow {Math.Max(0, side.Extent.Height - side.Viewport.Height):F0}");
        }
        async Task Both(string state, bool grid = false)
        {
            foreach (var (width, height) in new[] { (1210, 830), (1010, 680) })
            {
                await driver.Resize(width, height);
                if (grid) Fits(state);
                driver.Shoot(this, state);
            }
            await driver.Resize(1210, 830);
        }

        Reset();
        setup.SetText(SetupInput.Workers, "");
        await Click("Game setup");
        await driver.Resize(1210, 830);

        await Section("Count page", async () =>
        {
            await Click("Players");
            await driver.ClickOn(this.GetVisualDescendants().OfType<Button>()
                .First(b => AutomationProperties.GetName(b)?.StartsWith("Seat 3:") == true));
            await Settle();
            driver.Shoot(this, "player-panel");
            await Click("Edit counting system");
            UpdateLayout();
            Check(Says("My Hi-Lo") && Says("Counting system · 2 players here, 1 saved") && !Says("Unsaved changes · ") &&
                !Named("Save (used by 3 players)").IsEffectivelyEnabled && Says("✓ Balanced"),
                "The player panel's Edit button opens the count page with its reach and a disabled Save");
            Check(Box("Tag for A").Text == "-1" && Box("Tag for 10–K").Text == "-1" && Checked("True count") &&
                Box("Insurance count").Text == "3" && (string?)((Button)Named("Deviations tab")).Content == "Deviations (3)",
                "Tags, count type, insurance and the number of deviations are shown");
            await Both("page");

            const string warning = "The card tags or count type changed. The deviation numbers may no longer be right.";
            await Click("Raise tag for A");
            Check(Box("Tag for A").Text == "0" && Says("Unbalanced · a deck adds to +4") && Says(warning) &&
                Says("Unsaved changes · ") && !Named("Run simulation").IsEffectivelyEnabled,
                "Changing a tag unbalances the count, warns about deviations and blocks Run");
            await Both("changed");
            await Deviations();
            Check(Says(warning), "The warning also shows on the deviations page");
            await Both("warning", grid: true);
            await Click("Count tab");
            await Click("Numbers are fine");
            Check(!Says(warning) && Editor().HasChanges, "The warning can be dismissed");
            await Click("Undo");
            Check(Says("✓ Balanced") && !Says(warning) && !Editor().HasChanges, "Undo returns to the saved tags without a warning");

            await Type("Starting count, 8 decks", "1");
            await Type("Starting count, 8 decks", "12");
            Check(Editor().Draft.StartingCounts[8] == 12 && Named("Save (used by 3 players)").IsEffectivelyEnabled,
                "A typed number applies as it is typed");
            await Click("Undo");
            Check(Box("Starting count, 8 decks").Text == "0" && !Editor().HasChanges, "and is one Undo step");
            await Type("Starting count, 6 decks", "-");
            Check(!Editor().HasChanges, "A half-typed number changes nothing");

            await Click("Running count");
            Check(Says("The plain total of the cards seen.") && !Shown("Rounding") && Says(warning),
                "A running count has no rounding and warns about deviations");
            await Click("True count");
            Check(Shown("Rounding") && Shown("Deck estimate") && !Says(warning) && !Editor().HasChanges,
                "Back to true count there is nothing to warn about");
            ((ComboBox)Named("Rounding")).SelectedIndex = 1;
            ((ComboBox)Named("Deck estimate")).SelectedIndex = 2;
            Check(Editor().Draft is { Rounding: CountRounding.Truncate, EstimateCards: 26 }, "Rounding and deck estimate apply");
            await Click("Insurance: Never");
            Check(Editor().Draft.InsuranceAt == null && !Shown("Insurance count"), "Never insures has no count");
            await Click("Insurance: At a count");
            await Type("Insurance count", "4");
            Check(Editor().Draft.InsuranceAt == 4, "Insurance is taken at the chosen count");
            await UndoAll();
            Check(!Editor().HasChanges, "Undo walks back every change");
        });

        await Section("Deviations page", async () =>
        {
            await Open(two);
            await Deviations();
            Check(!Checked("Paint") && Cell(16, 10) == "S≥0" && Cell(15, 10) == "S+4" && Cell(12, 3) == "S+2" && Cell(12, 2) == "H" &&
                Name(16, 10) == "Hard 16 against 10: Stand. Deviations: Stand at 0 or higher" &&
                Name(12, 2) == "Hard 12 against 2: Hit", "Squares show their deviations over the player's strategy");
            Check(Says("Hard 16 against 10") && Says("Otherwise: Stand") && Says("No effect with this strategy") &&
                Says("Dim letters: My basic strategy") && Shown("Count −5: Stand") && Shown("Count +6: Stand"),
                "The side panel shows the basic play, the strip and the note");
            await Both("deviations", grid: true);
            await driver.ClickOn(Square(12, 3));
            Check(Shown("Count +1: Hit") && Shown("Count +2: Stand") && !Says("No effect with this strategy"),
                "The strip changes at the threshold");

            var draft = Editor().Draft;
            await driver.ClickOn(Square(4, 3));
            await driver.Drag(At(4, 3), At(5, 4), At(6, 5));
            await Key(Avalonia.Input.Key.Right);
            await Key(Avalonia.Input.Key.Space);
            Check(Editor().Draft == draft && Editor().ChartView.Selection.Count == 1, "With paint off, clicks, drags and keys never edit");

            await driver.ClickOn(Square(16, 9));
            await Click("Add at this count");
            Check(Cell(16, 9) == "S+4" && (string?)((Button)Named("Deviations tab")).Content == "Deviations (4)",
                "Add at this count adds a deviation");
            await Click("Add: play: Double");
            await Click("Direction: And lower");
            await Type("Count", "-2");
            await Click("Add at this count");
            Check(Cell(16, 9) == "S+4 D≤−2" && Shown("Count −3: Double") && Shown("Count −2: Double") &&
                Shown("Count −1: Surrender") && Shown("Count +3: Surrender") && Shown("Count +4: Stand"),
                $"Two deviations show on the square and on both sides of each threshold ({Cell(16, 9)})");
            await Click("Add: play: Hit");
            await Click("Direction: And higher");
            await Click("Count +5: Stand");
            Check(Cell(16, 9) == "3 plays" && Shown("Count +4: Stand") && Shown("Count +5: Hit") && Shown("Count +6: Hit"),
                "Clicking a count on the strip adds there, and the highest met number wins");
            await Both("three", grid: true);
            await Click("Remove Hit at +5 or higher");
            Check(Cell(16, 9) == "S+4 D≤−2", "A deviation can be removed");

            await Click("Direction: And lower");
            await Type("Count", "5");
            await Click("Add at this count");
            Check(Square(16, 9).Cell!.Colour == "a-X" && Says("These ranges overlap. An “or higher” number must be above every " +
                "“or lower” number, and numbers cannot repeat."), "Overlapping ranges are marked and explained");
            await Both("overlap", grid: true);
            await Click("Undo");
            Check(Square(16, 9).Cell!.Colour != "a-X", "Undo removes the overlap");

            await Click("Direction: And higher");
            await Type("Count", "4");
            await Click("Add: play: Stand");
            await driver.ClickOn(Square(16, 1));
            await Click("Applies to: Hits soft 17");
            await Click("Add at this count");
            Check(Says("You are viewing “Stands on 17”, so these changes will not show here.") &&
                !Name(16, 1).Contains("Deviations"), "A deviation for the other rule does not show on this chart");
            await Click("Show dealer: Hits soft 17");
            Check(Cell(16, 1) == "S+4" && Says("Preview · not this table’s rule"), "and shows in its preview");
            await Click("Show dealer: Stands on 17");
            await Click("Applies to: Both rules");

            await Click("Pairs");
            await Click("Add: play: Split");
            await Click("Hard");
            Check(Says("Only pairs can split. Squares are skipped.") && !Named("Add at this count").IsEffectivelyEnabled,
                "Only pairs can split");
        });

        await Section("Painting", async () =>
        {
            await Open(two);
            await Deviations();
            await Click("Paint");
            Check(Says("Painting is on") && !Editor().HasChanges, "Turning paint on changes nothing");
            await Click("Paint with: Stand");
            await Type("Count", "3");
            await driver.Drag(At(4, 2), At(4, 3), At(4, 4), At(4, 5));
            Check(new[] { 2, 3, 4, 5 }.All(up => Cell(4, up) == "S+3"), "A drag paints every square it crosses");
            await Both("painting", grid: true);
            await Click("Undo");
            Check(new[] { 2, 3, 4, 5 }.All(up => Cell(4, up) == "H") && !Named("Undo").IsEffectivelyEnabled,
                "One Undo reverts the whole stroke");
            await Click("Count +1: Hit");
            Check(Box("Count").Text == "1" && !Editor().HasChanges, "While painting, the strip sets the paint count");
            await Type("Count", "");
            await driver.ClickOn(Square(5, 2));
            Check(Says("Enter a whole-number count.") && !Editor().HasChanges, "Painting needs a count");
            await Click("Eraser");
            await driver.ClickOn(Square(15, 10));
            Check(Says("The eraser removes a square’s deviations.") && Cell(15, 10) == "R", "The eraser removes deviations");

            Editor().ChartView.Select(new(HandKind.Hard, 6, 2));
            Editor().ChartView.FocusCursor(NavigationMethod.Tab);
            await Click("Paint with: Stand");
            await Type("Count", "4");
            Editor().ChartView.FocusCursor(NavigationMethod.Tab);
            await Key(Avalonia.Input.Key.Enter);
            Check(Cell(6, 2) == "S+4", "Enter paints the cursor square");
            await Key(Avalonia.Input.Key.Escape);
            Check(setupView.OpenedEditor != null && driver.Dialog(this) == null && !Checked("Paint"), "Escape turns painting off");
            await Key(Avalonia.Input.Key.Escape);
            await Answer("Keep editing");
            Check(setupView.OpenedEditor != null, "A second Escape asks before leaving");
        });

        await Section("Save, Save as new, rename and delete", async () =>
        {
            Reset();
            await Open(two);
            await Deviations();
            await driver.ClickOn(Square(16, 9));
            await Click("Add at this count");
            await Click("Count tab");
            await Click("Raise tag for A");
            await Click("Save (used by 3 players)");
            await Closed();
            Check(CountOf(three) is { } saved && saved.Id == counting.Id && saved.Tags[0] == 0 && saved.Deviations.Count == 4 &&
                Says("Saved “My Hi-Lo”, used by 3 players."), "Save changes every player using the system");
            await Open(two);
            Check(!Shown("Numbers are fine") && !Editor().HasChanges, "The warning is not saved");
            await Key(Avalonia.Input.Key.Escape);
            await Closed();

            await Open(three);
            await Click("Raise tag for 2");
            await Click("Save as new");
            await NameIt("Counter three", "Save");
            await Closed();
            Check(CountOf(three) is { Name: "Counter three" } && CountOf(two)!.Id == counting.Id, "Save as new switches only the edited player");
            await Open(three);
            await Click("Rename");
            await NameIt("Renamed count", "Rename");
            await Click("Save (used by 1 player)");
            await Closed();
            Check(CountOf(three)!.Name == "Renamed count", "Rename saves the new name");

            await Open(two);
            await Click("Delete");
            await WaitForOutlook(() => driver.Dialog(this) != null);
            await Settle();
            var dialog = driver.Dialog(this)!;
            var choices = (ComboBox)Named("Replace with", dialog);
            Check(Says("Seat 3 · Counter", dialog) && Says("Saved player · Saved counter", dialog) &&
                choices.Items.Cast<string>().SequenceEqual(["Hi-Lo", "Knock-Out", "Renamed count", "None"]),
                "Delete lists the users and offers another system or none");
            choices.SelectedIndex = 3;
            driver.Shoot(dialog, "delete-dialog");
            await Answer("Replace and delete");
            await Closed();
            Check(setup.Library.Count(counting.Id) == null && CountOf(two) == null, "A deleted system can be replaced by none");
            await Open(three);
            await Click("Delete");
            await WaitForOutlook(() => driver.Dialog(this) != null);
            await Settle();
            ((ComboBox)Named("Replace with", driver.Dialog(this)!)).SelectedIndex = 1;
            await Answer("Replace and delete");
            await Closed();
            Check(CountOf(three)!.Id == SetupLibrary.KnockOutId && setup.Library.Counts.IsEmpty, "or by another system");
        });

        await Section("Built-in systems", async () =>
        {
            Reset();
            await Open(one);
            Check(!Shown("Rename") && !Shown("Delete") && Shown("Save as new") && Says("Built-in: save as new to keep changes") &&
                !this.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                    (AutomationProperties.GetName(b) ?? "").StartsWith("Save (")), "A built-in system offers only Save as new");
            await Both("built-in");
            await Click("Raise tag for 7");
            await Click("Back");
            await Answer("Save as new");
            await NameIt("Hi-Lo with sevens", "Save");
            await Closed();
            Check(CountOf(one) is { Name: "Hi-Lo with sevens" } own && own.Tags[6] == 1 && SetupLibrary.HiLo.Tags[6] == 0,
                "Leaving a built-in system can save a copy");
        });

        await Section("Strategy editor", async () =>
        {
            Reset();
            await Click("Players");
            setupView.EditStrategy(two.Id);
            await Settle();
            var editor = (StrategyEditor)setupView.OpenedEditor!;
            Check(Says("Basic strategy chart · 2 players here, 1 saved") && !Named("Save (used by 3 players)").IsEffectivelyEnabled &&
                Says("Built-in: Surrender, otherwise hit"), "The strategy editor still shows its header and square");
            await Click("Paint");
            await driver.ClickOn(editor.ChartView.SquareFor(new(HandKind.Hard, 9, 4)));
            Check(editor.HasChanges && Says("Painting is on") && Says("Unsaved changes · "), "and paints");
            driver.Shoot(this, "strategy");
            await Click("Undo");
            Check(!editor.HasChanges, "and undoes");
        });

        await Section("Knock-Out run", async () =>
        {
            Reset();
            setup.Update((s, l) => (SetupEditing.SetSettings(s, l, one.Id,
                new(SetupLibrary.BasicId, SetupLibrary.KnockOutId)) with
                { Target = new(SimulationTargetKind.MinimumDealerRounds, 50_000) }, l));
            await Click("Game setup");
            await Click("Run");
            await Click("Run simulation");
            await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
            Check(setup.Run.Phase == SetupRunPhase.Saved, $"A Knock-Out run saves. {setup.Run.Error}");
            var id = setup.Run.RunId!.Value;
            var player = (await repo.OpenAsync(id)).Summary.Run.Config.Players[0];
            Check(player.CountTags == "-1,1,1,1,1,1,1,0,0,-1;mode=running" && player.InitialRunningCount == -20,
                $"with a running count starting at −20 ({player.CountTags}, {player.InitialRunningCount})");
            var reads = archiveReads;
            await Click("Open in Outlook");
            await WaitForOutlook(() => archiveReads > reads && outlook.Ready && OutlookHost.IsVisible);
            await Settle();
            Check(outlookRun?.Header.RunId == id, "and opens in Outlook");
            driver.Shoot(this, "knockout-outlook");
        });

        driver.Finish();
    }
}
