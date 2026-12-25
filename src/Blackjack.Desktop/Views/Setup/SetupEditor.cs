using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blackjack.Application;
using static Blackjack.Desktop.Views.Setup.EditorParts;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>A full-page editor working on a draft. It replaces the section list and page until it closes.</summary>
public abstract class SetupEditor : UserControl
{
    public bool HasChanges { get; private set; }
    /// <summary>Raised when HasChanges changes. Run stays blocked while a draft is unsaved.</summary>
    public event Action? ChangesChanged;
    /// <summary>Raised once the editor may be removed, with a short confirmation to show.</summary>
    public event Action<string?>? Closed;

    /// <summary>Asks to save, discard or stay when there are changes. Null means stay; otherwise running the
    /// result carries out the choice and closes the editor, so nothing happens until the caller is sure.</summary>
    public abstract Task<Action?> AskLeaveAsync();

    public async Task<bool> LeaveAsync()
    {
        var leave = await AskLeaveAsync();
        leave?.Invoke();
        return leave != null;
    }

    /// <summary>Escape: leave, unless the editor has something of its own to turn off first.</summary>
    public virtual void Escape() => _ = LeaveAsync();

    protected void SetChanges(bool value)
    {
        if (HasChanges == value) return;
        HasChanges = value;
        ChangesChanged?.Invoke();
    }

    protected void Close(string? message = null) => Closed?.Invoke(message);

    /// <summary>A question is open, so nothing else may ask one.</summary>
    protected bool Asking { get; private set; }

    /// <summary>Shows a question over the window. 0 means it was cancelled or dismissed.</summary>
    protected async Task<int> AskAsync(string title, Control body, params (string Label, int Result, string? Style)[] choices)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return 0;
        Asking = true;
        try { return await Workbench.Ask(owner, title, body, choices).Answer; }
        finally { Asking = false; }
    }

    protected static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>Null when cancelled or left blank.</summary>
    protected async Task<string?> AskNameAsync(string title, string suggestion, string action)
    {
        var box = new TextBox
        {
            Text = suggestion, MaxLength = 40, Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Left
        };
        AutomationProperties.SetName(box, "Name");
        var choice = await AskAsync(title, box, ("Cancel", 0, null), (action, 1, "primary"));
        return choice == 1 && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }
}

/// <summary>An editor of one saved item: its header, undo, and leaving, saving, renaming and deleting.</summary>
public abstract class ItemEditor<T> : SetupEditor where T : class
{
    protected readonly SetupViewModel model;
    protected readonly Guid playerId;
    protected readonly T original;
    protected T draft;
    readonly Stack<T> history = new();
    readonly List<Button> undos = [];
    T? beforeStroke;
    object? typing;

    readonly Button back = EditorButton("← Back", "Back"), rename = EditorButton("Rename"),
        delete = EditorButton("Delete"), saveAs = EditorButton("Save as new"), save = EditorButton("Save");
    readonly TextBlock title = new() { FontSize = 17, FontWeight = FontWeight.Bold, LineHeight = 20,
        TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock unsaved = Text("small", "Unsaved changes · "), reach = Text("small");
    readonly Border felt = new() { Classes = { "felt" } };

    protected ItemEditor(SetupViewModel model, Guid playerId, T item)
    {
        this.model = model;
        this.playerId = playerId;
        original = draft = item;

        var header = BuildHeader();
        var page = new Grid { RowDefinitions = new("Auto,*") };
        page.Children.Add(header);
        Grid.SetRow(felt, 1);
        page.Children.Add(felt);
        Content = page;

        SizeChanged += (_, _) =>
        {
            var narrow = Bounds.Width < 1180;
            var low = Bounds.Height < 600;
            HeaderActions.Spacing = narrow ? 7 : 10;
            header.Padding = new(14, low ? 6 : 8);
            Resized(narrow, low);
        };

        back.Click += (_, _) => _ = LeaveAsync();
        rename.Click += async (_, _) =>
        {
            if (await AskNameAsync("Rename", NameOf(draft), "Rename") is { } name) Change(() => draft = Renamed(draft, name));
        };
        delete.Click += (_, _) => _ = DeleteAsync();
        saveAs.Click += async (_, _) =>
        {
            if (await AskNameAsync("Save as new", $"{NameOf(draft)} copy", "Save") is { } name) SaveAsNew(name);
        };
        save.Click += (_, _) => Save();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => FocusPage(NavigationMethod.Unspecified),
            DispatcherPriority.Loaded);
    }

