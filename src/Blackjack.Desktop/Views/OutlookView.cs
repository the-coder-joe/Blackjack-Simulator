using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Blackjack.Desktop.Views;

internal partial class OutlookView : UserControl
{
    static readonly IBrush Ink = Brush.Parse("#15322B"), Muted = Brush.Parse("#526860"), Jade = Brush.Parse("#006B53"), Line = Brush.Parse("#DCE7E0"), Pale = Brush.Parse("#F4F8F5"), Loss = Brush.Parse("#A74234");
    readonly TextBlock identity = Text("Open a saved result", 16, true), source = Text("", 12), statusText = Text("", 12);
    readonly TextBlock win = Text("—", 40, true), sd = Text("—", 13, true), ruin = Text("—", 13, true), edge = Text("—", 13, true), score = Text("—", 13, true);
    readonly TextBlock low = Text("—", 14, true), expected = Text("—", 14, true), high = Text("—", 14, true), rampNote = Text("", 12), rampTitle = Text("Wager by true count", 15, true);
    readonly OutlookPlot plot = new() { Height = 157, MinWidth = 150 };
    readonly OutlookProjectionTable table = new();
    readonly Grid overview;
    readonly Border welcome;
    readonly Border rampCard;
    readonly ScrollViewer rampScroll;
    readonly Dictionary<int, TextBox> editors = [];
    readonly Dictionary<int, Border> bars = [];
    readonly Dictionary<int, TextBlock> contributions = [];
    readonly Dictionary<int, Button> horizons = [];
    readonly Dictionary<TextBox, string> accepted = [];
    bool refreshing, initialPositioned;

    internal TextBox BankrollEditor { get; } = Editor("Bankroll in dollars", 88);
    internal TextBox PaceEditor { get; } = Editor("Original hands per hour", 65);
    internal Button UndoButton { get; } = new() { Content = "Undo", Padding = new Thickness(10, 4) };
    internal TextBox WagerEditor(int count) => editors[count];
    internal Button HorizonButton(int hours) => horizons[hours];
    public event Action? UndoRequested;
    public event Action? OpenResultRequested, GameSetupRequested;
    public event Action<int>? HorizonRequested;
    public event Action<int, string>? WagerDraftChanged;
    public event Action<int>? WagerCommitted, WagerReverted;
    public event Action<string>? BankrollDraftChanged, PaceDraftChanged;
    public event Action? BankrollCommitted, BankrollReverted, PaceCommitted, PaceReverted;

