using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

internal partial class ResultsView : UserControl
{
    static readonly IBrush Ink = Palette.Ink, Muted = Palette.Muted, Accent = Palette.Accent, Line = Palette.Line, Loss = Palette.Loss;
    readonly TextBlock identity = Text("Open a saved result", 16, true), source = Text("", 12), statusText = Text("", 12);
    readonly TextBlock win = Text("—", 40, true), sd = Text("—", 13, true), ruin = Text("—", 13, true), edge = Text("—", 13, true), score = Text("—", 13, true);
    readonly TextBlock winMargin = Text("", 12), note = Text("", 12), low = Text("—", 14, true), expected = Text("—", 14, true), high = Text("—", 14, true), rampNote = Text("", 12), rampTitle = Text("Bet at each true count", 15, true);
    readonly ResultsPlot plot = new() { Height = 157, MinWidth = 150 };
    readonly Grid overview;
    readonly Border welcome;
    readonly Border rampCard;
    readonly ScrollViewer rampScroll;
    readonly Dictionary<int, TextBox> editors = [];
    readonly Dictionary<int, Border> bars = [];
    readonly Dictionary<int, TextBlock> contributions = [];
    readonly Dictionary<int, Button> horizons = [];
    bool refreshing, initialPositioned, restoring;

    const string MarginHelp = "± is the 95% margin of error from simulating a limited number of hands. More hands make it smaller. " +
        "It doesn't show how much your own results will vary. The profit chart shows that.";

    internal TextBox BankrollEditor { get; } = Editor("Bankroll in dollars", 88);
    internal TextBox PaceEditor { get; } = Editor("Hands per hour", 65);
    internal Button UndoButton { get; } = new() { Content = "Undo bet change", Padding = new Thickness(10, 4) };
    internal TextBox WagerEditor(int count) => editors[count];
    internal Button HorizonButton(int hours) => horizons[hours];
    public event Action? UndoRequested;
    public event Action? OpenResultRequested, GameSetupRequested;
    public event Action<int>? HorizonRequested;
    public event Action<int, string>? WagerDraftChanged;
    public event Action<int>? WagerCommitted, WagerReverted;
    public event Action<string>? BankrollDraftChanged, PaceDraftChanged;
    public event Action? BankrollCommitted, BankrollReverted, PaceCommitted, PaceReverted;

