using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Blackjack.Desktop.Views;

// Points out the figures an edit changed, with a tint that fades.
internal partial class ResultsView
{
    const double HoldSeconds = .5, FadeSeconds = 1;
    readonly List<TextBlock> breakdownCells = [];
    readonly SolidColorBrush tint = new();
    readonly DispatcherTimer fade = new() { Interval = TimeSpan.FromMilliseconds(33) };
    TextBlock[] tinted = [];
    DateTime tintedAt;
    ResultsDisplay? shown;

    internal IReadOnlyList<TextBlock> ChangedFigures => tinted;
    internal Control BetCard => rampCard;
    internal string? Note => note.Text;

    /// <summary>Dims the figures while a slow calculation replaces them.</summary>
    internal bool Calculating { get; set { field = value; overview.Opacity = value ? .6 : 1; } }

    IEnumerable<TextBlock> Figures() =>
        [win, winMargin, sd, ruin, edge, score, low, expected, high, .. contributions.Values, .. figures.Values, .. breakdownCells];

    /// <summary>Another result is opening, so its figures are not a change.</summary>
    internal void StartOver() => shown = null;

    void ShowChanged(TextBlock[] changed)
    {
        foreach (var figure in tinted) figure.Background = null;
        tinted = changed;
        fade.Stop();
        if (changed.Length == 0) return;
        tint.Color = Palette.Changed.Color;
        tint.Opacity = 1;
        foreach (var figure in changed) figure.Background = tint;
        tintedAt = DateTime.UtcNow;
        fade.Start();
    }

    void FadeChanged()
    {
        double left = 1 - ((DateTime.UtcNow - tintedAt).TotalSeconds - HoldSeconds) / FadeSeconds;
        if (left <= 0) ShowChanged([]);
        else tint.Opacity = Math.Min(1, left);
    }
}
