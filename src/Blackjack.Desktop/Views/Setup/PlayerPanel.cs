using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    /// <summary>The open player's settings. Its controls are built once and updated in place.</summary>
    sealed class PlayerPanel : Border
    {
        // The offer to undo a change to None, while the player is still as that change left them.
        sealed record Cleared(Guid Player, PlayerSettings? Before, (Guid?, PlayerSettings?, PlayerSettings?) After);

        readonly SetupView view;
        SetupViewModel Model => view.model;
        Guid id;
        bool loading, entryByCount;
        Cleared? cleared;

        readonly TextBox name = new() { MaxLength = 40, Classes = { "name" } };
        public Button CloseButton { get; } = ActionButton("×", "Close player panel", "quiet");
        readonly TextBlock source = Small();
        readonly Border modified;
        public Button AnalyzeButton { get; } = ActionButton("", "Show this player's results");
        readonly Button reset = ActionButton("Reset"), saveNew = ActionButton("Save as new player");

        Guid?[] counts = [], strategies = [];
        readonly ComboBox count = Wide("Counting system"), strategy = Wide("Strategy"), secondSeat = new();
        readonly Button editCount = ActionButton("Edit", "Edit counting system"), editChart = ActionButton("Edit chart");
        readonly CheckBox deviations = new() { Content = "Use deviations", Classes = { "switch" } };
        readonly TextBlock plain = Small("Plain basic strategy, no insurance. The count still drives entry and, on the Results page, bets.");
        readonly Border stale, offer;
        readonly TextBlock offerText = Note("");

        readonly Button oneSpot = Segment("Spots", "One spot"), twoSpots = Segment("Spots", "Two spots"),
            countSpot = Segment("Spots", "Add a second spot at this count"), every = Segment("Entry", "Play every round"),
            byCount = Segment("Entry", "Enter and leave by count"), startIn = Segment("Start of shoe", "In"),
            startOut = Segment("Start of shoe", "Out"), recordOff = Segment("Record results", "Off"),
            recordOn = Segment("Record results", "On");
        readonly TextBox secondAt = CountBox("Second spot count"), enterAt = CountBox("Enter at count, blank for any"),
            leaveAt = CountBox("Leave at count, blank for never");
        readonly TextBlock secondError = Error(), enterError = Error(), leaveError = Error();
        readonly WrapPanel secondLine = new() { ItemSpacing = 7, LineSpacing = 6 };
        readonly Control secondWhen, secondThen, entry;
        readonly TextBlock always = Small("Plays every round.");
        readonly StackPanel entryCounts = new() { Spacing = 6, Margin = new(22, 0, 0, 0) };
        readonly StackPanel recorded = new() { Spacing = 2 };
        readonly (CollectionFlags Flag, CheckBox Box)[] flags =
        [
            (CollectionFlags.Signs, new() { Content = "Win and loss counts" }),
            (CollectionFlags.Actions, new() { Content = "How often each play was made" }),
            (CollectionFlags.Distribution, new() { Content = "Full range of outcomes" })
        ];
        readonly TextBlock resultsLimit = Small("The Results page can't edit bets for a player with two spots or without a count.");

        // Styled as the Border it is.
        protected override Type StyleKeyOverride => typeof(Border);

        public PlayerPanel(SetupView view)
        {
            this.view = view;
            Classes.Add("panel");
            var page = new StackPanel();
            Child = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

            var top = Section(page, "Player", null);
            var title = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
            AutomationProperties.SetName(name, "Player name");
            CloseButton.Classes.Add("icon");
            Add(title, name);
            Add(title, CloseButton, 1);
            top.Children.Add(title);
            top.Children.Add(source);

            var update = ActionButton("Update saved player");
            var saveModified = ActionButton("Save as new player");
            if (!Model.CanEditLibrary)
            {
                foreach (var button in new[] { update, saveModified, saveNew, editCount, editChart })
                {
                    button.IsEnabled = false;
                    ToolTip.SetTip(button, "Restore the setup library to edit saved players, strategies and counts.");
                    ToolTip.SetShowOnDisabled(button, true);
                }
            }
            var warning = Note("Modified at this seat only");
            warning.FontWeight = FontWeight.Bold;
            modified = Box("warn", new StackPanel { Spacing = 4, Children = { warning, Buttons(update, saveModified, reset) } });
            top.Children.Add(modified);
            AnalyzeButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            top.Children.Add(AnalyzeButton);
            var duplicate = ActionButton("Duplicate");
            var move = ActionButton("Move ▾", "Move player");
            var remove = ActionButton("Remove", style: "danger");
            top.Children.Add(Buttons(duplicate, move, remove, saveNew));

            var counting = Section(page, "Counting", "Counting");
            counting.Children.Add(Field(count, editCount));
            AutomationProperties.SetName(deviations, "Use deviations");
            counting.Children.Add(deviations);
            counting.Children.Add(plain);
            var staleText = Note("Count-based spots or entry need a counting system. Choose one above.");
            stale = Box("error", staleText);
            counting.Children.Add(stale);
            var undo = ActionButton("Undo");
            undo.HorizontalAlignment = HorizontalAlignment.Left;
            offer = Box("warn", new StackPanel { Spacing = 5, Children = { offerText, undo } });
            AutomationProperties.SetLiveSetting(offerText, Avalonia.Automation.AutomationLiveSetting.Polite);
            counting.Children.Add(offer);

            var basic = Section(page, "Basic strategy", "Basic strategy");
            basic.Children.Add(Field(strategy, editChart));

            var hands = Section(page, "Hands and entry", "Hands and entry");
            // The three labels only just fit the panel.
            foreach (var spots in new[] { oneSpot, twoSpots, countSpot }) spots.Padding = new(8, 0);
            hands.Children.Add(Segments(oneSpot, twoSpots, countSpot));
            secondWhen = Words("Play it at", secondAt, "or higher ·");
            AutomationProperties.SetName(secondSeat, "Second spot seat");
            secondThen = Words("Second seat", secondSeat);
            secondLine.Children.Add(secondWhen);
            secondLine.Children.Add(secondThen);
            hands.Children.Add(secondLine);
            hands.Children.Add(secondError);
            entry = Segments(every, byCount);
            hands.Children.Add(entry);
            hands.Children.Add(always);
            entryCounts.Children.Add(Words("Start", Segments(startIn, startOut)));
            entryCounts.Children.Add(Words("Enter at", enterAt, "or higher"));
            entryCounts.Children.Add(enterError);
            entryCounts.Children.Add(Words("Leave at", leaveAt, "or lower"));
            entryCounts.Children.Add(leaveError);
            enterAt.PlaceholderText = "any";
            leaveAt.PlaceholderText = "never";
            hands.Children.Add(entryCounts);

            var results = Section(page, "Results to record", "Results to record");
            results.Children.Add(Segments(recordOff, recordOn));
            foreach (var (_, box) in flags)
            {
                AutomationProperties.SetName(box, (string)box.Content!);
                recorded.Children.Add(box);
            }
            results.Children.Add(recorded);
            results.Children.Add(resultsLimit);
            results.Children.Add(Small("You set bets later, on the Results page."));

            CloseButton.Click += (_, _) => view.ClosePanel();
            name.TextChanging += (_, _) =>
            {
                if (!loading) Model.Update(setup => SetupEditing.Rename(setup, id, name.Text ?? ""));
            };
            // A blank name is not kept.
            name.LostFocus += (_, _) => { if (view.Seated(id) is { } player) SetText(name, player.Name, true); };
            update.Click += async (_, _) =>
            {
                if (view.Seated(id) is not { SavedPlayerId: Guid saved }) return;
                if (!Model.Update((setup, library) => SetupEditing.UpdateSavedPlayer(setup, library, id))) return;
                var followers = Model.Setup.Players.Count(player => player.SavedPlayerId == saved && player.Overrides == null);
                view.FocusSoon(AnalyzeButton);
                await view.ConfirmLibrarySaveAsync($"Updated “{Model.Library.Player(saved)!.Name}”. " +
                    $"{followers} seated player{(followers == 1 ? " follows" : "s follow")} it.");
            };
            saveModified.Click += (_, _) => view.SaveAsNewPlayer(id);
            saveNew.Click += (_, _) => view.SaveAsNewPlayer(id);
            reset.Click += (_, _) =>
            {
                entryByCount = false;
                Model.ClearPlayerText(id, Enum.GetValues<PlayerInput>());
                Model.Update(setup => SetupEditing.Reset(setup, Model.Library, id));
                view.Toast("Reset to the saved player.");
                view.FocusSoon(AnalyzeButton);
            };
            AnalyzeButton.Click += (_, _) => view.Analyze(id);
            duplicate.Click += (_, _) => view.DuplicatePlayer(id);
            move.Click += (_, _) => view.SeatMenu(move, view.openSeat);
            remove.Click += (_, _) => view.RemovePlayer(id);

            count.SelectionChanged += (_, _) => { if (!loading && count.SelectedIndex >= 0) ChooseCount(counts[count.SelectedIndex]); };
            strategy.SelectionChanged += (_, _) =>
            {
                if (!loading && strategy.SelectedIndex >= 0 && strategies[strategy.SelectedIndex] is Guid chosen)
                    Change(settings => settings with { StrategyId = chosen });
            };
            editCount.Click += (_, _) => view.EditCount(id);
            editChart.Click += (_, _) => view.EditStrategy(id);
            deviations.IsCheckedChanged += (_, _) =>
            {
                if (!loading) Change(settings => settings with { UseDeviations = deviations.IsChecked == true });
            };
            undo.Click += (_, _) =>
            {
                if (cleared is not { } last) return;
                cleared = null;
                entryByCount = false;
                Model.Update(setup => SetupEditing.SetOverrides(setup, last.Player, last.Before));
                view.RefreshPlayers();
                view.FocusSoon(count);
            };

            oneSpot.Click += (_, _) => view.SetSpots(id, two: false);
            twoSpots.Click += (_, _) => view.SetSpots(id, two: true);
            countSpot.Click += (_, _) => view.SetSpots(id, two: true, Settings()?.SecondSpotAt ?? 2);
            secondSeat.SelectionChanged += (_, _) =>
            {
                if (loading || secondSeat.SelectedItem is not int to) return;
                // The move changes this list, which has to wait until the list has finished changing its selection.
                Dispatcher.UIThread.Post(() =>
                {
                    if (Second() is not { } second || second.Position == to) return;
                    if (view.openSeat == second.Position) view.openSeat = to;
                    Model.Update(setup => SetupEditing.MoveSeat(setup, second.Position, to));
                });
            };
            every.Click += (_, _) =>
            {
                entryByCount = false;
                Model.ClearPlayerText(id, PlayerInput.EnterAt, PlayerInput.LeaveAt);
                Change(settings => settings with { StartsPlaying = true, EnterAt = null, LeaveAt = null });
                view.RefreshPlayers();
            };
            byCount.Click += (_, _) =>
            {
                if (entryCounts.IsVisible) return;
                entryByCount = true;
                Change(settings => settings with { EnterAt = 1, LeaveAt = -1 });
            };
            startIn.Click += (_, _) => Start(true);
            startOut.Click += (_, _) => Start(false);
            foreach (var (box, input) in new[]
            {
                (secondAt, PlayerInput.SecondSpotAt), (enterAt, PlayerInput.EnterAt), (leaveAt, PlayerInput.LeaveAt)
            })
                box.TextChanging += (_, _) =>
                {
                    if (loading) return;
                    // Both boxes can be blank while typing without the choice closing.
                    if (input != PlayerInput.SecondSpotAt) entryByCount = true;
                    Model.SetPlayerText(id, input, box.Text ?? "");
                };
            recordOff.Click += (_, _) => Record(null);
            recordOn.Click += (_, _) => Record(view.Seated(id)?.Record ?? CollectionFlags.Standard);
            foreach (var (flag, box) in flags)
                box.IsCheckedChanged += (_, _) =>
                {
                    if (loading || view.Seated(id)?.Record is not { } current) return;
                    Record(box.IsChecked == true ? current | flag : current & ~flag);
                };
        }

        static StackPanel Section(Panel page, string name, string? heading)
        {
            var section = new StackPanel { Spacing = 7 };
            if (heading != null)
            {
                var title = Heading(heading);
                title.FontSize = 13;
                section.Children.Add(title);
            }
            var border = new Border { Child = section, Classes = { "section" } };
            AutomationProperties.SetName(border, name);
            if (heading == null) border.Classes.Add("first");
            page.Children.Add(border);
            return section;
        }

        static Border Box(string style, Control child) => new() { Classes = { "note", style }, Child = child };
        static TextBlock Note(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        static TextBlock Error() => new() { Classes = { "error" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        static ComboBox Wide(string name)
        {
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Classes = { "wide" } };
            AutomationProperties.SetName(box, name);
            return box;
        }
        static TextBox CountBox(string name)
        {
            var box = new TextBox { Classes = { "count" } };
            AutomationProperties.SetName(box, name);
            return box;
        }
        static Button Segment(string group, string text) => ActionButton(text, $"{group}: {text}", "segment");

        static Border Segments(params Button[] buttons)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            panel.Children.AddRange(buttons);
            return new() { Classes = { "segments" }, Child = panel };
        }

        static WrapPanel Buttons(params Button[] buttons)
        {
            var panel = new WrapPanel { ItemSpacing = 5, LineSpacing = 5 };
            panel.Children.AddRange(buttons);
            return panel;
        }

        static Grid Field(ComboBox box, Button button)
        {
            var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
            Add(grid, box);
            Add(grid, button, 1);
            return grid;
        }

        static StackPanel Words(params object[] parts)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            foreach (var part in parts)
                line.Children.Add(part as Control ?? new TextBlock
                {
                    Text = (string)part, FontSize = 13, VerticalAlignment = VerticalAlignment.Center
                });
            return line;
        }

        PlayerSettings? Settings() => view.Seated(id) is { } player ? Model.Library.Settings(player) : null;
        TableSeat? Second() => Model.Setup.Seats.Find(seat => seat.PlayerId == id && seat.Slot == 2);

        void Change(Func<PlayerSettings, PlayerSettings> change)
        {
            // A player whose saved item is gone starts again from the default settings.
            var settings = Settings() ?? new(SetupLibrary.BasicId, SetupLibrary.HiLoId);
            Model.Update(setup => SetupEditing.SetSettings(setup, Model.Library, id, change(settings)));
        }

        void Start(bool playing)
        {
            entryByCount = true;
            Change(settings => settings with { StartsPlaying = playing });
        }

        void Record(CollectionFlags? record) => Model.Update(setup => SetupEditing.SetRecording(setup, id, record));

        void ChooseCount(Guid? chosen)
        {
            if (view.Seated(id) is not { } player || Settings() is { } current && current.CountId == chosen) return;
            if (chosen != null)
            {
                Change(settings => settings with { CountId = chosen });
                return;
            }
            var old = Settings();
            var lost = old != null && (!old.StartsPlaying || old.EnterAt != null || old.LeaveAt != null || old.SecondSpotAt != null);
            var before = player.Overrides;
            entryByCount = false;
            Change(settings => settings with { CountId = null });
            cleared = lost ? new(id, before, Stamp(view.Seated(id)!)) : null;
            view.RefreshPlayers();
        }

        (Guid?, PlayerSettings?, PlayerSettings?) Stamp(TablePlayer player) =>
            (player.SavedPlayerId, player.Overrides, Model.Library.Settings(player));

        static void SetText(TextBox box, string text, bool force)
        {
            // Never overwrite what is being typed.
            if ((force || !box.IsFocused) && box.Text != text) box.Text = text;
        }

        static void Choices(ComboBox box, ref Guid?[] ids, List<(string Name, Guid? Id)> choices, Guid? chosen)
        {
            if (chosen != null && !choices.Any(choice => choice.Id == chosen)) choices.Insert(0, ("Missing item", chosen));
            ids = choices.Select(choice => choice.Id).ToArray();
            var names = choices.Select(choice => choice.Name).ToArray();
            if (box.ItemsSource is not string[] old || !old.SequenceEqual(names)) box.ItemsSource = names;
            box.SelectedIndex = Array.IndexOf(ids, chosen);
        }

        public void Show(Guid player)
        {
            if (view.Seated(player) is not { } seated) return;
            var switched = player != id;
            if (switched) entryByCount = false;
            id = player;
            loading = true;
            try { Load(seated, switched); }
            finally { loading = false; }
        }

        void Load(TablePlayer player, bool switched)
        {
            var setup = Model.Setup;
            var library = Model.Library;
            var found = library.Settings(player);
            var settings = found ?? new(Guid.Empty);
            var saved = player.SavedPlayerId is Guid savedId ? library.Player(savedId) : null;
            var main = view.MainSeat(id);
            var second = Second();
            var counting = settings.CountId != null;
            var analyzed = setup.FocalPlayerId == id;
            AutomationProperties.SetName(this, $"Player settings for {player.Name}");

            SetText(name, player.Name, switched);
            source.Text = (saved != null ? $"From saved player “{saved.Name}”" : "Not from a saved player") +
                $" · Seat {main}{(second != null ? $" and {second.Position}" : "")}";
            modified.IsVisible = SetupEditing.IsModified(player);
            reset.IsEnabled = saved != null;
            saveNew.IsVisible = saved == null;
            var analyze = analyzed ? "Showing this player's results" : "Show this player's results";
            AnalyzeButton.Content = analyzed ? $"✓ {analyze}" : analyze;
            AnalyzeButton.Classes.Set("primary", analyzed);
            AutomationProperties.SetName(AnalyzeButton, analyze);

            var countChoices = new List<(string, Guid?)> { ("None", null) };
            countChoices.AddRange(new[] { SetupLibrary.HiLo, SetupLibrary.KnockOut }.Concat(library.Counts)
                .Select(item => (item.Name, (Guid?)item.Id)));
            Choices(count, ref counts, countChoices, settings.CountId);
            editCount.IsEnabled = Model.CanEditLibrary && settings.CountId is Guid countId && library.Count(countId) != null;
            deviations.IsVisible = counting;
            deviations.IsChecked = settings.UseDeviations;
            plain.IsVisible = counting && !settings.UseDeviations;

            var byCounts = !settings.StartsPlaying || settings.EnterAt != null || settings.LeaveAt != null;
            stale.IsVisible = !counting && (byCounts || (second != null && settings.SecondSpotAt != null));
            offer.IsVisible = cleared is { } last && last.Player == id && last.After == Stamp(player);
            offerText.Text = $"Count-based spot and entry choices were cleared. {player.Name} now plays every round" +
                $"{(second != null ? " on both spots" : "")}.";

            Choices(strategy, ref strategies, new[] { SetupLibrary.Basic }.Concat(library.Strategies)
                .Select(item => (item.Name, (Guid?)item.Id)).ToList(), found?.StrategyId ?? Guid.Empty);
            editChart.IsEnabled = Model.CanEditLibrary && library.Strategy(settings.StrategyId) != null;

            var atCount = second != null && settings.SecondSpotAt != null;
            SetSelected(oneSpot, second == null);
            SetSelected(twoSpots, second != null && !atCount);
            SetSelected(countSpot, atCount);
            countSpot.IsVisible = counting;
            secondLine.IsVisible = second != null;
            secondWhen.IsVisible = atCount && counting;
            if (second != null)
            {
                var seats = view.EmptySeats().Append(second.Position).Order().ToArray();
                if (secondSeat.ItemsSource is not int[] old || !old.SequenceEqual(seats)) secondSeat.ItemsSource = seats;
                secondSeat.SelectedItem = second.Position;
            }
            CountText(secondAt, secondError, PlayerInput.SecondSpotAt, settings.SecondSpotAt, switched);
            secondError.IsVisible &= secondWhen.IsVisible && secondLine.IsVisible;

            var drafted = Model.PlayerText(id, PlayerInput.EnterAt) != null || Model.PlayerText(id, PlayerInput.LeaveAt) != null;
            var showCounts = counting && (byCounts || entryByCount || drafted);
            entry.IsVisible = counting;
            always.IsVisible = !counting;
            SetSelected(every, !showCounts);
            SetSelected(byCount, showCounts);
            entryCounts.IsVisible = showCounts;
            SetSelected(startIn, settings.StartsPlaying);
            SetSelected(startOut, !settings.StartsPlaying);
            CountText(enterAt, enterError, PlayerInput.EnterAt, settings.EnterAt, switched);
            CountText(leaveAt, leaveError, PlayerInput.LeaveAt, settings.LeaveAt, switched);

            SetSelected(recordOff, player.Record == null);
            SetSelected(recordOn, player.Record != null);
            recorded.IsVisible = player.Record != null;
            foreach (var (flag, box) in flags) box.IsChecked = player.Record?.HasFlag(flag) == true;
            resultsLimit.IsVisible = analyzed && (second != null || !counting);
        }

        void CountText(TextBox box, TextBlock error, PlayerInput input, int? value, bool switched)
        {
            var typed = Model.PlayerText(id, input);
            SetText(box, typed ?? value?.ToString(CultureInfo.CurrentCulture) ?? "", switched);
            error.Text = typed == null ? null : "Enter a whole number.";
            error.IsVisible = typed != null;
            box.Classes.Set("invalid", typed != null);
        }

        public void FocusProblem(SetupField? field, PlayerInput? input) => Dispatcher.UIThread.Post(() =>
        {
            Control target = input switch
            {
                PlayerInput.SecondSpotAt => secondAt, PlayerInput.EnterAt => enterAt, PlayerInput.LeaveAt => leaveAt,
                _ => field switch
                {
                    SetupField.CountingSystem => count,
                    SetupField.Strategy => strategy,
                    SetupField.StrategySquare => editChart,
                    SetupField.Deviations or SetupField.CardTags or SetupField.CountMode or SetupField.CountRounding
                        or SetupField.DeckEstimate => editCount,
                    SetupField.LeaveAt => entryCounts.IsVisible ? leaveAt : every,
                    SetupField.EntryRules => entryCounts.IsVisible ? startOut : every,
                    SetupField.AnalyzePlayer => Model.Setup.FocalPlayerId == id ? recordOff : AnalyzeButton,
                    _ => name
                }
            };
            target.Focus(NavigationMethod.Tab);
            target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
