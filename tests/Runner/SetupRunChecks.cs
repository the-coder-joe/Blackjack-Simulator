using System.Text.Json;
using Blackjack.Application;
using Microsoft.Data.Sqlite;
using System.Diagnostics;

internal static class SetupRunChecks
{
    private static readonly SimulationRunOptions Options = new(WorkerCount: 1, ShoesPerBatch: 1, LowPriority: true);

    internal static async Task RunAsync()
    {
        var elapsed = Stopwatch.StartNew();
        var path = Path.Combine(Path.GetTempPath(), $"blackjack-setup-{Guid.NewGuid():N}");
        try
        {
            var repository = new RunRepository(path);
            var (setup, library) = CreateSetup();
            var oldSetup = JsonSerializer.Deserialize<GameSetup>("{}")!;
            using var oldJson = JsonDocument.Parse(JsonSerializer.Serialize(oldSetup));
            Check(oldSetup.TableMinimum == null && oldSetup.TableMaximum == null &&
                !oldJson.RootElement.TryGetProperty(nameof(GameSetup.TableMinimum), out _) &&
                !oldJson.RootElement.TryGetProperty(nameof(GameSetup.TableMaximum), out _),
                "old setup JSON defaults to no table limits and omits unset limits");
            var limited = setup with { TableMinimum = 25.50m, TableMaximum = 60m };
            foreach (var (scenario, field) in new[]
            {
                (setup with { TableMinimum = 0 }, SetupField.TableMinimum),
                (setup with { TableMaximum = -1 }, SetupField.TableMaximum),
                (setup with { TableMaximum = 7.501m }, SetupField.TableMaximum),
                (limited with { TableMaximum = 25 }, SetupField.TableMinimum)
            })
            {
                var invalidLimits = SetupResolver.Resolve(scenario, library);
                Check(invalidLimits.Config == null && invalidLimits.Issues.Any(issue =>
                    issue is { Severity: SetupSeverity.Error, Section: SetupSection.Table } && issue.Field == field),
                    "invalid limits produce a table field error");
            }
            var invalid = SetupRun.Start(repository, setup with { Players = [] }, library, 42, Options);
            Check(await invalid.Completion is { Status: SimulationStatus.Failed, RunId: null,
                Error: SetupRunBlockedException }, "resolver errors block publication");

            var session = SetupRun.Start(repository, setup, library, 42, Options);
            var edited = library.Save(library.Strategies[0] with { Edits = [] });
            var changedSetup = setup with
            {
                Game = setup.Game with { FixedRounds = 3 }, Target = new(SimulationTargetKind.Shoes, 5)
            };
            var result = await session.Completion;
            Check(result is { Status: SimulationStatus.Completed, RunId: not null, Error: null },
                $"setup run publishes: {result.Error}");
            var terminal = new List<SetupRunUpdate>();
            await foreach (var update in session.ReadUpdatesAsync()) terminal.Add(update);
            Check(terminal.Count == 1 && terminal[0].Terminal == result && terminal[0].Progress?.Shoes == 2,
                "a slow reader gets the published terminal update");

            var saved = await repository.OpenAsync(result.RunId!.Value);
            var run = saved.Summary.Run;
            var player = run.Players.Single();
            Check(run.Config.Players.Single().Strategy?.Contains("= H 16 10 S") == true &&
                run.Config.Players.Single().CountTags?.EndsWith(";mode=running") == true &&
                run.Config.NaturalNumerator == 3 && run.Config.NaturalDenominator == 2 &&
                run.Config.FixedRounds != changedSetup.Game.FixedRounds && run.Target != changedSetup.Target &&
                saved.Summary.Replay[0].Identity.Seed == 42, "published inputs survive edits to setup and library");

            var renamed = library with
            {
                Strategies = [library.Strategies[1], library.Strategies[0] with
                    { Name = "Renamed strategy", Edits = library.Strategies[0].Edits.Reverse() }],
                Counts = [library.Counts[1], library.Counts[0] with
                    { Name = "Renamed count", Deviations = library.Counts[0].Deviations.Reverse() }],
                Players = [library.Players[1], library.Players[0] with { Name = "Renamed player" }]
            };
            var equivalent = setup with { Game = setup.Game with
                { MaxShoes = 5, BudgetBytes = 96UL << 20, NaturalNumerator = 9, NaturalDenominator = 6 } };
            var candidates = await repository.FindAsync();
            Check(SetupRun.FindMatch(SetupResolver.Resolve(equivalent, renamed), candidates)?.Summary.Run.RunId == result.RunId,
                "match survives rename, reordering, equivalent payout and execution limits");
            var limitedResolution = SetupResolver.Resolve(limited, library);
            Check(JsonSerializer.Serialize(limitedResolution.Config) ==
                JsonSerializer.Serialize(SetupResolver.Resolve(setup, library).Config) &&
                (await repository.FindMatchAsync(limitedResolution))?.Summary.Run.RunId == result.RunId,
                "table limits leave simulator inputs and indexed matching unchanged");
            var expanded = setup with { Players = [setup.Players[0] with { Record = CollectionFlags.Distribution }] };
            Check(SetupRun.FindMatch(SetupResolver.Resolve(expanded, library), candidates) == null &&
                SetupRun.FindMatch(SetupResolver.Resolve(setup, edited), candidates) == null &&
                SetupRun.FindMatch(SetupResolver.Resolve(setup, library.Save(library.Counts[0] with
                    { Tags = library.Counts[0].Tags.SetItem(0, 0) })), candidates) == null,
                "missing coverage and changed count or strategy do not match");

            foreach (var resolution in new[] { SetupResolver.Resolve(equivalent, renamed),
                SetupResolver.Resolve(expanded, library), SetupResolver.Resolve(setup, edited) })
            {
                var expected = SetupRun.FindMatch(resolution, candidates, result.RunId);
                var indexed = await repository.FindMatchAsync(resolution, result.RunId);
                Check(expected?.Summary.Run.RunId == indexed?.Summary.Run.RunId, "indexed match agrees with catalog scan");
            }

            using (var database = new SqliteConnection($"Data Source={Path.Combine(path, "catalog.sqlite3")};Pooling=False"))
            {
                database.Open();
                using var reset = database.CreateCommand();
                reset.CommandText = "UPDATE archives SET specification = 'old-unnormalized-id'; PRAGMA user_version = 0;";
                reset.ExecuteNonQuery();
            }
            var migratedMatch = await new RunRepository(path).FindMatchAsync(SetupResolver.Resolve(equivalent, renamed));
            Check(migratedMatch?.Summary.Run.RunId == result.RunId, "indexed lookup upgrades existing game IDs");

            var fractionRun = await repository.PublishAsync(saved with
            {
                Summary = saved.Summary with
                {
                    ArchiveId = Guid.NewGuid(),
                    Run = run with
                    {
                        RunId = Guid.NewGuid(), JobId = Guid.NewGuid(), SampleId = Guid.NewGuid(),
                        Config = run.Config with { NaturalNumerator = 9, NaturalDenominator = 6 }
                    }
                }
            });
            var fractionResolution = SetupResolver.Resolve(setup, library);
            var fractionCandidates = await repository.FindAsync();
            Check(SetupRun.FindMatch(fractionResolution, fractionCandidates, fractionRun.Run.RunId)?.Summary.Run.RunId ==
                fractionRun.Run.RunId &&
                (await repository.FindMatchAsync(fractionResolution, fractionRun.Run.RunId))?.Summary.Run.RunId ==
                fractionRun.Run.RunId, "indexed lookup matches archives with a different payout fraction");

            var workspaces = new WorkspaceStore(Path.Combine(path, "workspaces"));
            foreach (var metadata in new[] { "", ",\"QueueMetadata\":null",
                ",\"QueueMetadata\":[null,{\"Name\":\"Named\",\"Seed\":9,\"Target\":{\"Kind\":0,\"Count\":3}}]" })
            {
                var id = Guid.NewGuid();
                Directory.CreateDirectory(Path.Combine(path, "workspaces"));
                var file = Path.Combine(path, "workspaces", $"{id:D}.bjworkspace");
                var config = JsonSerializer.Serialize(run.Config);
                var json = $$"""{"SchemaVersion":1,"Id":"{{id:D}}","Seed":99,"Shoes":2,"Queue":[{{config}},{{config}}],"SummaryMetrics":[0],"ChartMetric":1,"ActivePlayer":2{{metadata}}}""";
                File.WriteAllText(file, json);
                var legacy = workspaces.Open(id);
                Check(legacy.SchemaVersion == 2 && legacy.Queue.Count == 2 && legacy.RunBetLimits == null &&
                    legacy.Queue.All(item => !item.BetLimits.IsSet) &&
                    legacy.Queue[0] is { Name: "Scenario 1", Seed: 99, FirstStream: null } &&
                    legacy.Queue[0].Target == new SimulationTarget(SimulationTargetKind.Shoes, 2) &&
                    legacy.Queue[1].Seed == (metadata.Contains("Named") ? 9UL : 99UL) &&
                    legacy.Queue[0].Id == workspaces.Open(id).Queue[0].Id && File.ReadAllText(file) == json,
                    "legacy queue defaults, stable identities and read-only migration");
                if (metadata.Length == 0)
                {
                    var migrated = await Task.WhenAll(legacy.Queue.Select(entry =>
                        SetupRun.Start(repository, entry, Options, legacy.Queue).Completion));
                    var entries = await Task.WhenAll(migrated.Select(item => repository.OpenAsync(item.RunId!.Value)));
                    Check(!Streams(entries[0]).Intersect(Streams(entries[1])).Any(),
                        "legacy entries receive disjoint streams when started");
                }
            }

            var queued = await SetupRun.AppendToQueueAsync(repository, new() { Setup = limited }, limited, library, 99, "Knock-Out");
            var entry = queued.Queue.Single();
            Check(entry.Config.Players.SequenceEqual(run.Config.Players) &&
                !entry.Config.Players.SequenceEqual(SetupResolver.Resolve(setup, edited).Config!.Players),
                "queued inputs are frozen");
            var storedWorkspace = workspaces.Open(workspaces.Save(queued).Id);
            var stored = storedWorkspace.Queue.Single();
            Check(stored.Id == entry.Id && stored.FirstStream == entry.FirstStream &&
                storedWorkspace.Setup is { TableMinimum: 25.50m, TableMaximum: 60m } &&
                stored.BetLimits == new TableBetLimits(25.50m, 60m) &&
                stored.Config.Players.SequenceEqual(entry.Config.Players) &&
                SetupRun.RemoveFromQueue(queued, 0).Queue.IsEmpty, "queue round trip and removal");
            var direct99 = await SetupRun.Start(repository, setup, library, 99, Options, queued.Queue).Completion;
            var queuedResults = await RunQueue(repository, [stored]);
            var queued99 = queuedResults.Single().Run.Terminal!;
            var queuedSaved = await repository.OpenAsync(queued99.RunId!.Value);
            var directSaved = await repository.OpenAsync(direct99.RunId!.Value);
            Check(!Streams(directSaved).Intersect(Streams(queuedSaved)).Any(), "direct start avoids the queue reservation");
            var directJob = Guid.NewGuid();
            var explicitDirect = await repository.RunAndSaveAsync(new("explicit", run.Config, 99,
                entry.FirstStream!.Value, entry.Target), Options, directJob);
            CheckReplay(queuedSaved, await repository.OpenAsync(explicitDirect!.Run.RunId),
                "queued and direct scenarios agree with identical replay inputs");
            await CheckQueue(Path.Combine(path, "queue"), setup, library);

            var ramp = SetupRun.DefaultResultsRamp(run, player.PlayerId);
            var bounded = SetupRun.DefaultResultsRamp(run, player.PlayerId, stored.BetLimits);
            Check(bounded.X[20] == 25.50m && bounded.X[23] == 50m && bounded.X[25] == 60m &&
                bounded.Y.SequenceEqual(bounded.X), "example bets clamp each spot and preserve in-range bets");
            Check(SetupRun.DefaultResultsRamp(run, player.PlayerId, new(25.50m, null)).X[25] == 120m &&
                SetupRun.DefaultResultsRamp(run, player.PlayerId, new(null, 7.50m)).X.All(bet => bet == 7.50m),
                "either table limit works independently");
            Check(ramp is { Signal: CountKey.Running, Rounding: CountRounding.Floor } &&
                saved.Data.Any(data => data.Data.Rows.Any(row => row.Key.Count == -28 && row.Key.Depth == 0)),
                "real eight-deck Knock-Out coverage starts at -28");
            var endCell = Enumerable.Repeat(0m, 41).ToArray();
            endCell[0] = 10;
            var tail = Pricing.Evaluate(saved, player.PlayerId, ramp with { X = endCell, Y = endCell });
            Check(Pricing.Evaluate(saved, player.PlayerId, ramp).UnavailableReason == null &&
                Pricing.Evaluate(saved, player.PlayerId, new(ramp.X, ramp.Y)).UnavailableReason != null &&
                tail.UnavailableReason == null && Math.Abs(tail.AverageBet - 10) < 1e-9,
                "Knock-Out prices through the -20 end cell and fails with the previous ramp");
            foreach (var signal in new[] { CountKey.Rounded, CountKey.None })
            {
                var profile = player with { Coverage = player.Coverage with { Signal = signal, Rounding = CountRounding.Truncate } };
                var defaults = SetupRun.DefaultResultsRamp(run with { Players = [profile] }, player.PlayerId);
                Check(defaults.Signal == signal && defaults.Rounding == CountRounding.Truncate &&
                    (signal == CountKey.None ? defaults.X.All(wager => wager == 10) : defaults.X.SequenceEqual(ramp.X)),
                    "rounded ramps keep the wager schedule and uncounted ramps are flat");
            }

            var fresh = await SetupRun.Start(repository, setup, library, 42, Options).Completion;
            var independent = await repository.OpenAsync(fresh.RunId!.Value);
            var compared = Pricing.Compare(saved, player.PlayerId, ramp, independent,
                independent.Summary.Run.Players[0].PlayerId, ramp);
            var pooled = await CombinedSample.OpenAsync(repository, run.RunId, [independent.Summary.Run.RunId]);
            Check(!Streams(saved).Intersect(Streams(independent)).Any() &&
                JsonSerializer.Serialize(saved.Data) != JsonSerializer.Serialize(independent.Data) &&
                pooled.Summary.Run.Shoes == 4 && compared.Relationship == SampleRelationship.Independent &&
                compared.StandardError.HasValue, "same seed has independent cards and uncertainty, and can be pooled");
            var rejected = await SetupRun.Repeat(repository, pooled.Summary, Options).Completion;
            Check(rejected.Error is NotSupportedException, "pooled replay is explicitly rejected");
            await CheckRepeat(repository, saved);
            var roundTarget = setup with { Target = new(SimulationTargetKind.MinimumDealerRounds, 3) };
            var roundsRun = await SetupRun.Start(repository, roundTarget, library, 42,
                Options with { ShoesPerBatch = 2 }).Completion;
            var roundsSaved = await repository.OpenAsync(roundsRun.RunId!.Value);
            Check(roundsSaved.Summary.Run.Shoes == 4, "round target overshoots in whole batches");
            await CheckRepeat(repository, roundsSaved);

            var longSetup = setup with { Target = new(SimulationTargetKind.Shoes, 1_000_000) };
            var early = await StopAfterProgress(repository, longSetup, library);
            Check(early is { Status: SimulationStatus.SavedEarly, RunId: not null },
                $"stop and save publishes the accepted prefix: {early.Status} {early.Error}");
            var earlySaved = await repository.OpenAsync(early.RunId!.Value);
            Check(earlySaved.Summary.Run.Reason == "SavedEarly" && earlySaved.Summary.Run.Shoes < longSetup.Target.Count,
                "saved early retains actual shoes");
            await CheckRepeat(repository, earlySaved);
            int savedCount = (await repository.FindAsync()).Count;
            var spillSetup = longSetup with { Game = longSetup.Game with { FixedRounds = 0 },
                Players = [longSetup.Players[0] with { Record = CollectionFlags.Distribution }] };
            var discarded = await StopAfterProgress(repository, spillSetup, library, path);
            Check(discarded is { Status: SimulationStatus.Discarded, RunId: null } &&
                (await repository.FindAsync()).Count == savedCount && !Directory.EnumerateFiles(path, "*.tmp").Any(),
                "discard publishes nothing and cleans staging");

            var exhausted = setup with
            {
                Game = setup.Game with { Decks = 1, Burns = 47, Cut = 0 },
                Target = new(SimulationTargetKind.Shoes, 128)
            };
            var failure = await SetupRun.Start(repository, exhausted, library, 42, Options).Completion;
            Check(failure is { Status: SimulationStatus.Failed, RunId: null,
                Error.InnerException: NativeSimulationException { Status: 4 } }, $"native exhaustion surfaces: {failure.Status} {failure.Error}");

            var sized = await SetupRun.Start(repository, setup with { Target = new(SimulationTargetKind.MinimumDealerRounds, 3_000_000) },
                library, 42, new()).Completion;
            Check((await repository.OpenAsync(sized.RunId!.Value)).Summary.Replay.Count() is > 300 and <= 450, "automatic batches limit groups");

            var broken = new RunRepository(Path.Combine(path, "broken"),
                beforeRename: () => throw new IOException("Publication blocked for test."));
            var failedSave = SetupRun.Start(broken, setup, library, 42, Options);
            var failedResult = await failedSave.Completion;
            Check(failedResult is { Status: SimulationStatus.Failed, RunId: null, Error: IOException },
                "publication failure surfaces");
            var reportedFailure = false;
            await foreach (var update in failedSave.ReadUpdatesAsync())
                reportedFailure |= update.Terminal == failedResult;
            Check(reportedFailure, "the terminal update includes the publication failure");

            await CheckReservations(path, repository, setup, library, run.Config);
            await CheckFilteredPricing(repository, setup, library);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        Console.WriteLine($"Setup run, queue, matching and Results checks passed in {elapsed.Elapsed.TotalSeconds:F2} s.");
    }

    private static IEnumerable<ulong> Streams(SavedRun run) => run.Summary.Replay.Select(batch => batch.Identity.Stream);

    private static async Task<List<SetupQueueUpdate>> RunQueue(RunRepository repository, IReadOnlyList<SetupQueueEntry> entries)
    {
        var results = new List<SetupQueueUpdate>();
        await new SetupQueueRun(repository, entries, Options, update =>
        {
            if (update.Run.Terminal != null) results.Add(update);
            return Task.CompletedTask;
        }).Completion.WaitAsync(TimeSpan.FromSeconds(30));
        return results;
    }

    private static async Task CheckQueue(string path, GameSetup setup, SetupLibrary library)
    {
        var repository = new RunRepository(path);
        var store = new WorkspaceStore(Path.Combine(path, "workspaces"));
        var queued = new WorkspaceSnapshot();
        foreach (var name in new[] { "First", "Bad target", "Last", "Remove" })
            queued = await SetupRun.AppendToQueueAsync(repository, queued, setup, library, 81, name);
        queued = SetupRun.RemoveFromQueue(queued, 3);
        var editedLibrary = library.Save(library.Strategies[0] with { Edits = [] }).Save(
            library.Counts[0] with { Tags = library.Counts[0].Tags.SetItem(0, 0) });
        var editedSetup = setup with { Game = setup.Game with { FixedRounds = 3 } };
        queued = store.Save(queued with { Setup = editedSetup, Queue = queued.Queue.SetItem(1, queued.Queue[1] with
        {
            Target = new(SimulationTargetKind.Shoes, 0)
        }) });
        var reopened = store.Open(queued.Id);
        var updates = await RunQueue(repository, reopened.Queue);
        Check(updates.Select(u => (u.Position, u.Entry.Name, u.Run.Terminal!.Status)).SequenceEqual(new[]
        {
            (1, "First", SimulationStatus.Completed), (2, "Bad target", SimulationStatus.Failed),
            (3, "Last", SimulationStatus.Completed)
        }) && updates[1].Run.Terminal?.Error != null, "queue order, failure details, continuation and removal");

        // Leave the original workspace on disk to reproduce a restart before the queue was updated.
        repository = new(path);
        var replayed = await RunQueue(repository, store.Open(queued.Id).Queue);
        Check(replayed.Select(u => u.Run.Terminal!.RunId).SequenceEqual(updates.Select(u => u.Run.Terminal!.RunId)) &&
            (await repository.FindAsync()).Count == 2, "restart skips saved scenarios by their queue identity");

        var frozen = (await repository.OpenAsync(updates[0].Run.Terminal!.RunId!.Value)).Summary.Run;
        var edited = SetupResolver.Resolve(reopened.Setup!, editedLibrary).Config!;
        Check(frozen.Config.FixedRounds != edited.FixedRounds &&
            frozen.Config.Players.Single().Strategy != edited.Players.Single().Strategy &&
            frozen.Config.Players.Single().CountTags != edited.Players.Single().CountTags,
            "queued archive keeps its frozen rules, strategy and count after workspace round trip");

        foreach (bool restart in new[] { true, false })
        {
            var renamePath = Path.Combine(path, restart ? "restart" : "retry");
            var ambiguous = new RunRepository(renamePath, afterRename: () => throw new IOException("Interrupted after save."));
            Check((await RunQueue(ambiguous, [reopened.Queue[0]])).Single().Run.Terminal!.Status == SimulationStatus.Failed,
                "interruption after archive rename leaves the workspace behind");
            var recovered = restart ? new RunRepository(renamePath) : ambiguous;
            var recovery = (await RunQueue(recovered, [reopened.Queue[0]])).Single().Run.Terminal;
            Check(recovery is { Status: SimulationStatus.Completed, RunId: not null } &&
                (await recovered.FindAsync()).Single().Summary.Run.RunId == recovery.RunId,
                "unindexed published archive is recovered before retrying its queued scenario");
        }

        foreach (var mode in new[] { SimulationStopMode.StopAndSave, SimulationStopMode.CancelAndDiscard })
        {
            var longSetup = setup with { Target = new(SimulationTargetKind.MinimumDealerRounds, 100_000_000) };
            var stopQueue = await SetupRun.AppendToQueueAsync(repository, new(), longSetup, library, 82, "Stop here");
            stopQueue = await SetupRun.AppendToQueueAsync(repository, stopQueue, setup, library, 83, "Keep queued");
            var controller = new TaskCompletionSource<SetupQueueRun>(TaskCreationOptions.RunContinuationsAsynchronously);
            var changes = new List<SetupQueueUpdate>();
            var session = new SetupQueueRun(repository, stopQueue.Queue, Options, async update =>
            {
                changes.Add(update);
                if (update.Run is { Terminal: null, Progress.Shoes: > 0 }) (await controller.Task).Stop(mode);
            });
            controller.SetResult(session);
            await session.Completion.WaitAsync(TimeSpan.FromSeconds(30));
            var terminal = changes.Last().Run.Terminal;
            Check(changes.All(u => u.Position == 1) && (mode == SimulationStopMode.StopAndSave
                ? terminal is { Status: SimulationStatus.SavedEarly, RunId: not null }
                : terminal is { Status: SimulationStatus.Discarded, RunId: null }),
                $"{mode} affects the current scenario and leaves the rest unstarted");
        }
    }

    private static void CheckReplay(SavedRun expected, SavedRun actual, string description)
        => Check(expected.Summary.Replay.Select(batch => batch.Identity)
            .SequenceEqual(actual.Summary.Replay.Select(batch => batch.Identity)) &&
            JsonSerializer.Serialize(expected.Data) == JsonSerializer.Serialize(actual.Data), description);

    private static async Task CheckRepeat(RunRepository repository, SavedRun saved)
    {
        var repeat = await SetupRun.Repeat(repository, saved.Summary,
            Options with { WorkerCount = 3, ShoesPerBatch = 7 }).Completion;
        Check(repeat is { Status: SimulationStatus.Completed, RunId: not null }, $"repeat publishes: {repeat.Error}");
        CheckReplay(saved, await repository.OpenAsync(repeat.RunId!.Value), "repeat preserves all batches and data");
    }

    private static async Task CheckReservations(string path, RunRepository repository, GameSetup setup,
        SetupLibrary library, SimulationConfig config)
    {
        var importSource = new RunRepository(Path.Combine(path, "source"));
        const ulong high = (1UL << 63) - (1UL << 32);
        foreach (var stream in new[] { 0UL, high })
        {
            var source = await importSource.RunAndSaveAsync(new("import", config, 700, stream, setup.Target),
                Options, Guid.NewGuid());
            var archive = (await importSource.FindAsync(new(RunId: source!.Run.RunId))).Single();
            await repository.ImportAsync(archive.ArchivePath);
            var occupied = new SetupQueueEntry(Guid.NewGuid(), "Occupied", config, 99, stream, setup.Target);
            var blocked = await SetupRun.Start(repository, occupied, Options).Completion;
            Check(blocked.Error is InvalidOperationException, "saved streams block queue reservations regardless of seed");
        }

        const ulong block = 1UL << 32;
        var next = await SetupRun.AppendToQueueAsync(repository, new(), setup, library, 99, "Probe");
        var reserved = next.Queue.Single();
        ulong cursor = reserved.FirstStream!.Value + block;
        var imported = await importSource.RunAndSaveAsync(new("import-at-cursor", config, 701, cursor,
            setup.Target), Options, Guid.NewGuid());
        var cursorArchive = (await importSource.FindAsync(new(RunId: imported!.Run.RunId))).Single();
        await repository.ImportAsync(cursorArchive.ArchivePath);
        // A previously saved workspace can reserve a block beyond the allocator's current cursor.
        var future = new SetupQueueEntry(Guid.NewGuid(), "Future", config, 99, cursor + block, setup.Target);
        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(seed =>
            SetupRun.Start(repository, setup, library, (ulong)seed, Options, [future]).Completion));
        Check(runs.All(run => run.Status == SimulationStatus.Completed), "concurrent starts complete");
        var saved = await Task.WhenAll(runs.Select(run => repository.OpenAsync(run.RunId!.Value)));
        var streams = saved.SelectMany(Streams).ToArray();
        Check(streams.Distinct().Count() == streams.Length && !streams.Contains(cursor) &&
            !streams.Contains(cursor + 1) && streams.All(stream =>
            stream < future.FirstStream || stream >= future.FirstStream + block),
            "concurrent starts do not overlap each other or persisted queue reservations");

        var unreadable = Path.Combine(path, "catalog-blocked");
        File.WriteAllText(unreadable, "");
        var failed = await SetupRun.Start(new RunRepository(unreadable), setup, library, 42, Options).Completion;
        Check(failed is { Status: SimulationStatus.Failed, Error: IOException }, "an unreadable catalog blocks allocation");
    }

