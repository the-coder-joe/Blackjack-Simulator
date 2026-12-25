using Avalonia.Controls;

namespace Blackjack.Desktop.Views.Setup;

/// <summary>A full-page editor working on a draft. It replaces the section list and page until it closes.</summary>
public abstract class SetupEditor : UserControl
{
    public bool HasChanges { get; protected set; }
    /// <summary>Raised when HasChanges changes. Run stays blocked while a draft is unsaved.</summary>
    public event Action? ChangesChanged;
    /// <summary>Raised once the editor may be removed.</summary>
    public event Action? Closed;
    /// <summary>Asks to save, discard or stay when there are changes. False means stay.</summary>
    public abstract Task<bool> LeaveAsync();

    protected void NotifyChanges() => ChangesChanged?.Invoke();
    protected void Close() => Closed?.Invoke();
}

public sealed partial class SetupView
{
    // The strategy and counting editors plug in here. Players calls these from its Edit buttons.
    void EditStrategy(Guid playerId) { }
    void EditCount(Guid playerId) { }
}
