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
    async Task WalkthroughOutlook(string fixturePath)
    {
        string log = Path.Combine(root, "outlook-walkthrough.txt");
        File.WriteAllText(log, "");
        void Check(bool passed, string step)
        {
            if (!passed) throw new InvalidOperationException($"{step} | {outlook.Status} | {Notice.Text}");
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
            (outlook.EvaluationCount, outlook.PricingCount, materializedArchiveReads, simulationSubmissions);
        async Task Capture(string name)
        {
            await Task.Delay(120);
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(ClientSize, 1));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(root, name), PngBitmapEncoderOptions.Default);
        }

        Click(ShowOutlook);
        Check(outlook.Display == null && !outlook.Ready && Counters() == (0, 0, 0, 0),
            "Empty Outlook starts without analysis, archive materialization or simulation");
        await Capture("outlook-empty.png");
        var archive = await repo.ImportAsync(Path.GetFullPath(fixturePath));
        await SelectOutlookRun(archive.Run.RunId);
        await WaitForOutlook(() => OutlookHost.IsVisible && outlook.Ready);
        var original = outlook.Display!;
        Check(outlookRun?.Summary.Run.RunId == archive.Run.RunId && original.Header.RunId == archive.Run.RunId &&
            original.Header.Config.Decks == 6 && original.Price.Hands == 5575 && original.Inputs.Ramp.X[23] == 50 &&
            CloseTo(original.Price.Hourly, 53.00448430493273) && CloseTo(original.Price.HourlySd, 325.09422483677014) &&
            Counters() == (1, 1, 1, 0), "Opened the six-deck fixture at +3 $50 with the recorded hourly figures");
        await OutlookStateChecks.VerifyAsync(outlookRun!, original.Inputs);
        Check(true, "Recording and archive state checks passed");
        await Capture("outlook-baseline.png");

        var field = outlookView.WagerEditor(3);
        bool InOutlook(Control control) =>
            control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
            control.TranslatePoint(default, OutlookHost) is { } point &&
            point.X >= 0 && point.Y >= 0 &&
            point.X + control.Bounds.Width <= OutlookHost.Bounds.Width &&
            point.Y + control.Bounds.Height <= OutlookHost.Bounds.Height;
        bool WagerVisible() => InOutlook(field) && field.Parent is StackPanel rung &&
            rung.Children.Last() is TextBlock contribution && InOutlook(contribution);
        Check(WagerVisible(), "The initial outlook shows the +3 wager and its full hourly contribution");

        async Task Edit(TextBox editor, string text, bool wait = true)
        {
            editor.Focus();
            editor.Text = text;
            await Dispatcher.UIThread.InvokeAsync(() => Press(editor, Key.Enter), DispatcherPriority.Background);
            if (wait) await evaluation;
        }
        await Edit(field, "75");
        var edited = outlook.Display!;
        Check(outlook.Ready && edited.Header.RunId == original.Header.RunId && edited.Inputs.Ramp.X[23] == 75 &&
            CloseTo(edited.Price.Hourly, 52.5560538116592) && CloseTo(edited.Price.HourlySd, 343.8237270661986) &&
            edited.Projection?.Endpoint != original.Projection?.Endpoint &&
            CloseTo(edited.Cells.Sum(cell => cell.Contribution ?? 0), edited.Price.Hourly) &&
            field.IsFocused && Counters() == (2, 2, 1, 0),
            "One +3 edit updates the summary, projection and contributions together with focus on the same field");
        await Capture("outlook-edited.png");
        Click(outlookView.UndoButton);
        await evaluation;
        Check(outlook.Ready && outlook.Display?.Inputs.Ramp.X[23] == 50 && outlook.Display.Price.Hourly == original.Price.Hourly,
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
            Check(outlook.Display?.Inputs.Ramp.X[23] == 75 && outlook.Ready,
                "Newer reply publishes while the older reply waits");
        }
        finally
        {
            replyGate = null;
            release.TrySetResult();
        }
        await delayed;
        Check(outlook.Display?.Inputs.Ramp.X[23] == 75 && outlook.Display.Price.Hourly == edited.Price.Hourly,
            "Older reply cannot overwrite the display");

        var beforeInvalid = Counters();
        var lastAccepted = outlook.Display;
        await Edit(field, "");
        Check(!outlook.Ready && ReferenceEquals(outlook.Display, lastAccepted) && field.Text == "" &&
            Counters() == beforeInvalid,
            "A cleared wager keeps one previous display and does not reprice");
        Press(field, Key.Escape);
        await evaluation;
        Check(outlook.Ready && outlook.Display?.Inputs.Ramp.X[23] == 75 && field.Text == "75" && Counters() == beforeInvalid,
            "Escape restores the accepted wager without analytics work");

        var beforeHorizon = Counters();
        foreach (int horizon in new[] { 10, 50, 100, 500 })
        {
            Click(outlookView.HorizonButton(horizon));
            var display = outlook.Display!;
            var endpoint = display.Projection!.Endpoint;
            var terminal = Calculators.Evaluate(display.Price, display.Inputs.Bankroll, horizon,
                display.Inputs.Goal, display.Inputs.TargetRisk, new(Coverage: .90)).OutcomeInterval;
            Check(display.Horizon == horizon && display.Inputs.Hours == original.Inputs.Hours && terminal is { } interval &&
                CloseTo(endpoint.Lower, interval.Lower) && CloseTo(endpoint.Upper, interval.Upper) && Counters() == beforeHorizon,
                $"{horizon}h projection matches the 90% calculator interval with zero analysis, reads or submissions");
        }
        Click(outlookView.HorizonButton(100));
        var fixedProjection = outlook.Display!.Projection;
        var beforeBankroll = Counters();
        await Edit(outlookView.BankrollEditor, "20000");
        Check(outlook.Ready && outlook.Display?.Inputs.Bankroll == 20000 && outlook.Display.Calculators.Ruin != edited.Calculators.Ruin &&
            outlook.Display.Projection!.Points.SequenceEqual(fixedProjection!.Points) && materializedArchiveReads == beforeBankroll.Reads &&
            outlook.PricingCount == beforeBankroll.Prices && simulationSubmissions == 0,
            "Bankroll refreshes modeled ruin and keeps the fixed-wager projection and price");
        await Edit(outlookView.PaceEditor, "125");
        Check(outlook.Ready && outlook.Display?.Inputs.HandsPerHour == 125 &&
            CloseTo(outlook.Display.Price.Hourly, edited.Price.Hourly * 1.25) &&
            CloseTo(outlook.Display.Cells.Sum(cell => cell.Contribution ?? 0), outlook.Display.Price.Hourly) &&
            materializedArchiveReads == beforeBankroll.Reads && simulationSubmissions == 0,
            "Pace updates the summary, chart and contributions from the same stored observations");
        await Edit(outlookView.BankrollEditor, "10000");
        await Edit(outlookView.PaceEditor, "100");

        var beforeNavigation = Counters();
        Click(ShowGameSetup);
        Check(GameSetupHost.IsVisible && !OutlookHost.IsVisible, "Game setup opens an empty page");
        Click(ShowOutlook);
        Check(OutlookHost.IsVisible && outlook.Ready && Counters() == beforeNavigation && outlookRun?.Summary.Run.RunId == original.Header.RunId,
            "Returning to Outlook preserves the selection and runs no analysis");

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
        Check(Counters() == beforeResize && field.IsFocused && outlook.Display!.Inputs.Ramp.X[23] == 75,
            $"Resize preserves the selected wager with zero work. Dispatcher callbacks max {gaps.Max():F1} ms (not presentation timing)");
        await Capture("outlook-compact.png");
        Check(field.IsFocused && WagerVisible(),
            "The compact outlook keeps the focused +3 wager and its full hourly contribution in view");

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
        Check(outlook.Ready && outlook.Display?.Inputs.Ramp.X[23] == 75 &&
            Counters() == (beforeResize.Evaluations + 20, beforeResize.Prices + 20, beforeResize.Reads, 0),
            "Twenty warmed commits each reprice once and issue zero archive reads or submissions");

        var final = Counters();
        File.AppendAllText(log, $"Evaluations {final.Evaluations}, repricings {final.Prices}, materialized archive reads {final.Reads}, simulation submissions {final.Submissions}{Environment.NewLine}");
        Check(true, "PASS");
    }

    static async Task WaitForOutlook(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