    private static async Task CheckFilteredPricing(RunRepository repository, GameSetup setup, SetupLibrary library)
    {
        var second = setup.Players[0] with { Id = Guid.NewGuid(), Name = "Second player" };
        var twoPlayers = setup with
        {
            Players = [setup.Players[0], second],
            Seats = [setup.Seats[0], new(2, second.Id)],
            Target = new(SimulationTargetKind.Shoes, 32)
        };
        var result = await SetupRun.Start(repository, twoPlayers, library, 42, Options).Completion;
        Check(result is { Status: SimulationStatus.Completed, RunId: not null }, $"two recorded players publish: {result.Error}");
        var id = result.RunId!.Value;
        var full = await repository.OpenAsync(id);
        var catalog = (await repository.FindAsync(new RunQuery(RunId: id))).Single();
        Check(catalog.Summary.Run.Players.Length == 2, "catalog lists both recorded players");
        foreach (var player in catalog.Summary.Run.Players)
        {
            var filtered = await repository.OpenAsync(id, player.PlayerId);
            Check(filtered.Data.Length > 0 && filtered.Data.All(entry => entry.Data.Coverage.Player == player.Coverage.Player),
                "filtered open materializes only the selected player");
            var ramp = SetupRun.DefaultResultsRamp(full.Summary.Run, player.PlayerId);
            var expected = Pricing.Evaluate(full, player.PlayerId, ramp);
            var actual = Pricing.Evaluate(filtered, player.PlayerId, ramp);
            Check(expected.UnavailableReason == null && expected.StandardError.HasValue &&
                SameMetrics(expected, actual) && expected.Counts.Count == actual.Counts.Count &&
                expected.Counts.Zip(actual.Counts).All(pair =>
                    pair.First with { Metrics = pair.Second.Metrics } == pair.Second &&
                    SameMetrics(pair.First.Metrics, pair.Second.Metrics)),
                $"filtered pricing and uncertainty match exactly for configured player {player.Coverage.Player}");
        }
    }

