using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughResults(string fixturePath)
    {
        string log = Path.Combine(root, "results-walkthrough.txt");
        File.WriteAllText(log, "");
        void Check(bool passed, string step)
        {
            if (!passed) throw new InvalidOperationException($"{step} | {results.Status} | {Notice.Text}");
            File.AppendAllText(log, step + Environment.NewLine);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Press(TextBox field, Key key) => field.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key
        });
        static bool CloseTo(double a, double b) => Math.Abs(a - b) < 1e-9 * Math.Max(1, Math.Abs(b));
        (int Evaluations, int Prices, int Reads, int Submissions) Counters() =>
            (results.EvaluationCount, results.PricingCount, archiveReads, simulationSubmissions);
        async Task Capture(string name)
        {
            await Task.Delay(120);
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(ClientSize, 1));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(root, name), PngBitmapEncoderOptions.Default);
        }

        Click(ShowResults);
        Check(results.Display == null && !results.Ready && Counters() == (0, 0, 0, 0),
            "Empty Results starts without analysis, archive materialization or simulation");
        await Capture("results-empty.png");
        var archive = await repo.ImportAsync(Path.GetFullPath(fixturePath));
        await SelectResultsRun(archive.Run.RunId);
        await WaitForResults(() => ResultsHost.IsVisible && results.Ready);
        var original = results.Display!;
        Check(resultsRun?.Header.RunId == archive.Run.RunId && original.Header.RunId == archive.Run.RunId &&
            original.Header.Config.Decks == 6 && original.Price.Hands == 5575 && original.Inputs.Ramp.X[23] == 50 &&
            CloseTo(original.Price.Hourly, 53.00448430493273) && CloseTo(original.Price.HourlySd, 325.09422483677014) &&
            Counters() == (1, 1, 1, 0), "Opened the six-deck fixture at +3 $50 with the recorded hourly figures");
        await ResultsStateChecks.VerifyAsync(await repo.OpenAsync(archive.Run.RunId), resultsRun!, original.Inputs);
        Check(true, "Recording and archive state checks passed");
        await Capture("results-baseline.png");

        // Render a losing repricing without altering the walkthrough's accepted editor state.
        var losingRamp = original.Inputs.Ramp with { X = new decimal[41] };
        losingRamp.X[23] = original.Inputs.Ramp.X[23];
        var losingVm = new ResultsViewModel();
        await losingVm.EvaluateAsync(resultsRun!, original.Inputs with { Ramp = losingRamp }, [], new bool[41], default);
        var losingDisplay = losingVm.Display!;
        Check(losingDisplay.Price.Hourly < 0 && losingDisplay.Price.Edge < 0,
            $"Losing repricing: hourly {losingDisplay.Price.Hourly:R}, edge {losingDisplay.Price.Edge:R}, projected {losingDisplay.Projection!.Endpoint.Expected:R}");
        resultsView.Update(losingDisplay, "", true, false, false, false, _ => null);
        await Capture("results-losing.png");
        RefreshResults();

        var field = resultsView.WagerEditor(3);
        bool InResults(Control control) =>
            control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
            control.TranslatePoint(default, ResultsHost) is { } point &&
            point.X >= 0 && point.Y >= 0 &&
            point.X + control.Bounds.Width <= ResultsHost.Bounds.Width &&
            point.Y + control.Bounds.Height <= ResultsHost.Bounds.Height;
        bool WagerVisible() => InResults(field) && field.Parent is StackPanel rung &&
            rung.Children.Last() is TextBlock contribution && InResults(contribution);
        Check(WagerVisible(), "The initial Results page shows the +3 wager and its full hourly contribution");

        async Task Edit(TextBox editor, string text, bool wait = true)
        {
            editor.Focus();
            editor.Text = text;
            await Dispatcher.UIThread.InvokeAsync(() => Press(editor, Key.Enter), DispatcherPriority.Background);
            if (wait) await evaluation;
        }
        await Edit(field, "75");
        var edited = results.Display!;
        Check(results.Ready && edited.Header.RunId == original.Header.RunId && edited.Inputs.Ramp.X[23] == 75 &&
            CloseTo(edited.Price.Hourly, 52.5560538116592) && CloseTo(edited.Price.HourlySd, 343.8237270661986) &&
            edited.Projection?.Endpoint != original.Projection?.Endpoint &&
            CloseTo(edited.Cells.Sum(cell => cell.Contribution ?? 0), edited.Price.Hourly) &&
            field.IsFocused && Counters() == (2, 2, 1, 0),
            "One +3 edit updates the summary, projection and contributions together with focus on the same field");
        await Capture("results-edited.png");
        Click(resultsView.UndoButton);
        await evaluation;
        Check(results.Ready && results.Display?.Inputs.Ramp.X[23] == 50 && results.Display.Price.Hourly == original.Price.Hourly,
            "Undo restores the $50 wager and original figures");

        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        replyGate = () => { arrived.SetResult(); return release.Task; };
        await Edit(field, "60", false);
        var delayed = evaluation;
        try
        {
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
            replyGate = null;
            await Edit(field, "75");
            Check(results.Display?.Inputs.Ramp.X[23] == 75 && results.Ready,
                "Newer reply publishes while the older reply waits");
        }
        finally
        {
            replyGate = null;
            release.TrySetResult();
        }
        await delayed;
        Check(results.Display?.Inputs.Ramp.X[23] == 75 && results.Display.Price.Hourly == edited.Price.Hourly,
            "Older reply cannot overwrite the display");

        var beforeInvalid = Counters();
        var lastAccepted = results.Display;
        await Edit(field, "");
        Check(!results.Ready && ReferenceEquals(results.Display, lastAccepted) && field.Text == "" &&
            Counters() == beforeInvalid,
            "A cleared wager keeps one previous display and does not reprice");
        Press(field, Key.Escape);
        await evaluation;
        Check(results.Ready && results.Display?.Inputs.Ramp.X[23] == 75 && field.Text == "75" && Counters() == beforeInvalid,
            "Escape restores the accepted wager without analytics work");

        var beforeHorizon = Counters();
        foreach (int horizon in new[] { 10, 50, 100, 500 })
        {
            Click(resultsView.HorizonButton(horizon));
            var display = results.Display!;
            var endpoint = display.Projection!.Endpoint;
            var terminal = Calculators.Evaluate(display.Price, display.Inputs.Bankroll, horizon,
                display.Inputs.Goal, display.Inputs.TargetRisk, new(Coverage: .90)).OutcomeInterval;
            Check(display.Horizon == horizon && display.Inputs.Hours == original.Inputs.Hours && terminal is { } interval &&
                CloseTo(endpoint.Lower, interval.Lower) && CloseTo(endpoint.Upper, interval.Upper) && Counters() == beforeHorizon,
                $"{horizon}h projection matches the 90% calculator interval with zero analysis, reads or submissions");
        }
        Click(resultsView.HorizonButton(100));
        var fixedProjection = results.Display!.Projection;
        var beforeBankroll = Counters();
        await Edit(resultsView.BankrollEditor, "20000");
        Check(results.Ready && results.Display?.Inputs.Bankroll == 20000 && results.Display.Calculators.Ruin != edited.Calculators.Ruin &&
            results.Display.Projection!.Points.SequenceEqual(fixedProjection!.Points) && archiveReads == beforeBankroll.Reads &&
            results.PricingCount == beforeBankroll.Prices && simulationSubmissions == 0,
            "Bankroll refreshes modeled ruin and keeps the fixed-wager projection and price");
        await Edit(resultsView.PaceEditor, "125");
        Check(results.Ready && results.Display?.Inputs.HandsPerHour == 125 &&
            CloseTo(results.Display.Price.Hourly, edited.Price.Hourly * 1.25) &&
            CloseTo(results.Display.Cells.Sum(cell => cell.Contribution ?? 0), results.Display.Price.Hourly) &&
            archiveReads == beforeBankroll.Reads && simulationSubmissions == 0,
            "Pace updates the summary, chart and contributions from the same stored observations");
        await Edit(resultsView.BankrollEditor, "10000");
        await Edit(resultsView.PaceEditor, "100");

        var beforeNavigation = Counters();
        Click(ShowGameSetup);
        Check(GameSetupHost.IsVisible && !ResultsHost.IsVisible, "Game setup opens an empty page");
        Click(ShowResults);
        Check(ResultsHost.IsVisible && results.Ready && Counters() == beforeNavigation && resultsRun?.Header.RunId == original.Header.RunId,
            "Returning to Results preserves the selection and runs no analysis");

        field.Focus();
        var beforeResize = Counters();
        var gaps = new List<double>();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 12; i++)
        {
            Width = i % 2 == 0 ? 1210 : 1010;
            Height = i % 2 == 0 ? 830 : 680;
            await Task.Delay(16);
            gaps.Add(clock.Elapsed.TotalMilliseconds);
            clock.Restart();
        }
        Check(Counters() == beforeResize && field.IsFocused && results.Display!.Inputs.Ramp.X[23] == 75,
            $"Resize preserves the selected wager with zero work. Dispatcher callbacks max {gaps.Max():F1} ms (not presentation timing)");
        await Capture("results-compact.png");
        Check(field.IsFocused && WagerVisible(),
            "The compact Results page keeps the focused +3 wager and its full hourly contribution in view");

        var inputTimes = new List<double>();
        var commitTimes = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            clock.Restart();
            field.Text = i % 2 == 0 ? "50" : "75";
            inputTimes.Add(clock.Elapsed.TotalMilliseconds);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                clock.Restart();
                Press(field, Key.Enter);
            }, DispatcherPriority.Background);
            await evaluation;
            commitTimes.Add(clock.Elapsed.TotalMilliseconds);
        }
        static double P95(List<double> values) => values.Order().ElementAt((int)Math.Ceiling(.95 * values.Count) - 1);
        File.AppendAllText(log, FormattableString.Invariant(
            $"Warmed wager input setter p95 {P95(inputTimes):F2} ms, commit to updated controls p95 {P95(commitTimes):F2} ms. Presentation timing unmeasured.{Environment.NewLine}"));
        Check(results.Ready && results.Display?.Inputs.Ramp.X[23] == 75 &&
            Counters() == (beforeResize.Evaluations + 20, beforeResize.Prices + 20, beforeResize.Reads, 0),
            "Twenty warmed commits each reprice once and issue zero archive reads or submissions");

        var limits = new TableBetLimits(25m, 60m);
        await SelectResultsRun(archive.Run.RunId, setupLimits: limits);
        var bounded = results.Display!;
        Check(results.Ready && bounded.BetLimits == limits &&
            bounded.Inputs.Ramp.X[20] == 25m && bounded.Inputs.Ramp.X[23] == 50m && bounded.Inputs.Ramp.X[25] == 60m,
            "Opening Results with table limits adjusts the example bets");
        await Capture("results-bet-limits.png");
        var beforeBounds = Counters();
        await Edit(field, "24");
        Check(!results.Ready && results.Status == "The table minimum is $25." &&
            ReferenceEquals(results.Display, bounded), "A bet below the table minimum keeps the previous accepted figures");
        await Edit(field, "61");
        Check(!results.Ready && results.Status == "The table maximum is $60." &&
            ReferenceEquals(results.Display, bounded) && Counters() == beforeBounds,
            "A bet above the table maximum keeps the previous figures with no pricing or reads");
        Press(field, Key.Escape);
        await evaluation;
        Check(results.Ready && field.Text == "50" && Counters() == beforeBounds,
            "Escape restores the previous in-range bet without analytics work");
        await Edit(field, "60");
        Check(results.Ready && results.Display?.Inputs.Ramp.X[23] == 60m &&
            Counters() == (beforeBounds.Evaluations + 1, beforeBounds.Prices + 1, beforeBounds.Reads, 0),
            "A bet at the maximum reprices the existing sample once");
        Click(resultsView.UndoButton);
        await evaluation;
        Check(results.Ready && results.Display?.Inputs.Ramp.X[23] == 50m, "Undo restores the bounded example bet");

        var final = Counters();
        File.AppendAllText(log, $"Evaluations {final.Evaluations}, repricings {final.Prices}, archive reads {final.Reads}, simulation submissions {final.Submissions}{Environment.NewLine}");
        Check(true, "PASS");
    }

    static async Task WaitForResults(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
