using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

// Controls are retained across state updates so typing and keyboard focus survive resolution.
public sealed partial class SetupView : UserControl
{
    readonly SetupViewModel model;
    readonly StackPanel body = new() { Spacing = 12, Margin = new Thickness(22, 16) };
    readonly StackPanel problems = new() { Spacing = 4 };
    readonly Popup problemPopup = new() { Placement = PlacementMode.Top, IsLightDismissEnabled = true };
    Expander? tableAdvanced, runAdvanced;
    bool customPayout, customAmount;
    SimulationTarget frozenTarget;
    readonly TextBlock summary = new();
    readonly TextBlock storage = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed };
    readonly Dictionary<SetupInput, TextBox> inputs = [];
    readonly Dictionary<SetupInput, TextBlock> errors = [];
    readonly Dictionary<SetupField, Control> fields = [];
    readonly List<Action> refresh = [];
    readonly Button problemButton = new();
    readonly ProgressBar progress = new() { Minimum = 0, Maximum = 100, Height = 8 };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    readonly Button openSaved = new() { Content = "Open in Outlook" };
    readonly Button openMatch = new() { Content = "Open existing result" };
    readonly Button stop = new() { Content = "Stop and save" };
    readonly Button discard = new() { Content = "Cancel and discard" };
    readonly Dictionary<SetupSection, Control> sections = [];
    bool updating;
    SetupSection selected = SetupSection.Players;
    public event Action<Guid, int>? OpenResultRequested;

    public SetupView(SetupViewModel model)
    {
        this.model = model;
        var navigation = new StackPanel { Spacing = 3, Margin = new Thickness(8, 12) };
        foreach (var section in new[] { SetupSection.Table, SetupSection.Players, SetupSection.Run })
        {
            var button = new Button { Content = section.ToString(), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(button, section.ToString());
            button.Click += (_, _) => Select(section);
            navigation.Children.Add(button);
        }
        sections[SetupSection.Table] = BuildTable();
        sections[SetupSection.Players] = BuildPlayers();
        sections[SetupSection.Run] = BuildRun();
        foreach (var section in sections.Values) body.Children.Add(section);
        body.Children.Add(storage);
        
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("118,*"), RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(new Border { Child = navigation, Background = Brush.Parse("#F3F6F9") });
        Grid.SetColumn(scroll, 1); grid.Children.Add(scroll);
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(16, 10), ColumnSpacing = 10 };
        bottom.Children.Add(summary);
        AutomationProperties.SetName(problemButton, "Show problems and notes");
        problemPopup.PlacementTarget = problemButton;
        problemPopup.Child = new Border { Child = problems, Background = Brushes.White, BorderBrush = Brush.Parse("#D5E4DB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8), MaxWidth = 460 };
        problemButton.Click += (_, _) => problemPopup.IsOpen = !problemPopup.IsOpen;
        Grid.SetColumn(problemButton, 1); bottom.Children.Add(problemButton);
        var run = new Button { Content = "Run" }; run.Classes.Add("primary");
        AutomationProperties.SetName(run, "Run simulation");
        run.Click += (_, _) => Start(); Grid.SetColumn(run, 2); bottom.Children.Add(run);
        Grid.SetRow(bottom, 1); Grid.SetColumnSpan(bottom, 2); grid.Children.Add(bottom);
        grid.Children.Add(problemPopup);
        Content = grid;
        model.Changed += Changed;
        Select(selected); Changed(SetupChange.All);
    }

    internal void DiagnosticSelect(SetupSection section) => Select(section);
    internal TextBox DiagnosticInput(SetupInput input) => inputs[input];
    internal void DiagnosticRun() => Start();
    internal bool DiagnosticProblemsOpen => problemPopup.IsOpen;
    internal void DiagnosticNavigateFirst() => Navigate(model.Problems[0]);

    void Select(SetupSection section)
    {
        selected = section is SetupSection.Table or SetupSection.Run ? section : SetupSection.Players;
        foreach (var pair in sections) pair.Value.IsVisible = pair.Key == selected;
    }
    void Start() { if (!model.CanRun) { if (model.Problems.Any(p => p.Issue.Severity == SetupSeverity.Error)) problemPopup.IsOpen = true; return; } frozenTarget = model.Setup.Target; model.StartRun(); Select(SetupSection.Run); }
    void Changed(SetupChange change)
    {
        updating = true;
        try
        {
            if ((change & (SetupChange.Setup | SetupChange.Issues)) != 0)
            {
                foreach (var update in refresh) update();
                foreach (var (input, box) in inputs)
                {
                    var value = model.Text(input);
                    if (!box.IsFocused && box.Text != value) box.Text = value;
                    errors[input].Text = model.InputError(input) ?? "";
                }
                var g = model.Setup.Game;
                var playerCount = model.Setup.Players.Count; var spotCount = model.Setup.Seats.Count;
                var target = model.Setup.Target; var player = model.Setup.Players.Find(p => p.Id == model.Setup.FocalPlayerId)?.Name ?? "none";
                string amount = target.Count switch { 10_000_000 => "10 million", 100_000_000 => "100 million", 1_000_000_000 => "1 billion", _ => target.Count.ToString("N0") };
                summary.Text = $"{g.Decks} deck{(g.Decks == 1 ? "" : "s")} \u00b7 {(g.HitSoft17 ? "H17" : "S17")} \u00b7 {g.NaturalNumerator}:{g.NaturalDenominator} \u00b7 {playerCount} player{(playerCount == 1 ? "" : "s")}, {spotCount} spot{(spotCount == 1 ? "" : "s")} \u00b7 {amount} {(target.Kind == SimulationTargetKind.Shoes ? "shoes" : "rounds")} \u00b7 Analyzing {player}";
                problems.Children.Clear();
                foreach (var problem in model.Problems)
                {
                    var button = new Button { Content = $"{problem.Issue.Severity}: {problem.Issue.Message}", HorizontalAlignment = HorizontalAlignment.Stretch };
                    button.Click += (_, _) => Navigate(problem);
                    AutomationProperties.SetName(button, problem.Issue.Message);
                    problems.Children.Add(button);
                }
                int count = model.Problems.Count(p => p.Issue.Severity != SetupSeverity.Note);
                int notes = model.Problems.Count - count;
                problemButton.Content = count == 0 && notes == 0 ? "No problems" : string.Join(", ", new[] { count == 0 ? null : $"{count} problem{(count == 1 ? "" : "s")}", notes == 0 ? null : $"{notes} note{(notes == 1 ? "" : "s")}" }.Where(x => x != null));
            }
            if ((change & (SetupChange.Run | SetupChange.Match)) != 0)
            {
                var state = model.Run;
                status.Text = state.Phase switch { SetupRunPhase.Running => $"Running \u00b7 {state.Progress?.DealerRounds:N0} rounds \u00b7 {state.Progress?.Shoes:N0} shoes", SetupRunPhase.Stopping => "Stopping...", SetupRunPhase.Saved => "Run saved.", SetupRunPhase.Discarded => "Cancelled and discarded.", SetupRunPhase.Failed => $"Run failed: {state.Error}", _ => "Ready to run." };
                var active = state.Phase is SetupRunPhase.Running or SetupRunPhase.Stopping;
                progress.IsVisible = active;
                progress.IsIndeterminate = false;
                ulong done = frozenTarget.Kind == SimulationTargetKind.Shoes ? state.Progress?.Shoes ?? 0 : state.Progress?.DealerRounds ?? 0;
                progress.Value = frozenTarget.Count == 0 ? 0 : Math.Min(100, (double)done * 100 / frozenTarget.Count);
                if (active) status.Text = $"{(state.Phase == SetupRunPhase.Stopping ? "Stopping" : "Running")} · {progress.Value:0}% · {done:N0} of {frozenTarget.Count:N0} {(frozenTarget.Kind == SimulationTargetKind.Shoes ? "shoes" : "rounds")}";
                stop.IsVisible = discard.IsVisible = state.Phase == SetupRunPhase.Running;
                openSaved.IsVisible = state.Phase == SetupRunPhase.Saved && state.RunId != null;
                openMatch.IsVisible = model.Match != null;
            }
            if ((change & SetupChange.Storage) != 0) storage.Text = model.StorageProblem ?? "";
        }
        finally { updating = false; }
    }
    void Navigate(SetupProblem problem)
    {
        Select(problem.Issue.Section); problemPopup.IsOpen = false;
        if (problem.Issue.Section == SetupSection.Table && tableAdvanced != null) tableAdvanced.IsExpanded = true;
        if (problem.Issue.Section == SetupSection.Run && runAdvanced != null) runAdvanced.IsExpanded = true;
        Control? target = problem.Input is { } input && inputs.TryGetValue(input, out var box) ? box :
            problem.Issue.Field is { } field && fields.TryGetValue(field, out var control) ? control : null;
        target?.Focus(); target?.BringIntoView();
    }
    static TextBlock Heading(string text, int size = 18) => new() { Text = text, FontSize = size, FontWeight = FontWeight.SemiBold, Foreground = Brush.Parse("#17334D") };
    static StackPanel Page(string title, string subtitle)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Heading(title, 24)); panel.Children.Add(new TextBlock { Text = subtitle, Foreground = Brushes.SlateGray }); return panel;
    }
    static StackPanel Card(StackPanel parent, string title)
    {
        var panel = new StackPanel { Spacing = 8 }; panel.Children.Add(Heading(title, 14));
        parent.Children.Add(new Border { Child = panel, Background = Brushes.White, BorderBrush = SetupStyles.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14) }); return panel;
    }
    static Grid Row(Panel parent, string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("112,*"), ColumnSpacing = 8 };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }); Grid.SetColumn(control, 1); grid.Children.Add(control); parent.Children.Add(grid); return grid;
    }
    TextBox MakeTextInput(SetupInput input, string name, SetupField? field = null)
    {
        var box = new TextBox { Width = 85, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(box, name); inputs[input] = box; if (field != null) fields[field.Value] = box;
        box.TextChanged += (_, _) => { if (!updating) model.SetText(input, box.Text ?? ""); };
        return box;
    }
    Grid Typed(Panel parent, string label, SetupInput input, SetupField? field = null)
    {
        var stack = new StackPanel { Spacing = 2 }; stack.Children.Add(MakeTextInput(input, label, field));
        var error = new TextBlock { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap }; errors[input] = error; stack.Children.Add(error); return Row(parent, label, stack);
    }
    Control Choice<T>(string name, (string Label, T Value)[] options, Func<T> get, Action<T> set, SetupField? field = null)
    {
        if (name is "Insurance" or "Surrender" or "Unit" or "Bets lost to dealer blackjack")
        {
            var box = new ComboBox { ItemsSource = options.Select(x => x.Label).ToArray(), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 110 };
            AutomationProperties.SetName(box, name); if (field != null) fields[field.Value] = box;
            box.SelectionChanged += (_, _) => { if (!updating && box.SelectedIndex >= 0) set(options[box.SelectedIndex].Value); };
            refresh.Add(() => box.SelectedIndex = Array.FindIndex(options, x => EqualityComparer<T>.Default.Equals(x.Value, get()))); return box;
        }
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, Background = Brush.Parse("#EAF1EC") };
        foreach (var option in options)
        {
            var button = new Button { Content = option.Label, Padding = new Thickness(10, 5), FontSize = 12 };
            AutomationProperties.SetName(button, $"{name}: {option.Label}");
            button.Click += (_, _) => { if (!updating) set(option.Value); };
            refresh.Add(() => { bool active = EqualityComparer<T>.Default.Equals(option.Value, get()); button.Background = active ? Brushes.White : Brushes.Transparent; button.Foreground = Brush.Parse(active ? "#006C59" : "#28443C"); });
            panel.Children.Add(button);
            if (field != null && !fields.ContainsKey(field.Value)) fields[field.Value] = button;
        }
        return panel;
    }
    CheckBox Toggle(string name, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Content = name }; AutomationProperties.SetName(box, name);
        box.IsCheckedChanged += (_, _) => { if (!updating) set(box.IsChecked == true); }; refresh.Add(() => box.IsChecked = get()); return box;
    }
    void Game(Func<SimulationConfig, SimulationConfig> change) => model.Update(s => s with { Game = change(s.Game) });

}