    private static bool SameMetrics(PriceResult expected, PriceResult actual)
        => expected with { Counts = actual.Counts, Histogram = actual.Histogram } == actual &&
            (expected.Histogram == null ? actual.Histogram == null :
                actual.Histogram != null && expected.Histogram.SequenceEqual(actual.Histogram));

    private static async Task<SetupRunResult> StopAfterProgress(RunRepository repository, GameSetup setup,
        SetupLibrary library, string? spillDirectory = null)
    {
        var session = SetupRun.Start(repository, setup, library, 42, Options with { ShoesPerBatch = 16 });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await foreach (var update in session.ReadUpdatesAsync(timeout.Token))
            {
                if (update.Terminal != null || update.Progress?.Shoes is not > 0) continue;
                if (spillDirectory == null) session.StopAndSave();
                else
                {
                    if (!Directory.EnumerateFiles(spillDirectory, ".blackjack-collection-*.tmp").Any()) continue;
                    session.CancelAndDiscard();
                }
                break;
            }
        }
        finally
        {
            session.CancelAndDiscard();
            await session.Completion;
        }
        return await session.Completion;
    }

    private static (GameSetup Setup, SetupLibrary Library) CreateSetup()
    {
        var strategy = new BasicStrategy(Guid.NewGuid(), "Strategy")
        {
            Edits = [new(new(HandKind.Hard, 16, 10), [PlayAction.Stand]),
                new(new(HandKind.Hard, 15, 10), [PlayAction.Stand])]
        };
        var count = SetupLibrary.KnockOut with
        {
            Id = Guid.NewGuid(), Deviations = [new(new(HandKind.Hard, 13, 2), PlayAction.Hit, -20, true),
                new(new(HandKind.Hard, 12, 2), PlayAction.Stand, 3)]
        };
        var template = new SavedPlayer(Guid.NewGuid(), "Counter", new(strategy.Id, count.Id));
        var library = new SetupLibrary
        {
            Strategies = [strategy, new(Guid.NewGuid(), "Other strategy")],
            Counts = [count, SetupLibrary.HiLo with { Id = Guid.NewGuid() }],
            Players = [template, new(Guid.NewGuid(), "Other player", new(strategy.Id))]
        };
        var id = Guid.NewGuid();
        var setup = new GameSetup
        {
            Game = new() { Decks = 8, FixedRounds = 1, NaturalNumerator = 6, NaturalDenominator = 4 },
            Players = [new(id, "Player", template.Id) { Record = CollectionFlags.Signs }],
            Seats = [new(1, id)], FocalPlayerId = id, Target = new(SimulationTargetKind.Shoes, 2)
        };
        return (setup, library);
    }

    private static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }
}
