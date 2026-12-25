using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

// Controls are retained across state updates so typing and keyboard focus survive resolution.
public sealed class SetupView : UserControl
{
    readonly SetupViewModel model;
    readonly StackPanel body = new() { Spacing = 12, Margin = new Thickness(22, 16) };
    readonly StackPanel problems = new() { Spacing = 4, IsVisible = false };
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
        var navigation = new StackPanel { Spacing = 6, Margin = new Thickness(14) };
        navigation.Children.Add(new TextBlock { Text = "GAME SETUP", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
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
        body.Children.Add(problems);
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(new Border { Child = navigation, Background = Brush.Parse("#F3F6F9") });
        Grid.SetColumn(scroll, 1); grid.Children.Add(scroll);
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(16, 10), ColumnSpacing = 10 };
        bottom.Children.Add(summary);
        AutomationProperties.SetName(problemButton, "Show problems and notes");
        problemButton.Click += (_, _) => { problems.IsVisible = !problems.IsVisible; };
        Grid.SetColumn(problemButton, 1); bottom.Children.Add(problemButton);
        var run = new Button { Content = "Run" }; run.Classes.Add("primary");
        AutomationProperties.SetName(run, "Run simulation");
        run.Click += (_, _) => Start(); Grid.SetColumn(run, 2); bottom.Children.Add(run);
        Grid.SetRow(bottom, 1); Grid.SetColumnSpan(bottom, 2); grid.Children.Add(bottom);
        Content = grid;
        model.Changed += Changed;
        Select(selected); Changed(SetupChange.All);
    }

