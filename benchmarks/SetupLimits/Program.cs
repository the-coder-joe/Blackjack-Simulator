using Blackjack.Application;
using System.Diagnostics;

if (args.Length > 0 && args[0] == "large") {
    int count = int.Parse(args[1]); bool all = bool.Parse(args[2]); ulong rounds = ulong.Parse(args[3]);
    var watch = Stopwatch.StartNew();
    string dir = Path.Combine(Path.GetTempPath(), "setup-limits-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try {
        var setup = GameSetup.Default(); var first = setup.Players[0];
        var players = Enumerable.Range(0, count).Select(i => first with { Id = Guid.NewGuid(), Name = $"Player {i+1}", Record = all ? (CollectionFlags)15 : CollectionFlags.Standard }).ToArray();
        setup = setup with { Players = System.Collections.Immutable.ImmutableList.CreateRange(players), Seats = System.Collections.Immutable.ImmutableList.CreateRange(players.Select((p,i) => new TableSeat(i + 1, p.Id, 1))), FocalPlayerId = players[0].Id, Target = setup.Target with { Count = rounds } };
        var repository = new RunRepository(dir);
        int workerCount = Math.Clamp(Environment.ProcessorCount - 2, 1, SimulationRunOptions.MaxWorkerCount);
        var result = await SetupRun.Start(repository, setup, new SetupLibrary(), 20261224, new SimulationRunOptions(WorkerCount: workerCount)).Completion;
        Console.WriteLine($"publish status={result.Status} id={result.RunId} error={result.Error} seconds={watch.Elapsed.TotalSeconds:F1}");
        if (result.RunId is Guid id) {
            Console.WriteLine($"repository-bytes={Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)} archive-bytes={Directory.GetFiles(dir, "*.bjarchive", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)}");
            try {
                var saved = await repository.OpenAsync(id);
                var player = saved.Summary.Run.Players[0].PlayerId;
                var priced = Pricing.Evaluate(saved, player, SetupRun.DefaultResultsRamp(saved.Summary.Run, player));
                Console.WriteLine($"open=true groups={saved.Summary.Replay.Length} stored={saved.Data.Length} mean={priced.Mean} unavailable={priced.UnavailableReason} seconds={watch.Elapsed.TotalSeconds:F1}");
            } catch (Exception ex) {
                Console.WriteLine($"open/pricing failed {ex.GetType().Name}: {ex.Message} seconds={watch.Elapsed.TotalSeconds:F1}");
                try {
                    var info = await repository.VisitAsync(id, null, null, (summary, data) => (summary.Run, Groups: summary.Replay.Length));
                    Console.WriteLine($"groups={info.Groups}");
                    var player = info.Run.Players[0].PlayerId;
                    var one = await repository.OpenAsync(id, player);
                    var price = Pricing.Evaluate(one, player, SetupRun.DefaultResultsRamp(info.Run, player));
                    Console.WriteLine($"player-open=true mean={price.Mean} unavailable={price.UnavailableReason}");
                } catch (Exception nested) { Console.WriteLine($"player-open failed {nested.GetType().Name}: {nested.Message}"); }
            }
        }
    } finally { Directory.Delete(dir, true); }
    return;
}
int workers = Math.Max(1, Environment.ProcessorCount - 2);
string mode = args.Length > 0 ? args[0] : "fixed";
ulong shoes = args.Length > 1 ? ulong.Parse(args[1]) : 4_000_000;
string? strategy = mode == "custom" ? string.Join('\n',
    Enumerable.Range(1, 10).SelectMany(up =>
        Enumerable.Range(4, 13).Select(row => $"= H {row} {up} H")
        .Concat(Enumerable.Range(12, 6).Select(row => $"= S {row} {up} H"))
        .Concat(Enumerable.Range(1, 10).Select(row => $"= P {row} {up} PHS")))) : null;
var decksList = mode == "fixed" ? new[] { 1, 2, 4, 6, 8 } : mode == "custom" ? new[] { 2, 6 } : new[] { 1, 4, 8 };
foreach (int decks in decksList)
foreach (int seats in new[] { 1, 2, 4, 7 })
{
    var config = new SimulationConfig { Decks = decks, HitSoft17 = true, DoubleAfterSplit = true,
        ResplitAces = true, LateUpcards = 0, MaxHands = 4, MaxShoes = 1000,
        Players = Enumerable.Range(0, seats).Select(_ => new PlayerConfig(Strategy: strategy)).ToArray(),
        Seats = Enumerable.Range(0, seats).Select(i => new Seat(i, 1)).ToArray(), Coverage = [new Coverage()] };
    bool Test(int value, out long completed)
    {
        long done = 0; int failed = 0; long next = -1;
        long batches = (long)((shoes + 999) / 1000);
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ => {
            using var plan = new NativePlan(mode == "fixed" ? config with { FixedRounds = value } : config with { Cut = value });
            while (Volatile.Read(ref failed) == 0)
            {
                long batch = Interlocked.Increment(ref next); if (batch >= batches) break;
                ulong n = Math.Min(1000UL, shoes - (ulong)batch * 1000);
                try { plan.Run(new(20261224, (ulong)batch, 0, 0, n)); Interlocked.Add(ref done, (long)n); }
                catch (NativeSimulationException ex) when (ex.Status == 4) { Interlocked.Exchange(ref failed, 1); }
            }
        });
        completed = done; return failed == 0;
    }
    var watch = Stopwatch.StartNew();
    if (mode == "fixed") {
        int low = 0, high = decks * 52 / (2 * seats + 2) + 1;
        while (high - low > 1) { int mid = (low + high) / 2; bool ok = Test(mid, out long n); Console.WriteLine($"fixed decks={decks} seats={seats} rounds={mid} clean={ok} shoes={n} seconds={watch.Elapsed.TotalSeconds:F1}"); if (ok) low = mid; else high = mid; }
    } else {
        int start = Math.Min(20 + 5 * seats, 52 * decks - 1);
        for (int cut = start; cut >= 2; cut -= 2) { bool ok = Test(cut, out long n); Console.WriteLine($"{mode} decks={decks} seats={seats} cut={cut} clean={ok} shoes={n} seconds={watch.Elapsed.TotalSeconds:F1}"); if (!ok) break; }
    }
}

