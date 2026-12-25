using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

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
        static void Press(Control field, Key key) => field.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key
        });
        static bool CloseTo(double a, double b) => Math.Abs(a - b) < 1e-9 * Math.Max(1, Math.Abs(b));
        var archive = await repo.ImportAsync(Path.GetFullPath(fixturePath));
        await SelectResultsRun(archive.Run.RunId);
        await WaitForResults(() => ResultsHost.IsVisible && results.Ready);
        var original = results.Display!;
        Check(resultsRun?.Header.RunId == archive.Run.RunId && original.Header.RunId == archive.Run.RunId &&
            original.Header.Config.Decks == 6 && original.Price.Hands == 5575 && original.Inputs.Ramp.X[23] == 50 &&
            CloseTo(original.Price.Hourly, 53.00448430493273) && CloseTo(original.Price.HourlySd, 325.09422483677014) &&
            archiveReads == 1, "Opened the fixture with the recorded hourly figures");
        await ResultsStateChecks.VerifyAsync(await repo.OpenAsync(archive.Run.RunId), resultsRun!, original.Inputs);
        await CapturePage("results", compact: true);
        var plot = resultsView.GetVisualDescendants().OfType<ResultsPlot>().Single();
        plot.Focus(NavigationMethod.Tab);
        Press(plot, Key.End);
        var end = original.Projection!.Endpoint;
        Check(AutomationProperties.GetName(plot) == $"{original.Horizon} hours. Good luck (95th percentile) {ResultsMoney.Format(end.Upper, 0)}. " +
            $"Expected {ResultsMoney.Format(end.Expected, 0)}. Bad luck (5th percentile) {ResultsMoney.Format(end.Lower, 0)}.",
            "The last point of the graph reads the same as the values under it");
        await CapturePage("results-hover", compact: true);
        Press(plot, Key.Escape);
        Check(AutomationProperties.GetName(plot)?.StartsWith("Profit over ") == true, "Escape hides the graph's values");
        resultsView.MoreFigures.IsExpanded = resultsView.Breakdown.IsExpanded = true;
        UpdateLayout();
        resultsView.MoreFigures.BringIntoView();
        await CapturePage("results-details", compact: true);
        bool dark = Palette.Dark;
        Palette.Apply(true);
        await CapturePage("results-details-dark");
        Palette.Apply(dark);

        var field = resultsView.WagerEditor(3);
        async Task Edit(TextBox editor, string text, bool wait = true)
        {
            editor.Focus();
            editor.Text = text;
            await Dispatcher.UIThread.InvokeAsync(() => Press(editor, Key.Enter), DispatcherPriority.Background);
            if (wait) await evaluation;
        }
        double cards = resultsView.BetCard.Bounds.Y;
        // Type without pressing Enter, stopping once after the point.
        field.Focus();
        var typed = "70" + System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        field.Text = typed;
        await WaitForResults(() => results.Ready && results.Display!.Inputs.Ramp.X[23] == 70);
        Check(field.Text == typed && resultsView.ChangedFigures.Count > 0 && resultsView.Note?.StartsWith($"Hourly win {ResultsMoney.Format(original.Price.Hourly)} → ") == true,
            "Pausing updates and marks the figures without touching the typed text");
        await CapturePage("results-edited", compact: true);
        field.Text = "75";
        UpdateLayout();
        Check(resultsView.BetCard.Bounds.Y == cards, "Typing does not move the page");
        await WaitForResults(() => results.Ready && results.Display!.Inputs.Ramp.X[23] == 75);
        UpdateLayout();
        Check(resultsView.BetCard.Bounds.Y == cards, "New figures do not move the page");
        Press(field, Key.Escape);
        await evaluation;
        Check(field.Text == "50" && results.Display!.Price.Hourly == original.Price.Hourly && !CanUndoResults,
            "Escape returns to the bet from before the edit");
        field.Text = "7";
        await WaitForResults(() => results.Ready && results.Display!.Inputs.Ramp.X[23] == 7);
        await Edit(field, "75");
        var edited = results.Display!;
        Check(results.Ready && edited.Header.RunId == original.Header.RunId && edited.Inputs.Ramp.X[23] == 75 &&
            CloseTo(edited.Price.Hourly, 52.5560538116592) && CloseTo(edited.Price.HourlySd, 343.8237270661986) &&
            edited.Price.Hourly != original.Price.Hourly, "Changing the wager reprices the result");
        Click(resultsView.UndoButton);
        await evaluation;
        Check(results.Ready && results.Display?.Inputs.Ramp.X[23] == 50 && results.Display.Price.Hourly == original.Price.Hourly && !CanUndoResults,
            "One undo restores the $50 wager and original figures");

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

        await SelectResultsRun(archive.Run.RunId, setupLimits: new(25m, 60m));
        var bounded = results.Display!;
        Check(results.Ready && bounded.Inputs.Ramp.X[20] == 25m && bounded.Inputs.Ramp.X[23] == 50m &&
            bounded.Inputs.Ramp.X[25] == 60m, "Table limits adjust the example bets");
        await Edit(field, "24");
        UpdateLayout();
        Check(results.GetError(23) != null && resultsView.Note == results.GetError(23) && field.Text == "24" &&
            results.Display!.Inputs.Ramp.X[23] == 50m && results.Display.Price.Hourly == bounded.Price.Hourly &&
            resultsView.BetCard.Bounds.Y == cards, "A bet below the table minimum is marked and keeps the previous figures");
        await CapturePage("results-rejected", compact: true);
        await Edit(resultsView.BankrollEditor, "20000");
        Check(results.Display!.Bankroll == 20000 && results.GetError(23) != null && resultsView.Note?.StartsWith("Risk of ruin") == true, "A rejected bet does not hold up other fields");

        Check(true, "PASS");
    }

    static async Task WaitForResults(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