    void Select(SetupSection section)
    {
        selected = section is SetupSection.Table or SetupSection.Run ? section : SetupSection.Players;
        foreach (var pair in sections) pair.Value.IsVisible = pair.Key == selected;
    }
    void Start() { if (!model.CanRun) { problems.IsVisible = true; return; } model.StartRun(); }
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
                summary.Text = $"{g.Decks} decks · {(g.HitSoft17 ? "H17" : "S17")} · {g.NaturalNumerator}:{g.NaturalDenominator} · {model.Setup.Players.Count} player(s)";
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
                status.Text = state.Phase switch { SetupRunPhase.Running => $"Running · {state.Progress?.DealerRounds:N0} rounds · {state.Progress?.Shoes:N0} shoes", SetupRunPhase.Stopping => "Stopping…", SetupRunPhase.Saved => "Run saved.", SetupRunPhase.Discarded => "Cancelled and discarded.", SetupRunPhase.Failed => $"Run failed: {state.Error}", _ => "Ready to run." };
                var active = state.Phase is SetupRunPhase.Running or SetupRunPhase.Stopping;
                progress.IsVisible = active;
                progress.IsIndeterminate = active;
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
        Select(problem.Issue.Section); problems.IsVisible = false;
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
        var panel = new StackPanel { Spacing = 8 }; panel.Children.Add(Heading(title));
        parent.Children.Add(new Border { Child = panel, Background = Brushes.White, BorderBrush = Brush.Parse("#DCE4EB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(14) }); return panel;
    }
    static void Row(Panel parent, string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("145,*"), ColumnSpacing = 8 };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }); Grid.SetColumn(control, 1); grid.Children.Add(control); parent.Children.Add(grid);
    }
    TextBox MakeTextInput(SetupInput input, string name, SetupField? field = null)
    {
        var box = new TextBox { Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(box, name); inputs[input] = box; if (field != null) fields[field.Value] = box;
        box.TextChanged += (_, _) => { if (!updating) model.SetText(input, box.Text ?? ""); };
        return box;
    }
    void Typed(Panel parent, string label, SetupInput input, SetupField? field = null)
    {
        var stack = new StackPanel { Spacing = 2 }; stack.Children.Add(MakeTextInput(input, label, field));
        var error = new TextBlock { Foreground = Brushes.DarkRed, TextWrapping = TextWrapping.Wrap }; errors[input] = error; stack.Children.Add(error); Row(parent, label, stack);
    }
    ComboBox Choice<T>(string name, (string Label, T Value)[] options, Func<T> get, Action<T> set, SetupField? field = null)
    {
        var box = new ComboBox { ItemsSource = options.Select(x => x.Label).ToArray(), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140 };
        AutomationProperties.SetName(box, name); if (field != null) fields[field.Value] = box;
        box.SelectionChanged += (_, _) => { if (!updating && box.SelectedIndex >= 0) set(options[box.SelectedIndex].Value); };
        refresh.Add(() => box.SelectedIndex = Array.FindIndex(options, x => EqualityComparer<T>.Default.Equals(x.Value, get()))); return box;
    }
    CheckBox Toggle(string name, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Content = name }; AutomationProperties.SetName(box, name);
        box.IsCheckedChanged += (_, _) => { if (!updating) set(box.IsChecked == true); }; refresh.Add(() => box.IsChecked = get()); return box;
    }
    void Game(Func<SimulationConfig, SimulationConfig> change) => model.Update(s => s with { Game = change(s.Game) });
    Control BuildTable()
    {
        var page = Page("Table", "Rules for every player at this table.");
        var shoe = Card(page, "Shoe");
        Row(shoe, "Decks", Choice("Decks", new[] { ("1", 1), ("2", 2), ("4", 4), ("6", 6), ("8", 8) }, () => model.Setup.Game.Decks, v => Game(g => g with { Decks = v }), SetupField.Decks));
        Row(shoe, "Shuffle", Choice("Shuffle", new[] { ("At a cut", false), ("After fixed rounds", true) }, () => model.Setup.Game.FixedRounds != 0, v => Game(g => g with { FixedRounds = v ? 1 : 0 }), SetupField.FixedRounds));
        Typed(shoe, "Cards left", SetupInput.Cut, SetupField.Cut);
        var cutInfo = new TextBlock { Foreground = Brushes.SlateGray }; shoe.Children.Add(cutInfo);
        refresh.Add(() => { var g = model.Setup.Game; cutInfo.Text = $"{100.0 * g.Cut / (g.Decks * 52):0.#}% of the shoe · {g.Cut / 52.0:0.##} decks"; });
        Typed(shoe, "Rounds per shoe", SetupInput.FixedRounds, SetupField.FixedRounds);
        Typed(shoe, "Burn cards", SetupInput.Burns, SetupField.Burns);
        var dealer = Card(page, "Dealer and payout");
        Row(dealer, "Soft 17", Choice("Dealer on soft 17", new[] { ("Stands", false), ("Hits", true) }, () => model.Setup.Game.HitSoft17, v => Game(g => g with { HitSoft17 = v })));
        Row(dealer, "Blackjack pays", Choice("Blackjack payout", new[] { ("3:2", (3u, 2u)), ("6:5", (6u, 5u)), ("1:1", (1u, 1u)), ("Custom", (0u, 0u)) }, () => { var g = model.Setup.Game; var p = (g.NaturalNumerator, g.NaturalDenominator); return p is (3, 2) or (6, 5) or (1, 1) ? p : (0u, 0u); }, v => { if (v != (0u, 0u)) Game(g => g with { NaturalNumerator = v.Item1, NaturalDenominator = v.Item2 }); }, SetupField.Payout));
        Typed(dealer, "Payout amount", SetupInput.PayoutNumerator, SetupField.Payout); Typed(dealer, "Per bet", SetupInput.PayoutDenominator);
        Row(dealer, "Insurance", Choice("Insurance", new[] { ("Offered", Insurance.All), ("Not offered", Insurance.Disabled), ("Blackjack only", Insurance.NaturalsOnly) }, () => model.Setup.Game.Insurance, v => Game(g => g with { Insurance = v })));
        var split = Card(page, "Doubling and splitting");
        Row(split, "Double on", Choice("Doubling", new[] { ("Any two cards", false), ("Limited totals", true) }, () => model.Setup.Game.DoubleHard != null || model.Setup.Game.DoubleSoft != null,
            v => Game(g => g with { DoubleHard = v ? 0xf00u : null, DoubleSoft = v ? 0u : null })));
        var totals = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (int total in new[] { 8, 9, 10, 11 })
        {
            uint mask = 1u << total;
            totals.Children.Add(Toggle(total.ToString(), () => ((model.Setup.Game.DoubleHard ?? 0x1ffffcu) & mask) != 0,
                v => Game(g => g with { DoubleHard = v ? (g.DoubleHard ?? 0x1ffffcu) | mask : (g.DoubleHard ?? 0x1ffffcu) & ~mask })));
        }
        totals.Children.Add(Toggle("Soft hands", () => (model.Setup.Game.DoubleSoft ?? 0x1ffffcu) != 0,
            v => Game(g => g with { DoubleSoft = v ? 0x1ffffcu : 0u })));
        Row(split, "Hard totals", totals);
        Row(split, "After splitting", Toggle("Double allowed", () => model.Setup.Game.DoubleAfterSplit, v => Game(g => g with { DoubleAfterSplit = v })));
        Typed(split, "Split up to", SetupInput.MaxHands, SetupField.MaxHands);
        Row(split, "Split aces", Toggle("Resplit allowed", () => model.Setup.Game.ResplitAces, v => Game(g => g with { ResplitAces = v })));
        var surrender = Card(page, "Surrender");
        Row(surrender, "Surrender", Choice("Surrender", new[] { ("None", false), ("Late", true) }, () => model.Setup.Game.LateUpcards != 0, v => Game(g => g with { LateUpcards = v ? 0x7feu : 0 }), SetupField.SurrenderUpcards));
        var advanced = Card(page, "Advanced");
        advanced.Children.Add(new TextBlock { Text = "Early surrender uses a fixed built-in policy. The chart cannot change it yet.", TextWrapping = TextWrapping.Wrap });
        foreach (var early in new[] { true, false })
        {
            var line = new WrapPanel { Orientation = Orientation.Horizontal }; line.Children.Add(new TextBlock { Text = early ? "Early  " : "Late  " });
            for (int card = 1; card <= 10; card++)
            {
                int bit = card; uint mask = 1u << bit;
                line.Children.Add(Toggle(card == 1 ? "A" : card.ToString(), () => ((early ? model.Setup.Game.EarlyUpcards : model.Setup.Game.LateUpcards) & mask) != 0,
                    v => Game(g => early ? g with { EarlyUpcards = v ? g.EarlyUpcards | mask : g.EarlyUpcards & ~mask } : g with { LateUpcards = v ? g.LateUpcards | mask : g.LateUpcards & ~mask })));
            }
            advanced.Children.Add(line);
        }
        advanced.Children.Add(Toggle("Surrender after a split", () => model.Setup.Game.SurrenderAfterSplit, v => Game(g => g with { SurrenderAfterSplit = v })));
        advanced.Children.Add(Toggle("Surrender on more than two cards", () => model.Setup.Game.SurrenderMulti, v => Game(g => g with { SurrenderMulti = v })));
        advanced.Children.Add(Toggle("Hit split aces", () => model.Setup.Game.HitSplitAces, v => Game(g => g with { HitSplitAces = v })));
        advanced.Children.Add(Toggle("Split unlike tens, such as K–Q", () => model.Setup.Game.EqualValuePairs, v => Game(g => g with { EqualValuePairs = v })));
        advanced.Children.Add(Toggle("Dealer takes the second card late", () => model.Setup.Game.DealerSequence == DealerSequence.Delayed, v => Game(g => g with { DealerSequence = v ? DealerSequence.Delayed : DealerSequence.AmericanPeek, Liability = v ? g.Liability : Liability.All })));
        advanced.Children.Add(new TextBlock { Text = "The built-in chart assumes the dealer checks for blackjack first.", TextWrapping = TextWrapping.Wrap });
        Row(advanced, "Lost to blackjack", Choice("Bets lost to dealer blackjack", new[] { ("All bets", Liability.All), ("Original bet only", Liability.Original), ("Original and busted split bets", Liability.OriginalAndBustedSplitBases), ("Busted bets plus one", Liability.BustedPlusOne) }, () => model.Setup.Game.Liability, v => Game(g => g with { Liability = v }), SetupField.Liability));
        return page;
    }
    Control BuildPlayers()
    {
        var page = Page("Players", "Who is playing and what to record."); var card = Card(page, "Seated players");
        var players = new TextBlock { TextWrapping = TextWrapping.Wrap }; card.Children.Add(players);
        refresh.Add(() => players.Text = string.Join(Environment.NewLine, model.Setup.Seats.OrderBy(s => s.Position).Select(s => $"Seat {s.Position} · {model.Setup.Players.Find(p => p.Id == s.PlayerId)?.Name ?? "Unknown"}{(s.PlayerId == model.Setup.FocalPlayerId ? " · analyzed" : "")}")));
        card.Children.Add(new TextBlock { Text = "Seat editing comes next.", Foreground = Brushes.SlateGray }); return page;
    }
    Control BuildRun()
    {
        var page = Page("Run", "How much to simulate."); var amount = Card(page, "Amount");
        Row(amount, "Amount", Choice("Amount", new[] { ("10 million rounds", 10_000_000UL), ("100 million rounds", 100_000_000UL), ("1 billion rounds", 1_000_000_000UL), ("Custom", 0UL) }, () => model.Setup.Target.Kind == SimulationTargetKind.MinimumDealerRounds && model.Setup.Target.Count is 10_000_000 or 100_000_000 or 1_000_000_000 ? model.Setup.Target.Count : 0UL, v => { if (v != 0) model.Update(s => s with { Target = new(SimulationTargetKind.MinimumDealerRounds, v) }); }, SetupField.Target));
        Typed(amount, "Custom amount", SetupInput.Amount, SetupField.Target);
        Row(amount, "Unit", Choice("Unit", new[] { ("rounds", SimulationTargetKind.MinimumDealerRounds), ("shoes", SimulationTargetKind.Shoes) }, () => model.Setup.Target.Kind, v => model.Update(s => s with { Target = s.Target with { Kind = v } })));
        var advanced = Card(page, "Advanced"); Typed(advanced, "Seed", SetupInput.Seed); Typed(advanced, "Workers", SetupInput.Workers);
        advanced.Children.Add(Toggle("Run at low priority", () => model.LowPriority, v => model.LowPriority = v));
        var actions = Card(page, "Simulation"); actions.Children.Add(status); actions.Children.Add(progress);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal }; actions.Children.Add(buttons);
        var run = new Button { Content = "Run" }; run.Classes.Add("primary"); run.Click += (_, _) => Start(); buttons.Children.Add(run);
        stop.Click += (_, _) => model.StopAndSave(); discard.Click += (_, _) => model.CancelAndDiscard(); buttons.Children.Add(stop); buttons.Children.Add(discard);
        openSaved.Click += (_, _) => { if (model.Run.RunId is Guid id) OpenResultRequested?.Invoke(id, model.Run.PlayerIndex); };
        openMatch.Click += (_, _) => { if (model.Match is { } match) OpenResultRequested?.Invoke(match.RunId, match.PlayerIndex); };
        buttons.Children.Add(openSaved); buttons.Children.Add(openMatch);
        actions.Children.Add(new TextBlock { Text = "You can keep editing. This run uses the inputs it started with. Bets are set later in Outlook.", TextWrapping = TextWrapping.Wrap });
        return page;
    }
}

