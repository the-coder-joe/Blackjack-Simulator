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
        await CheckThrowingSaveHandler(Path.Combine(root, "save-handler"), repo);
        await CheckRuns(Path.Combine(root, "run-state"), repo);
        await CheckThrowingRunHandler(Path.Combine(root, "run-handler"));
        await CheckFrozenLibrary(Path.Combine(root, "frozen-library"));
        await CheckQueue(Path.Combine(root, "queue"));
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
        var events = new List<SetupChange>();
        var context = SynchronizationContext.Current;
        await using (var vm = new SetupViewModel(repo, folder))
        {
            await vm.MatchLookup;
            vm.Changed += flags =>
            {
                Check(context == SynchronizationContext.Current, "Changed returns to the owning thread.");
                events.Add(flags);
            };
            Check(vm.CanRun && vm.Text(SetupInput.Seed) == "8" && vm.Text(SetupInput.Workers) == "" &&
                !vm.LowPriority && vm.AutomaticWorkers == Math.Max(1, Environment.ProcessorCount - 1), "Legacy defaults.");
            vm.Update(setup => setup with { });
            vm.LowPriority = false;
            vm.SetText(SetupInput.Seed, "8");
            Check(events.Count == 0, "Equivalent updates raise no event.");

            foreach (var input in Enum.GetValues<SetupInput>())
            {
                if (input == SetupInput.FixedRounds) vm.Update(setup => setup with { Game = setup.Game with { FixedRounds = 3 } });
                var original = vm.Setup;
                events.Clear();
                vm.SetText(input, "oops");
                Check(vm.Text(input) == "oops" && vm.InputError(input) != null && vm.Setup == original && !vm.CanRun &&
                    vm.Problems.Count(problem => problem.Input == input && problem.Issue.Field != null &&
                        problem.Issue.Severity == SetupSeverity.Error) == 1 &&
                    events.SequenceEqual([SetupChange.Setup | SetupChange.Issues]), $"Invalid {input} retains its draft.");
                vm.StartRun();
                Check(vm.Run.Phase == SetupRunPhase.Idle, "Invalid drafts block StartRun.");
                vm.SetText(input, "oops");
                Check(events.Count == 1, "An identical draft raises no event.");
                vm.ClearText(input);
                Check(vm.CanRun && vm.InputError(input) == null, $"Clear {input}.");
            }

            vm.SetText(SetupInput.FixedRounds, "*");
            vm.Update(setup => setup with { Game = setup.Game with { FixedRounds = 0 } });
            Check(vm.CanRun && vm.Text(SetupInput.FixedRounds) == "*", "A hidden rounds draft does not block Run.");
            vm.SetText(SetupInput.Cut, "-1");
            Check(!vm.CanRun && vm.Setup.Game.Cut == initial.Game.Cut && vm.Problems[0].Issue.Field == SetupField.Cut,
                "The resolver supplies semantic input errors.");
            vm.Update(setup => setup with { Game = setup.Game with { FixedRounds = 3 } });
            Check(!vm.CanRun && !vm.Problems.Any(problem => problem.Input == SetupInput.Cut), "A hidden cut draft is ignored.");
            vm.SetText(SetupInput.FixedRounds, "4");
            Check(vm.CanRun && vm.Setup.Game.FixedRounds == 4 && vm.InputError(SetupInput.FixedRounds) == null,
                "A valid draft updates and clears the field.");
            vm.SetText(SetupInput.PayoutNumerator, "*");
            vm.SetText(SetupInput.PayoutDenominator, "5");
            Check(!vm.CanRun && vm.InputError(SetupInput.PayoutNumerator) != null, "Editing one payout box preserves the other draft.");
            vm.Update(setup => setup with { Game = setup.Game with { NaturalNumerator = 6, NaturalDenominator = 5 } });
            Check(vm.CanRun && vm.InputError(SetupInput.PayoutNumerator) == null, "Selecting a payout clears its draft.");

            vm.Update(setup => setup with { Target = new(SimulationTargetKind.Shoes, 0) });
            vm.SetText(SetupInput.Amount, "-");
            Check(vm.Problems.Count(problem => problem.Issue.Field == SetupField.Target) == 1 &&
                vm.Problems[0].Input == SetupInput.Amount, "Typed errors replace errors for the same control.");
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                vm.SetText(SetupInput.Amount, "1.234");
            }
            finally { CultureInfo.CurrentCulture = culture; }
            Check(vm.Setup.Target == new SimulationTarget(SimulationTargetKind.Shoes, 1234) && vm.CanRun,
                "Amount preserves units and accepts the current culture's grouping.");

            vm.SetText(SetupInput.Workers, "2");
            vm.SetText(SetupInput.Workers, " ");
            Check(vm.Text(SetupInput.Workers) == "" && vm.CanRun, "Blank workers returns to automatic.");
            vm.SetText(SetupInput.Workers, "1");
            vm.SetText(SetupInput.Seed, ulong.MaxValue.ToString(CultureInfo.InvariantCulture));
            vm.LowPriority = true;
            vm.UpdateLibrary(library => library.Save(new BasicStrategy(Guid.NewGuid(), "Custom strategy")));
            await Until(() => store.Open(prior.Id).Setup?.Target.Count == 1234, "The debounce saves without a flush.");
            // Something else reading the file briefly must not cost a save.
            vm.SetText(SetupInput.Amount, "4321");
            var reader = File.OpenRead(Path.Combine(folder, "workspaces", $"{prior.Id:D}.bjworkspace"));
            var save = vm.SaveNowAsync();
            await Task.Delay(120);
            reader.Dispose();
            await save;
            Check(vm.StorageProblem == null && store.Open(prior.Id).Setup?.Target.Count == 4321, "A briefly locked file is still saved.");
            vm.Update(setup => setup with { Game = setup.Game with { Decks = 5 } });
            await vm.SaveNowAsync();
            var saved = store.Open(prior.Id);
            Check(saved.Id == prior.Id && saved.Name == prior.Name && saved.Bankroll == prior.Bankroll &&
                saved.AdditionalRuns.SequenceEqual(prior.AdditionalRuns) && saved.Setup?.Game.Decks == 5 &&
                saved.Config.Decks == 6 && saved.Config.FixedRounds == 4,
                "Saving preserves unrelated fields and the last resolved configuration.");
            vm.Update(setup => setup with { Game = setup.Game with { Decks = 4 } });
            vm.SetText(SetupInput.Amount, "99");
        }

        await using var restored = new SetupViewModel(repo, folder);
        Check(restored.CanRun && restored.Setup.Game.Decks == 4 &&
            restored.Setup.Target == new SimulationTarget(SimulationTargetKind.Shoes, 99) &&
            restored.Text(SetupInput.Seed) == ulong.MaxValue.ToString(CultureInfo.InvariantCulture) &&
            restored.Text(SetupInput.Workers) == "1" && restored.LowPriority && restored.Library.Strategies.Count == 1,
            "Dispose flushes the latest state and restart restores it.");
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

        var retry = Path.Combine(folder, "retry");
        var blocked = Path.Combine(retry, "workspaces");
        Directory.CreateDirectory(retry);
        await using (var vm = new SetupViewModel(repo, retry))
        {
            File.WriteAllText(blocked, "Blocks creating the directory.");
            var storageEvents = 0;
            vm.Changed += flags => { if (flags == SetupChange.Storage) storageEvents++; };
            vm.SetText(SetupInput.Amount, "11");
            await vm.SaveNowAsync();
            Check(vm.StorageProblem?.Contains(blocked) == true && storageEvents == 1, "Save failure reports its path.");
            File.Delete(blocked);
            vm.SetText(SetupInput.Amount, "12");
            await Until(() => vm.StorageProblem == null, "The next edit retries a failed save.");
            Check(storageEvents == 2 && new WorkspaceStore(blocked).List().Count == 1,
                "A successful retry clears the write error.");
        }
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
        File.SetLastWriteTimeUtc(badFile, DateTime.UtcNow.AddDays(-1));
        await using (var vm = new SetupViewModel(repo, folder))
            Check(vm.Text(SetupInput.Seed) == "13" && vm.StorageProblem == null,
                "An older damaged workspace does not trigger storage feedback.");

        var future = DateTimeOffset.UtcNow.AddDays(2);
        var unsupported = System.Text.Encoding.UTF8.GetBytes($"{{\"SchemaVersion\":99,\"SavedAtUtc\":\"{future:O}\"}}");
        File.WriteAllBytes(badFile, unsupported);
        File.SetLastWriteTimeUtc(badFile, DateTime.UtcNow.AddDays(-1));
        await using (var vm = new SetupViewModel(repo, folder))
            Check(vm.Text(SetupInput.Seed) == "13" && vm.StorageProblem?.Contains(badFile) == true,
                "An unreadable workspace with the latest saved timestamp is also reported.");
    }

    private static async Task CheckThrowingSaveHandler(string folder, RunRepository repo)
    {
        Directory.CreateDirectory(folder);
        var blocked = Path.Combine(folder, "workspaces");
        await using var vm = new SetupViewModel(repo, folder);
        File.WriteAllText(blocked, "Blocks writing the workspace.");
        var error = new InvalidOperationException("Storage handler failed.");
        vm.Changed += ThrowOnStorage;
        vm.SetText(SetupInput.Seed, "11");
        await CheckFault(vm.SaveNowAsync(), error);
        vm.Changed -= ThrowOnStorage;
        File.Delete(blocked);
        vm.SetText(SetupInput.Seed, "12");
        await vm.SaveNowAsync();
        var store = new WorkspaceStore(blocked);
        Check(vm.StorageProblem == null && store.Open(store.List().Single().Id).Seed == 12,
            "A throwing storage handler does not prevent subsequent saves.");

        void ThrowOnStorage(SetupChange flags)
        {
            if (flags == SetupChange.Storage) throw error;
        }
    }

    private static async Task CheckThrowingRunHandler(string folder)
    {
        var repo = new RunRepository(Path.Combine(folder, "runs"));
        await using var vm = new SetupViewModel(repo, folder);
        vm.SetText(SetupInput.Workers, "1");
        vm.Update(setup => setup with { Game = setup.Game with { FixedRounds = 3 },
            Target = new(SimulationTargetKind.Shoes, 1_000_000) });
        var error = new InvalidOperationException("Progress handler failed.");
        vm.Changed += ThrowOnProgress;
        vm.StartRun();
        await CheckFault(vm.RunFinished, error);
        vm.Changed -= ThrowOnProgress;
        Check(vm.Run.Phase == SetupRunPhase.Discarded && vm.CanRun,
            "The run enters its terminal state before the progress error is surfaced.");

        vm.StartRun();
        Check(vm.Run.Phase == SetupRunPhase.Running, "A new run can start after a throwing progress handler.");
        vm.CancelAndDiscard();
        var notifications = 0;
        vm.Changed += _ => notifications++;
        await vm.DisposeAsync();
        Check(vm.RunFinished.IsCompletedSuccessfully && vm.Run.Phase == SetupRunPhase.Discarded && notifications == 0,
            "Disposal waits for the run's terminal state and suppresses pending notifications.");
        vm.SetText(SetupInput.Seed, "*");
        Check(notifications == 0, "No additional notifications are raised after disposal.");

        void ThrowOnProgress(SetupChange flags)
        {
            if (flags != SetupChange.Run || vm.Run is not { Phase: SetupRunPhase.Running, Progress.Shoes: > 0 }) return;
            vm.CancelAndDiscard();
            throw error;
        }
    }

    private static async Task CheckFault(Task task, Exception expected)
    {
        try { await task; }
        catch (Exception error) when (ReferenceEquals(error, expected)) { return; }
        throw new InvalidOperationException($"Expected the notification failure \"{expected.Message}\".");
    }

    private static async Task CheckRuns(string folder, RunRepository repo)
    {
        await using var vm = new SetupViewModel(repo, folder);
        var ownerThread = Environment.CurrentManagedThreadId;
        vm.Changed += _ => Check(Environment.CurrentManagedThreadId == ownerThread,
            "Run and match updates are delivered on the owning thread.");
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
        vm.SetText(SetupInput.TableMinimum, "25");
        vm.SetText(SetupInput.TableMaximum, "60");
        var limits = new TableBetLimits(25m, 60m);
        var frozen = vm.Setup;
        vm.StartRun();
        var finish = vm.RunFinished;
        Check(vm.Run is { Phase: SetupRunPhase.Running, PlayerIndex: 1 } && !vm.CanRun,
            "Start uses the focal player's configured index and blocks another run.");
        vm.StartRun();
        Check(ReferenceEquals(finish, vm.RunFinished), "A second start does nothing.");
        vm.SetText(SetupInput.Seed, "100");
        vm.Update(setup => setup with { FocalPlayerId = first.Id, Game = setup.Game with { HitSoft17 = true }, TableMinimum = 30m });
        await finish;
        Check(vm.Run is { Phase: SetupRunPhase.Saved, RunId: not null, PlayerIndex: 1 } && vm.CanRun,
            $"RunFinished observes the applied saved state. {vm.Run.Error}");
        var published = await repo.OpenAsync(vm.Run.RunId!.Value);
        Check(published.Summary.Run.Players.Length == 2 &&
            published.Summary.Run.Players.Any(player => player.Coverage.Player == 1) &&
            !published.Summary.Run.Config.HitSoft17 && published.Summary.Replay[0].Identity.Seed == 99 &&
            vm.ResultBetLimits(published.Summary.Run.RunId) == limits,
            "Editing the setup and seed during the run preserves the published inputs.");
        await vm.MatchLookup;
        Check(vm.Match == null, "The saved run refreshes the current setup rather than the frozen setup.");
        vm.Update(_ => frozen);
        await vm.MatchLookup;
        Check(vm.Match?.PlayerIndex == 1 && vm.Match.RunId == vm.Run.RunId, "Matching returns the configured focal position.");
        var matchLookup = vm.MatchLookup;
        var matchedId = vm.Match!.RunId;
        vm.SetText(SetupInput.TableMinimum, "40");
        Check(vm.Match?.RunId == matchedId && ReferenceEquals(vm.MatchLookup, matchLookup) &&
            vm.ResultBetLimits(matchedId) == limits, "Editing limits keeps the match and preserves its saved limits.");
        vm.SetText(SetupInput.TableMinimum, "25");
        await CheckStaleMatch(Path.Combine(folder, "stale"), repo, frozen);

        vm.Update(setup => setup with { Target = new(SimulationTargetKind.Shoes, 1_000_000) });
        vm.StartRun();
        vm.StopAndSave();
        Check(vm.Run.Phase == SetupRunPhase.Stopping, "An immediate stop enters Stopping.");
        await vm.RunFinished;
        Check(vm.Run is { Phase: SetupRunPhase.Discarded, RunId: null, Error: null }, "Stop before any batch saves nothing.");

        var sawProgress = false;
        vm.Changed += StopWithProgress;
        vm.StartRun();
        await vm.RunFinished;
        vm.Changed -= StopWithProgress;
        Check(sawProgress && vm.Run is { Phase: SetupRunPhase.Saved, RunId: not null, PlayerIndex: 1 } &&
            (await repo.OpenAsync(vm.Run.RunId.Value)).Summary.Run.Reason == "SavedEarly", "Stop with progress publishes an early result.");
        await vm.MatchLookup;
        Check(vm.Match?.RunId == vm.Run.RunId, "Publishing refreshes an existing match.");

        var early = (await repo.OpenAsync(vm.Run.RunId!.Value)).Summary;
        Check(vm.Match!.Target == new SimulationTarget(SimulationTargetKind.Shoes, early.Run.Shoes),
            "Repeating an early result targets the shoes it finished.");
        vm.SetText(SetupInput.TableMinimum, "35");
        vm.RepeatMatch();
        await vm.RunFinished;
        var repeated = vm.Run.RunId is Guid repeatedId ? (await repo.OpenAsync(repeatedId)).Summary : null;
        Check(repeated != null && repeated.Run.RunId != early.Run.RunId && repeated.Run.DealerRounds == early.Run.DealerRounds &&
            repeated.Replay.Select(batch => batch.Identity).SequenceEqual(early.Replay.Select(batch => batch.Identity)) &&
            vm.ResultBetLimits(repeated.Run.RunId) == new TableBetLimits(35m, 60m),
            $"Rerun with the same cards deals the same cards into a new result. {vm.Run.Error}");
        await vm.SaveNowAsync();
        await using (var restored = new SetupViewModel(repo, folder))
            Check(restored.Setup.TableMinimum == 35m && restored.ResultBetLimits(published.Summary.Run.RunId) == limits &&
                restored.ResultBetLimits(repeated!.Run.RunId) == new TableBetLimits(35m, 60m), "Restart restores each saved result's own limits.");
        await vm.MatchLookup;

        var canceledAfterProgress = false;
        vm.Changed += CancelWithProgress;
        vm.StartRun();
        await vm.RunFinished;
        vm.Changed -= CancelWithProgress;
        Check(canceledAfterProgress && vm.Run is { Phase: SetupRunPhase.Discarded, RunId: null } &&
            (await repo.FindAsync()).Count == 3, "Cancel discards completed batches without publishing.");

        var failing = new RunRepository(Path.Combine(folder, "publication-failure"),
            beforeRename: () => throw new IOException("Publication blocked for check."));
        await using var failed = new SetupViewModel(failing, Path.Combine(folder, "failed"));
        failed.Update(_ => frozen);
        failed.SetText(SetupInput.Workers, "1");
        failed.StartRun();
        await failed.DisposeAsync();
        await failed.RunFinished;
        Check(failed.Run is { Phase: SetupRunPhase.Failed, RunId: null, Error: "Publication blocked for check." },
            "A publication error is reported and disposal lets the run finish.");

        void StopWithProgress(SetupChange flags)
        {
            if (flags != SetupChange.Run || vm.Run is not { Phase: SetupRunPhase.Running, Progress.Shoes: > 0 }) return;
            sawProgress = true;
            vm.StopAndSave();
        }

        void CancelWithProgress(SetupChange flags)
        {
            if (flags != SetupChange.Run || vm.Run is not { Phase: SetupRunPhase.Running, Progress.Shoes: > 0 }) return;
            canceledAfterProgress = true;
            vm.CancelAndDiscard();
            Check(vm.Run.Phase == SetupRunPhase.Stopping, "Cancel enters Stopping.");
        }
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

        SetupChange reported = SetupChange.None;
        vm.Changed += flags => reported = flags;
        vm.Update(value => value with { Game = value.Game with { HitSoft17 = true } });
        Check(vm.Match == null && reported == (SetupChange.Setup | SetupChange.Match), "An edit clears the old match immediately.");
        await Until(() => started.Count == 1, "The edited catalog request starts.");
        started.TryDequeue(out var edited);
        edited!.SetResult(candidates);
        await vm.MatchLookup;
        Check(vm.Match == null, "The changed game has no compatible result.");
    }

    private static async Task CheckFrozenLibrary(string folder)
    {
        var repo = new RunRepository(Path.Combine(folder, "runs"));
        await using var vm = new SetupViewModel(repo, folder);
        var custom = new BasicStrategy(Guid.NewGuid(), "Stand on hard 16 against ten")
        {
            Edits = [new(new(HandKind.Hard, 16, 10), [PlayAction.Stand])]
        };
        vm.UpdateLibrary(library => library.Save(custom));
        vm.Update(setup => setup with
        {
            Players = [setup.Players[0] with { Overrides = new(custom.Id) }],
            Game = setup.Game with { FixedRounds = 3 },
            Target = new(SimulationTargetKind.Shoes, 2)
        });
        vm.SetText(SetupInput.Workers, "1");
        vm.StartRun();
        vm.UpdateLibrary(library => library.Save(custom with { Edits = [] }));
        await vm.RunFinished;
        Check(vm.Run is { Phase: SetupRunPhase.Saved, RunId: not null }, $"The custom strategy run saved. {vm.Run.Error}");
        var result = await repo.OpenAsync(vm.Run.RunId!.Value);
        Check(result.Summary.Run.Config.Players[0].Strategy?.Contains("= H 16 10 S") == true,
            "A library edit during the run leaves its original strategy in the archive.");
    }

    private static async Task CheckQueue(string folder)
    {
        var repo = new RunRepository(Path.Combine(folder, "runs"));
        SetupQueueEntry entry;
        Guid queuedRunId;
        await using (var vm = new SetupViewModel(repo, folder))
        {
            vm.SetText(SetupInput.Workers, "1");
            vm.SetText(SetupInput.Seed, "54");
            vm.Update(setup => setup with { Target = new(SimulationTargetKind.Shoes, 2) });
            vm.SetText(SetupInput.Amount, "oops");
            Check(!await vm.AddToQueueAsync("Invalid"), "Invalid text blocks adding to the queue.");
            vm.ClearText(SetupInput.Amount);
            vm.SetText(SetupInput.TableMinimum, "25");
            vm.SetText(SetupInput.TableMaximum, "60");
            Check(await vm.AddToQueueAsync("Frozen inputs"), "A valid setup can be queued.");
            entry = vm.Queue.Single();
            Check(await vm.AddToQueueAsync("Remove me") && await vm.RemoveQueuedAsync(vm.Queue[1].Id),
                "A queue entry can be removed.");
            vm.SetText(SetupInput.Seed, "55");
            vm.SetText(SetupInput.TableMinimum, "35");
            vm.Update(setup => setup with { Game = setup.Game with { HitSoft17 = true } });

            vm.StartRun();
            var direct = vm.RunFinished;
            vm.StartQueue();
            Check(vm.RunFinished == direct && !vm.IsQueueRunning, "The queue waits for a normal run to end.");
            vm.CancelAndDiscard();
            await direct;
        }

        await using (var vm = new SetupViewModel(repo, folder))
        {
            Check(vm.Queue.Single().Id == entry.Id && vm.Setup.Game.HitSoft17 && !vm.Queue[0].Config.HitSoft17 &&
                vm.Setup.TableMinimum == 35m && vm.Queue[0].BetLimits == new TableBetLimits(25m, 60m),
                "Restart restores the pending scenario with its frozen inputs.");
            vm.SetText(SetupInput.Amount, "oops");
            vm.StartQueue();
            var queued = vm.RunFinished;
            vm.StartRun();
            Check(vm.RunFinished == queued && vm.IsQueueRunning && !vm.CanRun,
                "The frozen queue can run with a current draft error and holds the run slot.");
            await queued;
            Check(vm.Run is { Phase: SetupRunPhase.Saved, RunId: not null } && vm.Queue.IsEmpty,
                $"A saved queue entry is removed. {vm.Run.Error}");
            queuedRunId = vm.Run.RunId!.Value;
            var result = await repo.OpenAsync(queuedRunId);
            Check(!result.Summary.Run.Config.HitSoft17 && result.Summary.Replay[0].Identity.Seed == 54,
                "The queued run uses the frozen rules and seed.");
        }

        await using var restored = new SetupViewModel(repo, folder);
        Check(restored.Queue.IsEmpty && restored.ResultBetLimits(queuedRunId) == new TableBetLimits(25m, 60m),
            "The completed entry stays removed and its result keeps the queued limits after restart.");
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
