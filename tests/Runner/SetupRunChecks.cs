using Blackjack.Application;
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
            var expanded = setup with { Players = [setup.Players[0] with { Record = CollectionFlags.Distribution }] };
            Check(SetupRun.FindMatch(SetupResolver.Resolve(expanded, library), candidates) == null &&
                SetupRun.FindMatch(SetupResolver.Resolve(setup, edited), candidates) == null &&
                SetupRun.FindMatch(SetupResolver.Resolve(setup, library.Save(library.Counts[0] with
                    { Tags = library.Counts[0].Tags.SetItem(0, 0) })), candidates) == null,
                "missing coverage and changed count or strategy do not match");

            var legacy = new WorkspaceSnapshot { Queue = [new()] };
            var queued = SetupRun.AppendToQueue(legacy, setup, library, 99, "Knock-Out");
            Check(queued.Queue.Count == 2 && legacy.Queue.Count == 1 &&
                queued.Queue[1].Players.SequenceEqual(run.Config.Players) &&
                !queued.Queue[1].Players.SequenceEqual(SetupResolver.Resolve(setup, edited).Config!.Players) &&
                queued.QueueMetadata!.SequenceEqual([null, new("Knock-Out", 99, setup.Target)]), "frozen queue and legacy defaults");
            var direct99 = await SetupRun.Start(repository, setup, library, 99, Options).Completion;
            var queued99 = await SetupRun.Start(repository, queued.Queue[1], queued.QueueMetadata![1]!, Options).Completion;
            var directSaved = await repository.OpenAsync(direct99.RunId!.Value);
            var queuedSaved = await repository.OpenAsync(queued99.RunId!.Value);
            Check(directSaved.Summary.Replay.Select(batch => batch.Identity).SequenceEqual(queuedSaved.Summary.Replay.Select(batch => batch.Identity)) &&
                System.Text.Json.JsonSerializer.Serialize(directSaved.Data) == System.Text.Json.JsonSerializer.Serialize(queuedSaved.Data),
                "queued and direct runs have identical counters and replay identities after edits");
            var legacyRun = await SetupRun.Start(repository, queued.Queue[1], null, 99, setup.Target, Options).Completion;
            var legacySaved = await repository.OpenAsync(legacyRun.RunId!.Value);
            Check(legacySaved.Summary.Replay.Select(batch => batch.Identity).SequenceEqual(directSaved.Summary.Replay.Select(batch => batch.Identity)),
                "legacy queue uses caller seed and target");
            var shorter = SetupRun.RemoveFromQueue(queued, 0);
            Check(shorter.Queue.Count == 1 && shorter.QueueMetadata!.Single()?.Name == "Knock-Out", "queue removal keeps names aligned");
            var workspaces = new WorkspaceStore(Path.Combine(path, "workspaces"));
            var stored = workspaces.Open(workspaces.Save(queued).Id);
            Check(stored.QueueMetadata!.SequenceEqual(queued.QueueMetadata!) &&
                stored.Queue[1].Players.SequenceEqual(queued.Queue[1].Players) &&
                workspaces.Open(workspaces.Save(legacy).Id).QueueMetadata == null, "queue metadata round trip");

            var ramp = SetupRun.DefaultOutlookRamp(run, player.PlayerId);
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
                var defaults = SetupRun.DefaultOutlookRamp(run with { Players = [profile] }, player.PlayerId);
                Check(defaults.Signal == signal && defaults.Rounding == CountRounding.Truncate &&
                    (signal == CountKey.None ? defaults.X.All(wager => wager == 10) : defaults.X.SequenceEqual(ramp.X)),
                    "rounded ramps keep the wager schedule and uncounted ramps are flat");
            }

            var repeat = await SetupRun.Start(repository, setup, library, 42, Options).Completion;
            var repeated = await repository.OpenAsync(repeat.RunId!.Value);
            Check(saved.Summary.Replay.Select(batch => batch.Identity).SequenceEqual(
                    repeated.Summary.Replay.Select(batch => batch.Identity)) &&
                Pricing.Compare(saved, player.PlayerId, ramp, repeated, repeated.Summary.Run.Players[0].PlayerId, ramp)
                    .Relationship != SampleRelationship.Independent, "rerunning a seed reuses its stream prefix");

            var longSetup = setup with { Target = new(SimulationTargetKind.Shoes, 1_000_000) };
            var early = await StopAfterProgress(repository, longSetup, library);
            Check(early is { Status: SimulationStatus.SavedEarly, RunId: not null } &&
                (await repository.OpenAsync(early.RunId.Value)).Summary.Run.Reason == "SavedEarly",
                $"stop and save publishes the accepted prefix: {early.Status} {early.Error}");
            var spillSetup = longSetup with { Game = longSetup.Game with { FixedRounds = 0 },
                Players = [longSetup.Players[0] with { Record = CollectionFlags.Distribution }] };
            var discarded = await StopAfterProgress(repository, spillSetup, library, path);
            Check(discarded is { Status: SimulationStatus.Discarded, RunId: null } &&
                (await repository.FindAsync()).Count == 6 && !Directory.EnumerateFiles(path, "*.tmp").Any(),
                "discard publishes nothing and cleans staging");

            var exhausted = setup with { Game = setup.Game with { Decks = 1, Burns = 47, Cut = 0 } };
            var failure = await SetupRun.Start(repository, exhausted, library, 42, Options).Completion;
            Check(failure is { Status: SimulationStatus.Failed, RunId: null,
                Error.InnerException: NativeSimulationException { Status: 4 } }, "native exhaustion surfaces");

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

            await CheckFilteredPricing(repository, setup, library);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        Console.WriteLine($"Setup run, queue, matching and Outlook checks passed in {elapsed.Elapsed.TotalSeconds:F2} s.");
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
            var ramp = SetupRun.DefaultOutlookRamp(full.Summary.Run, player.PlayerId);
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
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
