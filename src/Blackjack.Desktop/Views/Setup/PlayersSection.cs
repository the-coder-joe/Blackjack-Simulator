using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>The Players page: what can be done to seats and saved players, by menu, keyboard or dragging.</summary>
public sealed partial class SetupView
{
    const double TrayWidth = 172, PanelWidth = 364, PanelBesideFrom = 1180;

    // SetupView shows one control per section. Players fills the page, so this stands in and shows its parts.
    readonly Panel playersShown = new();
    readonly Grid stage = new() { ColumnDefinitions = new("*,Auto") };
    readonly ScrollViewer tableScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    readonly Border panelSpace = new() { Height = 1 };
    SeatTable seatTable = null!;
    SavedPlayers savedPlayers = null!;
    PlayerPanel playerPanel = null!;
    Guid? openPlayer;
    int openSeat;
    bool keyboard;

    Control BuildPlayers()
    {
        seatTable = new(this);
        savedPlayers = new(this);
        playerPanel = new(this) { Width = PanelWidth, HorizontalAlignment = HorizontalAlignment.Right };
        tableScroll.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Children = { seatTable, panelSpace }
        };
        tableScroll.SizeChanged += (_, e) =>
        {
            seatTable.Width = Math.Max(540, e.NewSize.Width);
            seatTable.Height = Math.Max(478, e.NewSize.Height);
            RevealSoon();
        };
        stage.Background = new RadialGradientBrush
        {
            Center = new(.5, .1, RelativeUnit.Relative), GradientOrigin = new(.5, .1, RelativeUnit.Relative),
            RadiusX = new(.8, RelativeUnit.Relative), RadiusY = new(.9, RelativeUnit.Relative),
            GradientStops = [new(Color.Parse("#163a32"), 0), new(Color.Parse("#081815"), 1)]
        };
        stage.Children.Add(tableScroll);
        stage.Children.Add(playerPanel);
        BuildToast();
        refresh.Add(RefreshPlayers);
        return playersShown;
    }

    /// <summary>The plain list of seated players shown under Run.</summary>
    StackPanel PlayerList()
    {
        var list = new StackPanel { Spacing = 3 };
        GameSetup? last = null;
        SetupLibrary? library = null;
        refresh.Add(() =>
        {
            var setup = model.Setup;
            if (last?.Players == setup.Players && last.Seats == setup.Seats && last.FocalPlayerId == setup.FocalPlayerId &&
                library == model.Library) return;
            last = setup;
            library = model.Library;
            list.Children.Clear();
            foreach (var group in setup.Seats.OrderBy(s => s.Position).GroupBy(s => s.PlayerId))
            {
                var player = setup.Players.Find(p => p.Id == group.Key);
                var settings = player == null ? null : library.Settings(player);
                var count = settings?.CountId is Guid id ? library.Count(id)?.Name : "No count";
                var strategy = settings == null ? null : library.Strategy(settings.StrategyId)?.Name;
                var row = new Grid { ColumnDefinitions = new("Auto,*,*"), ColumnSpacing = 4 };
                Add(row, Small($"Seat {string.Join(" + ", group.Select(s => s.Position))} ·"));
                var name = Small(player?.Name ?? "Unknown");
                name.FontWeight = FontWeight.Bold;
                name.Foreground = Foreground;
                Add(row, name, 1);
                var detail = Small($"{count ?? "Missing count"} · {strategy ?? "Missing strategy"}{(group.Key == setup.FocalPlayerId ? " · analyzed" : "")}");
                detail.TextAlignment = TextAlignment.Right;
                Add(row, detail, 2);
                list.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0,0,0,1), Padding = new Thickness(0,3) });
            }
            if (list.Children.Count == 0) list.Children.Add(Small("No players"));
        });
        return list;
    }

    void AttachPlayers(Grid grid, Control header)
    {
        Grid.SetRowSpan(savedPlayers, 3);
        Add(grid, savedPlayers, 1);
        stage.Margin = new(TrayWidth, 0, 0, 0);
        Add(grid, stage, 1, 2);
        Grid.SetRowSpan(dragLayer, 4);
        Grid.SetColumnSpan(dragLayer, 2);
        grid.Children.Add(dragLayer);
        grid.Children.Add(menuPopup);

        void Show(bool shown)
        {
            savedPlayers.IsVisible = stage.IsVisible = shown;
            scroll.IsVisible = !shown;
            header.Margin = new(shown ? TrayWidth : 0, 0, 0, 0);
            storage.Margin = new(shown ? TrayWidth + 16 : 16, 6, 16, 6);
            if (shown) return;
            menuPopup.IsOpen = false;
            EndDrag();
            openPlayer = null;
            RefreshPlayers();
        }
        playersShown.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Show(playersShown.IsVisible); };
        Show(true);

        SizeChanged += (_, _) =>
        {
            menuPopup.IsOpen = false;
            LayoutStage();
            RevealSoon();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !stage.IsVisible || openPlayer == null) return;
            ClosePanel();
            e.Handled = true;
        });
        AddHandler(KeyDownEvent, (_, _) => keyboard = true, RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, (_, _) => keyboard = false, RoutingStrategies.Tunnel, true);
        AttachDrag();
    }

    void RefreshPlayers()
    {
        if (openPlayer is Guid id)
        {
            if (!model.Setup.Players.Any(player => player.Id == id)) openPlayer = null;
            else if (!model.Setup.Seats.Any(seat => seat.Position == openSeat && seat.PlayerId == id)) openSeat = MainSeat(id);
        }
        seatTable.Show(openPlayer);
        savedPlayers.Show();
        LayoutStage();
        if (openPlayer is Guid shown) playerPanel.Show(shown);
    }

    bool PanelOverTable => Bounds.Width < PanelBesideFrom;

    void LayoutStage()
    {
        var over = PanelOverTable;
        playerPanel.IsVisible = openPlayer != null;
        Grid.SetColumn(playerPanel, over ? 0 : 1);
        playerPanel.Classes.Set("over", over);
        // Room to scroll the selected seat out from under the panel.
        panelSpace.Width = over && openPlayer != null ? PanelWidth : 0;
    }

    void RevealSoon() => Dispatcher.UIThread.Post(Reveal, DispatcherPriority.Loaded);

    void Reveal()
    {
        if (openPlayer == null)
        {
            tableScroll.Offset = default;
            return;
        }
        UpdateLayout();
        var seat = seatTable.View(openSeat).Bounds;
        var width = tableScroll.Viewport.Width - (PanelOverTable ? PanelWidth : 0);
        var (x, y) = (tableScroll.Offset.X, tableScroll.Offset.Y);
        if (PanelOverTable || seat.Left < x || seat.Right > x + width) x = seat.Center.X - width / 2;
        if (seat.Top < y) y = seat.Top - 6;
        else if (seat.Bottom > y + tableScroll.Viewport.Height) y = seat.Bottom - tableScroll.Viewport.Height + 6;
        tableScroll.Offset = new(
            Math.Clamp(x, 0, Math.Max(0, tableScroll.Extent.Width - tableScroll.Viewport.Width)),
            Math.Clamp(y, 0, Math.Max(0, tableScroll.Extent.Height - tableScroll.Viewport.Height)));
    }

    /// <summary>Focuses after layout, showing the focus ring only to keyboard users.</summary>
    void FocusSoon(Control control) => Dispatcher.UIThread.Post(
        () => control.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified), DispatcherPriority.Loaded);

    TablePlayer? Seated(Guid id) => model.Setup.Players.Find(player => player.Id == id);
    int MainSeat(Guid id) => model.Setup.Seats.First(seat => seat.PlayerId == id && seat.Slot == 1).Position;
    TableSeat? SeatAt(int position) => model.Setup.Seats.Find(seat => seat.Position == position);
    IEnumerable<int> EmptySeats() => Enumerable.Range(1, 7).Where(position => SeatAt(position) == null);

    void OpenPanel(int position)
    {
        if (SeatAt(position) is not { } seat) return;
        openPlayer = seat.PlayerId;
        openSeat = position;
        RefreshPlayers();
        RevealSoon();
        FocusSoon(playerPanel.CloseButton);
    }

    void ClosePanel()
    {
        var position = openSeat;
        openPlayer = null;
        RefreshPlayers();
        tableScroll.Offset = default;
        FocusSoon(seatTable.Button(position));
    }

    void AddPlayer(Guid? saved, int position)
    {
        if (SeatAt(position) != null) return;
        var noSecondSpot = false;
        model.Update(setup => SetupEditing.AddPlayer(setup, model.Library, position, saved, out noSecondSpot));
        var name = model.Setup.Players[^1].Name;
        Toast(noSecondSpot ? $"No free seat for {name}’s second spot." : $"{name} added to seat {position}.");
        FocusSoon(seatTable.Button(position));
    }

    void MovePlayer(int from, int to)
    {
        if (from == to || SeatAt(from) == null) return;
        var swapped = SeatAt(to) != null;
        if (openSeat == from) openSeat = to;
        else if (swapped && openSeat == to) openSeat = from;
        model.Update(setup => SetupEditing.MoveSeat(setup, from, to));
        RevealSoon();
        Toast(swapped ? $"Swapped seats {from} and {to}." : $"Moved to seat {to}.");
        FocusSoon(seatTable.Button(to));
    }

    void RemovePlayer(Guid id)
    {
        var name = Seated(id)!.Name;
        var position = MainSeat(id);
        if (openPlayer == id) openPlayer = null;
        model.Update(setup => SetupEditing.RemovePlayer(setup, id));
        Toast($"{name} removed.");
        FocusSoon(seatTable.Button(position));
    }

    void DuplicatePlayer(Guid id)
    {
        if (SetupEditing.NextFreeSeat(model.Setup, MainSeat(id)) is not int position)
        {
            Toast("No free seat.");
            return;
        }
        var oneSpot = false;
        model.Update(setup => SetupEditing.DuplicatePlayer(setup, id, position, out oneSpot));
        Toast($"{model.Setup.Players[^1].Name} added to seat {position}{(oneSpot ? ", with one spot: no free second seat" : "")}.");
        OpenPanel(position);
    }

    void Analyze(Guid id)
    {
        model.Update(setup => SetupEditing.Analyze(setup, id));
        Toast($"Analyzing {Seated(id)!.Name}.");
    }

    void SetSpots(Guid id, bool two, int? secondAt = null)
    {
        var before = model.Setup;
        model.Update((setup, library) => (SetupEditing.SetSpots(setup, library, id, two, secondAt), library));
        if (two && model.Setup == before && !before.Seats.Any(seat => seat.PlayerId == id && seat.Slot == 2))
            Toast("No free seat for a second spot.");
    }

    void SeatMenu(Control anchor, int position)
    {
        if (SeatAt(position) is not { } seat || Seated(seat.PlayerId) is not { } player) return;
        var id = player.Id;
        var second = model.Setup.Seats.Find(value => value.PlayerId == id && value.Slot == 2);
        var free = EmptySeats().ToArray();
        var items = new List<MenuEntry>
        {
            new("Open player", () => OpenPanel(position)),
            new("Analyze this player", model.Setup.FocalPlayerId == id ? null : () => Analyze(id)),
            new("Duplicate", free.Length == 0 ? null : () => DuplicatePlayer(id)),
            new($"Move from seat {position}", Head: true)
        };
        foreach (var other in Enumerable.Range(1, 7).Where(other => other != position))
            items.Add(new(SeatAt(other) is { } taken ? $"Swap with seat {other}, {Seated(taken.PlayerId)?.Name}"
                : $"Move to seat {other}", () => MovePlayer(position, other)));
        items.Add(new("Second spot", Head: true));
        if (second != null) items.Add(new("Remove second spot", () =>
        {
            SetSpots(id, two: false);
            FocusSoon(seatTable.Button(MainSeat(id)));
        }));
        else if (free.Length == 0) items.Add(new("No free seat"));
        else items.AddRange(free.Select(other => new MenuEntry($"Add second spot at seat {other}", () =>
        {
            model.Update(setup => SetupEditing.AddSecondSpot(setup, id, other));
            FocusSoon(seatTable.Button(other));
        })));
        items.Add(new("Player", Head: true));
        items.Add(new("Remove from table", () => RemovePlayer(id)));
        OpenMenu(anchor, items, $"Actions for {player.Name}");
    }

    void AddMenu(Control anchor, int position)
    {
        var items = new List<MenuEntry>
        {
            new($"Add to seat {position}", Head: true),
            new("Default player", () => AddPlayer(null, position))
        };
        items.AddRange(model.Library.Players.Select(saved => new MenuEntry(saved.Name, () => AddPlayer(saved.Id, position))));
        OpenMenu(anchor, items, $"Add a player to seat {position}");
    }

    void TrayMenu(Control anchor, Guid? savedId)
    {
        var items = new List<MenuEntry> { new("Add to seat", Head: true) };
        items.AddRange(EmptySeats().Select(position => new MenuEntry($"Seat {position}", () => AddPlayer(savedId, position))));
        if (items.Count == 1) items.Add(new("No free seat"));
        if (savedId is Guid id)
        {
            var index = model.Library.Players.FindIndex(saved => saved.Id == id);
            void Move(int by)
            {
                model.UpdateLibrary(library => SetupEditing.MoveSavedPlayer(library, id, index + by));
                FocusSoon(savedPlayers.Menu(id));
            }
            items.Add(new("Saved player", Head: true));
            items.Add(new("Rename", () => RenameSaved(id)));
            items.Add(new("Move up", index == 0 ? null : () => Move(-1)));
            items.Add(new("Move down", index == model.Library.Players.Count - 1 ? null : () => Move(1)));
            items.Add(new("Delete", () => DeleteSaved(id)));
        }
        OpenMenu(anchor, items, "Saved player actions");
    }

    async void RenameSaved(Guid id)
    {
        if (model.Library.Player(id) is not { } saved) return;
        var name = await AskName("Rename saved player", saved.Name, "Rename");
        if (name != null) model.UpdateLibrary(library => library.Save(saved with { Name = name }));
        FocusSoon(savedPlayers.Menu(id));
    }

    async void SaveAsNewPlayer(Guid id)
    {
        if (Seated(id) is not { } player) return;
        var name = await AskName("Save as new player", player.Name, "Save");
        if (name == null) return;
        model.Update((setup, library) => SetupEditing.SaveAsNewPlayer(setup, library, id, name, Guid.NewGuid()));
        Toast($"Saved “{name}”.");
        FocusSoon(playerPanel.AnalyzeButton);
    }

    async void DeleteSaved(Guid id)
    {
        if (model.Library.Player(id) is not { } saved) return;
        var users = SetupEditing.SavedPlayerUsers(model.Setup, id);
        Guid? replacement = null;
        bool confirmed;
        if (users.IsEmpty)
            confirmed = await Ask($"Delete “{saved.Name}”?", DialogText("No seat uses this saved player."), "Delete");
        else
        {
            var body = new StackPanel { Spacing = 8 };
            var list = new StackPanel();
            foreach (var user in users) list.Children.Add(DialogText($"Seat {MainSeat(user.Id)} · {user.Name}"));
            body.Children.Add(new Border
            {
                Child = new ScrollViewer { Content = list, MaxHeight = 140 }, BorderBrush = Line,
                BorderThickness = new(1), CornerRadius = new(8), Padding = new(10, 6)
            });
            var others = model.Library.Players.Where(other => other.Id != id).ToArray();
            var choice = new ComboBox
            {
                ItemsSource = others.Select(other => other.Name).ToArray(), SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(choice, "Replace with");
            if (others.Length == 0)
                body.Children.Add(DialogText("Save another player first, then choose it as the replacement."));
            else
            {
                body.Children.Add(Small("Replace with"));
                body.Children.Add(choice);
                body.Children.Add(Small("Modified seats keep their changes."));
            }
            confirmed = await Ask($"“{saved.Name}” is in use", body, others.Length == 0 ? null : "Replace and delete");
            if (confirmed) replacement = others[choice.SelectedIndex].Id;
        }
        if (!confirmed)
        {
            FocusSoon(savedPlayers.Menu(id));
            return;
        }
        model.Update((setup, library) =>
        {
            var result = SetupEditing.DeleteSavedPlayer(setup, library, id, replacement);
            return (result.Setup, result.Library);
        });
        Toast($"Deleted “{saved.Name}”.");
        FocusSoon(savedPlayers.DefaultMenu);
    }

    static TextBlock DialogText(string text) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    async Task<bool> Ask(string title, Control body, string? action)
    {
        var dialog = new Window
        {
            Title = title, Width = 430, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close(false);
        buttons.Children.Add(cancel);
        if (action != null)
        {
            var confirm = ActionButton(action, style: "primary");
            confirm.IsDefault = true;
            confirm.Click += (_, _) => dialog.Close(true);
            buttons.Children.Add(confirm);
        }
        var heading = Heading(title);
        heading.FontSize = 17;
        heading.TextWrapping = TextWrapping.Wrap;
        dialog.Content = new UserControl
        {
            Classes = { "setup" }, FontFamily = FontFamily, Foreground = Foreground,
            Content = new StackPanel { Margin = new(18), Spacing = 14, Children = { heading, body, buttons } }
        };
        dialog.Opened += (_, _) =>
        {
            var first = dialog.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => control is TextBox or ComboBox) ?? cancel;
            first.Focus(NavigationMethod.Tab);
            (first as TextBox)?.SelectAll();
        };
        return await dialog.ShowDialog<bool>((Window)TopLevel.GetTopLevel(this)!);
    }

    async Task<string?> AskName(string title, string suggestion, string action)
    {
        var box = new TextBox { Text = suggestion, MaxLength = 40, Classes = { "name" } };
        AutomationProperties.SetName(box, "Name");
        var body = new StackPanel { Spacing = 3, Children = { Small("Name"), box } };
        var name = await Ask(title, body, action) ? box.Text?.Trim() : null;
        return string.IsNullOrEmpty(name) ? null : name;
    }

    // Menus are drawn inside the window, like the problem list.
    sealed record MenuEntry(string Label, Action? Run = null, bool Head = false);

    readonly Popup menuPopup = new()
    {
        Placement = PlacementMode.BottomEdgeAlignedLeft, IsLightDismissEnabled = true,
        ShouldUseOverlayLayer = true, VerticalOffset = 3
    };

    void OpenMenu(Control anchor, IEnumerable<MenuEntry> entries, string label)
    {
        menuPopup.IsOpen = false;
        var list = new StackPanel();
        AutomationProperties.SetName(list, label);
        var buttons = new List<Button>();
        void Close()
        {
            menuPopup.IsOpen = false;
            anchor.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }
        foreach (var entry in entries)
        {
            if (entry.Head)
            {
                var head = Small(entry.Label);
                head.Classes.Add("menuhead");
                list.Children.Add(head);
                continue;
            }
            var button = ActionButton(entry.Label, style: "menuitem");
            AutomationProperties.SetControlTypeOverride(button, Avalonia.Automation.Peers.AutomationControlType.MenuItem);
            button.IsEnabled = entry.Run != null;
            button.Click += (_, _) =>
            {
                Close();
                entry.Run!();
            };
            buttons.Add(button);
            list.Children.Add(button);
        }
        list.KeyDown += (_, e) =>
        {
            var enabled = buttons.Where(button => button.IsEnabled).ToList();
            var index = enabled.FindIndex(button => button.IsFocused);
            var next = e.Key switch
            {
                Key.Down => (index + 1) % enabled.Count, Key.Up => (Math.Max(index, 0) - 1 + enabled.Count) % enabled.Count,
                Key.Home => 0, Key.End => enabled.Count - 1, _ => -1
            };
            if (e.Key is Key.Escape or Key.Tab) Close();
            else if (next >= 0) enabled[next].Focus(NavigationMethod.Tab);
            else return;
            e.Handled = true;
        };
        menuPopup.PlacementTarget = anchor;
        menuPopup.Child = new Border
        {
            Classes = { "menu" },
            Child = new ScrollViewer { Content = list, MaxHeight = Math.Max(200, Bounds.Height * .7) }
        };
        menuPopup.IsOpen = true;
        Dispatcher.UIThread.Post(() => buttons.FirstOrDefault(button => button.IsEnabled)?.Focus(
            keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified), DispatcherPriority.Loaded);
    }

    // Short confirmations, read out by screen readers.
    readonly TextBlock toastText = new() { FontSize = 12.5, Foreground = Brush.Parse("#f2faf4"), TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    Border toast = null!;

    void BuildToast()
    {
        toast = new Border
        {
            Child = toastText, Background = Brush.Parse("#173730"), CornerRadius = new(8), Padding = new(14, 7),
            Margin = new(10), MaxWidth = 340, IsVisible = false, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom
        };
        AutomationProperties.SetLiveSetting(toastText, Avalonia.Automation.AutomationLiveSetting.Polite);
        stage.Children.Add(toast);
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            toast.IsVisible = false;
        };
    }

    void Toast(string message)
    {
        toastText.Text = message;
        toast.IsVisible = true;
        toastTimer.Stop();
        toastTimer.Start();
    }

    // Dragging is done with plain pointer events so that Escape can cancel it.
    sealed record DragSource(int? Seat, Guid? Saved);

    readonly Canvas dragLayer = new() { IsHitTestVisible = false };
    readonly Border ghost = new() { Classes = { "ghost" }, IsVisible = false };
    DragSource? pressed;
    IPointer? dragPointer;
    Point pressedAt;
    bool dragging;
    int? dropSeat;

    void AttachDrag()
    {
        dragLayer.Children.Add(ghost);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var path = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().ToArray() ?? [];
            pressed = path.Any(control => control.Classes.Contains("more")) ? null
                : path.Select(control => control.Tag).OfType<DragSource>().FirstOrDefault();
            pressedAt = e.GetPosition(this);
        }, RoutingStrategies.Bubble, true);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (pressed == null) return;
            var point = e.GetPosition(this);
            if (!dragging)
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                {
                    pressed = null;
                    return;
                }
                if (Math.Abs(point.X - pressedAt.X) + Math.Abs(point.Y - pressedAt.Y) < 6) return;
                dragging = true;
                dragPointer = e.Pointer;
                // Taking the pointer from the button also stops it from clicking.
                e.Pointer.Capture(this);
                ghost.Child = new TextBlock
                {
                    Text = pressed.Seat is int from ? Seated(SeatAt(from)!.PlayerId)?.Name
                        : pressed.Saved is Guid saved ? model.Library.Player(saved)?.Name : "Default player"
                };
                ghost.IsVisible = true;
            }
            Canvas.SetLeft(ghost, point.X + 12);
            Canvas.SetTop(ghost, point.Y + 10);
            dropSeat = DropTarget(e);
            seatTable.Over(dropSeat);
        }, RoutingStrategies.Bubble, true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var source = pressed;
            var target = dragging ? DropTarget(e) : null;
            var wasDragging = dragging;
            EndDrag();
            if (!wasDragging) return;
            e.Handled = true;
            if (source == null || target is not int position) return;
            if (source.Seat is int from) MovePlayer(from, position);
            else AddPlayer(source.Saved, position);
        }, RoutingStrategies.Bubble, true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !dragging) return;
            EndDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The seat under the pointer that would take what is being dragged.</summary>
    int? DropTarget(PointerEventArgs e)
    {
        bool Over(Control control) => new Rect(control.Bounds.Size).Contains(e.GetPosition(control));
        if (pressed == null || !Over(tableScroll) || (playerPanel.IsVisible && Over(playerPanel))) return null;
        foreach (var position in Enumerable.Range(1, 7))
        {
            if (!Over(seatTable.View(position))) continue;
            // A saved player cannot be dropped on an occupied seat.
            return pressed.Seat == position || (pressed.Seat == null && SeatAt(position) != null) ? null : position;
        }
        return null;
    }

    void EndDrag()
    {
        var pointer = dragPointer;
        dragging = false;
        pressed = null;
        dragPointer = null;
        dropSeat = null;
        ghost.IsVisible = false;
        seatTable.Over(null);
        pointer?.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (dragging) EndDrag();
    }

    /// <summary>Opens the panel at the control that fixes a problem. False when the problem is not a player's.</summary>
    bool ShowPlayerProblem(SetupProblem problem)
    {
        var issue = problem.Issue;
        var first = model.Setup.Seats.Where(seat => seat.Slot == 1).OrderBy(seat => seat.Position)
            .Select(seat => (Guid?)seat.PlayerId).FirstOrDefault();
        if (issue.Field == SetupField.Seats && first == null)
        {
            Select(SetupSection.Players);
            keyboard = true;
            FocusSoon(seatTable.Button(1));
            return true;
        }
        var id = issue.PlayerId ?? issue.Field switch
        {
            SetupField.AnalyzePlayer => Seated(model.Setup.FocalPlayerId) != null ? model.Setup.FocalPlayerId : first,
            SetupField.EntryRules => first,
            _ => null
        };
        if (id is not Guid player || Seated(player) == null) return false;
        Select(SetupSection.Players);
        OpenPanel(MainSeat(player));
        playerPanel.FocusProblem(issue.Field, problem.PlayerInput);
        return true;
    }
}
