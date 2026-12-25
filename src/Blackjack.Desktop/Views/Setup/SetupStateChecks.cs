using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public static class SetupStateChecks
{
    public static Task RunAsync(string folder) => Task.Run(() =>
    {
        using var context = new CheckContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var root = Path.Combine(folder, $"setup-state-{Guid.NewGuid():N}");
            context.Complete(CheckAsync(root), TimeSpan.FromSeconds(27));
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    });

    private static async Task CheckAsync(string root)
    {
        var repo = new RunRepository(Path.Combine(root, "runs"));
        await CheckEditing(Path.Combine(root, "editing"), repo);
        await CheckWorkerSettings(Path.Combine(root, "workers"), repo);
        await CheckRevalidatingDrafts(Path.Combine(root, "drafts"), repo);
        await CheckBetLimitEditing(Path.Combine(root, "bet-limits"), repo);
        await CheckRecovery(Path.Combine(root, "recovery"), repo);
        await CheckWorkspaceOrder(Path.Combine(root, "workspace-order"), repo);
        await CheckQueueRecovery(Path.Combine(root, "queue-recovery"), repo);
        await CheckRuns(Path.Combine(root, "run-state"), repo);
    }

    private static async Task CheckBetLimitEditing(string folder, RunRepository repo)
    {
        await using var vm = new SetupViewModel(repo, folder, (_, _) => Task.FromResult<CatalogRun?>(null));
        Check(vm.Text(SetupInput.TableMinimum) == "" && vm.Text(SetupInput.TableMaximum) == "" && vm.CanRun,
            "The table starts without bet limits.");
        vm.SetText(SetupInput.TableMinimum, "0");
        Check(!vm.CanRun && vm.Problems.Single() is { Input: SetupInput.TableMinimum,
            Issue: { Section: SetupSection.Table, Field: SetupField.TableMinimum, Message: "The minimum bet must be above $0." } },
            "A zero minimum is an error on the minimum field.");
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            vm.SetText(SetupInput.TableMinimum, "7,50");
            vm.SetText(SetupInput.TableMaximum, "8,005");
            Check(vm.Setup.TableMinimum == 7.50m && vm.Setup.TableMaximum == null &&
                vm.InputError(SetupInput.TableMaximum) == "Enter the maximum bet in whole cents.",
                "Decimal commas work and fractions of a cent stay invalid.");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        vm.SetText(SetupInput.TableMaximum, "7");
        Check(vm.Problems.Single() is { Input: SetupInput.TableMaximum, Issue.Field: SetupField.TableMaximum } &&
            vm.InputError(SetupInput.TableMaximum) == SetupResolver.BetLimitOrderError,
            "A maximum below the minimum points to the edited maximum.");
        vm.SetText(SetupInput.TableMinimum, "");
        Check(vm.CanRun && vm.Setup.TableMinimum == null && vm.Setup.TableMaximum == 7m,
            "Clearing the minimum applies the now valid maximum draft.");
        vm.SetText(SetupInput.TableMinimum, "8");
        Check(!vm.CanRun && vm.Problems.Single().Issue.Field == SetupField.TableMinimum,
            "A minimum above the maximum points to the edited minimum.");
        vm.SetText(SetupInput.TableMinimum, "7");
        Check(vm.CanRun && vm.Setup.TableMinimum == 7m && vm.Setup.TableMaximum == 7m,
            "Equal limits are valid.");
    }

    private static async Task CheckWorkerSettings(string folder, RunRepository repo)
    {
        var store = new WorkspaceStore(Path.Combine(folder, "workspaces"));
        var saved = store.Save(new()
        {
            Workers = int.MaxValue,
            Queue = [new(Guid.NewGuid(), "Saved job", new(), 42, 0, new(SimulationTargetKind.Shoes, 1))]
        });
        await using (var vm = new SetupViewModel(repo, folder, (_, _) => Task.FromResult<CatalogRun?>(null)))
        {
            string max = SimulationRunOptions.MaxWorkerCount.ToString(CultureInfo.CurrentCulture);
            Check(vm.Text(SetupInput.Workers) == int.MaxValue.ToString(CultureInfo.CurrentCulture) &&
                vm.InputError(SetupInput.Workers)?.Contains(max) == true && !vm.CanRun && !vm.CanRunQueue,
                "A saved oversized count remains editable and blocks both run paths.");
            vm.StartRun();
            vm.StartQueue();
            Check(!vm.IsRunActive, "An invalid saved count cannot start a run or queue.");
            vm.SetText(SetupInput.Workers, max);
            Check(vm.CanRun && vm.CanRunQueue, "The maximum worker count is accepted.");
            foreach (var invalid in new[] { "0", "-1", (SimulationRunOptions.MaxWorkerCount + 1).ToString(CultureInfo.CurrentCulture), "2147483648" })
            {
                vm.SetText(SetupInput.Workers, invalid);
                Check(!vm.CanRun && !vm.CanRunQueue && vm.InputError(SetupInput.Workers) != null,
                    "An invalid worker draft blocks runs.");
            }
            vm.SetText(SetupInput.Workers, "");
            Check(vm.CanRun && vm.CanRunQueue && vm.AutomaticWorkers == SimulationRunOptions.AutomaticWorkerCount,
                "Clearing the field restores bounded automatic workers.");
            await vm.SaveNowAsync();
        }
        Check(store.Open(saved.Id).Workers == null, "The corrected worker setting persists.");
    }

    private static async Task CheckRevalidatingDrafts(string folder, RunRepository repo)
    {
        await using var vm = new SetupViewModel(repo, folder, (_, _) => Task.FromResult<CatalogRun?>(null));
        var events = new List<SetupChange>();
        vm.Changed += events.Add;
        vm.SetText(SetupInput.Cut, "350");
        var originalCut = vm.Setup.Game.Cut;
        vm.Update(setup => setup with { Game = setup.Game with { FixedRounds = 3, Decks = 8 } });
        Check(vm.CanRun && vm.Setup.Game.Cut == originalCut && vm.Text(SetupInput.Cut) == "350",
            "A cut draft is harmless while fixed rounds are active.");
        events.Clear();
        vm.Update(setup => setup with { Game = setup.Game with { FixedRounds = 0 } });
        Check(vm.CanRun && vm.Setup.Game.Cut == 350 && vm.InputError(SetupInput.Cut) == null &&
            events.SequenceEqual([SetupChange.Setup]),
            "One update applies a newly active, valid cut without reporting transient issues.");

        vm.SetText(SetupInput.Cut, "450");
        var initialError = vm.InputError(SetupInput.Cut);
        vm.Update(setup => setup with { Game = setup.Game with { Burns = 416 } });
        Check(vm.Text(SetupInput.Cut) == "450" && vm.Setup.Game.Cut == 350 &&
            initialError != null && vm.InputError(SetupInput.Cut) is { } error && error != initialError,
            "A draft still blocked by a new prerequisite reports the current reason.");
        vm.Update(setup => setup with { Game = setup.Game with { Burns = 0, Decks = 6 } });
        vm.SetText(SetupInput.Cut, "351");
        events.Clear();
        vm.Update(setup => setup with { Game = setup.Game with { Decks = 8 } });
        Check(vm.CanRun && vm.Setup.Game.Cut == 351 && vm.InputError(SetupInput.Cut) == null &&
            events.SequenceEqual([SetupChange.Setup | SetupChange.Issues]),
            "Increasing the deck count applies the cut draft.");
    }

    private static async Task CheckEditing(string folder, RunRepository repo)
    {
        var store = new WorkspaceStore(Path.Combine(folder, "workspaces"));
        var initial = GameSetup.Default();
        var prior = store.Save(new()
        {
            Name = "Evening", Setup = initial, Seed = 8, Bankroll = 456, AdditionalRuns = [Guid.NewGuid()]
        });
        await using (var vm = new SetupViewModel(repo, folder))
        {
            vm.SetText(SetupInput.Workers, "1");
            vm.LowPriority = true;
            vm.UpdateLibrary(library => library.Save(new BasicStrategy(Guid.NewGuid(), "Custom strategy")));
            vm.SetText(SetupInput.Amount, "4321");
            await vm.SaveNowAsync();
            var saved = store.Open(prior.Id);
            Check(saved.Setup?.Target.Count == 4321 && saved.Bankroll == prior.Bankroll &&
                saved.AdditionalRuns.SequenceEqual(prior.AdditionalRuns), "Save preserves unrelated fields.");
            vm.SetText(SetupInput.Amount, "99");
        }

        await using var restored = new SetupViewModel(repo, folder);
        Check(restored.CanRun && restored.Setup.Target.Count == 99 && restored.Text(SetupInput.Workers) == "1" &&
            restored.LowPriority && restored.Library.Strategies.Count == 1, "Dispose flushes the latest setup.");
    }

    private static async Task CheckRecovery(string folder, RunRepository repo)
    {
        var workspaces = Path.Combine(folder, "workspaces");
        Directory.CreateDirectory(workspaces);
        var badWorkspace = Path.Combine(workspaces, $"{Guid.NewGuid():D}.bjworkspace");
        var badLibrary = Path.Combine(folder, "setup-library.json");
        byte[] workspaceBytes = [0, 1, 2, 3];
        var libraryBytes = "{ broken setup library"u8.ToArray();
        File.WriteAllBytes(badWorkspace, workspaceBytes);
        File.WriteAllBytes(badLibrary, libraryBytes);

        await using (var vm = new SetupViewModel(repo, folder))
        {
            Check(vm.CanRun && !vm.CanEditLibrary && vm.StorageProblem?.Contains(badWorkspace) == true &&
                vm.StorageProblem.Contains(badLibrary) && vm.StorageProblem.Contains("reopen the app"),
                "Corrupt storage uses defaults, names both files and explains how to restore library editing.");
            var setup = vm.Setup;
            var originalLibrary = vm.Library;
            var player = setup.FocalPlayerId;
            var strategy = new BasicStrategy(Guid.NewGuid(), "New strategy");
            var count = SetupLibrary.HiLo with { Id = Guid.NewGuid(), Name = "New count" };
            Check(!vm.UpdateLibrary(library => library.Save(strategy)) &&
                !vm.Update((current, library) => SetupEditing.SaveStrategyAsNew(current, library, player, strategy)) &&
                !vm.Update((current, library) => SetupEditing.SaveCountAsNew(current, library, player, count)) &&
                !vm.Update((current, library) => SetupEditing.SaveAsNewPlayer(current, library, player, "New player", Guid.NewGuid())),
                "Both standalone and combined library edits are rejected.");
            Check(vm.Setup == setup && vm.Library == originalLibrary && !vm.HasUnsavedChanges,
                "Rejected edits leave no new settings, library items or pending saves.");
            vm.SetText(SetupInput.Amount, "83");
            await vm.SaveNowAsync();
            Check(!vm.HasUnsavedChanges, "An ordinary workspace edit still saves.");
        }
        Check(File.ReadAllBytes(badWorkspace).SequenceEqual(workspaceBytes) &&
            File.ReadAllBytes(badLibrary).SequenceEqual(libraryBytes) && Directory.GetFiles(workspaces).Length == 2,
            "Recovery saves to a new workspace and preserves both bad files byte for byte.");
        await using (var vm = new SetupViewModel(repo, folder))
            Check(vm.CanRun && !vm.CanEditLibrary && vm.Setup.Target.Count == 83 &&
                vm.Setup.Players.Single() is { SavedPlayerId: null, Overrides: { } settings } &&
                settings.StrategyId == SetupLibrary.BasicId && settings.CountId == SetupLibrary.HiLoId,
                "Restart picks the recovered workspace with all of its original references.");

        await CheckLibraryWriteFailure(Path.Combine(folder, "library-write"), repo);

        var future = Path.Combine(folder, "future");
        var futureWorkspaces = Path.Combine(future, "workspaces");
        Directory.CreateDirectory(futureWorkspaces);
        var futureFile = Path.Combine(futureWorkspaces, $"{Guid.NewGuid():D}.bjworkspace");
        var futureBytes = "{ \"SchemaVersion\": 99 }"u8.ToArray();
        File.WriteAllBytes(futureFile, futureBytes);
        await using (var vm = new SetupViewModel(repo, future))
        {
            Check(vm.CanRun && vm.StorageProblem?.Contains(futureFile) == true, "An unsupported workspace uses defaults.");
            vm.SetText(SetupInput.Amount, "23");
        }
        Check(File.ReadAllBytes(futureFile).SequenceEqual(futureBytes), "An unsupported workspace is also preserved.");
    }

    private static async Task CheckLibraryWriteFailure(string folder, RunRepository repo)
    {
        var libraryPath = Path.Combine(folder, "setup-library.json");
        var workspaces = new WorkspaceStore(Path.Combine(folder, "workspaces"));
        var setup = GameSetup.Default();
        var prior = workspaces.Save(new() { Setup = setup });
        var savedPlayerId = Guid.NewGuid();
        await using (var vm = new SetupViewModel(repo, folder))
        {
            Directory.CreateDirectory(libraryPath);
            Check(vm.CanEditLibrary &&
                vm.Update((current, library) => SetupEditing.SaveAsNewPlayer(current, library, setup.FocalPlayerId,
                    "New player", savedPlayerId)), "A healthy library accepts a combined edit.");
            await vm.SaveNowAsync();
            Check(vm.HasUnsavedChanges && vm.StorageProblem?.Contains(libraryPath) == true &&
                workspaces.Open(prior.Id).Setup?.Players.Single().SavedPlayerId == null,
                "A failed library replacement leaves the previously saved workspace intact.");

            Directory.Delete(libraryPath);
            await vm.SaveNowAsync();
            Check(!vm.HasUnsavedChanges && vm.StorageProblem == null, "A retry writes both files.");
        }

        await using var restored = new SetupViewModel(repo, folder);
        Check(restored.CanRun && restored.Setup.Players.Single().SavedPlayerId == savedPlayerId &&
            restored.Library.Player(savedPlayerId)?.Name == "New player",
            "The retried workspace resolves its saved player after a restart.");
    }

    private static async Task CheckWorkspaceOrder(string folder, RunRepository repo)
    {
        var workspaces = Path.Combine(folder, "workspaces");
        var store = new WorkspaceStore(workspaces);
        var older = store.Save(new() { Seed = 11 });
        var newer = store.Save(new() { Seed = 12 });
        var olderFile = Path.Combine(workspaces, $"{older.Id:D}.bjworkspace");
        var badFile = Path.Combine(workspaces, $"{Guid.NewGuid():D}.bjworkspace");
        var badBytes = "damaged"u8.ToArray();
        File.WriteAllBytes(badFile, badBytes);
        File.SetLastWriteTimeUtc(olderFile, DateTime.UtcNow.AddDays(1));
        File.SetLastWriteTimeUtc(badFile, DateTime.UtcNow.AddDays(2));
        await using (var vm = new SetupViewModel(repo, folder))
        {
            Check(vm.Text(SetupInput.Seed) == "12" && vm.StorageProblem?.Contains(badFile) == true,
                "Report the unreadable newest file and recover the newest readable save timestamp.");
            vm.SetText(SetupInput.Seed, "13");
            await vm.SaveNowAsync();
        }
        Check(store.Open(newer.Id).Seed == 13 && File.ReadAllBytes(badFile).SequenceEqual(badBytes),
            "Recovery saves back to the readable workspace and preserves the damaged file.");
    }

    private static async Task CheckQueueRecovery(string folder, RunRepository repo)
    {
        (string Name, string QueueJson)[] cases =
        [
            ("omitted", ""), ("null", ",\"Queue\":null"), ("null-entry", ",\"Queue\":[null]"),
            ("bad-shape", ",\"Queue\":{}"), ("bad-entry", ",\"Queue\":[{}]")
        ];
        foreach (var (name, queueJson) in cases)
        foreach (var hasOlder in new[] { false, true })
        {
            var path = Path.Combine(folder, name, hasOlder ? "with-older" : "without-older");
            var workspaces = Path.Combine(path, "workspaces");
            Directory.CreateDirectory(workspaces);
            var store = new WorkspaceStore(workspaces);
            var entry = new SetupQueueEntry(Guid.NewGuid(), "Kept scenario", new(), 75, null,
                new(SimulationTargetKind.Shoes, 10));
            var older = hasOlder ? store.Save(new() { Name = "Older setup", Seed = 75, Queue = [entry] }) : null;
            var id = Guid.NewGuid();
            var file = Path.Combine(workspaces, $"{id:D}.bjworkspace");
            File.WriteAllText(file, $$"""{"SchemaVersion":2,"Id":"{{id:D}}","Seed":13{{queueJson}}}""");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
            var bytes = File.ReadAllBytes(file);

            await using (var vm = new SetupViewModel(repo, path, (_, _) => Task.FromResult<CatalogRun?>(null)))
            {
                if (name == "omitted")
                {
                    Check(vm.Queue.IsEmpty && vm.Text(SetupInput.Seed) == "13" && vm.StorageProblem == null,
                        "An omitted queue restores the newest setup with an empty queue.");
                    continue;
                }

                var description = $"A {name} queue with hasOlder={hasOlder}";
                var destination = hasOlder ? "your recovered setup \"Older setup\"" : "a new file";
                Check(vm.CanRun && vm.StorageProblem?.Contains(file) == true &&
                    vm.StorageProblem.Contains("The file has been kept.") && vm.StorageProblem.Contains(destination),
                    $"{description} reports the preserved file and recovery destination.");
                Check(hasOlder ? vm.Queue.Count == 1 && vm.Queue[0].Id == entry.Id && vm.Text(SetupInput.Seed) == "75"
                    : vm.Queue.IsEmpty && vm.Text(SetupInput.Seed) == "42", $"{description} restores a usable queue.");
                vm.SetText(SetupInput.Seed, "83");
                await vm.SaveNowAsync();
            }

            Check(File.ReadAllBytes(file).SequenceEqual(bytes), $"Recovery preserves the {name} workspace byte for byte.");
            var saved = older == null ? store.List().Single(info => info.Id != id).Id : older.Id;
            Check(store.Open(saved).Seed == 83, "Edits are saved at the reported recovery destination.");
        }
    }

    private static async Task CheckRuns(string folder, RunRepository repo)
    {
        await using var vm = new SetupViewModel(repo, folder);
        var first = vm.Setup.Players[0];
        var second = first with { Id = Guid.NewGuid(), Name = "Focal" };
        vm.Update(setup => setup with
        {
            Players = [second, first], Seats = [new(1, first.Id), new(2, second.Id)],
            FocalPlayerId = second.Id, Game = setup.Game with { FixedRounds = 3 },
            Target = new(SimulationTargetKind.Shoes, 2)
        });
        vm.SetText(SetupInput.Workers, "1");
        vm.SetText(SetupInput.Seed, "99");
        var frozen = vm.Setup;
        vm.StartRun();
        var finish = vm.RunFinished;
        Check(vm.Run is { Phase: SetupRunPhase.Running, PlayerIndex: 1 } && !vm.CanRun,
            "Start uses the focal player's configured index and blocks another run.");
        vm.StartRun();
        Check(ReferenceEquals(finish, vm.RunFinished), "A second start does nothing.");
        vm.SetText(SetupInput.Seed, "100");
        vm.Update(setup => setup with
        {
            Players = [second with { Name = "Renamed" }, first], FocalPlayerId = first.Id,
            Game = setup.Game with { HitSoft17 = true }
        });
        await finish;
        Check(vm.Run is { Phase: SetupRunPhase.Saved, RunId: not null, PlayerIndex: 1 } && vm.CanRun,
            $"RunFinished observes the applied saved state. {vm.Run.Error}");
        var published = await repo.OpenAsync(vm.Run.RunId!.Value);
        Check(published.Summary.Run.Players.Length == 2 &&
            published.Summary.Run.Players.Any(player => player.Coverage.Player == 1) &&
            !published.Summary.Run.Config.HitSoft17 && published.Summary.Replay[0].Identity.Seed == 99,
            "Editing the setup and seed during the run preserves the published inputs.");
        await vm.MatchLookup;
        Check(vm.Match == null, "The saved run refreshes the current setup rather than the frozen setup.");
        var originalId = vm.Run.RunId!.Value;
        await vm.SaveNowAsync();
        await using (var reopened = new SetupViewModel(repo, folder))
            Check(reopened.ResultPlayerNames(originalId)?.SequenceEqual([first.Name, second.Name]) == true,
                "A run without table limits saves its original names in seat order and restores them on reopen.");
        vm.Update(_ => frozen);
        await vm.MatchLookup;
        Check(vm.Match?.PlayerIndex == 1 && vm.Match.RunId == vm.Run.RunId, "Matching returns the configured focal position.");
        await CheckStaleMatch(Path.Combine(folder, "stale"), repo, frozen);

        var renamed = second with { Name = "Renamed" };
        vm.Update(setup => setup with { Players = [renamed, first] });
        await vm.MatchLookup;
        vm.RepeatMatch();
        await vm.RunFinished;
        Check(vm.Run.RunId is Guid repeatId && repeatId != originalId &&
            vm.ResultPlayerNames(repeatId)?.SequenceEqual([first.Name, renamed.Name]) == true,
            "Repeating a match captures the current names for the new run.");

        Check(await vm.AddToQueueAsync("Names in seat order"), "The scenario is queued.");
        vm.Update(_ => frozen);
        await vm.SaveNowAsync();
        await using var queued = new SetupViewModel(repo, folder);
        Check(queued.Queue.Single().PlayerNames?.SequenceEqual([first.Name, renamed.Name]) == true,
            "Queued names survive reopening the workspace.");
        queued.StartQueue();
        await queued.RunFinished;
        Check(queued.Run.RunId is Guid queuedId && queued.Queue.IsEmpty &&
            queued.ResultPlayerNames(queuedId)?.SequenceEqual([first.Name, renamed.Name]) == true,
            "A queued run uses the names from when it was queued.");
    }

    private static async Task CheckStaleMatch(string folder, RunRepository repo, GameSetup setup)
    {
        var candidates = await repo.FindAsync();
        var started = new ConcurrentQueue<TaskCompletionSource<IReadOnlyList<CatalogRun>>>();
        var store = new WorkspaceStore(Path.Combine(folder, "workspaces"));
        store.Save(new() { Setup = setup });
        await using var vm = new SetupViewModel(repo, folder, async (resolution, _) =>
        {
            var result = new TaskCompletionSource<IReadOnlyList<CatalogRun>>(TaskCreationOptions.RunContinuationsAsynchronously);
            started.Enqueue(result);
            return SetupRun.FindMatch(resolution, await result.Task);
        });
        var stale = vm.MatchLookup;
        await Until(() => started.Count == 1, "The first catalog request starts.");
        vm.Update(value => value with { FocalPlayerId = value.Seats[0].PlayerId });
        await Until(() => started.Count == 2, "The second catalog request starts.");
        Check(started.TryDequeue(out var old) && started.TryPeek(out _), "Both catalog requests are pending.");
        started.TryDequeue(out var current);
        current!.SetResult(candidates);
        await vm.MatchLookup;
        Check(vm.Match?.PlayerIndex == 0, "The latest match uses the new focal index.");
        old!.SetResult(candidates);
        await stale;
        Check(vm.Match?.PlayerIndex == 0, "An old reply cannot overwrite a newer match.");
    }

    private static async Task Until(Func<bool> condition, string description)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Check(watch.Elapsed < TimeSpan.FromSeconds(5), description);
            await Task.Delay(10);
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Game setup state check failed. " + description);
    }

    private sealed class CheckContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<Action> queue = new();

        public override void Post(SendOrPostCallback callback, object? state) => queue.Add(() => callback(state));

        public void Complete(Task task, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Check(watch.Elapsed < timeout, "Timed out.");
                if (queue.TryTake(out var action, 20)) action();
            }
            task.GetAwaiter().GetResult();
        }

        public void Dispose() => queue.Dispose();
    }
}