    /// <summary>What the header calls this kind of item.</summary>
    protected abstract string Kind { get; }
    protected abstract Guid IdOf(T item);
    protected abstract string NameOf(T item);
    protected abstract T Renamed(T item, string name);
    /// <summary>Whether two versions would save the same thing.</summary>
    protected abstract bool Same(T a, T b);
    protected abstract ImmutableList<SetupUser> Users();
    protected abstract int Reach();
    protected abstract SetupLibrary Stored(SetupLibrary library, T item);
    /// <summary>Saves the draft under a new ID and switches only the edited player to it.</summary>
    protected abstract (GameSetup, SetupLibrary) StoredAsNew(GameSetup setup, SetupLibrary library, string name);
    /// <summary>What can take over when the item is deleted. A null ID is offered only where nothing may.</summary>
    protected abstract (Guid? Id, string Name)[] Replacements();
    protected abstract SetupDeleteResult Deleted(GameSetup setup, SetupLibrary library, Guid? replacement);
    /// <summary>Shows the draft below the header.</summary>
    protected abstract void ShowDraft();
    protected abstract void FocusPage(NavigationMethod method);
    protected abstract void Resized(bool narrow, bool low);

    protected StackPanel HeaderActions { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    protected Control Body { set => felt.Child = value; }

    Border BuildHeader()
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
        rename.Classes.Add("quiet");
        delete.Classes.AddRange(["quiet", "danger"]);
        save.Classes.Add("primary");
        HeaderActions.Children.AddRange([rename, delete, saveAs, save]);
        Grid.SetColumn(HeaderActions, 2);
        row.Children.Add(HeaderActions);
        return new() { Child = row, Classes = { "editor-head" } };
    }

    protected Button NewUndo()
    {
        var undo = EditorButton("↶ Undo", "Undo");
        undo.Click += (_, _) =>
        {
            if (history.Count == 0) return;
            draft = history.Pop();
            typing = null;
            Refresh();
            if (history.Count == 0) FocusPage(NavigationMethod.Tab);
        };
        undos.Add(undo);
        return undo;
    }

    protected void Refresh()
    {
        ShowDraft();
        ShowChanges();
        title.Text = NameOf(draft);
        AutomationProperties.SetName(title, $"{NameOf(draft)} · {Kind}");
        var builtIn = SetupLibrary.IsBuiltIn(IdOf(original));
        rename.IsVisible = delete.IsVisible = save.IsVisible = !builtIn;
        var placed = Users().Count(u => !u.IsSavedPlayer);
        var total = Reach();
        reach.Text = builtIn ? "Built-in: save as new to keep changes" :
            $"{Kind} · {Players(placed)} here{(total > placed ? $", {total - placed} saved" : "")}";
        var label = $"Save (used by {Players(total)})";
        save.Content = label;
        AutomationProperties.SetName(save, label);
        save.IsEnabled = HasChanges;
        foreach (var undo in undos) undo.IsEnabled = history.Count > 0 && beforeStroke == null;
    }

    protected void ShowChanges()
    {
        SetChanges(!Same(original, draft));
        unsaved.IsVisible = HasChanges;
    }

    /// <summary>One Undo step. Edits that share a typing session, such as the digits of a number, count as one.</summary>
    protected void Change(Action edit, object? session = null)
    {
        var before = draft;
        edit();
        if (Same(before, draft)) draft = before;
        else
        {
            if (session == null || session != typing) history.Push(before);
            else if (Same(history.Peek(), draft))
            {
                history.Pop();
                session = null;
            }
            typing = session;
        }
        Refresh();
    }

    protected void EndTyping() => typing = null;

    // One drag of the brush is one Undo step.
    protected void BeginStroke() => beforeStroke = draft;

    protected void EndStroke()
    {
        if (beforeStroke != null && !Same(beforeStroke, draft)) history.Push(beforeStroke);
        beforeStroke = null;
        typing = null;
        Refresh();
    }

    public override async Task<Action?> AskLeaveAsync()
    {
        if (Asking) return null;
        if (!HasChanges) return () => Close();
        var builtIn = SetupLibrary.IsBuiltIn(IdOf(original));
        var answer = await AskAsync("Save changes?", Paragraph($"Your changes to “{NameOf(draft)}” are not saved."),
            ("Keep editing", 0, null), ("Discard changes", 2, "danger"),
            (builtIn ? "Save as new" : (string)save.Content!, 1, "primary"));
        if (answer == 2) return () => Close();
        if (answer != 1) return null;
        if (!builtIn) return Save;
        return await AskNameAsync("Save as new", $"{NameOf(draft)} copy", "Save") is { } name ? () => SaveAsNew(name) : null;
    }

    void Save()
    {
        if (!HasChanges) return;
        var item = draft;
        model.UpdateLibrary(library => Stored(library, item));
        Close($"Saved “{NameOf(item)}”, used by {Players(Reach())}.");
    }

    void SaveAsNew(string name)
    {
        model.Update((setup, library) => StoredAsNew(setup, library, name));
        var player = model.Setup.Players.Find(p => p.Id == playerId)!.Name;
        Close($"{player} now uses “{name}”. Other players are unchanged.");
    }

