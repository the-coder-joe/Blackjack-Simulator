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
        await CheckRevalidatingDrafts(Path.Combine(root, "drafts"), repo);
        await CheckBetLimitEditing(Path.Combine(root, "bet-limits"), repo);
        await CheckRecovery(Path.Combine(root, "recovery"), repo);
        await CheckWorkspaceOrder(Path.Combine(root, "workspace-order"), repo);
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
            Check(vm.CanRun && vm.StorageProblem?.Contains(badWorkspace) == true && vm.StorageProblem.Contains(badLibrary),
                "A corrupt workspace and library use defaults and name both files.");
            vm.SetText(SetupInput.Amount, "83");
            vm.UpdateLibrary(library => library.Save(new BasicStrategy(Guid.NewGuid(), "In memory")));
            await vm.SaveNowAsync();
        }
        Check(File.ReadAllBytes(badWorkspace).SequenceEqual(workspaceBytes) &&
            File.ReadAllBytes(badLibrary).SequenceEqual(libraryBytes) && Directory.GetFiles(workspaces).Length == 2,
            "Recovery saves to a new workspace and preserves both bad files byte for byte.");
        await using (var vm = new SetupViewModel(repo, folder))
            Check(vm.Setup.Target.Count == 83 && vm.Library.Strategies.Count == 0, "Restart picks the recovered workspace.");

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

    private static async Task CheckRuns(string folder, RunRepository repo)
    {
        await using var vm = new SetupViewModel(repo, folder);
        var first = vm.Setup.Players[0];
        var second = first with { Id = Guid.NewGuid(), Name = "Focal" };
        vm.Update(setup => setup with
        {
            Players = [first, second], Seats = [new(1, first.Id), new(2, second.Id)],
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
        vm.Update(setup => setup with { FocalPlayerId = first.Id, Game = setup.Game with { HitSoft17 = true } });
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
        vm.Update(_ => frozen);
        await vm.MatchLookup;
        Check(vm.Match?.PlayerIndex == 1 && vm.Match.RunId == vm.Run.RunId, "Matching returns the configured focal position.");
        await CheckStaleMatch(Path.Combine(folder, "stale"), repo, frozen);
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
        vm.Update(value => value with { FocalPlayerId = value.Players[0].Id });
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
