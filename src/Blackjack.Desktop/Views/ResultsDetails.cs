using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

/// <summary>Hourly versions of the calculator's per-round figures, and the win in units of the smallest bet.</summary>
internal sealed record ResultsFigures(decimal? Unit, double? UnitsPerHour, double? N0Hours, double? CertaintyPerHour, double? CertaintyShare)
{
    public static ResultsFigures From(ResultsDisplay display)
    {
        var (price, calculators) = (display.Price, display.Calculators);
        static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;
        decimal? unit = display.Cells.Where(cell => cell.Wager > 0).Select(cell => (decimal?)cell.Wager).Min();
        // Watched and skipped rounds take time too, so there can be more rounds than hands in an hour.
        double? rounds = price.Hands == 0 ? null : price.HandsPerHour * price.Opportunities / price.Hands;
        return new(unit, Finite(price.Hourly / (double?)unit), Finite(calculators.N0 / rounds),
            Finite(calculators.CertaintyEquivalent * rounds), price.Hourly > 0 ? Finite(calculators.CertaintyEquivalentRatio) : null);
    }
}

/// <summary>One count's share of the result. A null share means the recorded detail cannot isolate the count.</summary>
internal sealed record ResultsCountRow(int? Count, ulong Hands, double? Share, double? Edge, double? EdgeMargin, double? Bet, double? Hourly)
{
    public bool Empty => Hands == 0 && (Count == null || Share != null);

    /// <summary>Counts from lowest to highest seen. Empty counts stay only between counts that have hands.</summary>
    public static IReadOnlyList<ResultsCountRow> From(ResultsDisplay display)
    {
        static double? Finite(double value) => double.IsFinite(value) ? value : null;
        var price = display.Price;
        var rows = price.Counts.Select(item =>
        {
            var metrics = item.Metrics;
            bool known = metrics.Hands > 0 && metrics.UnavailableReason == null;
            return new ResultsCountRow(item.Count, metrics.Hands, item.HandFrequency,
                known ? Finite(metrics.Edge) : null, // A handful of identical results has no spread, which says nothing about its accuracy.
                known && ResultsMargins.From(metrics).Edge is > 0 and { } margin ? margin : null,
                known ? Finite(metrics.AverageBet) : null,
                known ? Finite(metrics.Profit * price.HandsPerHour / price.Hands) : null);
        }).ToArray();
        var counts = rows.Where(row => row.Count != null).OrderBy(row => row.Count).ToList();
        int first = counts.FindIndex(row => !row.Empty), last = counts.FindLastIndex(row => !row.Empty);
        return [.. first < 0 ? [] : counts[first..(last + 1)], .. rows.Where(row => row.Count == null && !row.Empty)];
    }
}

internal partial class ResultsView
{
    readonly Dictionary<string, TextBlock> figures = [];
    readonly TextBlock unitHelp = Text("", 12);
    readonly Expander moreFigures = Details("More figures"), breakdown = Details("Breakdown by count");
    readonly ComboBox playerChoice = new() { MinWidth = 150, Padding = new(10, 4), VerticalAlignment = VerticalAlignment.Center };
    Guid[] playerIds = [];
    ResultsDisplay? shownBreakdown;

    internal ComboBox PlayerChoice => playerChoice;
    internal Expander MoreFigures => moreFigures;
    internal Expander Breakdown => breakdown;
    public event Action<Guid>? PlayerRequested;

