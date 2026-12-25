using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView : UserControl
{
    readonly SetupViewModel model;
    readonly Dictionary<SetupSection, Button> navigation = [];
    readonly Dictionary<SetupSection, Control> sections = [];
    readonly Dictionary<SetupInput, TextBox> inputs = [];
    readonly Dictionary<SetupField, Control> fields = [];
    readonly List<Action> refresh = [];
    readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly StackPanel problems = new() { Margin = new(3) };
    readonly Popup problemPopup = new()
    {
        Placement = PlacementMode.TopEdgeAlignedRight, IsLightDismissEnabled = true,
        ShouldUseOverlayLayer = true, VerticalOffset = -6, HorizontalOffset = -12
    };
    readonly Button problemButton = ActionButton("", "Show problems and notes");
    readonly TextBlock title = Heading("");
    readonly TextBlock subtitle = Small();
    readonly TextBlock summary = Small();
    readonly TextBlock analyzing = Small();
    readonly TextBlock badge = Small();
    readonly TextBlock storage = Small();
    StackPanel tableAdvanced = null!, runAdvanced = null!;
    bool customPayout, customAmount, updating;
    public event Action<Guid, int, TableBetLimits, ImmutableList<string>?>? OpenResultRequested;

    public SetupView(SetupViewModel model)
    {
        this.model = model;
        Classes.Add("setup");
        UseLayoutRounding = false;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = Palette.Ink;
        var grid = new Grid { ColumnDefinitions = new("118,*"), RowDefinitions = new("Auto,Auto,*,52") };
        var menu = new StackPanel { Spacing = 3, Margin = new Thickness(8, 12) };
        var sidebar = new Border
        {
            Child = menu, Background = Palette.Side, BorderBrush = Line, BorderThickness = new Thickness(0,0,1,0)
        };
        Grid.SetRowSpan(sidebar, 3);
        Add(grid, sidebar);
        foreach (var section in new[] { SetupSection.Table, SetupSection.Players, SetupSection.Run })
        {
            var button = ActionButton(section.ToString(), style: "section");
            button.Click += (_, _) => Select(section);
            navigation.Add(section, button);
            menu.Children.Add(button);
        }
        var players = new Grid { ColumnDefinitions = new("*,18") };
        Add(players, new TextBlock { Text = "Players", VerticalAlignment = VerticalAlignment.Center });
        badge.FontSize = 11;
        badge.TextAlignment = TextAlignment.Center;
        Add(players, new Border { Child = badge, Height = 18, CornerRadius = new(9), Background = Palette.Badge }, 1);
        navigation[SetupSection.Players].Content = players;

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(16,0) };
        title.FontSize = 22;
        title.LineHeight = 26;
        title.LetterSpacing = -.66;
        title.VerticalAlignment = VerticalAlignment.Center;
        subtitle.Margin = new Thickness(0,9,0,0);
        head.Children.Add(title);
        head.Children.Add(subtitle);
        var header = new Border { Child = head, BorderBrush = Line, BorderThickness = new Thickness(0,0,0,1), Height = 42 };
        Add(grid, header, 1);
        storage.Foreground = Loss;
        storage.Margin = new Thickness(16,6);
        Add(grid, storage, 1, 1);

        sections[SetupSection.Table] = BuildTable();
        sections[SetupSection.Players] = BuildPlayers();
        sections[SetupSection.Run] = BuildRun();
        var body = new Grid { Margin = new Thickness(16,12,16,18), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var section in sections.Values) body.Children.Add(section);
        scroll.Content = body;
        Add(grid, scroll, 1, 2);
        SizeChanged += (_, _) =>
        {
            body.Width = Math.Min(980, Math.Max(0, Bounds.Width - 150));
            header.Height = Bounds.Height <= 674 ? 38 : 42;
            runColumns.ColumnDefinitions[0].Width = new GridLength(Bounds.Width <= 1100 ? 1 : 1.1, GridUnitType.Star);
        };
        var bottom = BuildBar();
        Grid.SetColumnSpan(bottom, 2);
        Add(grid, bottom, 0, 3);
        problemPopup.PlacementTarget = bottom;
        problemPopup.Child = new Border
        {
            Child = new ScrollViewer { Content = problems, MaxHeight = 362 }, Width = 460,
            Background = Palette.Popup, BorderBrush = Palette.PopupLine, BorderThickness = new(1),
            CornerRadius = new(10), Padding = new(8), BoxShadow = BoxShadows.Parse("0 8 26 #33173730")
        };
        grid.Children.Add(problemPopup);
        problems.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            problemPopup.IsOpen = false;
            problemButton.Focus(NavigationMethod.Tab);
            e.Handled = true;
        };
        Content = grid;
        AttachPlayers(grid, header);
        model.Changed += Changed;
        Select(SetupSection.Players);
        Changed(SetupChange.All);
    }

    Border BuildBar()
    {
        var bar = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto"), ColumnSpacing = 10 };
        var line = new Grid { ColumnDefinitions = new("Auto,*") };
        summary.FontSize = analyzing.FontSize = 13;
        summary.FontWeight = FontWeight.Bold;
        summary.Foreground = Foreground;
        analyzing.TextWrapping = TextWrapping.NoWrap;
        analyzing.TextTrimming = TextTrimming.CharacterEllipsis;
        Add(line, summary);
        Add(line, analyzing, 1);
        Add(bar, line);
        barStatus.MinHeight = problemButton.MinHeight = 33;
        barStatus.Click += (_, _) => LeaveThen(() =>
        {
            if (!model.IsRunActive && model.Run.RunId != null) OpenSaved();
            else Select(SetupSection.Run);
        });
        Add(bar, barStatus, 1);
        problemButton.Click += (_, _) => ShowProblems();
        Add(bar, problemButton, 2);
        var run = RunButton("Run simulation");
        run.MinWidth = 96;
        run.MinHeight = 33;
        run.FontSize = 13;
        // Starting a run from the bar shows its progress, so a clean editor makes way.
        run.Click += (_, _) => { if (openEditor != null && model.Run.Phase == SetupRunPhase.Running) LeaveThen(() => { }); };
        Add(bar, run, 3);
        return new Border
        {
            Child = bar, Padding = new Thickness(18,0,14,0), BorderBrush = Palette.Line,
            BorderThickness = new Thickness(0,1,0,0)
        };
    }

    void Select(SetupSection section)
    {
        if (!sections.ContainsKey(section)) section = SetupSection.Players;
        foreach (var pair in sections)
        {
            pair.Value.IsVisible = pair.Key == section;
            SetSelected(navigation[pair.Key], pair.Key == section);
        }
        title.Text = section.ToString();
        subtitle.Text = section switch
        {
            SetupSection.Table => "Rules for every player at this table.",
            SetupSection.Run => "How much to simulate.",
            _ => "Seat 1 acts first, seat 7 last. Empty seats are skipped."
        };
        scroll.Offset = default;
    }

    void Changed(SetupChange change)
    {
        updating = true;
        try
        {
            if (change.HasFlag(SetupChange.Setup))
            {
                foreach (var update in refresh) update();
                UpdateSummary();
            }
            if (change.HasFlag(SetupChange.Issues)) UpdateProblems();
            if ((change & (SetupChange.Issues | SetupChange.Match | SetupChange.Run)) != 0) RefreshDraftBlock();
            if (change.HasFlag(SetupChange.Storage))
            {
                storage.Text = model.StorageProblem;
                storage.IsVisible = storage.Text != null;
            }
        }
        finally { updating = false; }
    }

    static string Count(ulong count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";

    void UpdateSummary()
    {
        var setup = model.Setup;
        var g = setup.Game;
        var target = setup.Target;
        var amount = AmountLabel(target);
        var rules = RulesLabel(g);
        var shuffle = g.FixedRounds == 0 ? $"{Count((ulong)Math.Max(0, g.Cut), "card")} behind the cut card" : $"{g.FixedRounds} rounds per shoe";
        var bets = (setup.TableMinimum, setup.TableMaximum) switch
        {
            (decimal min, decimal max) => $" · Bets ${min:#,0.##}–${max:#,0.##}",
            (decimal min, null) => $" · Minimum bet ${min:#,0.##}",
            (null, decimal max) => $" · Maximum bet ${max:#,0.##}",
            _ => ""
        };
        description.Text = $"{rules} · {shuffle} · {amount}";
        badge.Text = setup.Players.Count.ToString();
        summary.Text = $"{rules} · {Count((ulong)setup.Players.Count, "player")}, {Count((ulong)setup.Seats.Count, "seat")} · {amount}";
        analyzing.Text = $" · Results for {setup.Players.Find(p => p.Id == setup.FocalPlayerId)?.Name ?? "no one"}{bets}";
    }

    void UpdateProblems()
    {
        var notes = model.Problems.Count(p => p.Issue.Severity == SetupSeverity.Note);
        var count = model.Problems.Count - notes;
        var text = (count, notes) switch
        {
            (0,0) => "No problems", (0,_) => Count((ulong)notes, "note"), (_,0) => Count((ulong)count, "problem"),
            _ => $"{Count((ulong)count, "problem")}, {Count((ulong)notes, "note")}"
        };
        problemButton.Content = text;
        AutomationProperties.SetName(problemButton, text);
        var error = model.Problems.Any(p => p.Issue.Severity == SetupSeverity.Error);
        problemButton.Background = error ? Palette.ErrorFill : count > 0 ? Palette.WarningFill : Palette.Raised;
        problemButton.BorderBrush = error ? Palette.ErrorLine : count > 0 ? Palette.WarningLine : Palette.Edge;
        problemButton.Foreground = error ? Palette.Error : count > 0 ? Palette.Warning : Palette.Ink;
        problems.Children.Clear();
        problems.Children.Add(Heading(text));
        foreach (var problem in model.Problems)
        {
            var issue = problem.Issue;
            var button = ActionButton("", issue.Message);
            var row = new Grid { ColumnDefinitions = new("62,*"), ColumnSpacing = 8 };
            var severity = Small(issue.Severity.ToString());
            severity.FontWeight = FontWeight.Bold;
            if (issue.Severity == SetupSeverity.Error) severity.Foreground = Loss;
            Add(row, severity);
            Add(row, Small(issue.Message), 1);
            button.Content = row;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(6,7);
            button.BorderThickness = new Thickness(0,1,0,0);
            button.Click += (_, _) => Navigate(problem);
            problems.Children.Add(button);
        }
    }

    void ShowProblems()
    {
        problemPopup.IsOpen = true;
        if (problems.Children.Count > 1) problems.Children[1].Focus(NavigationMethod.Tab);
    }

    void Navigate(SetupProblem problem)
    {
        problemPopup.IsOpen = false;
        if (openEditor != null)
        {
            LeaveThen(() => Navigate(problem));
            return;
        }
        if (ShowPlayerProblem(problem)) return;
        var field = problem.Issue.Field;
        var section = field == SetupField.DealerSequence ? SetupSection.Table : problem.Issue.Section;
        Select(section);
        if (field is SetupField.SurrenderOptions or SetupField.SurrenderUpcards or SetupField.DealerSequence or SetupField.Liability)
            tableAdvanced.IsVisible = true;
        if (field is SetupField.Seed or SetupField.Workers) runAdvanced.IsVisible = true;
        var target = problem.Input is { } input ? inputs[input] :
            field is { } key && fields.TryGetValue(key, out var control) ? control : navigation[SetupSection.Players];
        Dispatcher.UIThread.Post(() =>
        {
            target.Focus(NavigationMethod.Tab);
            target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    void Game(Func<SimulationConfig, SimulationConfig> change) => model.Update(s => s with { Game = change(s.Game) });
}