    async Task DeleteAsync()
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var user in Users())
        {
            var seats = model.Setup.Seats.Where(s => s.PlayerId == user.Id).Select(s => s.Position).Order();
            list.Children.Add(Paragraph(user.IsSavedPlayer ? $"Saved player · {user.Name}" :
                $"Seat {string.Join(" + ", seats)} · {user.Name}"));
        }
        var others = Replacements();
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
        var name = NameOf(original);
        var answer = await AskAsync($"“{name}” is in use", body, ("Cancel", 0, null), ("Replace and delete", 1, "primary"));
        if (answer != 1) return;
        var target = others[Math.Max(0, replacement.SelectedIndex)].Id;
        model.Update((setup, library) =>
        {
            var deleted = Deleted(setup, library, target);
            return (deleted.Setup, deleted.Library);
        });
        Close($"Deleted “{name}”.");
    }
}

public sealed partial class SetupView
{
    SetupEditor? openEditor;
    readonly List<Control> covered = [];
    Control? returnTo;
    Border? toast;

    internal SetupEditor? OpenedEditor => openEditor;

    // The strategy and counting editors plug in here. Players calls these from its Edit buttons.
    internal void EditStrategy(Guid playerId)
    {
        if (openEditor != null || model.Setup.Players.Find(p => p.Id == playerId) is not { } player ||
            model.Library.Settings(player) is not { } settings ||
            model.Library.Strategy(settings.StrategyId) is not { } strategy) return;
        ShowEditor(new StrategyEditor(model, playerId, strategy));
    }

    internal void EditCount(Guid playerId)
    {
        if (openEditor != null || model.Setup.Players.Find(p => p.Id == playerId) is not { } player ||
            model.Library.Settings(player) is not { CountId: Guid id } || model.Library.Count(id) is not { } count) return;
        ShowEditor(new CountEditor(model, playerId, count));
    }

    void ShowEditor(SetupEditor editor)
    {
        openEditor = editor;
        returnTo = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        var grid = (Grid)Content!;
        // Everything but the bottom bar, the storage message and popups makes way.
        covered.Clear();
        covered.AddRange(grid.Children.Where(c => c.IsVisible && c != storage && c is not Popup && Grid.GetRow(c) != 3));
        covered.ForEach(c => c.IsVisible = false);
        Grid.SetRow(editor, 2);
        Grid.SetColumnSpan(editor, 2);
        grid.Children.Add(editor);
        editor.ChangesChanged += RefreshDraftBlock;
        editor.Closed += HideEditor;
        TopLevel.GetTopLevel(this)?.AddHandler(KeyDownEvent, EscapeEditor);
    }

    void HideEditor(string? message)
    {
        if (openEditor == null) return;
        ((Grid)Content!).Children.Remove(openEditor);
        openEditor = null;
        covered.ForEach(c => c.IsVisible = true);
        TopLevel.GetTopLevel(this)?.RemoveHandler(KeyDownEvent, EscapeEditor);
        RefreshDraftBlock();
        var origin = returnTo;
        var name = origin == null ? null : AutomationProperties.GetName(origin);
        returnTo = null;
        Dispatcher.UIThread.Post(() =>
        {
            // The page may have rebuilt the button that opened the editor.
            var target = origin is { IsEffectivelyVisible: true } && TopLevel.GetTopLevel(origin) != null ? origin :
                this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => name != null && c.Focusable &&
                    c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name) ?? navigation[SetupSection.Players];
            target.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        if (message != null) Toast(message);
    }

    void EscapeEditor(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || openEditor == null) return;
        e.Handled = true;
        openEditor.Escape();
    }

    /// <summary>Asks about an unsaved draft. True when no editor is left open.</summary>
    public async Task<bool> LeaveEditorAsync() => openEditor == null || await openEditor.LeaveAsync();

    /// <summary>The same question without acting on the answer yet. Null means stay.</summary>
    public Task<Action?> AskLeaveEditorAsync() =>
        openEditor?.AskLeaveAsync() ?? Task.FromResult<Action?>(() => { });

    async void LeaveThen(Action action)
    {
        if (await LeaveEditorAsync()) action();
    }

    void RefreshDraftBlock()
    {
        UpdateRun();
        BlockRunForDraft();
    }

    void BlockRunForDraft()
    {
        var draft = openEditor is { HasChanges: true };
        foreach (var button in starts)
        {
            ToolTip.SetTip(button, draft ? "Save or cancel your changes first" : null);
            ToolTip.SetShowOnDisabled(button, true);
            if (!draft) continue;
            button.IsEnabled = false;
            button.Opacity = .5;
        }
    }

    void Toast(string message)
    {
        var grid = (Grid)Content!;
        if (toast != null) grid.Children.Remove(toast);
        var text = new TextBlock { Text = message, Foreground = Brush.Parse("#f2faf4"), FontSize = 12.5 };
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var shown = toast = new Border
        {
            Child = text, Background = Brush.Parse("#173730"), CornerRadius = new(8), Padding = new(14, 7),
            Margin = new(10), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false
        };
        Grid.SetRow(shown, 2);
        Grid.SetColumnSpan(shown, 2);
        grid.Children.Add(shown);
        DispatcherTimer.RunOnce(() => grid.Children.Remove(shown), TimeSpan.FromSeconds(3.5));
    }
}