    static Expander Details(string header)
    {
        var expander = new Expander { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        expander.Resources["ExpanderContentBackground"] = Palette.Panel;
        expander.Classes.Add("projection-table");
        return expander;
    }

    void BuildDetails(Panel root)
    {
        AutomationProperties.SetName(playerChoice, "Player to show results for");
        playerChoice.SelectionChanged += (_, _) =>
        {
            if (!refreshing && playerChoice.SelectedIndex is >= 0 and var index && index < playerIds.Length)
                PlayerRequested?.Invoke(playerIds[index]);
        };
        var grid = new Grid { ColumnDefinitions = new("*,*,*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 28, RowSpacing = 16 };
        void Figure(string name, TextBlock help)
        {
            var value = figures[name] = Text("—", 16, true);
            var cell = new StackPanel { Spacing = 2, Children = { Text(name, 12), value, help } };
            Grid.SetColumn(cell, grid.Children.Count % 3);
            Grid.SetRow(cell, grid.Children.Count / 3);
            grid.Children.Add(cell);
        }
        Figure("Average bet", Text("Your typical starting bet per hand, before doubling or splitting.", 12));
        Figure("Win in units", unitHelp);
        Figure("Standard deviation per hand", Text("How far one hand's result typically lands from the average.", 12));
        Figure("Desirability index (DI)", Text("Win rate divided by risk, times 1,000. Higher is better. Game score is this number squared.", 12));
        Figure("Rounds to outrun luck (N₀)", Text("How long until your expected win is as big as one standard deviation of luck. Shorter is better.", 12));
        Figure("Certainty equivalent", Text("A guaranteed hourly amount worth as much as this risky win, for your bankroll. Below $0, the bets are too risky for it.", 12));
        moreFigures.Content = grid;
        breakdown.PropertyChanged += (_, e) => { if (e.Property == Expander.IsExpandedProperty) UpdateBreakdown(shownBreakdown); };
        root.Children.Add(moreFigures);
        root.Children.Add(breakdown);
    }

    void UpdateDetails(ResultsDisplay? display, bool ready)
    {
        moreFigures.IsVisible = breakdown.IsVisible = display != null;
        var players = display?.Header.Players ?? [];
        var ids = players.Select(player => player.PlayerId).ToArray();
        var names = players.Select(player => display!.PlayerName(player.Coverage.Player)).ToArray();
        if (!ids.SequenceEqual(playerIds) || playerChoice.ItemsSource is string[] previous && !names.SequenceEqual(previous))
        {
            playerIds = ids;
            playerChoice.ItemsSource = names;
        }
        playerChoice.IsVisible = ids.Length > 1;
        // While another player loads, keep the choice on the player that was asked for.
        if (ready && display != null) playerChoice.SelectedIndex = Array.IndexOf(ids, display.PlayerId);

        if (display != null)
        {
            var (price, extra) = (display.Price, ResultsFigures.From(display));
            figures["Average bet"].Text = Money(price.AverageBet);
            figures["Win in units"].Text = extra.UnitsPerHour is { } units ? $"{Signed(units)} per hour" : "—";
            unitHelp.Text = extra.Unit is { } unit ? $"Your hourly win measured in your smallest bet, {Money((double)unit)}." : "Your hourly win measured in your smallest bet.";
            figures["Standard deviation per hand"].Text = Money(price.HandSd);
            figures["Desirability index (DI)"].Text = Signed(display.Calculators.DI);
            figures["Rounds to outrun luck (N₀)"].Text = price.Hourly > 0 && display.Calculators.N0 is { } n0 && double.IsFinite(n0)
                ? $"{n0:N0} rounds" + (extra.N0Hours is { } hours ? $", about {hours:#,0.#} h" : "") : price.Hourly <= 0 ? "Never, at these bets" : "—";
            figures["Certainty equivalent"].Text = extra.CertaintyPerHour is { } certainty
                ? $"{Money(certainty)} per hour" + (extra.CertaintyShare is >= 0 and { } share ? $", {share:P0} of your win" : "") : "—";
        }
        UpdateBreakdown(display);
    }

    // The rows are only built while they can be seen.
    void UpdateBreakdown(ResultsDisplay? display)
    {
        if (breakdown.IsExpanded && breakdown.Content != null && display != null && ReferenceEquals(display.Price, shownBreakdown?.Price)) return;
        shownBreakdown = display;
        breakdownCells.Clear();
        if (!breakdown.IsExpanded || display == null) { breakdown.Content = null; return; }
        var rows = ResultsCountRow.From(display);
        if (!rows.Any(row => row.Count != null))
        {
            breakdown.Content = Text("This result has no counts to break down for this player.", 12);
            return;
        }
        var grid = new Grid { ColumnDefinitions = new("*,*,*,1.4*,*,*"), HorizontalAlignment = HorizontalAlignment.Stretch };
        void AddRow(string[] values, bool bold, bool loss = false)
        {
            int line = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new(GridLength.Auto));
            var rule = new Border { BorderBrush = Line, BorderThickness = new(0, 0, 0, 1) };
            Grid.SetRow(rule, line); Grid.SetColumnSpan(rule, 6); grid.Children.Add(rule);
            for (int i = 0; i < values.Length; i++)
            {
                var cell = Text(values[i], 12, bold || i == 0);
                if (!bold && i > 0) cell.Foreground = loss && i == 5 ? Loss : Ink;
                cell.Margin = new(6, 4);
                cell.TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right;
                Grid.SetRow(cell, line); Grid.SetColumn(cell, i); grid.Children.Add(cell);
                breakdownCells.Add(cell);
            }
        }
        string Edge(double? edge, double? margin) => Percent(edge).Replace("-", "−") + (edge != null && margin is { } value ? " " + ResultsMargins.Percent(value) : "");
        var price = display.Price;
        AddRow([display.Header.Players.Single(player => player.PlayerId == display.PlayerId).Coverage.Signal == CountKey.Running ? "Running count" : "True count",
            "Hands", "How often", "Your edge", "Average bet", "Adds per hour"], true);
        foreach (var row in rows)
        {
            var label = row.Count is { } count ? CountLabel(count) : "Other";
            AddRow(row.Empty ? [label, "No hands", "—", "—", "—", "—"] :
                row.Count != null && row.Share == null ? [label, "Not recorded", "—", "—", "—", "—"] :
                [label, $"{row.Hands:N0}", Share(row.Share ?? (double)row.Hands / price.Hands), Edge(row.Edge, row.EdgeMargin), Money(row.Bet), SignedMoney(row.Hourly)],
                false, row.Hourly < 0);
        }
        AddRow(["All", $"{price.Hands:N0}", "100%", Edge(price.Edge, ResultsMargins.From(price).Edge), Money(price.AverageBet), SignedMoney(price.Hourly)], true);
        breakdown.Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Text("Where your hourly win comes from. ± is the 95% margin of error, so an edge smaller than its ± could be luck. No ± means too few hands to tell. " +
                    "≤−20 and ≥+20 also include every count beyond them.", 12),
                grid
            }
        };
    }

    static string Share(double share) => share is > 0 and < .0001 ? "<0.01%" : share.ToString("P2");
    static string Signed(double? value) => value is { } number && double.IsFinite(number)
        ? (number < 0 ? "−" : "") + Math.Abs(number).ToString("N2", CultureInfo.CurrentCulture) : "—";
}
