using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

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
        resultsView.MoreFigures.IsExpanded = resultsView.Breakdown.IsExpanded = true;
        UpdateLayout();
        resultsView.MoreFigures.BringIntoView();
        await CapturePage("results-details", compact: true);
        Palette.Apply(true);
        await CapturePage("results-details-dark");
        Palette.Apply(false);

        var field = resultsView.WagerEditor(3);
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
            edited.Price.Hourly != original.Price.Hourly, "Changing the wager reprices the result");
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

        await SelectResultsRun(archive.Run.RunId, setupLimits: new(25m, 60m));
        var bounded = results.Display!;
        Check(results.Ready && bounded.Inputs.Ramp.X[20] == 25m && bounded.Inputs.Ramp.X[23] == 50m &&
            bounded.Inputs.Ramp.X[25] == 60m, "Table limits adjust the example bets");
        await Edit(field, "24");
        Check(!results.Ready && results.Status == "The table minimum is $25." && ReferenceEquals(results.Display, bounded),
            "A bet below the table minimum keeps the previous figures");

        Check(true, "PASS");
    }

    static async Task WaitForResults(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }
}
