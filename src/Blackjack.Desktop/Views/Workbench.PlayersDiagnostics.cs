using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Avalonia.Rendering.Composition;
using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    /// <summary>Drives the Players page in its own window and data folder, with pointer and key events.</summary>
    async Task WalkthroughPlayers()
    {
        var folder = Path.Combine(root, "players");
        Directory.CreateDirectory(folder);
        var log = Path.Combine(root, "players-walkthrough.txt");
        File.WriteAllText(log, "");
        var failures = new List<string>();
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            throw new InvalidOperationException("The walkthrough needs the desktop application.");

        Workbench window = null!;
        SetupViewModel model = null!;

        void Check(bool ok, string message)
        {
            if (!ok) failures.Add(message);
            File.AppendAllText(log, (ok ? "ok   " : "FAIL ") + message + Environment.NewLine);
        }

        async Task Settle(int delay = 60)
        {
            window.UpdateLayout();
            await Task.Delay(delay);
            window.UpdateLayout();
            // Hit testing reads the last committed frame, which can lag well behind layout on a busy machine.
            if (ElementComposition.GetElementVisual(window)?.Compositor is { } compositor)
                await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TimeSpan.FromSeconds(20));
        }

        // Menus close when the window loses focus, which someone using this machine can cause at any moment.
        Control? opener = null;
        var (lost, lostBefore) = (0, 0);

        async Task Open()
        {
            window = new Workbench(folder);
            window.Deactivated += (_, _) => lost++;
            window.Show();
            model = window.setup;
            await Settle(150);
            ClickSetup(window, "Game setup");
            await Settle(150);
        }

        void Capture(Window target, string state)
        {
            target.UpdateLayout();
            var size = new PixelSize((int)Math.Round(target.ClientSize.Width), (int)Math.Round(target.ClientSize.Height));
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(target);
            bitmap.Save(Path.Combine(root, $"{size.Width}x{size.Height}-players-{state}.png"), PngBitmapEncoderOptions.Default);
        }

        async Task Resize(int width, int height)
        {
            window.Width = width;
            window.Height = height;
            await WaitForResults(() => Math.Abs(window.ClientSize.Width - width) < 1 && Math.Abs(window.ClientSize.Height - height) < 1);
            await Settle(120);
        }

        async Task Both(string state)
        {
            foreach (var (width, height) in new[] { (1210, 830), (1010, 680) })
            {
                await Resize(width, height);
                Capture(window, state);
            }
            await Resize(1210, 830);
        }

        IEnumerable<T> Visible<T>(Visual scope) where T : Control =>
            scope.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible);
        T? Maybe<T>(string name, Window? scope = null) where T : Control =>
            Visible<T>(scope ?? window).FirstOrDefault(control => AutomationProperties.GetName(control) == name);
        T Get<T>(string name, Window? scope = null) where T : Control =>
            Maybe<T>(name, scope) ?? throw new InvalidOperationException($"Missing visible {typeof(T).Name}: {name}");
        Button Seat(int position) => Visible<Button>(window).First(button =>
            AutomationProperties.GetName(button) is { } name &&
            (name.StartsWith($"Seat {position}:") || name.StartsWith($"Seat {position}, empty")));
        string Named(Control control) => AutomationProperties.GetName(control) ?? "";
        Control? Focused() => window.FocusManager?.GetFocusedElement() as Control;

        // Pointer events go to whatever is really under the point, so a covered control cannot be clicked.
        Point Middle(Control control)
        {
            window.UpdateLayout();
            return control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), window) ??
                throw new InvalidOperationException($"Not on screen: {Named(control)}");
        }
        Point Token(int position) => Seat(position).TranslatePoint(new(Seat(position).Bounds.Width / 2, 22), window)!.Value;
        InputElement Under(Point point) => window.InputHitTest(point) as InputElement ??
            throw new InvalidOperationException($"Nothing at {point}");
        ulong Time() => (ulong)Environment.TickCount64;

        InputElement Press(Pointer pointer, Point point)
        {
            var target = Under(point);
            pointer.Capture(target);
            target.RaiseEvent(new PointerPressedEventArgs(target, pointer, window, point, Time(),
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            return target;
        }
        void Move(Pointer pointer, Point point)
        {
            var target = pointer.Captured as InputElement ?? Under(point);
            target.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, target, pointer, window, point, Time(),
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
        }
        void Release(Pointer pointer, Point point)
        {
            var target = pointer.Captured as InputElement ?? Under(point);
            target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, window, point, Time(),
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            pointer.Capture(null);
        }
        Pointer Mouse() => new(Pointer.GetNextFreeId(), PointerType.Mouse, true);

        async Task Click(Control control)
        {
            if (!control.Classes.Contains("menuitem")) (opener, lostBefore) = (control, lost);
            control.BringIntoView();
            await Settle(30);
            var point = Middle(control);
            var hit = Under(point) as Visual;
            if (hit != control && hit?.GetVisualAncestors().Contains(control) != true)
                throw new InvalidOperationException($"{Named(control)} is covered");
            var pointer = Mouse();
            Press(pointer, point);
            Release(pointer, point);
            await Settle();
        }
        Task ClickName(string name) => Click(Get<Button>(name));
        async Task Choose(string item)
        {
            Button Item() => Visible<Button>(window).FirstOrDefault(b => b.Classes.Contains("menuitem") && Named(b) == item) ??
                throw new InvalidOperationException($"No menu item: {item}");
            try
            {
                await Click(Item());
            }
            catch (InvalidOperationException) when (lost != lostBefore && opener != null)
            {
                File.AppendAllText(log, $"note The window lost focus; opening the menu for {item} again{Environment.NewLine}");
                await Click(opener);
                await Click(Item());
            }
        }

        async Task Drag(Point from, Point to, bool drop = true, string? shot = null)
        {
            var pointer = Mouse();
            Press(pointer, from);
            Move(pointer, from + new Point(12, 12));
            Move(pointer, to);
            await Settle();
            if (shot != null) Capture(window, shot);
            if (!drop)
            {
                await Key(Avalonia.Input.Key.Escape);
                Release(pointer, to);
            }
            else Release(pointer, to);
            await Settle();
        }
        Point Tray(string name) => Middle(Get<Button>($"Actions for saved player {name}")) - new Point(80, 0);

        async Task Key(Avalonia.Input.Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var target = Focused() ?? window;
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = target, Key = key, KeyModifiers = modifiers });
            target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Source = target, Key = key, KeyModifiers = modifiers });
            await Settle();
        }

        async Task<bool> TabTo(string name)
        {
            for (var i = 0; i < 80; i++)
            {
                if (Focused() is { } control && Named(control) == name) return true;
                await Key(Avalonia.Input.Key.Tab);
            }
            return false;
        }

        async Task<bool> ArrowTo(string item)
        {
            for (var i = 0; i < 20; i++)
            {
                if (Focused() is { } control && Named(control) == item) return true;
                await Key(Avalonia.Input.Key.Down);
            }
            return false;
        }

        // Arrow keys change a closed list, so this picks an entry without opening it.
        async Task Pick(string combo, string item)
        {
            var box = Get<ComboBox>(combo);
            box.BringIntoView();
            box.Focus(NavigationMethod.Tab);
            var wanted = box.Items.Cast<object>().Select(value => value.ToString()).ToList().IndexOf(item);
            if (wanted < 0) throw new InvalidOperationException($"{combo} has no {item}");
            for (var i = 0; i < 12 && box.SelectedIndex != wanted; i++)
                await Key(box.SelectedIndex < wanted ? Avalonia.Input.Key.Down : Avalonia.Input.Key.Up);
            await Settle();
        }

        async Task Type(string name, string text)
        {
            var box = Get<TextBox>(name);
            box.BringIntoView();
            box.Focus(NavigationMethod.Tab);
            box.Text = text;
            await Settle();
            Check(box.IsFocused && box.Text == text, $"{name} keeps focus and \"{text}\"");
        }

        async Task<Window> Dialog()
        {
            await WaitForResults(() => lifetime.Windows.Any(other => other.Owner == window));
            await Settle(150);
            return lifetime.Windows.Single(other => other.Owner == window);
        }
        async Task Closed()
        {
            await WaitForResults(() => !lifetime.Windows.Any(other => other.Owner == window));
            await Settle(100);
        }

        TablePlayer? At(int position) => model.Setup.Seats.Find(seat => seat.Position == position) is { } seat
            ? model.Setup.Players.Find(player => player.Id == seat.PlayerId) : null;
        PlayerSettings Settings(int position) => model.Library.Settings(At(position)!)!;
        SavedPlayer SavedNamed(string name) => model.Library.Players.Single(player => player.Name == name);
        string Json() => JsonSerializer.Serialize(new { model.Setup, model.Library });

        async Task<bool> Escape()
        {
            await Key(Avalonia.Input.Key.Escape);
            return Maybe<Button>("Close player panel") == null;
        }

        async Task Scenario(string name, Func<Task> body)
        {
            try
            {
                await body();
            }
            catch (Exception error)
            {
                Check(false, $"{name}: {error.Message}");
                File.AppendAllText(log, error + Environment.NewLine);
                try { Capture(window, $"failed-{name}"); } catch (InvalidOperationException) { }
                // Leave nothing open for the next part.
                foreach (var dialog in lifetime.Windows.Where(other => other.Owner == window).ToArray()) dialog.Close();
                await Key(Avalonia.Input.Key.Escape);
                await Key(Avalonia.Input.Key.Escape);
            }
        }

        await Open();
        await Resize(1210, 830);

        await Scenario("resize", async () =>
        {
            var original = model.Setup;
            var sizes = new[] { (1010, 600), (1010, 640), (1010, 680), (1179, 720), (1180, 760), (1210, 830), (1280, 680) };
            try
            {
                for (var count = 1; count <= 7; count++)
                {
                    if (count > 1)
                    {
                        var position = Enumerable.Range(1, 7).First(position => At(position) == null);
                        model.Update(setup => SetupEditing.AddPlayer(setup, model.Library, position, null, out _));
                    }
                    var first = model.Setup.Seats.Min(seat => seat.Position);
                    foreach (var (width, height) in sizes)
                    {
                        await Resize(width, height);
                        foreach (var panelOpen in new[] { false, true })
                        {
                            if (panelOpen) await Click(Seat(first));
                            var seats = Enumerable.Range(1, 7).Select(Seat).ToArray();
                            var table = Get<Panel>("Blackjack table");
                            var area = InWindow(table);
                            var stageBounds = InWindow((Grid)table.Parent!);
                            var panel = Maybe<Button>("Close player panel")?.GetVisualAncestors().OfType<Border>()
                                .First(border => border.Classes.Contains("panel"));
                            var right = panel == null ? stageBounds.Right : InWindow(panel).Left;
                            var visible = new Rect(stageBounds.X, stageBounds.Y, right - stageBounds.X, stageBounds.Height);
                            var bounds = seats.Select(InWindow).ToArray();
                            var unavailable = Enumerable.Range(0, 7).Where(i => !area.Contains(bounds[i]) ||
                                bounds.Where((_, other) => other != i).Any(bounds[i].Intersects) ||
                                (window.InputHitTest(bounds[i].Center) as Visual)?.GetSelfAndVisualAncestors()
                                    .Contains(seats[i]) != true).Select(i => i + 1).ToArray();
                            var state = $"resize-{count}-{(panelOpen ? "open" : "closed")}";
                            Check((panel != null) == panelOpen && visible.Contains(area) &&
                                new Rect(window.ClientSize).Contains(area) && unavailable.Length == 0,
                                $"{width}x{height} {state}: all seats fit and accept clicks (unavailable: {string.Join(", ", unavailable)})");
                            if (count is 1 or 7) Capture(window, state);
                            if (panelOpen) await Escape();
                        }
                    }
                }

                await Resize(1010, 600);
                await Click(Seat(1));
                var (firstPlayer, lastPlayer) = (At(1)!.Id, At(7)!.Id);
                await Drag(Token(1), Token(7), shot: "compact-drag");
                Check(At(1)?.Id == lastPlayer && At(7)?.Id == firstPlayer,
                    "Dragging between the outer seats swaps them at minimum size with the panel open");
                foreach (var (action, state) in new[] { ("Edit chart", "strategy-editor"), ("Edit counting system", "count-editor") })
                {
                    await ClickName(action);
                    if (window.setupView.OpenedEditor is CountEditor)
                        await ClickName("Deviations tab");
                    var chart = Visible<ChartGrid>(window).Single();
                    var squares = Visible<ChartSquare>(chart).ToArray();
                    var chartBounds = InWindow(chart);
                    Check(squares.Length > 0 && squares.All(square => chartBounds.Contains(InWindow(square))),
                        $"{state} at minimum size shows all {squares.Length} squares");
                    Capture(window, state);
                    await ClickName("Back");
                }
                await Escape();
                await ClickName("Table");
                Capture(window, "table-rules");
                await ClickName("Results");
                Capture(window, "results");
                var args = Environment.GetCommandLineArgs();
                var playersOnly = Array.IndexOf(args, "--players-only");
                if (playersOnly >= 0 && args.Length > playersOnly + 1 && File.Exists(args[playersOnly + 1]))
                {
                    var sample = await window.repo.ImportAsync(Path.GetFullPath(args[playersOnly + 1]));
                    await window.SelectResultsRun(sample.Run.RunId);
                    await WaitForResults(() => window.results.Ready);
                    await Settle();
                    Capture(window, "results-loaded");
                }
                await ClickName("Game setup");
                await ClickName("Players");
            }
            finally
            {
                model.Update(_ => original);
                await Resize(1210, 830);
            }
        });

        Rect InWindow(Control control) => new(control.TranslatePoint(default, window)!.Value,
            control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), window)!.Value);

        await Scenario("keyboard", async () =>
        {
            await Both("default");
            Get<Button>("Players").Focus(NavigationMethod.Tab);
            Check(await TabTo("Seat 2, empty. Add a player"), "Tab reaches an empty seat");
            await Key(Avalonia.Input.Key.Enter);
            Check(Focused() is { } first && Named(first) == "Default player", "Enter on an empty seat opens the add menu");
            Capture(window, "add-menu");
            await Key(Avalonia.Input.Key.Enter);
            Check(At(2)?.Name == "Player 2" && Focused() == Seat(2), "Default player added by keyboard, focus stays on the seat");
            await Key(Avalonia.Input.Key.F10, KeyModifiers.Shift);
            Check(await ArrowTo("Move to seat 5"), "Seat menu lists Move to seat 5");
            Capture(window, "seat-menu");
            await Key(Avalonia.Input.Key.Enter);
            Check(At(5)?.Name == "Player 2" && At(2) == null && Focused() == Seat(5), "Seat menu moves by keyboard");
            await Key(Avalonia.Input.Key.Enter);
            Check(Focused() is { } close && Named(close) == "Close player panel", "Enter on a seat opens its panel");
            Check(await Escape() && Focused() == Seat(5), "Escape closes the panel and returns to the seat");
            await Key(Avalonia.Input.Key.F10, KeyModifiers.Shift);
            await Key(Avalonia.Input.Key.Escape);
            Check(!Visible<Button>(window).Any(b => b.Classes.Contains("menuitem")) && Focused() is { } more &&
                Named(more).StartsWith("Actions for seat 5"), "Escape closes a menu and returns to its button");
        });

        await Scenario("saved", async () =>
        {
            await Click(Seat(1));
            Check(Maybe<Button>("Showing this player's results") != null, "Clicking a seat opens its panel");
            await Both("panel");
            await ClickName("Save as new player");
            var dialog = await Dialog();
            var box = Get<TextBox>("Name", dialog);
            Check(box.IsFocused && box.Text == "Player 1", "Save as new asks for a name, starting with the player's");
            box.Text = "Hi-Lo counter";
            Capture(dialog, "dialog-save");
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = box, Key = Avalonia.Input.Key.Enter });
            await Closed();
            Check(model.Library.Players.Count == 1 && At(1)!.SavedPlayerId == SavedNamed("Hi-Lo counter").Id &&
                Focused() is { } analyze && Named(analyze) == "Showing this player's results", "Enter saves the new player");
            await Escape();
            await Click(Seat(5));
            await Pick("Counting system", "None");
            await ClickName("Save as new player");
            dialog = await Dialog();
            Get<TextBox>("Name", dialog).Text = "Basic player";
            ClickSetup(dialog, "Save");
            await Closed();
            Check(model.Library.Players.Count == 2 && SavedNamed("Basic player").Settings.CountId == null,
                "A second player is saved without a count");
            await Escape();
        });

        await Scenario("drag", async () =>
        {
            await Drag(Tray("Hi-Lo counter"), Token(4), shot: "dragging");
            Check(At(4)?.SavedPlayerId == SavedNamed("Hi-Lo counter").Id, "Dragging from the tray adds a saved player");
            await Drag(Token(4), Token(6));
            Check(At(4) == null && At(6)?.Name == "Hi-Lo counter", "Dragging a seat moves it");
            var (one, six) = (At(1)!.Id, At(6)!.Id);
            await Drag(Token(6), Token(1));
            Check(At(1)?.Id == six && At(6)?.Id == one, "Dragging onto a player swaps seats");
            var count = model.Setup.Players.Count;
            await Drag(Tray("Basic player"), Token(1));
            Check(model.Setup.Players.Count == count && At(1)?.Id == six, "A saved player cannot be dropped on a taken seat");
            var before = Json();
            await Drag(Token(1), Token(3), drop: false);
            Check(Json() == before, "Escape cancels a drag");
            await Drag(Token(1), Middle(Get<Button>("Add default player")) - new Point(60, 0));
            Check(Json() == before, "Dropping away from a seat does nothing");
            await Click(Get<Button>("Actions for saved player Basic player"));
            await Choose("Seat 3");
            Check(At(3)?.SavedPlayerId == SavedNamed("Basic player").Id, "The tray menu adds to a chosen seat");
        });

        await Scenario("duplicate-remove", async () =>
        {
            await Click(Seat(3));
            await ClickName("Duplicate");
            Check(At(4)?.Name == "Basic player 2" && Maybe<Button>("Close player panel") != null &&
                Get<TextBox>("Player name").Text == "Basic player 2", "Duplicate takes the next seat and opens it");
            await ClickName("Remove");
            Check(At(4) == null && Focused() == Seat(4) && Maybe<Button>("Close player panel") == null,
                "Remove clears the seat and focuses it");
            await Click(Seat(3));
            await Type("Player name", "Dealer's friend");
            Check(At(3)!.Name == "Dealer's friend", "Renaming a seated player");
            await Type("Player name", "");
            Get<Button>("Close player panel").Focus();
            await Settle();
            Check(At(3)!.Name == "Dealer's friend" && Get<TextBox>("Player name").Text == "Dealer's friend",
                "A blank name is not kept");
            await Escape();
        });

        await Scenario("second-spot", async () =>
        {
            await Click(Get<Button>($"Actions for seat 6, {At(6)!.Name}"));
            await Choose("Add second spot at seat 2");
            Check(At(2)?.Id == At(6)!.Id, "The seat menu adds a second spot");
            await Click(Seat(2));
            var title = Get<TextBox>("Player name").Text;
            await Escape();
            await Click(Seat(6));
            Check(Get<TextBox>("Player name").Text == title, "Both linked seats open the same player");
            await ClickName("Spots: Add a second spot at this count");
            Check(Settings(6).SecondSpotAt == 2 && Get<TextBox>("Second spot count").Text == "2", "Second spot at a count");
            await Type("Second spot count", "3");
            Check(Settings(6).SecondSpotAt == 3, "Typing the second spot count");
            await Pick("Second spot seat", "7");
            Check(At(7)?.Id == At(6)!.Id && At(2) == null, "Choosing the second seat moves it");
            await Both("two-spots");
            await ClickName("Spots: Two spots");
            Check(Settings(6).SecondSpotAt == null && At(7) != null, "Two spots always");
            await ClickName("Spots: One spot");
            Check(At(7) == null && Maybe<TextBox>("Second spot count") == null, "One spot removes the second seat");
            await ClickName("Spots: Two spots");
            Check(model.Setup.Seats.Count(seat => seat.PlayerId == At(6)!.Id) == 2, "Two spots takes a free seat");
            await ClickName("Move player");
            await Choose("Remove second spot");
            Check(model.Setup.Seats.Count(seat => seat.PlayerId == At(6)!.Id) == 1, "The menu removes a second spot");
        });

        await Scenario("modified", async () =>
        {
            var saved = SavedNamed("Hi-Lo counter");
            await Escape();
            await Click(Seat(1));
            Check(At(1)!.SavedPlayerId == saved.Id && At(6)!.SavedPlayerId == saved.Id, "Two seats follow one saved player");
            await Click(Get<CheckBox>("Use deviations"));
            Check(SetupEditing.IsModified(At(1)!) && Named(Seat(1)).Contains("modified") && Maybe<Button>("Reset") != null,
                "A change marks the seat modified");
            await Both("modified");
            await ClickName("Reset");
            Check(!SetupEditing.IsModified(At(1)!) && Settings(1).UseDeviations, "Reset follows the saved player again");
            await Click(Get<CheckBox>("Use deviations"));
            await Escape();
            await Click(Seat(6));
            await Pick("Counting system", "Knock-Out");
            await Escape();
            await Click(Seat(1));
            await ClickName("Update saved player");
            Check(!SavedNamed("Hi-Lo counter").Settings.UseDeviations && !SetupEditing.IsModified(At(1)!) &&
                Settings(6).CountId == SetupLibrary.KnockOutId && SetupEditing.IsModified(At(6)!),
                "Update saved player changes it, and a modified seat keeps its own settings");
            await Escape();
            await Click(Seat(6));
            await ClickName("Save as new player");
            var dialog = await Dialog();
            Get<TextBox>("Name", dialog).Text = "KO counter";
            ClickSetup(dialog, "Save");
            await Closed();
            Check(At(6)!.SavedPlayerId == SavedNamed("KO counter").Id && !SetupEditing.IsModified(At(6)!),
                "Save as new player from a modified seat");
            await Click(Get<CheckBox>("Use deviations"));
            await Click(Get<CheckBox>("Use deviations"));
            await Escape();
            await Click(Seat(1));
            await ClickName("Show this player's results");
            Check(model.Setup.FocalPlayerId == At(1)!.Id && At(1)!.Record != null, "Show this player's results also records it");
            await ClickName("Record results: On");
            await Click(Get<CheckBox>("How often each play was made"));
            Check(At(1)!.Record == CollectionFlags.Actions, "Results to record");
            await Click(Get<CheckBox>("How often each play was made"));
            await Escape();
        });

        await Scenario("none-undo", async () =>
        {
            await Click(Seat(6));
            // Arrowing to None passes through every system above it, and Undo returns to the last one.
            await Pick("Counting system", "Hi-Lo");
            await ClickName("Spots: Add a second spot at this count");
            await ClickName("Entry: Enter and leave by count");
            await ClickName("Start of shoe: Out");
            await Type("Enter at count, blank for any", "2");
            await Type("Leave at count, blank for never", "-3");
            var before = At(6)!.Overrides;
            var seats = model.Setup.Seats;
            Check(before is { EnterAt: 2, LeaveAt: -3, StartsPlaying: false, SecondSpotAt: 2 }, "Entry by count");
            await Both("entry");
            await Pick("Counting system", "None");
            Check(Settings(6) is { CountId: null, EnterAt: null, LeaveAt: null, SecondSpotAt: null, StartsPlaying: true } &&
                model.Setup.Seats == seats, "None clears count settings and keeps the second seat");
            Check(Maybe<CheckBox>("Use deviations") == null && Maybe<Button>("Entry: Play every round") == null &&
                Maybe<Button>("Spots: Add a second spot at this count") == null && Maybe<TextBox>("Second spot count") == null &&
                Visible<TextBlock>(window).Any(text => text.Text?.Contains("plays every round on both spots") == true),
                "None hides count controls and says what was cleared");
            await Both("none");
            await ClickName("Undo");
            Check(At(6)!.Overrides == before && model.Setup.Seats == seats, "Undo restores the settings exactly");
            await Escape();
        });

        await Scenario("typed", async () =>
        {
            await Click(Seat(6));
            await Type("Enter at count, blank for any", "abc");
            Check(!model.CanRun && Settings(6).EnterAt == 2 && Visible<TextBlock>(window).Any(t => t.Text == "Enter a whole number."),
                "Invalid text stays, shows an error and blocks Run");
            await Both("invalid-count");
            await Escape();
            await Click(Seat(6));
            Check(Get<TextBox>("Enter at count, blank for any").Text == "abc", "Invalid text survives closing the panel");
            await Escape();
            ClickSetup(window, "Table");
            var problem = model.Problems.First(p => p.PlayerInput == PlayerInput.EnterAt).Issue.Message;
            ClickSetup(window, "Run simulation");
            await Settle(150);
            Check(model.Run.Phase == SetupRunPhase.Idle, "Run does not start");
            ClickSetup(window, problem);
            await Settle(200);
            Check(Focused() == Get<TextBox>("Enter at count, blank for any") && Get<TextBox>("Enter at count, blank for any").Text == "abc",
                "The problem opens the player at the box");
            await Type("Enter at count, blank for any", "");
            Check(model.CanRun && Settings(6).EnterAt == null && Maybe<TextBox>("Enter at count, blank for any") != null,
                "Blank means any count");
            await Type("Second spot count", "");
            Check(!model.CanRun && Settings(6).SecondSpotAt == 2, "A second spot needs a count");
            await ClickName("Spots: Two spots");
            Check(model.CanRun, "Removing the control drops its text");
            await Type("Leave at count, blank for never", "-");
            await ClickName("Entry: Play every round");
            Check(model.CanRun && Settings(6) is { EnterAt: null, LeaveAt: null, StartsPlaying: true } &&
                Maybe<TextBox>("Leave at count, blank for never") == null, "Play every round drops typed text");
            await ClickName("Entry: Enter and leave by count");
            await Type("Enter at count, blank for any", "x");
            await ClickName("Remove");
            Check(model.CanRun && model.Problems.All(p => p.PlayerInput == null), "Removing a player drops its text");
        });

        await Scenario("problems", async () =>
        {
            await Click(Seat(1));
            await ClickName("Entry: Enter and leave by count");
            await Type("Leave at count, blank for never", "5");
            var warning = model.Problems.First(p => p.Issue.Field == SetupField.LeaveAt).Issue.Message;
            await Escape();
            ClickSetup(window, "Table");
            ClickSetup(window, model.Problems.Count == 1 ? "1 problem" : $"{model.Problems.Count} problems");
            await Settle(100);
            ClickSetup(window, warning);
            await Settle(200);
            Check(Focused() == Get<TextBox>("Leave at count, blank for never"), "A warning opens the player at Leave at");
            await ClickName("Entry: Play every round");
            await ClickName("Record results: Off");
            var error = model.Problems.First(p => p.Issue.Field == SetupField.AnalyzePlayer).Issue.Message;
            await Escape();
            ClickSetup(window, "Run simulation");
            await Settle(150);
            Capture(window, "problem-list");
            ClickSetup(window, error);
            await Settle(200);
            Check(Focused() is { } focused && (Named(focused) == "Show this player's results" || Named(focused) == "Record results: Off"),
                "The analyze problem opens a player");
            await ClickName("Show this player's results");
            Check(model.CanRun, "Choosing whose results to show fixes it");
            await Escape();
        });

        await Scenario("tray", async () =>
        {
            await Click(Get<Button>("Actions for saved player Basic player"));
            await Choose("Rename");
            var dialog = await Dialog();
            Get<TextBox>("Name", dialog).Text = "Flat player";
            ClickSetup(dialog, "Rename");
            await Closed();
            Check(model.Library.Players.Any(p => p.Name == "Flat player") && At(3)!.Name == "Dealer's friend" &&
                Focused() is { } menu && Named(menu) == "Actions for saved player Flat player", "Rename a saved player");
            await Key(Avalonia.Input.Key.Enter);
            Check(await ArrowTo("Move up"), "Tray menu by keyboard");
            await Key(Avalonia.Input.Key.Enter);
            Check(model.Library.Players[0].Name == "Flat player" && Focused() is { } moved &&
                Named(moved) == "Actions for saved player Flat player", "Move up reorders and keeps focus");
            await Click(Get<Button>("Actions for saved player Flat player"));
            await Choose("Move down");
            Check(model.Library.Players[1].Name == "Flat player", "Move down");

            var before = model.Library;
            await Click(Get<Button>("Actions for saved player Hi-Lo counter"));
            await Choose("Delete");
            dialog = await Dialog();
            var names = Visible<TextBlock>(dialog).Select(text => text.Text ?? "").ToArray();
            Check(names.Any(text => text.Contains("Seat 1 · ")), "Delete lists the seats that use it");
            Capture(dialog, "dialog-delete");
            var cancel = Get<Button>("Cancel", dialog);
            cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = cancel, Key = Avalonia.Input.Key.Escape });
            await Closed();
            Check(model.Library == before, "Escape keeps the saved player");
            await Click(Get<Button>("Actions for saved player Hi-Lo counter"));
            await Choose("Delete");
            dialog = await Dialog();
            var replace = Get<ComboBox>("Replace with", dialog);
            var others = replace.Items.Cast<object>().Select(value => value.ToString()).ToList();
            replace.SelectedIndex = others.IndexOf("KO counter");
            ClickSetup(dialog, "Replace and delete");
            await Closed();
            Check(model.Library.Players.All(p => p.Name != "Hi-Lo counter") && At(1)!.SavedPlayerId == SavedNamed("KO counter").Id,
                "Delete with a replacement moves the seats to it");
        });

        await Scenario("seven", async () =>
        {
            foreach (var position in Enumerable.Range(1, 7).Where(position => At(position) == null).ToArray())
            {
                await Click(Seat(position));
                await Choose(position % 2 == 0 ? "Default player" : "Flat player");
            }
            Check(model.Setup.Seats.Count == 7, "Seven seats filled");
            await Click(Get<Button>($"Actions for seat 1, {At(1)!.Name}"));
            Check(Visible<Button>(window).Any(b => b.Classes.Contains("menuitem") && Named(b) == "No free seat" && !b.IsEnabled),
                "A full table offers no second spot");
            await Key(Avalonia.Input.Key.Escape);
            await Click(Get<Button>("Add default player"));
            Check(Visible<Button>(window).Any(b => b.Classes.Contains("menuitem") && Named(b) == "No free seat"),
                "A full table offers no seat in the tray");
            await Key(Avalonia.Input.Key.Escape);
            await Both("seven");
            foreach (var (width, height) in new[] { (1210, 830), (1010, 680) })
            {
                await Resize(width, height);
                for (var position = 1; position <= 7; position++)
                {
                    await Click(Seat(position));
                    await Settle(100);
                    var panel = Get<Button>("Close player panel").GetVisualAncestors().OfType<Border>()
                        .First(border => border.Classes.Contains("panel"));
                    var left = panel.TranslatePoint(default, window)!.Value.X;
                    var seat = Seat(position);
                    var start = seat.TranslatePoint(default, window)!.Value;
                    Check(start.X >= 290 && start.X + seat.Bounds.Width <= left + 1 && start.Y >= 0 &&
                        start.Y + seat.Bounds.Height <= height - 52, $"{width}: seat {position} stays in view beside its panel");
                    var edge = panel.TranslatePoint(new(panel.Bounds.Width, 0), window)!.Value.X;
                    Check(edge <= width + 1, $"{width}: the panel fits");
                    if (position is 4 or 7) Capture(window, $"seven-panel{position}");
                    await Escape();
                }
            }
            await Resize(1010, 680);
            await Click(Seat(2));
            var unnamed = Visible<Control>(window).Where(control => control is Button or TextBox or ComboBox or CheckBox &&
                control.TemplatedParent == null && string.IsNullOrWhiteSpace(AutomationProperties.GetName(control))).ToArray();
            Check(unnamed.Length == 0, $"Every control has a name ({string.Join(", ", unnamed.Select(c => c.GetType().Name))})");
            await Escape();
            await Resize(1210, 830);
        });

        await Scenario("restart", async () =>
        {
            var before = Json();
            window.Close();
            await WaitForResults(() => window.closeReady && !window.IsVisible);
            await Open();
            Check(Json() == before, "Restarting keeps the table and saved players");
            await Both("restarted");
        });

        window.Close();
        await WaitForResults(() => window.closeReady && !window.IsVisible);
        if (failures.Count > 0)
            throw new InvalidOperationException($"Players walkthrough failed: {string.Join("; ", failures)}");
        File.AppendAllText(log, "PASS" + Environment.NewLine);
    }
}
