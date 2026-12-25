using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    readonly Grid runColumns = new() { ColumnDefinitions = new("1.1*,*"), ColumnSpacing = 12 };
    readonly TextBlock description = Small(), status = Heading(""), progressText = Small(), speedText = Small(), matchText = Small();
    readonly TextBlock runningScenario = Small();
    readonly Button openSaved = ActionButton("View results", style: "primary");
    readonly Button openMatch = ActionButton("View saved result");
    readonly Button repeatMatch = ActionButton("Rerun with the same cards");
    readonly Button stop = ActionButton("Stop and save");
    readonly Button discard = ActionButton("Stop and discard");
    readonly Button barStatus = ActionButton("");
    readonly List<Button> starts = [];
    readonly ProgressBar progress = new()
    {
        Maximum = 100, Height = 8, MinHeight = 8, CornerRadius = new(4), Foreground = Palette.Accent, Background = Line
    };
    readonly TextBlock editing = Small();
    readonly TextBlock blocked = Small();
    Border result = null!;
    SimulationTarget frozenTarget;

    Button RunButton(string name)
    {
        var button = ActionButton("Run", name, "primary");
        starts.Add(button);
        button.Click += (_, _) =>
        {
            if (!model.CanRun) { ShowProblems(); return; }
            frozenTarget = model.Setup.Target;
            model.StartRun();
            Select(SetupSection.Run);
        };
        return button;
    }

    ulong Preset()
    {
        var target = model.Setup.Target;
        return !customAmount && target.Kind == SimulationTargetKind.MinimumDealerRounds &&
            target.Count is 10_000_000 or 100_000_000 or 1_000_000_000 ? target.Count : 0;
    }

    void ChooseAmount(ulong value)
    {
        if (value != 0)
        {
            model.ClearText(SetupInput.Amount);
            model.Update(s => s with { Target = new(SimulationTargetKind.MinimumDealerRounds, value) });
        }
        customAmount = value == 0; // Last, because the updates above refresh the page with the old amount.
        Changed(SetupChange.Setup);
    }

    Control BuildRun()
    {
        var left = new StackPanel { Spacing = 12 };
        var right = new StackPanel { Spacing = 12 };
        Add(runColumns, left);
        Add(runColumns, right, 1);
        var amount = Card(left, "Amount");
        // Once an amount is custom, typing a preset amount must not close the box.
        refresh.Add(() => customAmount |= Preset() == 0);
        amount.Children.Add(Choice("Amount", new[]
        {
            ("10 million", 10_000_000UL), ("100 million", 100_000_000UL), ("1 billion", 1_000_000_000UL), ("Custom", 0UL)
        }, Preset, ChooseAmount));
        var editor = Editor(SetupInput.Amount, "Custom amount", SetupField.Target);
        var unit = Menu("Unit", 88, new[] { ("rounds", SimulationTargetKind.MinimumDealerRounds), ("shoes", SimulationTargetKind.Shoes) },
            () => model.Setup.Target.Kind, v => model.Update(s => s with { Target = s.Target with { Kind = v } }));
        editor.ColumnDefinitions = new("130,Auto,*");
        Grid.SetColumn(editor.Children[1], 2);
        Add(editor, unit, 1);
        amount.Children.Add(editor);
        var rounds = Small("Rounds dealt.");
        amount.Children.Add(rounds);
        refresh.Add(() => rounds.IsVisible = !(editor.IsVisible = Preset() == 0));

        runAdvanced = Advanced(left, "Advanced run settings");
        Typed(runAdvanced, "Random seed", SetupInput.Seed, SetupField.Seed,
            Small("Running again with the same seed still deals new cards."));
        Typed(runAdvanced, "CPU threads", SetupInput.Workers, SetupField.Workers, Small($"blank = automatic ({model.AutomaticWorkers})"));
        Row(runAdvanced, "Priority", Toggle("Run at low priority", () => model.LowPriority, v => model.LowPriority = v));
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        actions.Children.Add(RunButton("Start simulation"));
        actions.Children.Add(openMatch);
        actions.Children.Add(repeatMatch);
        actions.Children.Add(BuildAddToQueue());
        left.Children.Add(actions);
        left.Children.Add(matchText);
        blocked.Foreground = Loss;
        left.Children.Add(blocked);

        var state = Card(right);
        result = (Border)state.Parent!;
        state.Children.Add(status);
        state.Children.Add(runningScenario);
        AutomationProperties.SetName(progress, "Simulation progress");
        state.Children.Add(progress);
        state.Children.Add(progressText);
        ToolTip.SetTip(speedText, "Speed and CPU use are averages since this run started. CPU use is the app's share of the whole computer.");
        state.Children.Add(speedText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        stop.Click += (_, _) => model.StopAndSave();
        discard.Click += (_, _) => model.CancelAndDiscard();
        discard.Foreground = Loss;
        buttons.Children.Add(stop);
        buttons.Children.Add(discard);
        buttons.Children.Add(openSaved);
        state.Children.Add(buttons);
        state.Children.Add(editing);
        openSaved.Click += (_, _) => OpenSaved();
        openMatch.Click += (_, _) =>
        {
            if (model.Match is { } match)
                OpenResultRequested?.Invoke(match.RunId, match.PlayerIndex, model.CurrentBetLimits, model.CurrentPlayerNames);
        };
        repeatMatch.Click += (_, _) =>
        {
            if (!model.CanRun || model.Match is not { } match) return;
            frozenTarget = match.Target;
            model.RepeatMatch();
        };
        var details = Card(right, "What will run");
        details.Children.Add(description);
        details.Children.Add(PlayerList());
        details.Children.Add(Small("You set bets later, on the Results page."));
        BuildQueue(right);
        return runColumns;
    }

    void OpenSaved()
    {
        if (model.Run.RunId is Guid id) OpenResultRequested?.Invoke(id, model.Run.PlayerIndex, model.ResultBetLimits(id), null);
    }

    static string PhaseLabel(SetupRunPhase phase) => phase switch
    {
        SetupRunPhase.PreparingArchive => "Preparing to save…",
        SetupRunPhase.Stopping => "Stopping…",
        SetupRunPhase.Saving => "Saving…",
        SetupRunPhase.Discarded => "Run discarded",
        SetupRunPhase.Failed => "Run failed",
        _ => phase.ToString()
    };

    static string Duration(TimeSpan time)
    {
        var seconds = (long)time.TotalSeconds;
        return seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min {seconds % 60} s" :
            $"{seconds / 3600:N0} h {seconds % 3600 / 60} min";
    }

    internal static string SpeedLabel(SetupRunPhase phase, SimulationProgress? progress)
    {
        bool active = phase is SetupRunPhase.Running or SetupRunPhase.Stopping;
        if (!active && phase != SetupRunPhase.Saved) return "";
        if (progress is not { DealerRounds: > 0 }) return active ? "Measuring speed…" : "";
        var rate = progress.DealerRoundsPerSecond;
        var speed = (rate >= 1_000_000 ? $"{rate / 1_000_000:0.0} million" : $"{rate:N0}") + " rounds per second";
        if (!active) return $"Took {Duration(progress.Elapsed)} · {speed}";
        var parts = new List<string> { $"{Duration(progress.Elapsed)} elapsed" };
        // A stop request makes the time to the full amount meaningless.
        if (phase == SetupRunPhase.Running && progress.EstimatedRemaining is { } left)
            parts.Add($"about {Duration(TimeSpan.FromSeconds(Math.Ceiling(left.TotalSeconds)))} left");
        parts.Add(speed);
        if (progress.ProcessCpuUsage is { } cpu) parts.Add($"{cpu:P0} CPU");
        return string.Join(" · ", parts);
    }

    void UpdateRun()
    {
        var state = model.Run;
        var active = model.IsRunActive;
        var errors = model.Problems.Count(p => p.Issue.Severity == SetupSeverity.Error);
        foreach (var button in starts)
        {
            button.IsEnabled = model.CanEditQueue;
            button.Opacity = model.CanRun ? 1 : .5;
        }
        blocked.IsVisible = errors > 0;
        blocked.Text = $"{Count((ulong)errors, "error")} to fix before this can run.";
        matchText.IsVisible = openMatch.IsVisible = repeatMatch.IsVisible = model.Match != null && errors == 0;
        matchText.Text = $"You already have a saved result for this setup · {model.Match?.DealerRounds:N0} rounds. " +
            "Run deals new cards. Rerun with the same cards deals that result's cards again.";
        repeatMatch.IsEnabled = model.CanRun;
        result.IsVisible = state.Phase != SetupRunPhase.Idle;
        progress.IsVisible = editing.IsVisible = active;
        editing.Text = model.IsQueueRunning
            ? "You can keep editing. Stopping leaves the waiting scenarios queued."
            : "You can keep editing. Changes won't affect this run.";
        var scenario = model.CurrentScenario;
        var target = scenario?.Target ?? frozenTarget;
        bool shoes = target.Kind == SimulationTargetKind.Shoes;
        ulong done = (shoes ? state.Progress?.Shoes : state.Progress?.DealerRounds) ?? 0;
        progress.Value = target.Count == 0 ? 0 : Math.Min(100, (double)done * 100 / target.Count);
        var finished = done >= target.Count ? "Run finished" : "Stopped early";
        status.Text = state.Phase switch
        {
            SetupRunPhase.Saved => finished,
            SetupRunPhase.Discarded when state.Error != null => "Stopped",
            _ => PhaseLabel(state.Phase)
        };
        if (model.IsQueueRunning)
            status.Text = model.IsStopping && state.Phase != SetupRunPhase.Saving ? "Stopping queue" :
                scenario == null ? "Starting queue" :
                $"Scenario {model.QueuePosition} of {model.QueueTotal} · {status.Text}";
        runningScenario.Text = scenario?.Name;
        runningScenario.IsVisible = scenario != null;
        // Visible from every section, so a run is never out of sight.
        barStatus.IsVisible = active || state.RunId != null;
        barStatus.Content = state.Phase == SetupRunPhase.Saving ? "Saving…" :
            model.IsQueueRunning ? $"Queue · {Math.Floor(progress.Value)}%" :
            active ? $"{PhaseLabel(state.Phase)} {Math.Floor(progress.Value)}%" : $"{finished} · View results";
        AutomationProperties.SetName(barStatus, active ? "Show run progress" : "View results of the latest run");
        var unit = shoes ? "shoe" : "round";
        progressText.Text = state.Phase switch
        {
            SetupRunPhase.Saved => $"{Count(done, unit)} saved.",
            SetupRunPhase.Discarded => state.Error ?? "Nothing was saved.",
            SetupRunPhase.Failed => state.Error,
            _ => $"{progress.Value:0.##}% · {done:N0} of {Count(target.Count, unit)}"
        };
        speedText.Text = SpeedLabel(state.Phase, state.Progress);
        speedText.IsVisible = speedText.Text.Length > 0;
        var saving = state.Phase == SetupRunPhase.Saving;
        discard.IsVisible = active && !model.IsStopping && !saving;
        stop.IsVisible = active && !model.IsStopping && (!saving || model.IsQueueRunning);
        stop.Content = saving ? "Stop queue after save" : "Stop and save";
        AutomationProperties.SetName(stop, (string)stop.Content);
        openSaved.IsVisible = !active && state.Phase == SetupRunPhase.Saved && state.RunId != null;
        UpdateQueue();
    }
}