    public OutlookView()
    {
        Background = Brush.Parse("#EEF3EF");
        var root = new StackPanel { Spacing = 12, Margin = new Thickness(18, 14) };
        var heading = new StackPanel { Spacing = 3, Children = { identity, source } };
        root.Children.Add(heading);
        var welcomeContent = new StackPanel { Spacing = 12 };
        welcomeContent.Children.Add(Text("Outlook", 26, true));
        welcomeContent.Children.Add(Text("See expected returns, risk, and profit projections for a saved run. Open a result to explore its figures.", 14));
        var openResult = new Button { Content = "Open saved result", Background = Jade, Foreground = Brushes.White, Padding = new Thickness(15, 8) };
        var gameSetup = new Button { Content = "Set up game", Padding = new Thickness(15, 8) };
        openResult.Click += (_, _) => OpenResultRequested?.Invoke();
        gameSetup.Click += (_, _) => GameSetupRequested?.Invoke();
        welcomeContent.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, Children = { openResult, new Border { Width = 8 }, gameSetup } });
        welcome = new Border { Child = welcomeContent, Background = Brush.Parse("#ECF7EE"), BorderBrush = Brush.Parse("#B7D5C2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(22), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
        root.Children.Add(welcome);
        root.Children.Add(statusText);
        var grid = overview = new Grid { ColumnDefinitions = new ColumnDefinitions("270, *"), ColumnSpacing = 12 };
        var hero = new StackPanel { Spacing = 6 };
        hero.Children.Add(Text("Expected hourly win", 14, true));
        var winRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { win, Text("/ hour", 12) } };
        hero.Children.Add(winRow);
        hero.Children.Add(Metric("Hourly standard deviation", sd));
        hero.Children.Add(Metric("Modeled risk of ruin", ruin));
        hero.Children.Add(Metric("Player edge", edge));
        hero.Children.Add(Metric("Comparative score", score));
        hero.Children.Add(Setting("Bankroll $", BankrollEditor));
        hero.Children.Add(Setting("Original hands / h", PaceEditor));
        grid.Children.Add(Card(hero, "#ECF7EE"));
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
        legend.Children.Add(Legend("#006B53", "Expected profit", 2));
        legend.Children.Add(Legend("#DCEFE4", "Central 90% outcome range", 8));
        projection.Children.Add(legend);
        var endpoints = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        AddEndpoint(endpoints, 0, "5th percentile", low); AddEndpoint(endpoints, 1, "Expected", expected); AddEndpoint(endpoints, 2, "95th percentile", high);
        projection.Children.Add(endpoints); projection.Children.Add(table);
        var projectionCard = Card(projection, "#FFFFFF"); Grid.SetColumn(projectionCard, 1); grid.Children.Add(projectionCard);
        root.Children.Add(grid);
        var ramp = new StackPanel { Spacing = 6 };
        var rampHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        rampHeader.Children.Add(new StackPanel { Children = { rampTitle, rampNote } });
        Grid.SetColumn(UndoButton, 1); rampHeader.Children.Add(UndoButton); ramp.Children.Add(rampHeader);
        var rungs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 0, 0, 14) };
        for (int count = -20; count <= 20; count++)
        {
            int c = count;
            var tower = new Border { Width = 25, Height = 1, Background = Brush.Parse("#80B99D"), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(3, 3, 0, 0) };
            var track = new Border { Height = 32, Background = Brush.Parse("#F1F6F2"), Child = tower, HorizontalAlignment = HorizontalAlignment.Stretch };
            var editor = Editor($"Wager at count {CountLabel(c)} in dollars", 66);
            if (c == 3) { tower.Background = Jade; editor.Background = Brush.Parse("#EEF8F1"); editor.BorderBrush = Brush.Parse("#6CA78B"); }
            var contribution = Text("—", 11); contribution.HorizontalAlignment = HorizontalAlignment.Center;
            var label = Text(CountLabel(c), 12, true); label.HorizontalAlignment = HorizontalAlignment.Center;
            var rung = new StackPanel { Width = 66, Spacing = 3, Children = { track, label, editor, contribution } };
            editors[c] = editor; bars[c] = tower; contributions[c] = contribution; rungs.Children.Add(rung);
            Wire(editor, s => WagerDraftChanged?.Invoke(c, s), () => WagerCommitted?.Invoke(c), () => WagerReverted?.Invoke(c));
        }
        rampScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rungs };
        ramp.Children.Add(rampScroll); rampCard = Card(ramp, "#FFFFFF"); root.Children.Add(rampCard);
        Content = new ScrollViewer { Content = root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SizeChanged += (_, _) => { plot.Height = Bounds.Height < 650 ? 90 : 157; };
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
            else if (e.Key == Key.Escape) { revert(); if (accepted.TryGetValue(box, out var value)) { refreshing = true; try { SetText(box, value); } finally { refreshing = false; } } e.Handled = true; }
        };
        box.GotFocus += (_, _) => box.BringIntoView();
    }

    public void Update(OutlookDisplay? display, string status, bool ready, bool canUndo, string projectName, bool canEdit, Func<int, string?> getDraft)
    {
        refreshing = true;
        try
        {
            UndoButton.IsEnabled = canUndo;
            overview.IsVisible = rampCard.IsVisible = display != null;
            welcome.IsVisible = display == null;
            identity.IsVisible = display != null;
            statusText.Text = (display != null && !ready ? "Showing previous accepted figures. " : "") + status;
            statusText.IsVisible = !string.IsNullOrWhiteSpace(statusText.Text);
            statusText.Foreground = ready ? Jade : Muted;
            var header = display?.Header;
            var player = header?.Players.FirstOrDefault(p => p.PlayerId == display!.PlayerId);
            identity.Text = header == null ? "Outlook" : $"{(string.IsNullOrWhiteSpace(projectName) ? "Workspace" : projectName)} · {header.Config.Decks} decks · {(header.Config.HitSoft17 ? "H17" : "S17")} · {(header.Config.DoubleAfterSplit ? "DAS" : "No DAS")} · Cut {header.Config.Cut} · Player {player!.Coverage.Player + 1}";
            source.IsVisible = display != null;
            source.Text = display == null ? "" : $"{display.Price.Hands:N0} original hands · {PrecisionLabel(display.Price.Precision)} · {player?.Coverage.Signal} / {player?.Coverage.Rounding} · {(display.Additional.Count == 0 ? "Run" : $"Pooled {display.Additional.Count + 1} runs, primary")} {header!.RunId.ToString()[..8]}";
            win.Text = Money(display?.Price.Hourly); sd.Text = Money(display?.Price.HourlySd);
            ruin.Text = RuinPercent(display?.Calculators.Ruin); edge.Text = Percent(display?.Price.Edge); score.Text = Number(display?.Calculators.ComparativeScore);
            ToolTip.SetTip(win, display?.Price.HourlyUnavailableReason); ToolTip.SetTip(sd, display?.Price.HourlyUnavailableReason);
            ToolTip.SetTip(edge, display?.Price.EdgeUnavailableReason);
            plot.Series = table.Series = display?.Projection;
            var end = display?.Projection?.Endpoint;
            low.Text = Money(end?.Lower, 0); expected.Text = Money(end?.Expected, 0); high.Text = Money(end?.Upper, 0);
            foreach (var (hours, button) in horizons) { button.IsEnabled = display != null; button.Background = display?.Horizon == hours ? Jade : Brushes.White; button.Foreground = display?.Horizon == hours ? Brushes.White : Ink; }
            accepted[BankrollEditor] = display?.Bankroll.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
            accepted[PaceEditor] = display?.Price.HandsPerHour.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
            SetText(BankrollEditor, getDraft(OutlookViewModel.BankrollKey) ?? accepted[BankrollEditor]);
            SetText(PaceEditor, getDraft(OutlookViewModel.PaceKey) ?? accepted[PaceEditor]);
            BankrollEditor.IsEnabled = PaceEditor.IsEnabled = canEdit && display != null;
            rampTitle.Text = player?.Coverage.Signal == Blackjack.Application.CountKey.Running ? "Wager by running count" : "Wager by true count";
            rampNote.Text = display?.RampIssue ?? "Wager ($) above contribution per hour · all depths";
            var max = display?.Cells.Max(c => c.Wager) ?? 0;
            foreach (var (count, editor) in editors)
            {
                var cell = display?.Cells[count + 20];
                accepted[editor] = cell?.Wager.ToString("0.##", CultureInfo.CurrentCulture) ?? "";
                SetText(editor, getDraft(count) ?? accepted[editor]);
                editor.IsEnabled = canEdit && display != null && display.RampIssue == null && cell?.Locked == false;
                bars[count].Height = max > 0 && cell != null ? Math.Max(1, (double)(cell.Wager / max) * 32) : 1;
                contributions[count].Text = SignedMoney(cell?.Contribution); contributions[count].Foreground = cell?.Contribution < 0 ? Loss : Jade;
            }
            if (display != null && !initialPositioned)
            {
                initialPositioned = true;
                Dispatcher.UIThread.Post(() => rampScroll.Offset = new Vector(18 * 71, 0), DispatcherPriority.Loaded);
            }
        }
        finally { refreshing = false; }
    }

    static void SetText(TextBox box, string value) { if (box.Text != value) box.Text = value; }
    static string CountLabel(int c) => c == -20 ? "≤−20" : c == 20 ? "≥+20" : c > 0 ? $"+{c}" : c.ToString().Replace('-', '−');
    static string Money(double? n, int digits = 2) => n is double v && double.IsFinite(v) ? v.ToString($"C{digits}") : "—";
    static string SignedMoney(double? n) => n is double v && double.IsFinite(v) ? (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v).ToString("C2") : "—";
    static string Percent(double? n) => n is double v && double.IsFinite(v) ? v.ToString("P2") : "—";
    static string RuinPercent(double? n) => n is > 0 and < 0.0001 ? "<0.01%" : Percent(n);
    static string PrecisionLabel(string? precision) => precision == "exactTicks" ? "exact ticks" : precision ?? "saved sample";
    static string Number(double? n) => n is double v && double.IsFinite(v) ? v.ToString("N2") : "—";
    static TextBlock Text(string value, double size, bool bold = false) => new() { Text = value, FontSize = size, Foreground = bold ? Ink : Muted, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
    static TextBox Editor(string name, double width) { var box = new TextBox { Width = width, MinHeight = 28, Padding = new Thickness(5, 2), HorizontalContentAlignment = HorizontalAlignment.Center }; AutomationProperties.SetName(box, name); return box; }
    static Border Card(Control content, string background) => new() { Child = content, Background = Brush.Parse(background), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12) };
    static Control Metric(string name, TextBlock value) { var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 1) }; row.Children.Add(Text(name, 12)); Grid.SetColumn(value, 1); row.Children.Add(value); return row; }
    static Control Setting(string name, TextBox box) { var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") }; row.Children.Add(Text(name, 12)); Grid.SetColumn(box, 1); row.Children.Add(box); return row; }
    static Control Legend(string color, string label, double height) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new Border { Width = 14, Height = height, Background = Brush.Parse(color), VerticalAlignment = VerticalAlignment.Center }, Text(label, 11) } };
    static void AddEndpoint(Grid grid, int column, string name, TextBlock value) { var stack = new StackPanel { Children = { Text(name, 11), value } }; Grid.SetColumn(stack, column); grid.Children.Add(stack); }
}
