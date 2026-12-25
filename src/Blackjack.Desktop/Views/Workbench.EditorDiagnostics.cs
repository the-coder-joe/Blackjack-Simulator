using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    // Events enter where the platform layer delivers the user's, so hit testing, capture and focus are the real ones,
    // while the windows stay off screen.
    static class Send
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static object Value(object? target, Type type, string name) => type.GetProperty(name, Any)!.GetValue(target)!;
        static object RootOf(TopLevel top) => Value(top, typeof(TopLevel), "InputRoot");
        static object Keys => Value(null, typeof(KeyboardDevice), "Instance");
        static ulong Now => (ulong)Environment.TickCount64;

        // These members are public at run time but left out of the assemblies compiled against.
        static void Deliver(TopLevel top, Type type, params object?[] arguments)
        {
            // A dialog can close on the key down, leaving nowhere to send the key up.
            if (typeof(TopLevel).GetProperty("PlatformImpl", Any)!.GetValue(top) is not { } impl) return;
            var input = (Delegate)Value(impl, impl.GetType(), "Input");
            input.DynamicInvoke(Activator.CreateInstance(type, Any, null, arguments, null));
        }

        public static void Pointer(TopLevel top, RawPointerEventType type, Point at,
            RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var impl = Value(top, typeof(TopLevel), "PlatformImpl");
            Deliver(top, typeof(RawPointerEventArgs), Value(impl, impl.GetType(), "MouseDevice"), Now, RootOf(top), type, at, modifiers);
        }

        public static void Key(TopLevel top, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            foreach (var type in new[] { RawKeyEventType.KeyDown, RawKeyEventType.KeyUp })
                Deliver(top, typeof(RawKeyEventArgs), Keys, Now, RootOf(top), type, key, modifiers, PhysicalKey.None, null,
                    KeyDeviceType.Keyboard);
        }

        public static void Text(TopLevel top, string text) => Deliver(top, typeof(RawTextInputEventArgs), Keys, Now, RootOf(top), text);
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(nint context, int index);

    const RawInputModifiers Held = RawInputModifiers.LeftMouseButton;

    // Hit testing reads the last rendered scene, so input waits until what is on screen has reached it.
    static Task Rendered(TopLevel top) => ElementComposition.GetElementVisual(top)!.Compositor
        .RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TimeSpan.FromSeconds(10));

    static Point Centre(Control control, TopLevel top) =>
        control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;

    static async Task Settle()
    {
        await Task.Delay(40);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    async Task WalkthroughStrategy()
    {
        var log = Path.Combine(root, "strategy-walkthrough.txt");
        File.WriteAllText(log, "");
        var failures = 0;
        void Note(string line) => File.AppendAllText(log, line + Environment.NewLine);
        void Check(bool ok, string message)
        {
            Note((ok ? "PASS " : "FAIL ") + message);
            if (!ok) failures++;
        }
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            throw new InvalidOperationException("The walkthrough needs the desktop application.");
        Window? Dialog(Window owner) => lifetime.Windows.FirstOrDefault(w => w.Owner == owner);

        // ---- Fixture ----
        var mine = new BasicStrategy(Guid.NewGuid(), "My basic strategy")
            { Edits = [new(new(HandKind.Hard, 16, 10), [PlayAction.Stand])] };
        TablePlayer Player(string name, Guid strategy, Guid? count) => new(Guid.NewGuid(), name, Overrides: new(strategy, count));
        var one = Player("Player 1", SetupLibrary.BasicId, SetupLibrary.HiLoId) with { Record = CollectionFlags.Standard };
        var two = Player("Basic player", mine.Id, null);
        var three = Player("Two-spot counter", mine.Id, SetupLibrary.HiLoId);
        void Reset(SimulationConfig? game = null) => setup.Update((s, l) => (s with
        {
            Game = game ?? new(), Players = [one, two, three], Seats = [new(1, one.Id), new(3, two.Id), new(5, three.Id), new(6, three.Id, 2)],
            FocalPlayerId = one.Id, Target = new(SimulationTargetKind.MinimumDealerRounds, 100_000_000)
        }, new SetupLibrary().Save(mine).Save(new SavedPlayer(Guid.Parse("7a1e0000-0000-4000-8000-000000000001"),
            "Saved counter", new(mine.Id, SetupLibrary.HiLoId)))));

        BasicStrategy StrategyOf(TablePlayer player) => setup.Library.Strategy(
            setup.Library.Settings(setup.Setup.Players.First(p => p.Id == player.Id))!.StrategyId)!;
        PlayAction Plays(TablePlayer player, HandKind hand, int row, int up, bool hits = false) =>
            StrategyChart.BuiltIn(6, hits, true).With(StrategyOf(player), hits)[new(hand, row, up)][0];

        // ---- Driving the window ----
        StrategyEditor Editor() => (StrategyEditor)(setupView.OpenedEditor ?? throw new InvalidOperationException("No editor is open"));
        ChartSquare Square(int row, int up, HandKind hand = HandKind.Hard) => Editor().ChartView.SquareFor(new(hand, row, up));
        string Name(int row, int up, HandKind hand = HandKind.Hard) => AutomationProperties.GetName(Square(row, up, hand))!;
        int Selected() => Editor().ChartView.Selection.Count;
        Control Named(string name, Window? window = null) => Find<Control>(window ?? this, name);
        bool Shown(string name) => this.GetVisualDescendants().OfType<Control>()
            .Any(c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name);
        bool Says(string text, Window? window = null) => (window ?? this).GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == text);
        bool Checked(string name) => ((ToggleButton)Named(name)).IsChecked == true;
        Control? Focused() => FocusManager?.GetFocusedElement() as Control;

        async Task ClickOn(Control control, Window? window = null, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var top = window ?? this;
            top.UpdateLayout();
            await Rendered(top);
            if (!control.IsEffectivelyEnabled || !control.IsEffectivelyVisible)
                throw new InvalidOperationException($"Cannot click {AutomationProperties.GetName(control)}");
            var at = Centre(control, top);
            Send.Pointer(top, RawPointerEventType.Move, at, modifiers);
            Send.Pointer(top, RawPointerEventType.LeftButtonDown, at, modifiers | Held);
            Send.Pointer(top, RawPointerEventType.LeftButtonUp, at, modifiers);
            await Settle();
        }
        async Task Click(string name, Window? window = null) => await ClickOn(Named(name, window), window);
        async Task Key(Key key, RawInputModifiers modifiers = RawInputModifiers.None, Window? window = null)
        {
            Send.Key(window ?? this, key, modifiers);
            await Settle();
        }
        async Task Drag(params Point[] path)
        {
            await Rendered(this);
            Send.Pointer(this, RawPointerEventType.Move, path[0]);
            Send.Pointer(this, RawPointerEventType.LeftButtonDown, path[0], Held);
            foreach (var point in path[1..]) Send.Pointer(this, RawPointerEventType.Move, point, Held);
            Send.Pointer(this, RawPointerEventType.LeftButtonUp, path[^1]);
            await Settle();
        }
        Point At(int row, int up, HandKind hand = HandKind.Hard) => Centre(Square(row, up, hand), this);
        async Task Answer(string choice, Window? window = null)
        {
            var owner = window ?? this;
            await WaitForOutlook(() => Dialog(owner) != null);
            await Settle();
            var dialog = Dialog(owner)!;
            await Click(choice, dialog);
            await WaitForOutlook(() => !lifetime.Windows.Contains(dialog));
            await Settle();
        }
        async Task Closed()
        {
            await WaitForOutlook(() => setupView.OpenedEditor == null);
            await Settle();
        }
        async Task Open(TablePlayer player)
        {
            if (!GameSetupHost.IsVisible) await Click("Game setup");
            await Click("Players");
            setupView.EditStrategy(player.Id);
            await Settle();
            UpdateLayout();
            _ = Editor();
        }
        async Task Section(string name, Func<Task> body)
        {
            Note("== " + name);
            try { await body(); }
            catch (Exception error) { Check(false, $"{name}: {error.Message}{Environment.NewLine}{error.StackTrace}"); }
            // Leave nothing behind for the next section.
            foreach (var dialog in lifetime.Windows.Where(w => w.Owner == this).ToArray()) dialog.Close(0);
            await Settle();
            if (setupView.OpenedEditor != null)
            {
                var leaving = setupView.LeaveEditorAsync();
                await Settle();
                if (Dialog(this) != null) await Answer("Discard changes");
                await leaving;
            }
        }

        // ---- Screenshots and checks of what is on screen ----
        void Shoot(Window window, string state)
        {
            window.UpdateLayout();
            var size = new PixelSize((int)Math.Round(window.ClientSize.Width), (int)Math.Round(window.ClientSize.Height));
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(window);
            bitmap.Save(Path.Combine(root, $"{size.Width}x{size.Height}-strategy-{state}.png"), PngBitmapEncoderOptions.Default);
        }
        async Task Resize(int width, int height)
        {
            Width = width;
            Height = height;
            await WaitForOutlook(() => Math.Abs(ClientSize.Width - width) < 1 && Math.Abs(ClientSize.Height - height) < 1);
            await Task.Delay(80);
            UpdateLayout();
        }
        static double Contrast(IBrush? ink, IBrush? fill)
        {
            static double Light(Color c, Color under)
            {
                // See-through fills sit on the lightest felt colour, the worst case.
                double Channel(byte top, byte bottom)
                {
                    var v = (top * c.A + bottom * (255 - c.A)) / 255d / 255d;
                    return v <= .03928 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
                }
                return .2126 * Channel(c.R, under.R) + .7152 * Channel(c.G, under.G) + .0722 * Channel(c.B, under.B);
            }
            var felt = Color.FromRgb(23, 96, 77);
            var a = Light(((ISolidColorBrush)ink!).Color, felt);
            var b = Light(((ISolidColorBrush)fill!).Color, felt);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }
        void Inspect(string state)
        {
            UpdateLayout();
            var editor = Editor();
            var squares = editor.GetVisualDescendants().OfType<ChartSquare>().Where(s => s.IsEffectivelyVisible).ToArray();
            var coloured = squares.Cast<TemplatedControl>().Concat(editor.GetVisualDescendants().OfType<RadioButton>()
                    .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("pill")))
                .Concat(editor.GetVisualDescendants().OfType<ContentControl>()
                    .Where(c => c.IsEffectivelyVisible && c.Classes.Contains("swatch"))).ToArray();
            var lowest = coloured.Min(c => Contrast(c.Foreground, c.Background));
            var board = squares[0].GetVisualParent<Panel>()!;
            var area = new Rect(board.Bounds.Size);
            var outside = squares.Count(s => !area.Contains(s.Bounds) || s.Bounds.Height < 17 || s.Bounds.Width < 20);
            var scrolls = squares[0].GetVisualAncestors().OfType<ScrollViewer>().Any();
            var names = squares.Select(s => AutomationProperties.GetName(s) ?? "").ToArray();
            var side = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
            var label = $"{state} {ClientSize.Width:0}x{ClientSize.Height:0}";
            Check(squares.Length is 170 or 90 or 100 && outside == 0 && !scrolls && lowest >= 4.5 &&
                names.All(n => n.Contains(" against ") && n.Contains(": ")) && names.Distinct().Count() == names.Length,
                $"{label}: {squares.Length} named squares fit without scrolling, {outside} outside, lowest contrast {lowest:F2}, " +
                $"square {squares[0].Bounds.Width:F0}x{squares[0].Bounds.Height:F1}, side panel overflow {Math.Max(0, side.Extent.Height - side.Viewport.Height):F0}");
        }
        async Task Both(string state)
        {
            foreach (var (width, height) in new[] { (1210, 830), (1010, 680) })
            {
                await Resize(width, height);
                Inspect(state);
                Shoot(this, state);
            }
        }

        Reset();
        setup.SetText(SetupInput.Workers, "");
        await Click("Game setup");
        await Resize(1210, 830);

        await Section("Open and inspect", async () =>
        {
            await Click("Players");
            var origin = Named("Players");
            setupView.EditStrategy(two.Id);
            await Settle();
            Check(Says("My basic strategy") && Says("Basic strategy chart · 2 players here, 1 saved") && !Says("Unsaved changes · ") &&
                !Named("Save (used by 3 players)").IsEffectivelyEnabled, "Header shows the name, reach and a disabled Save");
            Check(Name(16, 10) == "Hard 16 against 10: Stand, changed" && Name(16, 9) == "Hard 16 against 9: Surrender, otherwise hit",
                "Squares are named with hand, dealer card, plays and change");
            Check(((CheckBox)Named("Paint")).IsChecked == false && Checked("Show dealer: Stands on 17") &&
                Focused() == Square(16, 10) && Says("Built-in: Surrender, otherwise hit") && Shown("10 and 6 against a dealer 10"),
                "Opens with paint off, the table's rule and the square shown as cards");
            Check(Editor().GetVisualDescendants().OfType<ChartSquare>().Count(KeyboardNavigation.GetIsTabStop) == 1,
                "Only the cursor square is a tab stop");
            await Both("chart");

            // Paint off never edits.
            await ClickOn(Square(4, 2));
            await Drag(At(4, 3), At(5, 4), At(6, 5));
            Check(Selected() == 9, "Drag selects a rectangle of squares");
            await ClickOn(Square(8, 6), null, RawInputModifiers.Shift);
            await Key(Avalonia.Input.Key.Right);
            await Key(Avalonia.Input.Key.Space);
            Check(!Editor().HasChanges && !Named("Undo").IsEffectivelyEnabled, "With paint off, clicks, drags and keys never edit");
            await Resize(1210, 830);
            await Key(Avalonia.Input.Key.Escape);
            await Closed();
            Check(Dialog(this) == null && Focused() == origin, "Without changes Escape just leaves and focus returns");
            await Open(two);
            await Click("Back");
            await Closed();
            Check(Dialog(this) == null, "Without changes Back just leaves");
            await Open(two);
            await Click("Outlook");
            await Closed();
            Check(OutlookHost.IsVisible, "Without changes the Outlook tab just leaves");
            await Click("Game setup");
        });

        await Section("Select, play buttons, backups and undo", async () =>
        {
            await Open(two);
            await Drag(At(4, 2), At(5, 4));
            await Click("Play: Stand");
            Check(Selected() == 6 && Name(5, 4) == "Hard 5 against 4: Stand, changed" && Says("6 squares selected"),
                "A play applies to every selected square");
            await Click("Reset squares");
            Check(Name(5, 4) == "Hard 5 against 4: Hit" && Name(16, 10).EndsWith("changed"), "Reset squares returns to built-in");
            await ClickOn(Square(8, 3));
            await ClickOn(Square(9, 4), null, RawInputModifiers.Shift);
            Check(Selected() == 4 && Says("Play · mixed") && !Checked("Play: Hit") && !Checked("Play: Double") &&
                !Shown("If that is not allowed: Hit"), "A mixed selection says so and checks nothing");
            await Both("mixed");
            await Resize(1210, 830);
            await ClickOn(Square(12, 8));
            await Key(Avalonia.Input.Key.Right, RawInputModifiers.Shift);
            await Key(Avalonia.Input.Key.Down, RawInputModifiers.Shift);
            Check(Selected() == 4, "Shift and arrows extend the selection");
            await Key(Avalonia.Input.Key.Enter);
            Check(AutomationProperties.GetName(Focused()!)!.StartsWith("Play: "), "Enter on a square moves to its plays");
            await ClickOn(Square(12, 8));
            await Click("Play: Double");
            Check(Name(12, 8) == "Hard 12 against 8: Double, otherwise hit, changed" && Checked("If that is not allowed: Hit") &&
                !Shown("If that is not allowed: Play as its total"), "A double asks for a backup and hard squares end in hit or stand");
            await Click("If that is not allowed: Stand");
            Check(Name(12, 8).Contains("Double, otherwise stand"), "The backup can be changed");
            await Click("Play: Surrender");
            await Click("If that is not allowed: Double");
            await Click("Then: Stand");
            Check(Name(12, 8) == "Hard 12 against 8: Surrender, otherwise double, otherwise stand, changed", "A third choice follows a double");
            await Both("backups");
            await Resize(1210, 830);
            Check(Says("Unsaved changes · ") && !Named("Run simulation").IsEffectivelyEnabled, "An unsaved draft blocks Run");
            var steps = 0;
            while (Named("Undo").IsEffectivelyEnabled && steps < 20)
            {
                await Click("Undo");
                steps++;
            }
            Check(steps == 7 && !Editor().HasChanges && Named("Run simulation").IsEffectivelyEnabled,
                $"Undo walks back every change ({steps} steps) and Run is free again");
            await Click("Soft");
            Check(Name(18, 9, HandKind.Soft) == "Soft 18 against 9: Hit", "The Soft tab shows soft hands");
        });

        await Section("Soft 17 preview and scope", async () =>
        {
            await Open(two);
            await Click("Applies to: Hits soft 17");
            Check(Says("You are viewing “Stands on 17”, so these changes will not show here."), "Editing the other rule warns");
            await Click("Play: Hit");
            Check(Name(16, 10) == "Hard 16 against 10: Stand, changed" && Editor().HasChanges, "A hits-only edit leaves stands alone");
            await Click("Show dealer: Hits soft 17");
            Check(Name(16, 10).Contains(": Hit") && Says("Preview · not this table’s rule"), "The preview shows the other rule");
            await Both("preview");
            await Resize(1210, 830);
            await Click("Applies to: Stands on 17");
            await ClickOn(Square(15, 10));
            var before = Name(15, 10);
            await Click("Play: Stand");
            Check(Name(15, 10) == before, "A stands-only edit leaves hits alone");
            await Click("Show dealer: Stands on 17");
            Check(Name(15, 10).Contains(": Stand, changed") && !Says("Preview · not this table’s rule"), "and shows under stands");
        });

        await Section("Pairs", async () =>
        {
            await Open(two);
            await ClickOn(Square(9, 4));
            await Click("Play: Stand");
            await Click("Pairs");
            await ClickOn(Square(9, 6, HandKind.Pair));
            Check(Name(9, 6, HandKind.Pair) == "Pair of 9s against 6: Split" && Checked("Play: Split") &&
                Checked("If that is not allowed: Play as its total"), "A split pair offers to play as its total");
            await Both("pairs");
            await Resize(1210, 830);
            await ClickOn(Square(4, 2, HandKind.Pair));
            Check(Name(4, 2, HandKind.Pair) == "Pair of 4s against 2: Play as its total" && Checked("Play: Play as its total"),
                "A pair that is not split plays as its total");
            await Click("Play: Stand");
            await Click("Play: Play as its total");
            Check(Name(4, 2, HandKind.Pair).EndsWith("Play as its total"), "A pair can be set back to its total");
            await ClickOn(Square(8, 10, HandKind.Pair));
            await Click("Play: Surrender");
            Check(Name(8, 10, HandKind.Pair) == "Pair of 8s against 10: Surrender, otherwise split, changed",
                "A surrendered pair falls back to splitting");
        });

        await Section("Painting", async () =>
        {
            await Open(two);
            await Click("Paint");
            Check(Says("Painting is on") && Checked("Paint with: Stand") && !Editor().HasChanges, "Turning paint on changes nothing");
            await Drag(At(4, 2), At(4, 3), At(4, 4), At(4, 5));
            Check(new[] { 2, 3, 4, 5 }.All(up => Name(4, up).EndsWith("Stand, changed")), "A drag paints every square it crosses");
            await Click("Undo");
            Check(new[] { 2, 3, 4, 5 }.All(up => Name(4, up).EndsWith(": Hit")) && !Named("Undo").IsEffectivelyEnabled,
                "One Undo reverts the whole stroke");

            // One pointer event from end to end, along a slant.
            Point from = At(6, 2), to = At(8, 9);
            var squares = Editor().GetVisualDescendants().OfType<ChartSquare>().Where(s => s.IsEffectivelyVisible).ToArray();
            var crossed = squares.Where(s =>
            {
                var bounds = new Rect(s.TranslatePoint(default, this)!.Value, s.Bounds.Size).Deflate(2);
                return Enumerable.Range(0, 2001).Any(i => bounds.Contains(from + (to - from) * (i / 2000d)));
            }).ToArray();
            await Drag(from, to);
            Check(crossed.Length >= 8 && crossed.All(s => s.Cell!.Text == "S"), $"A fast drag misses none of the {crossed.Length} squares on its path");
            await Click("Undo");

            // Release outside the grid, straight up so the way there is easy to follow.
            var outside = At(7, 3).WithY(50);
            await Drag(At(7, 2), At(7, 3), outside);
            var painted = Name(7, 3).EndsWith("changed");
            Send.Pointer(this, RawPointerEventType.Move, At(8, 5));
            await Settle();
            Check(painted && Name(8, 5).EndsWith(": Hit") && Named("Undo").IsEffectivelyEnabled,
                "Releasing outside the grid ends the stroke");
            await Click("Undo");
            Check(Name(7, 3).EndsWith(": Hit") && !Editor().HasChanges, "and it is one Undo step");

            await ClickOn(Square(9, 4));
            Check(Name(9, 4) == "Hard 9 against 4: Stand, changed", "A click paints one square");
            await Both("painting");
            await Resize(1210, 830);
            await Click("Paint with: Double");
            await Click("If that is not allowed: Stand");
            await Drag(At(5, 2), At(5, 3), At(5, 4));
            Check(Name(5, 3) == "Hard 5 against 3: Double, otherwise stand, changed", "Paint writes the play and its backup");
            await Click("Eraser");
            await ClickOn(Square(16, 10));
            Check(Name(16, 10) == "Hard 16 against 10: Surrender, otherwise hit" && Says("The eraser puts squares back to the built-in play."),
                "The eraser returns a square to built-in");

            await Click("Pairs");
            await Click("Paint with: Play as its total");
            await ClickOn(Square(8, 2, HandKind.Pair));
            Check(Name(8, 2, HandKind.Pair).Contains("Play as its total"), "Pairs can be painted as their total");
            foreach (var tab in new[] { "Hard", "Soft" })
            {
                await Click(tab);
                var hand = tab == "Hard" ? HandKind.Hard : HandKind.Soft;
                var draft = Editor().Draft;
                await Drag(At(13, 2, hand), At(13, 6, hand));
                Check(Editor().Draft == draft && Says($"{tab} hands cannot use this play. Squares are skipped."),
                    $"{tab} squares skip a play they cannot use");
            }

            // By keyboard.
            await Click("Hard");
            await Click("Paint with: Stand");
            Editor().ChartView.Select(new(HandKind.Hard, 6, 2));
            Editor().ChartView.FocusCursor(NavigationMethod.Tab);
            await Key(Avalonia.Input.Key.Right);
            await Key(Avalonia.Input.Key.Down);
            Check(Focused() == Square(7, 3) && Name(7, 3).EndsWith(": Hit"), "Arrows move without painting");
            await Key(Avalonia.Input.Key.Enter);
            await Key(Avalonia.Input.Key.Right);
            await Key(Avalonia.Input.Key.Space);
            Check(Name(7, 3).EndsWith("Stand, changed") && Name(7, 4).EndsWith("Stand, changed") && Selected() == 1,
                "Enter and Space paint the cursor square");
            await Click("Undo");
            Check(Name(7, 4).EndsWith(": Hit") && Name(7, 3).EndsWith("changed"), "Each key press is one Undo step");

            // Painting follows the soft 17 choice.
            await Click("Applies to: Hits soft 17");
            await ClickOn(Square(8, 8));
            Check(Name(8, 8).EndsWith(": Hit"), "A hits-only stroke does not show under stands");
            await Click("Show dealer: Hits soft 17");
            Check(Name(8, 8).EndsWith("Stand, changed") && Name(7, 3).EndsWith("Stand, changed"), "but shows under hits");
            await Click("Eraser");
            await ClickOn(Square(7, 3));
            await Click("Show dealer: Stands on 17");
            Check(Name(7, 3).EndsWith("Stand, changed"), "Erasing one rule keeps the other");

            await ClickOn(Square(7, 3));
            var cursor = Square(7, 3);
            Editor().ChartView.FocusCursor(NavigationMethod.Tab);
            await Key(Avalonia.Input.Key.Escape);
            Check(setupView.OpenedEditor != null && Dialog(this) == null && !Checked("Paint") && Focused() == cursor,
                "The first Escape only turns painting off");
            await Key(Avalonia.Input.Key.Escape);
            await WaitForOutlook(() => Dialog(this) != null);
            Shoot(Dialog(this)!, "leave-dialog");
            await Answer("Keep editing");
            Check(setupView.OpenedEditor != null && Editor().HasChanges, "The second asks, and Keep editing stays");
        });

        await Section("Leaving with changes", async () =>
        {
            // A deep cut gives a warning to click.
            Reset(new() { Cut = 20 });
            async Task Dirty()
            {
                await Open(two);
                await ClickOn(Square(10, 10));
                await Click("Play: Stand");
            }
            await Dirty();
            foreach (var leave in new[] { "Back", "Outlook", "Open result" })
            {
                await Click(leave);
                await Answer("Keep editing");
                Check(setupView.OpenedEditor != null && GameSetupHost.IsVisible && Editor().HasChanges, $"{leave} asks and can stay");
            }
            await Click("1 problem");
            var problem = setup.Problems[0].Issue.Message;
            await Click(problem);
            await Answer("Keep editing");
            Check(setupView.OpenedEditor != null, "Clicking a problem asks and can stay");
            await Click("1 problem");
            await Click(problem);
            await Answer("Discard changes");
            await Closed();
            Check(Focused() is TextBox box && AutomationProperties.GetName(box) == "Cards left" && StrategyOf(two).Edits.Count == 1,
                "Discard then goes to the problem and saves nothing");
            await Dirty();
            await Click("Outlook");
            await Answer("Discard changes");
            await Closed();
            Check(OutlookHost.IsVisible, "Discard leaves for Outlook");
            await Click("Game setup");
            await Dirty();
            await Click("Outlook");
            await Answer("Save (used by 3 players)");
            await Closed();
            Check(OutlookHost.IsVisible && Plays(two, HandKind.Hard, 10, 10) == PlayAction.Stand, "Save from the question saves and leaves");
            await Click("Game setup");
        });

        await Section("Save, Save as new, built-in, rename and delete", async () =>
        {
            Reset();
            await Open(two);
            await Click("Play: Hit");
            await Click("Save (used by 3 players)");
            await Closed();
            Check(Plays(two, HandKind.Hard, 16, 10) == PlayAction.Hit && Plays(three, HandKind.Hard, 16, 10) == PlayAction.Hit &&
                StrategyOf(two).Id == mine.Id, "Save changes both players sharing the strategy");
            Check(Says("Saved “My basic strategy”, used by 3 players.") && Focused() is Button back &&
                AutomationProperties.GetName(back) == "Players", "Save confirms and returns focus");

            await Open(two);
            await Click("Save as new");
            await WaitForOutlook(() => Dialog(this) != null);
            await Settle();
            Send.Text(Dialog(this)!, "Seat 3 only");
            await Settle();
            Shoot(Dialog(this)!, "save-as-dialog");
            await Key(Avalonia.Input.Key.Enter, RawInputModifiers.None, Dialog(this)!);
            await Closed();
            Check(StrategyOf(two) is { Name: "Seat 3 only" } && StrategyOf(three).Id == mine.Id, "Save as new switches only the edited player");
            await Open(two);
            await Click("Play: Stand");
            await Click("Save (used by 1 player)");
            await Closed();
            Check(Plays(two, HandKind.Hard, 16, 10) == PlayAction.Stand && Plays(three, HandKind.Hard, 16, 10) == PlayAction.Hit,
                "Changing the new one changes only that player");

            await Open(one);
            Check(!Shown("Rename") && !Shown("Delete") && Shown("Save as new") && Says("Built-in: save as new to keep changes") &&
                !this.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                    (AutomationProperties.GetName(b) ?? "").StartsWith("Save (")), "A built-in strategy offers only Save as new");
            await Both("built-in");
            await Resize(1210, 830);
            await Key(Avalonia.Input.Key.Escape);
            await Closed();

            await Open(three);
            await ClickOn(Square(15, 10));
            await Click("Applies to: Hits soft 17");
            await Click("Play: Stand");
            await Click("Save (used by 2 players)");
            await Closed();
            Check(Plays(three, HandKind.Hard, 15, 10) == PlayAction.Surrender && Plays(three, HandKind.Hard, 15, 10, true) == PlayAction.Stand,
                "A one-rule edit saves without changing the other rule");

            // Rename keeps matching results.
            setup.Update(s => s with { Target = new(SimulationTargetKind.MinimumDealerRounds, 50_000) });
            await Click("Run simulation");
            await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(120));
            await setup.MatchLookup;
            var run = setup.Run.RunId;
            await Open(three);
            await Click("Rename");
            await WaitForOutlook(() => Dialog(this) != null);
            await Settle();
            Send.Text(Dialog(this)!, "Renamed");
            await Answer("Rename");
            Check(Says("Renamed") && Says("Unsaved changes · "), "Rename changes the draft");
            await Click("Save (used by 2 players)");
            await Closed();
            await setup.MatchLookup;
            Check(StrategyOf(three).Name == "Renamed" && run != null && setup.Match?.RunId == run, "The saved result still matches after renaming");

            await Open(three);
            await Click("Delete");
            await WaitForOutlook(() => Dialog(this) != null);
            await Settle();
            var dialog = Dialog(this)!;
            Check(Says("Seat 5 + 6 · Two-spot counter", dialog) && Says("Saved player · Saved counter", dialog), "Delete lists the users");
            Shoot(dialog, "delete-dialog");
            await Answer("Cancel");
            Check(setup.Library.Strategy(mine.Id) != null, "Cancel keeps the strategy");
            await Click("Delete");
            await WaitForOutlook(() => Dialog(this) != null);
            await Settle();
            // The next choice after Basic strategy.
            await Key(Avalonia.Input.Key.Down, RawInputModifiers.None, Dialog(this)!);
            await Answer("Replace and delete");
            await Closed();
            Check(setup.Library.Strategy(mine.Id) == null && StrategyOf(three).Name == "Seat 3 only" &&
                setup.Library.Players[0].Settings.StrategyId == StrategyOf(two).Id, "Delete replaces it everywhere with the chosen one");
        });

        await Section("Reset all", async () =>
        {
            Reset();
            await Open(two);
            await Click("Reset all");
            await WaitForOutlook(() => Dialog(this) != null);
            await Settle();
            Shoot(Dialog(this)!, "reset-dialog");
            await Key(Avalonia.Input.Key.Escape, RawInputModifiers.None, Dialog(this)!);
            await WaitForOutlook(() => Dialog(this) == null);
            Check(!Editor().HasChanges, "Reset all asks first and Escape cancels");
            await Click("Reset all");
            await Answer("Reset all");
            Check(Editor().Draft.Edits.IsEmpty && Name(16, 10).EndsWith("Surrender, otherwise hit"), "Reset all returns every square");
        });

        await Section("Paint timing during a run", async () =>
        {
            Reset();
            setup.Update(s => s with { Target = new(SimulationTargetKind.MinimumDealerRounds, 1_000_000_000) });
            await Click("Run simulation");
            await WaitForOutlook(() => setup.Run.Progress?.Shoes > 0);
            await Open(one);
            await Click("Paint");
            List<double> updates = [], waits = [], frames = [];
            var compositor = ElementComposition.GetElementVisual(this)!.Compositor;
            var missed = 0;
            // Each move reaches a square that the stroke changes: stand on rows that hit, then erase.
            // The first pass warms up the paint path and is not counted.
            foreach (var (brush, counted) in new[] { ("Paint with: Stand", false), ("Eraser", true),
                         ("Paint with: Stand", true), ("Eraser", true), ("Paint with: Stand", true), ("Eraser", true) })
            {
                await Click(brush);
                Send.Pointer(this, RawPointerEventType.Move, At(4, 2));
                Send.Pointer(this, RawPointerEventType.LeftButtonDown, At(4, 2), Held);
                for (var step = 1; step < 50; step++)
                {
                    var row = 4 + step / 10;
                    var up = step % 10;
                    if (row % 2 == 1) up = 9 - up;
                    int card = up == 9 ? 1 : up + 2;
                    var target = Square(row, card);
                    var point = Centre(target, this);
                    var was = target.Cell;
                    var done = new TaskCompletionSource<Task>();
                    var clock = new Stopwatch();
                    double waited = 0, updated = 0;
                    // Queued like a real move, behind whatever the run's progress has put on the UI thread.
                    await Task.Run(() =>
                    {
                        clock.Start();
                        Dispatcher.UIThread.Post(() =>
                        {
                            waited = clock.Elapsed.TotalMilliseconds;
                            Send.Pointer(this, RawPointerEventType.Move, point, Held);
                            updated = clock.Elapsed.TotalMilliseconds - waited;
                            done.SetResult(compositor.RequestCompositionBatchCommitAsync().Rendered);
                        }, DispatcherPriority.Input);
                    });
                    await await done.Task;
                    if (counted)
                    {
                        waits.Add(waited);
                        updates.Add(updated);
                        frames.Add(clock.Elapsed.TotalMilliseconds);
                    }
                    if (target.Cell == was) missed++;
                    await Task.Delay(8);
                }
                Send.Pointer(this, RawPointerEventType.LeftButtonUp, At(8, 2));
                await Settle();
            }
            static double Percentile(List<double> values, double p) => values.Order().ElementAt((int)Math.Ceiling(p * values.Count) - 1);
            var refresh = GetDeviceCaps(GetDC(0), 116);
            Note(FormattableString.Invariant($"Paint moves: {updates.Count} with a run active ({setup.Run.Phase}, {setup.AutomaticWorkers} workers, {Environment.ProcessorCount} logical processors, {refresh} Hz, scaling {RenderScaling})"));
            void Report(string what, List<double> values) => Note(FormattableString.Invariant(
                $"{what} ms: p50 {Percentile(values, .5):F2}, p95 {Percentile(values, .95):F2}, p99 {Percentile(values, .99):F2}, max {values.Max():F2}"));
            Report("UI event dispatch to redraw request", updates);
            Report("Wait for the UI thread before dispatch", waits);
            Report("Move to rendered frame (window off screen)", frames);
            Check(missed == 0 && setup.Run.Phase == SetupRunPhase.Running, $"Every paint move changed its square during the run ({missed} missed)");
            Check(Percentile(updates, .95) <= 3 && Percentile(updates, .99) <= 5, "Painting meets p95 3 ms and p99 5 ms");
            setup.CancelAndDiscard();
            await setup.RunFinished;
        });

        await Section("Closing with a draft and a run", async () =>
        {
            var folder = Path.Combine(root, "close-checks");
            var strategy = new BasicStrategy(Guid.NewGuid(), "Closing");
            SetupLibrary OnDisk() => new SetupLibraryStore(Path.Combine(folder, "setup-library.json")).Load();
            async Task<Workbench> Start(bool run)
            {
                var window = new Workbench(folder);
                window.Show();
                await Settle();
                await Click("Game setup", window);
                var player = Player("Closer", strategy.Id, null) with { Record = CollectionFlags.Standard };
                window.setup.Update((s, l) => (s with
                {
                    Players = [player], Seats = [new(1, player.Id)], FocalPlayerId = player.Id,
                    Target = new(SimulationTargetKind.MinimumDealerRounds, 1_000_000_000)
                }, new SetupLibrary().Save(strategy)));
                if (run)
                {
                    window.setup.StartRun();
                    await WaitForOutlook(() => window.setup.Run.Progress?.Shoes > 0);
                }
                window.setupView.EditStrategy(player.Id);
                await Settle();
                window.UpdateLayout();
                await Click("Play: Hit", window);
                return window;
            }
            int Dialogs(Window window) => lifetime.Windows.Count(w => w.Owner == window);
            async Task Close(Window window)
            {
                window.Close();
                await Settle();
            }

            var window = await Start(run: true);
            await Close(window);
            await Close(window);
            Check(Dialogs(window) == 1, "Closing twice asks once");
            await Answer("Keep editing", window);
            await WaitForOutlook(() => !window.closePending);
            Check(window.IsVisible && window.setupView.OpenedEditor is { HasChanges: true } && window.setup.Run.Phase == SetupRunPhase.Running,
                "Keep editing keeps the window, draft and run");
            await Close(window);
            await Answer("Discard changes", window);
            await Answer("Keep running", window);
            await WaitForOutlook(() => !window.closePending);
            Check(window.IsVisible && window.setupView.OpenedEditor is { HasChanges: true } && window.setup.Run.Phase == SetupRunPhase.Running,
                "Keep running keeps the draft, whatever was answered for it");
            var runs = (await window.repo.FindAsync()).Count;
            await Close(window);
            await Answer("Save (used by 1 player)", window);
            await Answer("Save partial result", window);
            await WaitForOutlook(() => !window.IsVisible);
            Check(OnDisk().Strategy(strategy.Id)!.Edits.Count == 1 && (await window.repo.FindAsync()).Count == runs + 1,
                "Closing saves the chart and the partial result");

            window = await Start(run: false);
            await Close(window);
            await Answer("Discard changes", window);
            await WaitForOutlook(() => !window.IsVisible);
            Check(OnDisk().Strategy(strategy.Id)!.Edits.IsEmpty, "Discard on closing saves only what was already saved");
        });

        Note($"{failures} failures");
        if (failures > 0) throw new InvalidOperationException($"{failures} strategy checks failed. See {log}");
    }
}
