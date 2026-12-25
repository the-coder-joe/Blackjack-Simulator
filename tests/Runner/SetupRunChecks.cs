using System.Text.Json;
using Blackjack.Application;
using Microsoft.Data.Sqlite;

internal static class SetupRunChecks
{
    private static readonly SimulationRunOptions Options = new(WorkerCount: 1, ShoesPerBatch: 1, LowPriority: true);

    internal static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"blackjack-setup-{Guid.NewGuid():N}");
        try
        {
            var repository = new RunRepository(path);
            var (setup, library) = CreateSetup();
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
            var session = SetupRun.Start(repository, setup, library, 42, Options);
            var edited = library.Save(library.Strategies[0] with { Edits = [] });
            var changedSetup = setup with
            {
                Game = setup.Game with { FixedRounds = 3 }, Target = new(SimulationTargetKind.Shoes, 5)
            };
            var result = await session.Completion;
            Check(result is { Status: SimulationStatus.Completed, RunId: not null, Error: null },
                $"setup run publishes: {result.Error}");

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

            using (var database = new SqliteConnection($"Data Source={Path.Combine(path, "catalog.sqlite3")};Pooling=False"))
            {
                database.Open();
                using var reset = database.CreateCommand();
                reset.CommandText = "UPDATE archives SET specification = 'old-unnormalized-id'; PRAGMA user_version = 0;";
                reset.ExecuteNonQuery();
            }
            var migratedMatch = await new RunRepository(path).FindMatchAsync(SetupResolver.Resolve(equivalent, renamed));
            Check(migratedMatch?.Summary.Run.RunId == result.RunId, "indexed lookup upgrades existing game IDs");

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

            await CheckReservations(path, repository, setup, library, run.Config);
            await CheckFilteredPricing(repository, setup, library);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        Console.WriteLine("Setup run, queue, matching and Results checks passed.");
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
