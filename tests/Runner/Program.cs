using Blackjack.Application;
using System.Diagnostics;
using System.Text.Json;

static void Check(bool passed, string reason)
{
    if (!passed) throw new InvalidOperationException(reason);
}

static void Reject<T>(Action operation) where T : Exception
{
    try { operation(); } catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

var game = new SimulationConfig();
var script = game with { FixedRounds = 2, MaxShoes = 1_000_000_000_000_000,
    Coverage = [new(Flags: (CollectionFlags)15)] };
var request = new BatchRequest(42, 54, 0, 0, 1);
byte[] faces = [36,37,20,32,28,20,29,36,8,37,38,30];

using (var plan = new NativePlan(script, startEmpty: true))
{
    var sample = plan.Scripted(request, faces);
    Check(sample.Scripted && sample.Retries == 1 && sample.Scale == 2 && sample.DealerRounds == 2, "short retry");
    var p = sample.Players.Single();
    Check(p.WideMask != 0 && p.WideMask != 0x3fff && p.Histogram.Length == 2, "mixed widths");
    var first = p.Rows.Single(r => r.Key.Depth == 0);
    var second = p.Rows.Single(r => r.Key.Depth == 4);
    Check(first.Moments[0] == -1 && first.Moments[5] == -1 && first.Extras?.Surrender == 1,
        "negative surrender and signed cube");
    Check(second.Moments[0] == 6 && second.Moments[9] == 1296 && second.SplitHands == 1 &&
        second.Extras?.Split == 1 && second.Extras?.Double == 1, "split followed by double");
    Check(plan.Scripted(request, faces).Retries == 0, "capacity reuse");
    Reject<NativeSimulationException>(() => plan.Scripted(request, [52]));
    Reject<NativeSimulationException>(() => plan.Scripted(request, [1]));
    Reject<NativeSimulationException>(() => plan.Run(request with { Stream = 1UL << 63 }));
    Check(plan.Scripted(request, faces).DealerRounds == 2, "reuse after rejected batch");
}
using (var plan = new NativePlan(game with { FixedRounds = 1, NaturalNumerator = 1,
    NaturalDenominator = uint.MaxValue }))
{
    var result = plan.Scripted(request, [36,37,24,28]);
    var square = result.Players[0].Rows[0].Moments[2];
    Check(square == (Int128)result.Scale * result.Scale && square > ulong.MaxValue, "high limb");
}
Reject<NativeSimulationException>(() => new NativePlan(game with { NaturalDenominator = 0 }));

// The first round exposes T,T,6 (Hi-Lo running count -1). The next
// pre-bet bucket must reflect the selected count definition.
using (var standard = new NativePlan(script))
using (var neutral = new NativePlan(script with { Players = [new(CountTags: "0,0,0,0,0,0,0,0,0,0")] }))
{
    var hiLo = standard.Scripted(request, faces).Players[0].Rows.Single(r => r.Key.Depth == 4);
    var zero = neutral.Scripted(request, faces).Players[0].Rows.Single(r => r.Key.Depth == 4);
    Check(hiLo.Key.Count == -1 && zero.Key.Count == 0, "custom count changes pre-bet bucket");
}

// Hard 16 against ten normally surrenders. A stand override loses the
// full stake against dealer 19, while an unmet threshold keeps the default.
var oneRound = game with { FixedRounds = 1 };
byte[] hard16 = [36, 37, 20, 32];
using (var standard = new NativePlan(oneRound))
using (var stand = new NativePlan(oneRound with { Players = [new(Strategy: "H 16 10 S")] }))
using (var enabled = new NativePlan(oneRound with { Players = [new(Strategy: "H 16 10 S -1")] }))
using (var disabled = new NativePlan(oneRound with { Players = [new(Strategy: "H 16 10 S 0")] }))
{
    static Int128 Profit(NativePlan plan, BatchRequest batch, byte[] cards) =>
        plan.Scripted(batch, cards).Players[0].Rows.Single().Moments[0];
    Check(Profit(standard, request, hard16) == -1 && Profit(stand, request, hard16) == -2 &&
        Profit(enabled, request, hard16) == -2 && Profit(disabled, request, hard16) == -1,
        "strategy override, count threshold and basic fallback");
}
foreach (var invalid in new PlayerConfig[]
{
    new(CountTags: "0,0,0"),
    new(Counting: false, CountTags: "0,0,0,0,0,0,0,0,0,0"),
    new(Strategy: "H 99 10 S"),
    new(Strategy: "H 16 10 S\nH 16 10 H"),
    new(Counting: false, Strategy: "H 16 10 S 0"),
    new(Counting: false, InitialRunningCount: 1),
    new(Counting: false, InsuranceThreshold: 3)
})
    Reject<NativeSimulationException>(() => new NativePlan(oneRound with { Players = [invalid] }));

foreach (var (decks, expectedDouble) in new[] { (1,true), (2,false), (6,false) })
{
    using var plan = new NativePlan(oneRound with { Decks=decks, Cut=0, Coverage=[new(Flags:CollectionFlags.Actions)] });
    // Hard 8 (3+5) vs dealer 6, dealer's hole card is a ten.
    var cell = plan.Scripted(request, [8,20,16,36,37,24]).Players[0].Rows.Single();
    Check(cell.Extras!.Value.Double==(expectedDouble?1UL:0UL),"single-deck hard 8 variant");
}
for (int decks = 1; decks <= 8; decks++)
{
    using var plan = new NativePlan(oneRound with { Decks = decks, Cut = 0 });
    Check(plan.Scripted(request, hard16).DealerRounds == 1, "one-to-eight deck chart");
}
using (var unbalanced = new NativePlan(script with { Players = [new(CountTags: "1,0,0,0,0,0,0,0,0,0", InitialRunningCount: -4)] }))
{
    var first = unbalanced.Scripted(request, faces).Players[0].Rows.Single(r => r.Key.Depth == 0);
    Check(first.Key.Count == -1, "unbalanced count starts at configured running count before true-count conversion");
}
using (var below = new NativePlan(oneRound with { Players = [new(Strategy: "H 16 10 S <=-1")] }))
using (var above = new NativePlan(oneRound with { Players = [new(Strategy: "H 16 10 S <=-2")] }))
{
    Check(below.Scripted(request, hard16).Players[0].Rows.Single().Moments[0] == -2 &&
          above.Scripted(request, hard16).Players[0].Rows.Single().Moments[0] == -1, "at-most deviation and fallback");
}
using (var insured = new NativePlan(oneRound with { Players = [new(InsuranceThreshold: -1)], Coverage = [new(Flags: CollectionFlags.Actions)] }))
using (var declined = new NativePlan(oneRound with { Players = [new(InsuranceThreshold: 1)], Coverage = [new(Flags: CollectionFlags.Actions)] }))
{
    byte[] aceUp = [36, 0, 20, 32];
    Check(insured.Scripted(request, aceUp).Players[0].Rows.Single().Extras?.Insurance == 1 &&
          declined.Scripted(request, aceUp).Players[0].Rows.Single().Extras?.Insurance == 0, "insurance count threshold");
}
using (var early = new NativePlan(oneRound with { EarlyUpcards = 1u << 10, LateUpcards = 0, Coverage = [new(Flags: CollectionFlags.Actions)] }))
    Check(early.Scripted(request, hard16).Players[0].Rows.Single().Extras?.Surrender == 1, "early surrender policy");
// Early surrender gives up hard 5 against an ace, and splits eights against a 9.
using (var early = new NativePlan(oneRound with { EarlyUpcards = (1u << 1) | (1u << 9), LateUpcards = 0, Coverage = [new(Flags: CollectionFlags.Actions)] }))
{
    var hardFive = early.Scripted(request, [4, 0, 8, 32]).Players[0].Rows.Single().Extras!.Value;
    var eights = early.Scripted(request, [28, 32, 29, 36, 37, 38]).Players[0].Rows.Single().Extras!.Value;
    Check(hardFive.Surrender == 1 && eights.Surrender == 0 && eights.Split == 1, "published early surrender list");
}
using (var delayed = new NativePlan(oneRound with { DealerSequence = DealerSequence.Delayed, Liability = Liability.Original }))
    Check(delayed.Scripted(request, hard16).DealerRounds == 1, "delayed dealer and liability rules");

ReplayChecks.Run();
CountTextChecks.Run();
ParticipationChecks.Run();
await QuickEstimateChecks.RunAsync();
SetupChecks.Run();
SetupEditingChecks.Run();
await SetupRunChecks.RunAsync();

using (var tiny = new NativePlan(game, transferLimit: 1))
    Reject<InvalidOperationException>(() => tiny.Run(request));
var released = new NativePlan(game);
released.Dispose();
Reject<ObjectDisposedException>(() => released.Run(request));

var multiplayer = game with { Players = [new(SecondAt: 3), new(Counting:false)],
    Seats = [new(0,1),new(1,1),new(0,2)],
    Coverage = [new(1,CollectionFlags.Actions,CountKey.None),new(0,(CollectionFlags)15)] };
var scenario = new SimulationScenario("sample", multiplayer, 42, 54, new(SimulationTargetKind.Shoes, 37));
var runner = new SimulationRunner();
async Task<string[]> Replay(int workers, ulong? batchSize)
{
    var data = new List<string>();
    var status = (await runner.RunAsync([scenario], new(workers, batchSize), (_, batch) =>
    {
        Check(batch.Identity.Batch == (ulong)data.Count && batch.Identity.Stream == 54UL + (ulong)data.Count,
            "out-of-order or duplicate commit");
        data.Add(JsonSerializer.Serialize(batch with { Retries = 0 }));
    })).Single();
    Check(status.Status == SimulationStatus.Completed && status.Shoes == 37 && status.Batches == 3,
        status.Error?.ToString() ?? "incorrect shoe target");
    return data.ToArray();
}
var serial = await Replay(1, null);
var parallel = await Replay(4, 16);
Check(serial.SequenceEqual(parallel), "parallel replay diverged");

using var later = new ManualResetEventSlim();
var shuffled = new SimulationRunner(_ => batch =>
{
    if (batch.Batch == 0) Check(later.Wait(TimeSpan.FromSeconds(5)), "second worker did not run");
    if (batch.Batch == 1) later.Set();
    return new(batch, 7, 2, []);
});
var order = new List<ulong>();
var prefix = (await shuffled.RunAsync([scenario with { Target = new(SimulationTargetKind.MinimumDealerRounds, 15) }],
    new(2, 1), (_, batch) => order.Add(batch.Identity.Batch))).Single();
Check(prefix.Overshoot == 6 && order.SequenceEqual(new ulong[] {0,1,2}), "ordered minimum-round prefix");

foreach (var mode in new[] { SimulationStopMode.CancelAndDiscard, SimulationStopMode.StopAndSave })
{
    var stop = new SimulationStop();
    var provisional = 0;
    var result = (await runner.RunAsync([scenario with { Stop = stop }], new(2,1),
        (_, _) => { ++provisional; stop.Request(mode); })).Single();
    Check(mode == SimulationStopMode.CancelAndDiscard
        ? result.Status == SimulationStatus.Discarded && result.Batches == 0
        : result.Status == SimulationStatus.SavedEarly && result.Batches == (ulong)provisional && result.Shoes < 37,
        "stop semantics");
}
using (var cancel = new CancellationTokenSource())
{
    var status = (await runner.RunAsync([scenario], new(2,1), (_,_) => cancel.Cancel(),
        cancellationToken: cancel.Token)).Single();
    Check(status.Status == SimulationStatus.Discarded && status.Shoes == 0, "token cancellation");
}
var bad = new SimulationRunner(_ => b => new(b with { Batch = 99 }, 1, 2, []));
Check((await bad.RunAsync([scenario], new(1,1), (_,_) => {})).Single().Status == SimulationStatus.Failed,
    "mismatched identity");
Reject<ArgumentException>(() => runner.RunAsync([scenario, scenario with { Id = "duplicate stream" }],
    new(2,1), (_,_) => {}));
var abandon = new SimulationStop();
var terminal = new List<string>();
var outcomes = await runner.RunAsync([scenario with { Stop = abandon },
    scenario with { Id = "other", FirstStream = 200 },
    scenario with { Id = "bad", FirstStream = 300, Config = game with { MaxHands = 0 } }],
    new(3, 2), (id, _) =>
    {
        if (id == scenario.Id) abandon.Request(SimulationStopMode.CancelAndDiscard);
    }, progress => { if (progress.Terminal != null) terminal.Add(progress.Id); });
Check(outcomes[0].Status == SimulationStatus.Discarded && outcomes[1].Shoes == 37 &&
    outcomes[2].Status == SimulationStatus.Failed && terminal.Distinct().Count() == 3,
    "one scenario must not cancel or fail another");
Console.WriteLine("Managed ABI, retries, exact moments, parallel replay, ordering, stop and failure checks passed.");

if (args.Contains("--benchmark"))
{
    foreach (int workers in new[] { 1, 4 })
    {
        var target = new SimulationTarget(SimulationTargetKind.Shoes, 2048);
        var job = scenario with { Config = game, Target = target };
        var clock = Stopwatch.StartNew();
        var done = (await runner.RunAsync([job], new(workers,16), (_,_) => {})).Single();
        Check(done.Status == SimulationStatus.Completed, "benchmark failed");
        double speed = done.DealerRounds / clock.Elapsed.TotalSeconds;
        var latency = new List<double>();
        for (int i = 0; i < 5; ++i)
        {
            using var token = new CancellationTokenSource();
            var cancelled = (await runner.RunAsync([job], new(workers,16), (_,_) =>
            {
                if (!token.IsCancellationRequested) { clock.Restart(); token.Cancel(); }
            }, cancellationToken: token.Token)).Single();
            Check(cancelled.Status == SimulationStatus.Discarded, "benchmark cancellation");
            latency.Add(clock.Elapsed.TotalMilliseconds);
        }
        latency.Sort();
        Console.WriteLine($"{workers} worker(s), {done.DealerRounds} rounds, {speed:F0} rounds/s, median drain {latency[2]:F2} ms");
    }
}
