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

    /// <summary>Shows a question over the window. Null means it was dismissed.</summary>
    protected async Task<string?> AskAsync(string title, Control body,
        params (string Label, string Value, string? Style)[] choices)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        var dialog = new Window
        {
            Title = title, Width = 430, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brushes.White
        };
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var (label, value, style) in choices)
        {
            var button = new Button { Content = label, IsCancel = value == "cancel", IsDefault = style == "primary" };
            AutomationProperties.SetName(button, label);
            if (style != null) button.Classes.Add(style);
            button.Click += (_, _) => dialog.Close(value);
            buttons.Children.Add(button);
        }
        var heading = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        dialog.Content = new UserControl
        {
            Classes = { "setup" }, FontFamily = new("Segoe UI"), FontSize = 13, Foreground = Brush.Parse("#15322b"),
            Content = new StackPanel { Margin = new(18), Spacing = 12, Children = { heading, body, buttons } }
        };
        dialog.Opened += (_, _) =>
        {
            var first = body.GetSelfAndVisualDescendants().OfType<InputElement>().FirstOrDefault(c => c.Focusable);
            (first ?? buttons.Children[0]).Focus(NavigationMethod.Tab);
            (first as TextBox)?.SelectAll();
        };
        Asking = true;
        try { return await dialog.ShowDialog<string?>(owner); }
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
        var choice = await AskAsync(title, box, ("Cancel", "cancel", null), (action, "ok", "primary"));
        return choice == "ok" && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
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

    void EditCount(Guid playerId) { }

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
