using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughQueue()
    {
        var log = Path.Combine(root, "queue-walkthrough.txt");
        File.WriteAllText(log, "");
        void Check(bool ok, string message)
        {
            File.AppendAllText(log, (ok ? "ok   " : "FAIL ") + message + Environment.NewLine);
            if (!ok) throw new InvalidOperationException(message);
        }

        async Task Both(string state)
        {
            foreach (var (width, height) in new[] { (1210, 830), (1010, 680) })
            {
                Width = width;
                Height = height;
                await WaitForResults(() => Math.Abs(ClientSize.Width - width) < 1 && Math.Abs(ClientSize.Height - height) < 1);
                UpdateLayout();
                if (ElementComposition.GetElementVisual(this)?.Compositor is { } compositor)
                    await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TimeSpan.FromSeconds(20));
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
                bitmap.Render(this);
                bitmap.Save(Path.Combine(root, $"{width}x{height}-queue-{state}.png"), PngBitmapEncoderOptions.Default);
            }
        }

        async Task Add(SimulationTarget target)
        {
            setup.Update(s => s with { Target = target });
            ClickSetup(this, "Add to queue");
            await setup.QueueEditFinished;
        }

        if (!GameSetupHost.IsVisible) ClickSetup(this, "Game setup");
        ClickSetup(this, "Run");
        await Both("empty");
        setup.SetText(SetupInput.Workers, "oops");
        Check(!await setup.AddToQueueAsync("Invalid") && setup.Queue.IsEmpty, "Invalid input blocks adding to the queue");
        setup.SetText(SetupInput.Workers, "1");

        var longRun = new SimulationTarget(SimulationTargetKind.MinimumDealerRounds, 100_000_000);
        var shortRun = new SimulationTarget(SimulationTargetKind.Shoes, 2);
        await Add(longRun);
        setup.Update(s => s with { Game = s.Game with { HitSoft17 = true } });
        await Add(shortRun);
        setup.Update(s => s with { Game = s.Game with { HitSoft17 = false }, TableMinimum = 25m, TableMaximum = 60m });
        await Add(shortRun);
        await Add(shortRun);
        ClickSetup(this, "Remove queued scenario 4");
        await setup.QueueEditFinished;
        setup.Update(s => s with { TableMinimum = 35m, TableMaximum = null });
        Check(setup.Queue.Count == 3 && setup.Queue[1].Config.HitSoft17 && !setup.Setup.Game.HitSoft17,
            "Three queued scenarios after removal, with their original rules");
        await Both("several");

        var blocked = setup.Queue[1];
        await repo.RunAndSaveAsync(new("occupied-stream", blocked.Config, blocked.Seed + 1,
            blocked.FirstStream!.Value, shortRun), new(WorkerCount: 1, ShoesPerBatch: 1), Guid.NewGuid());
        ClickSetup(this, "Run queue");
        await WaitForResults(() => setup.Run.Progress?.Shoes > 0);
        Check(!Find<Button>(this, "Run simulation").IsEffectivelyEnabled, "Normal run is disabled during the queue");
        await Both("running");
        ClickSetup(this, "Stop and discard");
        await setup.RunFinished;
        Check(setup.Run.Phase == SetupRunPhase.Discarded && setup.Queue.Count == 2 && setup.Queue[0].Id == blocked.Id,
            "Discard removes the current scenario and leaves the rest queued");
        ClickSetup(this, "Run queue");
        await setup.RunFinished;
        Check(setup.Run.Phase == SetupRunPhase.Saved && setup.Queue.Single().LastError?.Contains("overlaps") == true,
            "The failed scenario shows its reason and the next scenario saves");
        await Both("one-failed");
        var reads = archiveReads;
        ClickSetup(this, "View results");
        await WaitForResults(() => archiveReads > reads && results.Ready);
        Check(ResultsHost.IsVisible && results.Display?.BetLimits == new TableBetLimits(25m, 60m) &&
            results.Display.Inputs.Ramp.X[20] == 25m && results.Display.Inputs.Ramp.X[25] == 60m,
            "A queued result opens with the limits it was queued with");
        await using (var restored = new SetupViewModel(repo, root))
            Check(restored.Queue.Single().LastError == setup.Queue.Single().LastError,
                "Restart preserves the failed scenario and its reason");

        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            throw new InvalidOperationException("The walkthrough needs the desktop application.");
        foreach (bool save in new[] { true, false })
        {
            var folder = Path.Combine(root, save ? "close-save" : "close-discard");
            var window = new Workbench(folder);
            window.Show();
            window.setup.SetText(SetupInput.Workers, "1");
            window.setup.Update(s => s with { Target = longRun });
            await window.setup.AddToQueueAsync("Current scenario");
            window.setup.Update(s => s with { Target = shortRun });
            await window.setup.AddToQueueAsync("Waiting scenario");
            window.setup.StartQueue();
            await WaitForResults(() => window.setup.Run.Progress?.Shoes > 0);
            async Task Choose(string choice)
            {
                window.Close();
                await WaitForResults(() => lifetime.Windows.Any(w => w.Owner == window));
                var dialog = lifetime.Windows.Single(w => w.Owner == window);
                Check(dialog.Title == "Queue running", "Closing during the queue asks about the current scenario");
                ClickSetup(dialog, choice);
            }
            if (save)
            {
                await Choose("Keep running");
                await WaitForResults(() => !window.closePending);
                Check(window.IsVisible && window.setup.IsQueueRunning, "Keep running returns to the active queue");
            }
            await Choose(save ? "Stop and save" : "Stop and discard");
            await WaitForResults(() => window.closeReady && !window.IsVisible);
            await using var restored = new SetupViewModel(new RunRepository(Path.Combine(folder, "runs")), folder);
            var catalog = await window.repo.FindAsync();
            Check(restored.Queue.Single().Name == "Waiting scenario" &&
                (save ? catalog.Single().Summary.Run.Reason == "SavedEarly" : catalog.Count == 0),
                save ? "Close saves a partial result and preserves the waiting scenario" :
                    "Close discards the current scenario and preserves the waiting scenario");
        }
        Check(true, "PASS");
    }
}
