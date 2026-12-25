using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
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

    static void ClickSetup(Window window, string name)
    {
        var button = Find<Button>(window, name);
        if (!button.IsEffectivelyEnabled) throw new InvalidOperationException($"Disabled button: {name}");
        button.Focus();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
    }

    async Task WalkthroughSetup()
    {
        var log = Path.Combine(root, "setup-walkthrough.txt");
        File.WriteAllText(log, "");
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            File.AppendAllText(log, message + Environment.NewLine);
        }

        void Capture(Window window, string state)
        {
            window.UpdateLayout();
            var size = new PixelSize((int)Math.Round(window.ClientSize.Width), (int)Math.Round(window.ClientSize.Height));
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(window);
            bitmap.Save(Path.Combine(root, $"{size.Width}x{size.Height}-{state}.png"), PngBitmapEncoderOptions.Default);
        }

        async Task Resize(Window window, int width, int height)
        {
            window.Width = width;
            window.Height = height;
            // Display scaling can round the client size by a fraction.
            await WaitForResults(() => Math.Abs(window.ClientSize.Width - width) < 1 && Math.Abs(window.ClientSize.Height - height) < 1);
            await Task.Delay(70);
        }

        async Task Both(string state, Workbench? other = null)
        {
            var window = other ?? this;
            foreach (var (width, height) in new[] { (1210,830), (1010,680) })
            {
                await Resize(window, width, height);
                Capture(window, state);
            }
        }

        void Click(string name) => ClickSetup(this, name);
        TextBox Type(string name, string value)
        {
            var box = Find<TextBox>(this, name);
            box.Focus();
            box.Text = value;
            UpdateLayout();
            if (!box.IsFocused || box.Text != value) throw new InvalidOperationException($"Lost edit: {name}");
            return box;
        }

        await SetupStateChecks.RunAsync(Path.Combine(root, "state-checks"));
        Check(true, "Setup state checks passed");
        await WalkthroughPlayers();
        Click("Game setup");
        await Both("players");
        Click("Table");
        await Both("table");
        Type("Minimum bet $", 7.50m.ToString(CultureInfo.CurrentCulture));
        var maximumBet = Type("Maximum bet $", "7");
        Click("Run simulation");
        Click(SetupResolver.BetLimitOrderError);
        await WaitForResults(() => maximumBet.IsFocused);
        Check(setup.Setup.TableMinimum == 7.50m && maximumBet.Text == "7" && !setup.CanRun,
            "The bet limit problem takes focus back to the invalid maximum");
        Type("Maximum bet $", "60");
        Type("Minimum bet $", "25");
        await Both("table-bet-limits");
        Click("Decks: 8");
        Click("Dealer on soft 17: Hits");
        Find<CheckBox>(this, "Double allowed").IsChecked = false;
        Check(setup.Setup.Game is { Decks: 8, HitSoft17: true, DoubleAfterSplit: false }, "Rule controls update the setup");
        Click("Decks: 6");
        Click("Dealer on soft 17: Stands");
        Find<CheckBox>(this, "Double allowed").IsChecked = true;
        var cut = Type("Cards behind the cut card", "999");
        Check(!setup.CanRun && setup.InputError(SetupInput.Cut) != null, "Invalid cut remains visible and blocks Run");
        await Both("invalid");
        Click("Run simulation");
        var problem = setup.Problems[0].Issue.Message;
        await WaitForResults(() => this.GetVisualDescendants().OfType<Button>().Any(b => AutomationProperties.GetName(b) == problem));
        Check(setup.Run.Phase == SetupRunPhase.Idle, "Run opens problems without starting");
        await Both("problems");
        Click(problem);
        await WaitForResults(() => cut.IsFocused);
        Check(cut.Text == "999", "Problem click focuses the original cut editor");
        Type("Cards behind the cut card", "78");
        Click("Shuffle: After a number of rounds");
        Type("Rounds per shoe", "0");
        Check(!setup.CanRun && setup.Setup.Game.FixedRounds == 1 && Find<TextBox>(this, "Rounds per shoe").IsFocused,
            "Zero rounds stays in the box as an error");
        Type("Rounds per shoe", "7");
        Click("Shuffle: After a number of rounds");
        Check(setup.Setup.Game.FixedRounds == 7, "Clicking the selected choice changes nothing");
        Click("Shuffle: At the cut card");
        var surrender = Find<ComboBox>(this, "Surrender");
        Check(surrender.Items.OfType<ComboBoxItem>().Count(item => item.IsVisible) == 2, "Surrender offers only None and Late");
        var hit = Find<CheckBox>(this, "Resplit allowed");
        Check(hit.IsChecked == false && this.InputHitTest(hit.TranslatePoint(new(7, hit.Bounds.Height / 2), this)!.Value) is Visual mark &&
            (mark == hit || mark.GetVisualAncestors().Contains(hit)), "The middle of an empty check box takes the mouse");
        Click("Blackjack payout: Custom");
        Check(Find<TextBox>(this, "Blackjack wins").Text == "3", "Custom payout stays open at preset values");
        Type("Blackjack wins", "bad");
        Type("For every", "bad");
        Click("Blackjack payout: 3:2");
        Check(setup.CanRun && setup.Text(SetupInput.PayoutNumerator) == "3" && setup.Text(SetupInput.PayoutDenominator) == "2",
            "Same payout preset clears both drafts");
        Click("Advanced table rules");
        Find<CheckBox>(this, "Dealer has no hole card until players finish").IsChecked = true;
        Click("Advanced table rules");
        Click("Run");
        Click("1 problem");
        await Task.Delay(80);
        Click(setup.Problems[0].Issue.Message);
        await WaitForResults(() => Find<CheckBox>(this, "Dealer has no hole card until players finish").IsFocused);
        Check(true, "Warning opens Table, expands Advanced and focuses the dealer rule");
        await Both("table-advanced");
        Find<CheckBox>(this, "Dealer has no hole card until players finish").IsChecked = false;
        Click("Advanced table rules");
        Click("Run");
        await Both("run");
        Click("Amount: Custom");
        Check(Find<TextBox>(this, "Custom amount").Text == "100000000", "Custom amount stays open at a preset");
        Type("Custom amount", "bad");
        Click("Amount: 100 million");
        Check(setup.CanRun && setup.InputError(SetupInput.Amount) == null, "Same amount preset clears its draft");
        Click("Advanced run settings");
        Type("CPU threads", "1");
        Type("Random seed", "99");
        Click("Amount: Custom");
        Type("Custom amount", "50000");
        await Both("run-advanced");
        Click("Advanced run settings");

        // Stage 2 has no seat editor. Supply the two recorded players as fixture data.
        var first = setup.Setup.Players[0];
        var second = first with { Id = Guid.NewGuid(), Name = "Player 2" };
        setup.Update(s => s with
        {
            Players = [first, second], Seats = [new(1, first.Id), new(2, second.Id)], FocalPlayerId = second.Id
        });
        Click("Start simulation");
        Check(setup.Run is { Phase: SetupRunPhase.Running, PlayerIndex: 1 }, "Run starts with the second player analyzed");
        Click("Table");
        Click("Dealer on soft 17: Hits");
        Type("Minimum bet $", "35");
        Click("Run");
        await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
        Check(setup.Run.Phase == SetupRunPhase.Saved, $"Small run saved. {setup.Run.Error}");
        var id = setup.Run.RunId!.Value;
        var saved = (await repo.OpenAsync(id)).Summary.Run;
        Check(!saved.Config.HitSoft17 && setup.Setup.Game.HitSoft17 && saved.Target.Count == 50000,
            "The archive keeps the original rules after a live edit");
        await Both("finished");
        var limits = new TableBetLimits(25m, 60m);
        async Task Open(string name, RunHeader expected)
        {
            var reads = archiveReads;
            Click(name);
            await WaitForResults(() => archiveReads > reads && results.Ready && ResultsHost.IsVisible);
            Check(resultsRun?.Header.RunId == expected.RunId &&
                resultsInputs?.PlayerId == expected.Players.Single(p => p.Coverage.Player == 1).PlayerId &&
                results.Display?.BetLimits == limits && resultsInputs.Ramp.X[20] == limits.TableMinimum && resultsInputs.Ramp.X[25] == 60m,
                $"{name} selects the correct archive, second player and expected table limits");
            Click("Game setup");
        }
        await Open("View results", saved);
        Click("Table");
        await Open("View results of the latest run", saved);
        Click("Table");
        Click("Dealer on soft 17: Stands");
        Click("Run");
        await setup.MatchLookup;
        Check(setup.Match?.RunId == id, "The original setup finds its matching result");
        await Both("existing");
        // A match follows the Table page as it is now. The run itself keeps the limits it started with.
        limits = new(35m, 60m);
        await Open("View saved result", saved);
        Click("Rerun with the same cards");
        Check(setup.Run.Phase == SetupRunPhase.Running, "Rerun with the same cards starts from the matching result");
        await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
        var repeated = (await repo.OpenAsync(setup.Run.RunId!.Value)).Summary;
        Check(repeated.Run.RunId != id && repeated.Run.DealerRounds == saved.DealerRounds &&
            repeated.Replay[0].Identity == (await repo.OpenAsync(id)).Summary.Replay[0].Identity,
            "Rerun with the same cards saves the same cards as a new result");
        await setup.MatchLookup;
        await Both("repeated");
        await Open("View results", repeated.Run);
        var archivePath = (await repo.FindAsync(new(RunId: id))).Single().ArchivePath;
        var imported = await repo.ImportAsync(archivePath);
        SetResultsVisible(true);
        await SelectResultsRun(imported.Run.RunId);
        Check(results.Ready && results.Display?.BetLimits == new TableBetLimits(25m, 60m), "Opening the archive in its original workspace restores its limits");
        Click("Game setup");

        // Larger runs use batches too long for a prompt first progress update on one worker.
        Click("Amount: 100 million");
        foreach (var save in new[] { true, false })
        {
            var before = (await repo.FindAsync()).Count;
            Click("Run simulation");
            await WaitForResults(() => setup.Run.Progress?.Shoes > 0);
            if (save)
            {
                Click("Amount: 10 million");
                var value = Find<ProgressBar>(this, "Simulation progress").Value;
                Check(value > 0 && Math.Abs(value - setup.Run.Progress!.DealerRounds * 100d / 100_000_000) < 1e-9,
                    "Live progress uses the frozen target");
                var speed = SetupView.SpeedLabel(SetupRunPhase.Running, setup.Run.Progress);
                Check(speed.Contains(" elapsed · about ") && speed.Contains(" left · ") && speed.Contains(" rounds per second"),
                    $"Live progress shows time and speed. {speed}");
                Check(!SetupView.SpeedLabel(SetupRunPhase.Stopping, setup.Run.Progress).Contains(" left") &&
                    SetupView.SpeedLabel(SetupRunPhase.Saved, setup.Run.Progress).StartsWith("Took ") &&
                    SetupView.SpeedLabel(SetupRunPhase.Discarded, setup.Run.Progress) == "",
                    "Time left ends with a stop request, and a saved run keeps its duration");
                await Both("running");
                Click("Table");
                Click("Show run progress");
                Check(Find<ProgressBar>(this, "Simulation progress").IsVisible, "The bottom bar leads back to the running simulation");
                Click("Amount: 100 million");
            }
            await Resize(this, save ? 1210 : 1010, save ? 830 : 680);
            Click(save ? "Stop and save" : "Stop and discard");
            Check(setup.Run.Phase == SetupRunPhase.Stopping, "Stopping is visible");
            Capture(this, "stopping");
            await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
            var catalog = await repo.FindAsync();
            Check(save ? setup.Run.Phase == SetupRunPhase.Saved && catalog.Count == before + 1 &&
                catalog.Any(r => r.Summary.Run.RunId == setup.Run.RunId && r.Summary.Run.Reason == "SavedEarly")
                : setup.Run.Phase == SetupRunPhase.Discarded && catalog.Count == before,
                save ? "Stop and save publishes a partial archive" : "Stop and discard publishes nothing");
            await Both(save ? "saved" : "discarded");
        }

        await setup.SaveNowAsync();
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime)
            throw new InvalidOperationException("The walkthrough needs the desktop application.");
        async Task<Workbench> Reopen()
        {
            var window = new Workbench(root);
            window.Show();
            await Task.Delay(100);
            ClickSetup(window, "Game setup");
            ClickSetup(window, "Run");
            return window;
        }

        foreach (var save in new[] { true, false })
        {
            var window = await Reopen();
            await Resize(window, save ? 1210 : 1010, save ? 830 : 680);
            var before = (await repo.FindAsync()).Count;
            ClickSetup(window, "Run simulation");
            await WaitForResults(() => window.setup.Run.Progress?.Shoes > 0);
            async Task Prompt(string choice)
            {
                window.Close();
                await WaitForResults(() => lifetime.Windows.Any(w => w.Owner == window));
                var dialog = lifetime.Windows.Single(w => w.Owner == window);
                await Task.Delay(80);
                Capture(dialog, $"prompt-{choice.Replace(' ', '-')}");
                ClickSetup(dialog, choice);
            }
            if (save)
            {
                await Prompt("Keep running");
                await WaitForResults(() => !window.closePending);
                Check(window.IsVisible && window.setup.Run.Phase == SetupRunPhase.Running, "Keep running returns to the active window");
            }
            ClickSetup(window, "Advanced run settings");
            Find<TextBox>(window, "Random seed").Text = save ? "123" : "456";
            await Prompt(save ? "Stop and save" : "Stop and discard");
            await WaitForResults(() => !window.IsVisible);
            Check(window.closeReady && window.setup.RunFinished.IsCompleted &&
                window.setup.Run.Phase == (save ? SetupRunPhase.Saved : SetupRunPhase.Discarded) &&
                (await repo.FindAsync()).Count == before + (save ? 1 : 0), $"Close waits for {(save ? "partial save" : "discard")}");
        }
        var reopened = await Reopen();
        Check(reopened.setup.Setup.FocalPlayerId == second.Id && reopened.setup.Text(SetupInput.Seed) == "456" &&
            reopened.setup.Setup.Target.Count == 100_000_000, "Reopening restores the setup and last edit");
        await Both("reopened", reopened);
        reopened.Close();
        await WaitForResults(() => reopened.closeReady && !reopened.IsVisible);
        Check(true, "Idle close completes without a prompt");

        var failureRoot = Path.Combine(root, "failed-publication");
        Directory.CreateDirectory(failureRoot);
        File.WriteAllText(Path.Combine(failureRoot, "setup-library.json"), "{");
        var failing = new Workbench(failureRoot, new RunRepository(Path.Combine(failureRoot, "runs"),
            beforeRename: () => throw new IOException("Publication blocked for check.")));
        failing.Show();
        ClickSetup(failing, "Game setup");
        ClickSetup(failing, "Run");
        ClickSetup(failing, "Amount: Custom");
        Find<TextBox>(failing, "Custom amount").Text = "1000";
        Find<TextBox>(failing, "Custom amount").Text = "10000000";
        Check(Find<TextBox>(failing, "Custom amount").IsVisible, "Typing a preset amount keeps the box open");
        Find<TextBox>(failing, "Custom amount").Text = "1000";
        ClickSetup(failing, "Run simulation");
        await failing.setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
        Check(failing.setup.Run.Phase == SetupRunPhase.Failed && failing.setup.StorageProblem != null,
            "Publication failure and unreadable library leave setup accessible");
        await Both("failed", failing);
        failing.Close();
        await WaitForResults(() => !failing.IsVisible);
        // The queue checks count saved runs, so they get a folder of their own.
        var queued = new Workbench(Path.Combine(root, "queue"));
        queued.Show();
        await queued.WalkthroughQueue();
        queued.Close();
        await WaitForResults(() => !queued.IsVisible);
        await WalkthroughStrategy();
        await WalkthroughCount();
        Check(true, "Setup walkthrough passed");
        Check(true, "PASS");
    }
}