    public ResultsView()
    {
        Background = Palette.Page;
        var root = new StackPanel { Spacing = 12, Margin = new Thickness(18, 14) };
        // One line each, so a message never moves the cards below.
        identity.TextWrapping = winMargin.TextWrapping = source.TextWrapping = note.TextWrapping = TextWrapping.NoWrap;
        identity.TextTrimming = source.TextTrimming = note.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        var heading = new StackPanel { Spacing = 3, Children = { identity, source } };
        var headingRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        headingRow.Children.Add(heading); Grid.SetColumn(playerChoice, 1); headingRow.Children.Add(playerChoice);
        root.Children.Add(headingRow);
        var welcomeContent = new StackPanel { Spacing = 12 };
        welcomeContent.Children.Add(Text("Results", 26, true));
        welcomeContent.Children.Add(Text("See how much a game is expected to win, how risky it is, and how your bets change that.", 14));
        var openResult = new Button { Content = "Open result file", Background = Palette.AccentFill, Foreground = Brushes.White, Padding = new Thickness(15, 8) };
        var gameSetup = new Button { Content = "Set up game", Padding = new Thickness(15, 8) };
        openResult.Click += (_, _) => OpenResultRequested?.Invoke();
        gameSetup.Click += (_, _) => GameSetupRequested?.Invoke();
        welcomeContent.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, Children = { openResult, new Border { Width = 8 }, gameSetup } });
        welcome = new Border { Child = welcomeContent, Background = Palette.Hero, BorderBrush = Palette.HeroLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(22), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
        root.Children.Add(welcome);
        root.Children.Add(statusText);
        var grid = overview = new Grid { ColumnDefinitions = new ColumnDefinitions("270, *"), ColumnSpacing = 12 };
        var hero = new StackPanel { Spacing = 6 };
        hero.Children.Add(Text("Expected hourly win", 14, true));
        var winRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { win, Text("/ hour", 12) } };
        hero.Children.Add(winRow);
        hero.Children.Add(winMargin);
        hero.Children.Add(Metric("Hourly standard deviation", sd));
        hero.Children.Add(Metric("Risk of ruin", ruin));
        hero.Children.Add(Metric("Player edge", edge));
        var scoreRow = Metric("Game score (c-SCORE)", score);
        ToolTip.SetTip(scoreRow, "Win rate compared with risk. Higher is better. " + MarginHelp);
        hero.Children.Add(scoreRow);
        hero.Children.Add(Setting("Bankroll $", BankrollEditor));
        var paceRow = Setting("Hands per hour", PaceEditor);
        ToolTip.SetTip(paceRow, "Your playing speed. A split still counts as one hand.");
        hero.Children.Add(paceRow);
        grid.Children.Add(Card(hero, Palette.Hero));
        var projection = new StackPanel { Spacing = 5 };
        var projectionHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        projectionHeader.Children.Add(new StackPanel { Children = { Text("Profit over time", 15, true), Text("Estimated cumulative profit", 12) } });
        var choices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        foreach (int h in new[] { 10, 50, 100, 500 })
        {
            var b = new Button { Content = $"{h} h", Padding = new Thickness(7, 4) };
            b.Click += (_, _) => HorizonRequested?.Invoke(h);
            AutomationProperties.SetName(b, $"Projection horizon {h} hours");
            horizons[h] = b; choices.Children.Add(b);
        }
        Grid.SetColumn(choices, 1); projectionHeader.Children.Add(choices);
        projection.Children.Add(projectionHeader); projection.Children.Add(plot);
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        legend.Children.Add(Legend(Accent, "Expected profit", 2));
        legend.Children.Add(Legend(Palette.PlotBand, "90% of outcomes land here", 8));
        projection.Children.Add(legend);
        var endpoints = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        AddEndpoint(endpoints, 0, "Bad luck (5th percentile)", low); AddEndpoint(endpoints, 1, "Expected", expected); AddEndpoint(endpoints, 2, "Good luck (95th percentile)", high);
        projection.Children.Add(endpoints);
        var projectionCard = Card(projection, Palette.Panel); Grid.SetColumn(projectionCard, 1); grid.Children.Add(projectionCard);
        root.Children.Add(grid);
        var ramp = new StackPanel { Spacing = 6 };
        var rampHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var rampTop = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16, Children = { rampTitle, note } };
        note.HorizontalAlignment = HorizontalAlignment.Right; note.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(note, 1);
        rampHeader.Children.Add(new StackPanel { Children = { rampTop, rampNote } });
        Grid.SetColumn(UndoButton, 1); rampHeader.Children.Add(UndoButton); ramp.Children.Add(rampHeader);
        var rungs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 0, 0, 14) };
        for (int count = -20; count <= 20; count++)
        {
            int c = count;
            var tower = new Border { Width = 25, Height = 1, Background = Palette.BetBar, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(3, 3, 0, 0) };
            var track = new Border { Height = 32, Background = Palette.Track, Child = tower, HorizontalAlignment = HorizontalAlignment.Stretch };
            var editor = Editor($"Bet at count {CountLabel(c)} in dollars", 66);
            if (c == 3) { tower.Background = Accent; editor.Background = Palette.MainBetField; editor.BorderBrush = Palette.MainBetLine; }
            var contribution = Text("—", 11); contribution.HorizontalAlignment = HorizontalAlignment.Center; contribution.TextWrapping = TextWrapping.NoWrap;
            var label = Text(CountLabel(c), 12, true); label.HorizontalAlignment = HorizontalAlignment.Center;
            var rung = new StackPanel { Width = 66, Spacing = 3, Children = { track, label, editor, contribution } };
            editors[c] = editor; bars[c] = tower; contributions[c] = contribution; rungs.Children.Add(rung);
            Wire(editor, s => WagerDraftChanged?.Invoke(c, s), () => WagerCommitted?.Invoke(c), () => WagerReverted?.Invoke(c));
        }
        rampScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rungs };
        ramp.Children.Add(rampScroll); rampCard = Card(ramp, Palette.Panel); root.Children.Add(rampCard);
        BuildDetails(root);
        Content = new ScrollViewer { Content = root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // The tint should hug the number, not fill its column.
        foreach (var figure in new[] { winMargin, low, expected, high }.Concat(figures.Values)) figure.HorizontalAlignment = HorizontalAlignment.Left;
        fade.Tick += (_, _) => FadeChanged();
        UndoButton.Click += (_, _) => UndoRequested?.Invoke();
        Wire(BankrollEditor, s => BankrollDraftChanged?.Invoke(s), () => BankrollCommitted?.Invoke(), () => BankrollReverted?.Invoke());
        Wire(PaceEditor, s => PaceDraftChanged?.Invoke(s), () => PaceCommitted?.Invoke(), () => PaceReverted?.Invoke());
    }

    void Wire(TextBox box, Action<string> draft, Action commit, Action revert)
    {
        box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty && !refreshing) draft(box.Text ?? ""); };
        box.LostFocus += (_, _) => { if (!refreshing) commit(); };
        box.KeyDown += (_, e) => {
            if (e.Key == Key.Enter) { commit(); e.Handled = true; }
            else if (e.Key == Key.Escape) { restoring = true; try { revert(); } finally { restoring = false; } e.Handled = true; }
        };
        box.GotFocus += (_, _) => box.BringIntoView();
    }

    public void Update(ResultsDisplay? display, string status, bool ready, bool canUndo, bool exampleBets, bool canEdit, Func<int, string?> getDraft,
        Func<int, string?> getError, string? latestError, ResultsDisplay? before)
    {
        refreshing = true;
        var earlier = Figures().Select(figure => figure.Text).ToArray();
        try
        {
            UndoButton.IsEnabled = canUndo;
            overview.IsVisible = rampCard.IsVisible = display != null;
            welcome.IsVisible = display == null;
            identity.IsVisible = display != null;
            statusText.Text = status;
            statusText.IsVisible = display == null && !string.IsNullOrWhiteSpace(status);
            var header = display?.Header;
            var player = header?.Players.FirstOrDefault(p => p.PlayerId == display!.PlayerId);
            identity.Text = header == null ? "Results" : $"{header.Config.Decks} decks · {(header.Config.HitSoft17 ? "H17" : "S17")} · {(header.Config.DoubleAfterSplit ? "DAS" : "No DAS")} · Cut {header.Config.Cut} · {display!.PlayerName(player!.Coverage.Player)}";
            source.IsVisible = display != null;
            source.Text = display == null ? "" : $"{display.Price.Hands:N0} hands · {CountDescription(player!.Coverage)} · {(display.Additional.Count == 0 ? "Result" : $"{display.Additional.Count + 1} results combined, first")} {header!.RunId.ToString()[..8]}";
            if (display != null && !string.IsNullOrWhiteSpace(status)) source.Text = status;
            ToolTip.SetTip(source, source.Text);
            win.Text = Money(display?.Price.Hourly); win.Foreground = display?.Price.Hourly < 0 ? Loss : Ink; sd.Text = Money(display?.Price.HourlySd);
            ruin.Text = RuinPercent(display?.Calculators.Ruin); edge.Text = Percent(display?.Price.Edge);
            // The score squares the win rate, which would make a losing game look good.
            bool winning = display?.Price.Hourly > 0;
            score.Text = winning ? Number(display?.Calculators.ComparativeScore) : "—";
            ToolTip.SetTip(win, display?.Price.HourlyUnavailableReason); ToolTip.SetTip(sd, display?.Price.HourlyUnavailableReason);
            ToolTip.SetTip(edge, display?.Price.EdgeUnavailableReason ?? MarginHelp);
            var margins = display == null ? default : ResultsMargins.From(display.Price);
            winMargin.Text = "Margin of error " + (margins.Hourly is { } hourlyMargin ? ResultsMargins.Money(hourlyMargin) : "unavailable");
            ToolTip.SetTip(winMargin, margins.Hourly != null ? MarginHelp :
                display?.Price.HourlyUnavailableReason ?? display?.Price.UncertaintyUnavailableReason ?? "This result can't provide a margin of error.");
            if (margins.Edge is { } edgeMargin) edge.Text += " " + ResultsMargins.Percent(edgeMargin);
            ToolTip.SetTip(score, display != null && !winning ? "Game score only applies when the expected win is above $0." : display != null && margins.Score == null ? "No margin of error is shown because this result is too small to rule out a win rate of zero, or has no error data." : null);
            if (winning && margins.Score is { } scoreMargin) score.Text += " " + ResultsMargins.Number(scoreMargin);
            plot.Series = display?.Projection;
            var end = display?.Projection?.Endpoint;
            low.Text = Money(end?.Lower, 0); expected.Text = Money(end?.Expected, 0); high.Text = Money(end?.Upper, 0);
            foreach (var (hours, button) in horizons) { button.IsEnabled = display != null; button.Background = display?.Horizon == hours ? Palette.AccentFill : Palette.Raised; button.Foreground = display?.Horizon == hours ? Brushes.White : Ink; }
            SetText(BankrollEditor, getDraft(ResultsViewModel.BankrollKey) ?? display?.Bankroll.ToString("0.##", CultureInfo.CurrentCulture) ?? "");
            SetText(PaceEditor, getDraft(ResultsViewModel.PaceKey) ?? display?.Price.HandsPerHour.ToString("0.##", CultureInfo.CurrentCulture) ?? "");
            SetError(BankrollEditor, getError(ResultsViewModel.BankrollKey));
            SetError(PaceEditor, getError(ResultsViewModel.PaceKey));
            BankrollEditor.IsEnabled = PaceEditor.IsEnabled = canEdit && display != null;
            rampTitle.Text = player?.Coverage.Signal == CountKey.Running ? "Bet at each running count" : "Bet at each true count";
            rampNote.Text = display?.RampIssue is { } issue ? $"{issue} The figures use example bets." :
                "Top: your bet. Bottom: what this count adds to or takes from your hourly win.";
            note.Text = latestError ?? EffectNote(before, display) ??
                (exampleBets && display is { RampIssue: null } ? "Starting bets are examples. Enter your own." : "");
            note.Foreground = latestError != null ? Loss : before != null ? Ink : Muted;
            ToolTip.SetTip(note, note.Text.Length == 0 ? null : note.Text);
            rampNote.Text += (display?.BetLimits.TableMinimum, display?.BetLimits.TableMaximum) switch
            {
                (decimal min, decimal maximum) => $" Table limits ${min:#,0.##}–${maximum:#,0.##} per spot.",
                (decimal min, null) => $" Table minimum ${min:#,0.##} per spot.",
                (null, decimal maximum) => $" Table maximum ${maximum:#,0.##} per spot.",
                _ => ""
            };
            UpdateDetails(display, ready);
            var max = display?.Cells.Max(c => c.Wager) ?? 0;
            foreach (var (count, editor) in editors)
            {
                var cell = display?.Cells[count + 20];
                SetText(editor, getDraft(count) ?? cell?.Wager.ToString("0.##", CultureInfo.CurrentCulture) ?? "");
                SetError(editor, getError(count));
                editor.IsEnabled = canEdit && display != null && display.RampIssue == null && cell?.Locked == false;
                bars[count].Height = max > 0 && cell != null ? Math.Max(1, (double)(cell.Wager / max) * 32) : 1;
                contributions[count].Text = SignedMoney(cell?.Contribution); contributions[count].Foreground = cell?.Contribution < 0 ? Loss : Palette.Gain;
            }
            if (display != null && !initialPositioned)
            {
                initialPositioned = true;
                Dispatcher.UIThread.Post(() => rampScroll.Offset = new Vector(18 * 71, 0), DispatcherPriority.Loaded);
            }
            // Only an edit is worth pointing out, not another result, player or time range.
            if (display == null || shown == null || display.PlayerId != shown.PlayerId ||
                display.Header.RunId != shown.Header.RunId || display.Horizon != shown.Horizon) ShowChanged([]);
            else if (!ReferenceEquals(display, shown))
            {
                var now = Figures().ToArray();
                var changed = now.Length != earlier.Length ? [] : now.Where((figure, i) => figure.Text != earlier[i]).ToArray();
                if (changed.Length > 0) ShowChanged(changed);
            }
            shown = display;
        }
        finally { refreshing = false; }
    }

    static string? EffectNote(ResultsDisplay? before, ResultsDisplay? now)
    {
        if (before == null || now == null) return null;
        string win = Money(before.Price.Hourly), newWin = Money(now.Price.Hourly);
        if (win != newWin) return $"Hourly win {win} → {newWin}";
        string ruin = RuinPercent(before.Calculators.Ruin), newRuin = RuinPercent(now.Calculators.Ruin);
        return ruin != newRuin ? $"Risk of ruin {ruin} → {newRuin}" : null;
    }

    static void SetError(TextBox box, string? message)
    {
        box.Classes.Set("rejected", message != null);
        ToolTip.SetTip(box, message);
        AutomationProperties.SetHelpText(box, message ?? "");
    }

    // Leaves equal numbers alone while they are typed, so a pause after "75." does not lose the point.
    void SetText(TextBox box, string value)
    {
        if (box.Text == value || !restoring && box.IsFocused && double.TryParse(box.Text, out var typed) &&
            double.TryParse(value, out var current) && typed == current) return;
        box.Text = value;
    }
    static string CountLabel(int c) => c == -20 ? "≤−20" : c == 20 ? "≥+20" : c > 0 ? $"+{c}" : c.ToString().Replace('-', '−');
    static string Money(double? n, int digits = 2) => ResultsMoney.Format(n, digits);
    static string SignedMoney(double? n) => ResultsMoney.Format(n, 2, true);
    static string Percent(double? n) => n is double v && double.IsFinite(v) ? v.ToString("P2") : "—";
    static string RuinPercent(double? n) => n is > 0 and < 0.0001 ? "<0.01%" : Percent(n);
    static string CountDescription(Coverage coverage) => coverage.Signal switch
    {
        CountKey.None => "No count",
        CountKey.Running => "Running count",
        CountKey.Raw => "True count, not rounded",
        _ => "True count, " + coverage.Rounding switch
        {
            CountRounding.Floor => "rounded down",
            CountRounding.Truncate => "rounded toward zero",
            CountRounding.NearestUp => "rounded to nearest, half up",
            _ => "rounded to nearest, half even"
        }
    };
    static string Number(double? n) => n is double v && double.IsFinite(v) ? v.ToString("N2") : "—";
    static TextBlock Text(string value, double size, bool bold = false) => new() { Text = value, FontSize = size, Foreground = bold ? Ink : Muted, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
    static TextBox Editor(string name, double width) { var box = new TextBox { Width = width, MinHeight = 28, Padding = new Thickness(5, 2), HorizontalContentAlignment = HorizontalAlignment.Center }; AutomationProperties.SetName(box, name); return box; }
    static Border Card(Control content, IBrush background) => new() { Child = content, Background = background, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12) };
    static Control Metric(string name, TextBlock value) { var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 1) }; row.Children.Add(Text(name, 12)); Grid.SetColumn(value, 1); row.Children.Add(value); return row; }
    static Control Setting(string name, TextBox box) { var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") }; row.Children.Add(Text(name, 12)); Grid.SetColumn(box, 1); row.Children.Add(box); return row; }
    static Control Legend(IBrush color, string label, double height) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new Border { Width = 14, Height = height, Background = color, VerticalAlignment = VerticalAlignment.Center }, Text(label, 11) } };
    static void AddEndpoint(Grid grid, int column, string name, TextBlock value) { var stack = new StackPanel { Children = { Text(name, 11), value } }; Grid.SetColumn(stack, column); grid.Children.Add(stack); }
}
