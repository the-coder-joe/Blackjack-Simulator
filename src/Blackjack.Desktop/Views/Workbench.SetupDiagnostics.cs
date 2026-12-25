using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    static T Find<T>(Window window, string name) where T : Control
    {
        window.UpdateLayout();
        return window.GetVisualDescendants().OfType<T>().FirstOrDefault(c =>
            c.IsEffectivelyVisible && AutomationProperties.GetName(c) == name)
            ?? throw new InvalidOperationException($"Missing visible {typeof(T).Name}: {name}");
    }

    static void InvokeButton(Button button)
    {
        if (!button.IsEffectivelyEnabled) throw new InvalidOperationException($"Disabled: {AutomationProperties.GetName(button)}");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void ClickSetup(Window window, string name)
    {
        InvokeButton(Find<Button>(window, name));
        window.UpdateLayout();
    }

    static IClassicDesktopStyleApplicationLifetime SetupVerificationLifetime() =>
        Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime
            ? lifetime : throw new InvalidOperationException("Setup verification requires the desktop lifetime.");

    void CheckSetup(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        File.AppendAllText(Path.Combine(root, "setup-walkthrough.txt"), message + Environment.NewLine);
    }

    async Task CapturePage(string name, bool compact = false)
    {
        async Task Capture(int width, int height)
        {
            Width = width;
            Height = height;
            await WaitForResults(() => Math.Abs(ClientSize.Width - width) < 1 && Math.Abs(ClientSize.Height - height) < 1);
            UpdateLayout();
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
            bitmap.Render(this);
            bitmap.Save(Path.Combine(root, $"{width}x{height}-{name}.png"), PngBitmapEncoderOptions.Default);
        }
        await Capture(1210, 830);
        if (compact) await Capture(1010, 680);
    }

    async Task WalkthroughSetup()
    {
        File.WriteAllText(Path.Combine(root, "setup-walkthrough.txt"), "");
        void Click(string name) => ClickSetup(this, name);
        void Type(string name, string text) => Find<TextBox>(this, name).Text = text;

        await SetupStateChecks.RunAsync(Path.Combine(root, "state-checks"));
        var unreadable = Palette.UnreadablePair();
        CheckSetup(unreadable == null, $"Text stays readable on every felt, in light and dark {unreadable}".TrimEnd());
        CheckSetup(Palette.Felts.Skip(2).All(felt => felt.Colors.Keys.ToHashSet().SetEquals(Palette.Felts[1].Colors.Keys)), "Every felt sets the same colors");
        var (startedDark, startedFelt) = (Palette.Dark, Palette.Felt);
        var otherFelt = Palette.Felts.First(felt => felt != startedFelt);
        Palette.Apply(!startedDark, otherFelt);
        Palette.Save(root);
        Palette.Apply(startedDark, startedFelt);
        Palette.Load(root);
        CheckSetup(Palette.Dark != startedDark && Palette.Felt == otherFelt, "The chosen theme and felt are remembered");
        Palette.Apply(startedDark, startedFelt);
        await WalkthroughPlayers();
        Click("Table");
        await CapturePage("table", compact: true);
        Type("Minimum bet $", "25");
        Type("Maximum bet $", "60");
        Type("Cards behind the cut card", "999");
        CheckSetup(!setup.CanRun && setup.InputError(SetupInput.Cut) != null, "Invalid cut blocks Run");
        Click("Run simulation");
        var problem = setup.Problems[0].Issue.Message;
        await WaitForResults(() => this.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetName(b) == problem));
        CheckSetup(setup.Run.Phase == SetupRunPhase.Idle, "Run opens problems without starting");
        Click(problem);
        Type("Cards behind the cut card", "78");
        Click("Run");
        Click("Advanced run settings");
        Type("CPU threads", "1");
        Type("Random seed", "99");
        Click("Advanced run settings");
        Click("Amount: Custom");
        Type("Custom amount", "50000");
        await CapturePage("run", compact: true);

        var first = setup.Setup.Players[0];
        var second = first with { Id = Guid.NewGuid(), Name = "Morgan" };
        setup.Update(s => s with
        {
            Players = [first, second], Seats = [new(1, first.Id), new(2, second.Id)], FocalPlayerId = second.Id
        });
        Click("Start simulation");
        CheckSetup(setup.Run is { Phase: SetupRunPhase.Running, PlayerIndex: 1 }, "Run starts with second player");
        Click("Table");
        Click("Dealer on soft 17: Hits");
        Click("Run");
        await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
        CheckSetup(setup.Run.Phase == SetupRunPhase.Saved, $"Small run saved. {setup.Run.Error}");
        var id = setup.Run.RunId!.Value;
        var saved = (await repo.OpenAsync(id)).Summary.Run;
        CheckSetup(!saved.Config.HitSoft17 && setup.Setup.Game.HitSoft17 && saved.Target.Count == 50000,
            "The archive keeps the original rules after a live edit");
        Click("View results");
        await WaitForResults(() => results.Ready && ResultsHost.IsVisible);
        CheckSetup(resultsRun?.Header.RunId == id && resultsInputs?.PlayerId == saved.Players.Single(p => p.Coverage.Player == 1).PlayerId &&
            results.Display?.BetLimits == new TableBetLimits(25m, 60m),
            "Results selects the saved archive, second player and table limits");
        var shown = results.Display!;
        int other = resultsView.PlayerChoice.SelectedIndex == 0 ? 1 : 0, original = 1 - other;
        CheckSetup(resultsView.PlayerChoice.ItemsSource is string[] names &&
            names[original] == second.Name && names[other] == first.Name,
            "The Results dropdown shows the names of the recorded players");
        resultsView.BankrollEditor.Text = "20000";
        resultsView.WagerEditor(3).Text = "55";
        CommitResultsDrafts();
        await evaluation;
        resultsView.PlayerChoice.SelectedIndex = other;
        await evaluation;
        CheckSetup(results.Ready && results.Display!.PlayerId != shown.PlayerId && results.Display.Bankroll == 20000 &&
            results.Display.Inputs.Ramp.X[23] == 50, "Another player keeps the bankroll and has their own bets");
        await CapturePage("results-other-player");
        resultsView.PlayerChoice.SelectedIndex = original;
        await evaluation;
        CheckSetup(results.Ready && results.Display!.PlayerId == shown.PlayerId && results.Display.Inputs.Ramp.X[23] == 55 &&
            CanUndoResults, "Returning to a player restores their bets and undo");
        await CapturePage("results");
        Click("Game setup");
        Click("Run");
        Click("Amount: 100 million");
        foreach (var save in new[] { true, false })
        {
            var before = (await repo.FindAsync()).Count;
            Click("Run simulation");
            await WaitForResults(() => setup.Run.Progress?.Shoes > 0);
            Click(save ? "Stop and save" : "Stop and discard");
            await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
            var catalog = await repo.FindAsync();
            CheckSetup(save ? setup.Run.Phase == SetupRunPhase.Saved && catalog.Count == before + 1 &&
                catalog.Any(r => r.Summary.Run.RunId == setup.Run.RunId && r.Summary.Run.Reason == "SavedEarly")
                : setup.Run.Phase == SetupRunPhase.Discarded && catalog.Count == before,
                save ? "Stop and save publishes a partial archive" : "Cancel and discard publishes nothing");
        }

        await setup.SaveNowAsync();
        var window = new Workbench(root);
        window.Show();
        ClickSetup(window, "Game setup");
        ClickSetup(window, "Run");
        CheckSetup(window.setup.Setup.FocalPlayerId == second.Id && window.setup.Setup.Game.HitSoft17 &&
            window.setup.Text(SetupInput.Seed) == "99", "Reopening restores the setup");
        ClickSetup(window, "Run simulation");
        await WaitForResults(() => window.setup.Run.Progress?.Shoes > 0);
        var lifetime = SetupVerificationLifetime();
        window.Close();
        await WaitForResults(() => lifetime.Windows.Any(w => w.Owner == window));
        ClickSetup(lifetime.Windows.Single(w => w.Owner == window), "Stop and discard");
        await WaitForResults(() => !window.IsVisible);
        CheckSetup(window.closeReady && window.setup.RunFinished.IsCompleted && window.setup.Run.Phase == SetupRunPhase.Discarded,
            "Closing waits for discard");

        await WalkthroughRunLock();
        var queued = new Workbench(Path.Combine(root, "queue"));
        queued.Show();
        await queued.WalkthroughQueue();
        queued.Close();
        await WaitForResults(() => !queued.IsVisible);
        await WalkthroughStrategy();
        await WalkthroughCount();
        CheckSetup(true, "Setup walkthrough passed");
    }

    async Task WalkthroughRunLock()
    {
        var lifetime = SetupVerificationLifetime();
        var scratch = Path.Combine(root, $"run-lock-{Guid.NewGuid():N}");
        var promptTimeout = TimeSpan.FromSeconds(3);
        foreach (bool warm in new[] { false, true })
        {
            var name = warm ? "warm" : "cold";
            using var coldWriter = warm ? null : HoldWriter(name);
            var (window, repository) = OpenWindow(name);
            if (warm) await repository.FindAsync();
            using var warmWriter = warm ? HoldWriter(name) : null;
            window.setup.StartRun();
            if (warm) await WaitForResults(() => window.setup.Run.Phase == SetupRunPhase.PreparingArchive);
            window.Close();
            await WaitForResults(() => lifetime.Windows.Any(w => w.Owner == window));
            ClickSetup(lifetime.Windows.Single(w => w.Owner == window), "Stop and discard");
            await window.setup.RunFinished.WaitAsync(promptTimeout);
            await WaitForResults(() => !window.IsVisible);
            CheckSetup(window.closeReady && window.setup.Run.Phase == SetupRunPhase.Discarded &&
                !Directory.EnumerateFiles(Runs(name), "*.bjarchive").Any(),
                warm ? "Closing discards a completed simulation waiting for the writer lock" :
                "Closing discards a simulation waiting for first catalog access");
        }

        using var busyWriter = HoldWriter("timeout");
        var (busy, busyRepository) = OpenWindow("timeout");
        busy.setup.StartRun();
        await busy.setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(10));
        CheckSetup(busy.setup.Run is { Phase: SetupRunPhase.Failed, Error: var error } &&
            error?.Contains("then try again", StringComparison.Ordinal) == true,
            "A busy cold catalog times out with recovery instructions");
        busyWriter.Dispose();
        busy.setup.StartRun();
        await busy.setup.RunFinished.WaitAsync(promptTimeout);
        CheckSetup(busy.setup.Run.Phase == SetupRunPhase.Saved && (await busyRepository.FindAsync()).Count == 1,
            "The same repository saves after the writer lock is released");
        busy.Close();
        await WaitForResults(() => !busy.IsVisible);

        var (closing, closingRepository) = OpenWindow("close-timeout");
        await closingRepository.FindAsync();
        using (HoldWriter("close-timeout"))
        {
            closing.setup.StartRun();
            await WaitForResults(() => closing.setup.Run.Phase == SetupRunPhase.PreparingArchive);
            closing.Close();
            await WaitForResults(() => lifetime.Windows.Any(w => w.Owner == closing));
            ClickSetup(lifetime.Windows.Single(w => w.Owner == closing), "Stop and save");
            await closing.setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(10));
            await WaitForResults(() => lifetime.Windows.Any(w => w.Owner == closing && w.Title == "Run failed"));
            ClickSetup(lifetime.Windows.Single(w => w.Owner == closing && w.Title == "Run failed"), "Keep open");
            await WaitForResults(() => !closing.closePending);
            CheckSetup(closing.IsVisible && closing.setup.Run.Error?.Contains("then try again", StringComparison.Ordinal) == true,
                "Closing after a lock timeout shows the recovery message and lets the user stay");
        }
        closing.Close();
        await WaitForResults(() => !closing.IsVisible);

        using var finishSave = new ManualResetEventSlim();
        var (queued, queueRepository) = OpenWindow("committed", () =>
        {
            if (!finishSave.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Save was never released.");
        });
        await queued.setup.AddToQueueAsync("First");
        await queued.setup.AddToQueueAsync("Second");
        var waiting = queued.setup.Queue[1].Id;
        queued.setup.StartQueue();
        try
        {
            await WaitForResults(() => queued.setup.Run.Phase == SetupRunPhase.Saving);
            CheckSetup(!queued.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                AutomationProperties.GetName(button) == "Stop and discard"),
                "A committed archive shows Saving and removes discard");
            queued.Close();
            await WaitForResults(() => queued.closePending && !queued.IsEnabled);
            CheckSetup(!lifetime.Windows.Any(w => w.Owner == queued), "Closing during Saving does not offer discard");
        }
        finally { finishSave.Set(); }
        await WaitForResults(() => !queued.IsVisible);
        CheckSetup(queued.setup.Run.Phase == SetupRunPhase.Saved && queued.setup.Queue.Single().Id == waiting &&
            (await queueRepository.FindAsync()).Count == 1, "Closing saves the committed scenario and leaves the next queued");

        string Runs(string name) => Path.Combine(scratch, name, "runs");

        FileStream HoldWriter(string name)
        {
            Directory.CreateDirectory(Runs(name));
            return File.Open(Path.Combine(Runs(name), ".blackjack-writer.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }

        (Workbench Window, RunRepository Repository) OpenWindow(string name, Action? afterRename = null)
        {
            var folder = Path.Combine(scratch, name);
            var repository = new RunRepository(Runs(name), afterRename: afterRename);
            var window = new Workbench(folder, repository);
            window.Show();
            ClickSetup(window, "Game setup");
            ClickSetup(window, "Run");
            window.setup.SetText(SetupInput.Workers, "1");
            window.setup.Update(s => s with { Game = s.Game with { FixedRounds = 3 },
                Target = new(SimulationTargetKind.Shoes, 1) });
            return (window, repository);
        }
    }
}
