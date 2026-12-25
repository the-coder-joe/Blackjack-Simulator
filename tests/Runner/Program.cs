using Blackjack.Application;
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
    Check(plan.Scripted(request, faces).DealerRounds == 2, "reuse after rejected batch");
}
using (var plan = new NativePlan(game with { FixedRounds = 1, NaturalNumerator = 1,
    NaturalDenominator = uint.MaxValue }))
{
    var result = plan.Scripted(request, [36,37,24,28]);
    var square = result.Players[0].Rows[0].Moments[2];
    Check(square == (Int128)result.Scale * result.Scale && square > ulong.MaxValue, "high limb");
}

var oneRound = game with { FixedRounds = 1 };
foreach (var (decks, expectedDouble) in new[] { (1,true), (2,false), (6,false) })
{
    using var plan = new NativePlan(oneRound with { Decks=decks, Cut=0, Coverage=[new(Flags:CollectionFlags.Actions)] });
    // Hard 8 (3+5) vs dealer 6, dealer's hole card is a ten.
    var cell = plan.Scripted(request, [8,20,16,36,37,24]).Players[0].Rows.Single();
    Check(cell.Extras!.Value.Double==(expectedDouble?1UL:0UL),"single-deck hard 8 variant");
}
using (var insured = new NativePlan(oneRound with { Players = [new(InsuranceThreshold: -1)], Coverage = [new(Flags: CollectionFlags.Actions)] }))
using (var declined = new NativePlan(oneRound with { Players = [new(InsuranceThreshold: 1)], Coverage = [new(Flags: CollectionFlags.Actions)] }))
{
    byte[] aceUp = [36, 0, 20, 32];
    Check(insured.Scripted(request, aceUp).Players[0].Rows.Single().Extras?.Insurance == 1 &&
          declined.Scripted(request, aceUp).Players[0].Rows.Single().Extras?.Insurance == 0, "insurance count threshold");
}
// Early surrender gives up hard 5 against an ace, and splits eights against a 9.
using (var early = new NativePlan(oneRound with { EarlyUpcards = (1u << 1) | (1u << 9), LateUpcards = 0, Coverage = [new(Flags: CollectionFlags.Actions)] }))
{
    var hardFive = early.Scripted(request, [4, 0, 8, 32]).Players[0].Rows.Single().Extras!.Value;
    var eights = early.Scripted(request, [28, 32, 29, 36, 37, 38]).Players[0].Rows.Single().Extras!.Value;
    Check(hardFive.Surrender == 1 && eights.Surrender == 0 && eights.Split == 1, "published early surrender list");
}
ReplayChecks.Run();
CountTextChecks.Run();
ParticipationChecks.Run();
await QuickEstimateChecks.RunAsync();
SetupChecks.Run();
await SetupRunChecks.RunAsync();

var multiplayer = game with { Players = [new(SecondAt: 3), new(Counting:false)],
    Seats = [new(0,1),new(1,1),new(0,2)],
    Coverage = [new(1,CollectionFlags.Actions,CountKey.None),new(0,(CollectionFlags)15)] };
var scenario = new SimulationScenario("sample", multiplayer, 42, 54, new(SimulationTargetKind.Shoes, 37));
var runner = new SimulationRunner();
int maxWorkers = SimulationRunOptions.MaxWorkerCount;
var tiny = scenario with { Target = new(SimulationTargetKind.Shoes, 1) };
var bounded = new SimulationRunner(_ => batch => new(batch, 1, 2, []));
foreach (int invalid in new[] { int.MinValue, 0, maxWorkers + 1, int.MaxValue })
    Reject<ArgumentOutOfRangeException>(() => bounded.RunAsync([tiny], new(invalid), (_, _) => { }));
Check(SimulationRunOptions.AutomaticWorkerCount == Math.Clamp(Environment.ProcessorCount - 1, 1, maxWorkers),
    "automatic workers must leave one CPU available when possible and respect the cap");
foreach (int? requested in new int?[] { maxWorkers, null })
{
    var result = (await bounded.RunAsync([tiny], new(requested), (_, _) => { })).Single();
    Check(result.Status == SimulationStatus.Completed && result.Settings.WorkerCount == 1 &&
        result.Settings.Requested.WorkerCount == requested, "one batch needs one worker");
}
var twoJobs = await bounded.RunAsync([tiny, tiny with { Id = "tiny 2", FirstStream = 55 }],
    new(maxWorkers), (_, _) => { });
Check(twoJobs.All(result => result.Status == SimulationStatus.Completed && result.Settings.WorkerCount == 2),
    "the worker bound includes batches from all scenarios");
var limited = tiny with { Target = new(SimulationTargetKind.MinimumDealerRounds, 1), FirstStream = (1UL << 63) - 1 };
var lastStream = (await bounded.RunAsync([limited], new(maxWorkers), (_, _) => { })).Single();
Check(lastStream.Status == SimulationStatus.Completed && lastStream.Settings.WorkerCount == 1,
    "a round target with one reserved stream needs one worker");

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
