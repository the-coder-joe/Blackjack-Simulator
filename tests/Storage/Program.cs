using Blackjack.Application;
using System.Runtime.InteropServices;
using System.Text.Json;
using static LargeArchive;

static void Check(bool ok,string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static async Task Reject(Func<Task> action)
{
    try { await action(); }
    catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException
        or OperationCanceledException or InvalidOperationException or ArgumentException) { return; }
    throw new Exception("Invalid operation unexpectedly succeeded");
}

// Archive keys sort by count first, native keys by activity. Compare by logical identity.
static string Payload(IEnumerable<StoredPlayer> data) => JsonSerializer.Serialize(data
    .OrderBy(p => p.Batch).ThenBy(p => p.Data.Coverage.Player).Select(p => new {
        p.Batch, p.Data.Coverage, p.Data.WideMask,
        Rows = p.Data.Rows.OrderBy(r => r.Key.Activity).ThenBy(r => r.Key.Count).ThenBy(r => r.Key.Depth)
            .ToArray(),
        Histogram = p.Data.Histogram.OrderBy(r => r.Key.Activity).ThenBy(r => r.Key.Count)
            .ThenBy(r => r.Key.Depth).ThenBy(r => r.X).ThenBy(r => r.Y)
    }));

var root = Path.GetFullPath(args[1]);
Directory.CreateDirectory(root);
string At(string name) => Path.Combine(root,name);
var online = args[0] is "save" or "large-save";
NativeLibrary.SetDllImportResolver(typeof(RunRepository).Assembly, (name, _, _) =>
    name != "blackjack_native" ? 0 : online ? NativeLibrary.Load(Path.GetFullPath(args[2])) :
        throw new Exception("The offline reader attempted to load the game engine."));
var source = new RunRepository(At("source"));
if (args[0] == "large-save")
{
    ulong shoes = args.Length > 3 ? ulong.Parse(args[3]) : 122_880;
    ulong shoesPerBatch = args.Length > 4 ? ulong.Parse(args[4]) : 256;
    await MeasureArchiveSave(source, At("source"), shoes, shoesPerBatch);
    return;
}
if (args[0] == "large-offline")
{
    await MeasureArchiveReopen(source, At("source"), requireLarge: !args.Contains("calibrate"),
        importDirectory: args.Contains("import") ? At("large-import") : null);
    return;
}
if (!online) SplitFrames.Verify();
if (online)
{
    var config = new SimulationConfig {
        Players = [new(SecondAt: 0),new(Counting:false),new(InitiallyPlaying:false,EnterAt:int.MaxValue)],
        Seats = [new(0,1),new(1,1),new(0,2),new(2,1)],
        Coverage = [new(0,(CollectionFlags)15),new(1,CollectionFlags.Actions,CountKey.None),
            new(2,(CollectionFlags)15)], MaxShoes = 10_000_000_000_000 };
    var scenario = new SimulationScenario("phase8",config,42,54,new(SimulationTargetKind.Shoes,7));
    var batches = new List<BatchResult>();
    var options = new SimulationRunOptions(2,3);
    var status = (await new SimulationRunner().RunAsync([scenario],options,(_,b) => batches.Add(b))).Single();
    Check(status.Status == SimulationStatus.Completed, status.Error?.ToString() ?? "run failed");
    var run = SavedRun.FromCompleted(scenario,status,batches,Guid.NewGuid());
    Check(run.Summary.Run.Players[0].WideMask != 0, "missing wide columns");
    await source.PublishAsync(run);
    File.WriteAllText(At("expected.json"),Payload(run.Data));
    File.WriteAllText(At("run.txt"),run.Summary.Run.RunId.ToString());
    var other = await source.RunAndSaveAsync(scenario with { Config = config with { Cut = 77 } }, options, Guid.NewGuid());
    Check(other?.Run.Shoes == 7, "runner-to-repository integration");
    var stop = new SimulationStop();
    stop.Request(SimulationStopMode.CancelAndDiscard);
    Check(await source.RunAndSaveAsync(scenario with { Stop = stop },options,Guid.NewGuid()) == null,
        "discarded run published");
    // Leave more batches than the runner can dispatch before the first spill callback.
    // Stop-and-save drains dispatched work, so a shorter run can reach its target.
    await CheckCollectionStaging(root, scenario with { Target = new(SimulationTargetKind.Shoes,9) },
        options with { ShoesPerBatch = 1 });
    Console.WriteLine("Published two real parallel runs without analysis.");
    return;
}

var id = Guid.Parse(File.ReadAllText(At("run.txt")));
var catalog = await source.FindAsync(new RunQuery(Cut:78));
Check(catalog.Count == 1 && catalog.Single().Summary.Run.RunId == id, "cut selection");
var file = catalog.Single().ArchivePath;
var saved = await source.OpenAsync(id);
Check(Payload(saved.Data) == File.ReadAllText(At("expected.json")), "stored data differs from native batches");
var player = saved.Summary.Run.Players[0].PlayerId;
var selected = await source.OpenAsync(id,player,1);
Check(selected.Data.Length == 1 && selected.Data[0].Batch == 1 &&
    Payload(selected.Data) == Payload(saved.Data.Where(p => p.Batch == 1 && p.Data.Coverage.Player == 0)),
    "player/group addressing");
var imported = new RunRepository(At("import"));
await imported.ImportAsync(file);
await imported.ImportAsync(file);
Check((await imported.FindAsync()).Count == 1 && Payload((await imported.OpenAsync(id)).Data) == Payload(saved.Data),
    "portable idempotent import");
await imported.RebuildAsync();
Check((await imported.OpenAsync(id)).Summary.Run.JobId == saved.Summary.Run.JobId, "catalog rebuild");

async Task CheckCollectionStaging(string directory, SimulationScenario scenario, SimulationRunOptions options)
{
    var batches = new List<BatchResult>();
    var status = (await new SimulationRunner().RunAsync([scenario], options, (_, batch) => batches.Add(batch))).Single();
    var baseline = SavedRun.FromCompleted(scenario, status, batches, Guid.NewGuid());
    var stagingPath = Path.Combine(directory, "collection");
    var repository = new RunRepository(stagingPath);
    var first = batches[0];
    long retained = 256 + first.Players.Sum(p => 256L + p.Histogram.LongLength * 64 +
        p.Rows.LongLength * (256 + (p.Coverage.Flags.HasFlag(CollectionFlags.Higher) ? 224 : 80)));
    int spills = 0;
    var saved = (await repository.RunGroupAsync([scenario], options, Guid.NewGuid(),
        retainedBatchBudget: retained, onSpillOpened: _ =>
        {
            spills++;
            var live = Directory.EnumerateFiles(stagingPath,".blackjack-collection-*.tmp").SingleOrDefault();
            var orphan = Path.Combine(stagingPath,".blackjack-collection-orphan.tmp");
            File.WriteAllText(orphan, "interrupted spill");
            repository.RecoverAsync().GetAwaiter().GetResult();
            Check(!File.Exists(orphan) && (live is null || File.Exists(live)), "recovery touched a live spool or left an orphan");
        })).Single();
    Check(spills == 1, "native sample did not trigger spill after an in-memory batch");
    Check(saved.Summary is not null, saved.Error?.ToString() ?? "forced spill publication failed");
    var summary = saved.Summary!;
    var restored = await repository.OpenAsync(summary.Run.RunId);
    Check(restored.Summary.Run.Shoes == baseline.Summary.Run.Shoes &&
        restored.Summary.Run.DealerRounds == baseline.Summary.Run.DealerRounds &&
        restored.Summary.Run.Players.Select(p => p.Coverage).SequenceEqual(baseline.Summary.Run.Players.Select(p => p.Coverage)) &&
        restored.Summary.Replay.Select(b => (b.Identity,b.DealerRounds)).SequenceEqual(
            baseline.Summary.Replay.Select(b => (b.Identity,b.DealerRounds))), "forced spill replay or coverage differs");
    Check(Payload(restored.Data) == Payload(baseline.Data), "forced spill exact payload differs");
    var player = summary.Run.Players[0].PlayerId;
    var selected = await repository.OpenAsync(summary.Run.RunId, player, 1);
    Check(Payload(selected.Data) == Payload(baseline.Data.Where(p => p.Batch == 1 && p.Data.Coverage.Player == 0)),
        "forced spill selected player/group differs");
    var ramp = new BetRamp(Enumerable.Repeat(10m,41).ToArray(), Enumerable.Repeat(10m,41).ToArray());
    var expected = Pricing.Evaluate(baseline, baseline.Summary.Run.Players[0].PlayerId, ramp);
    var actual = await Pricing.EvaluateAsync(repository, summary.Run.RunId, player, ramp);
    Check(expected.UnavailableReason is null && expected.StandardError.HasValue &&
        actual.Profit == expected.Profit && actual.Variance == expected.Variance &&
        actual.StandardError == expected.StandardError && actual.EdgeStandardError == expected.EdgeStandardError &&
        actual.HourlyStandardError == expected.HourlyStandardError &&
        actual.PositiveFractionStandardError == expected.PositiveFractionStandardError &&
        actual.ComparativeScoreStandardError == expected.ComparativeScoreStandardError &&
        actual.Counts.Select(c => (c.Count,c.Metrics.StandardError)).SequenceEqual(
            expected.Counts.Select(c => (c.Count,c.Metrics.StandardError))), "forced spill repricing differs");

    var grouped = baseline with { Summary = baseline.Summary with {
        Replay = baseline.Summary.Replay.Select(b => b with { Identity = b.Identity with { Group = 9 } }).ToArray()
    } };
    var groupSummary = await repository.PublishAsync(grouped);
    var groupPlayer = groupSummary.Run.Players[0].PlayerId;
    var groupRows = await repository.OpenAsync(groupSummary.Run.RunId, groupPlayer, 9);
    Check(Payload(groupRows.Data) == Payload(baseline.Data.Where(p => p.Data.Coverage.Player == 0)),
        "one statistical group lost dispatch batches");
    var groupPrice = await Pricing.EvaluateAsync(repository, groupSummary.Run.RunId, groupPlayer, ramp);
    Check(groupPrice.Profit == expected.Profit && groupPrice.Variance == expected.Variance &&
        groupPrice.StandardError is null, "one statistical group was treated as independent batches");

    var failed = scenario with { Id = "spill-failure", FirstStream = 500 };
    var siblings = await repository.RunGroupAsync([scenario, failed], options, Guid.NewGuid(),
        retainedBatchBudget: 1, onSpillOpened: id =>
        {
            if (id == failed.Id) throw new IOException("injected spill disk failure");
        });
    Check(siblings[0].Summary is not null && siblings[1] is { Summary: null, Error: IOException },
        "spill failure affected another scenario");

    foreach (var mode in new[] { SimulationStopMode.StopAndSave, SimulationStopMode.CancelAndDiscard })
    {
        var stop = new SimulationStop();
        var outcome = (await repository.RunGroupAsync([scenario with { Stop = stop }], options, Guid.NewGuid(),
            retainedBatchBudget: 1, onSpillOpened: _ => stop.Request(mode))).Single();
        if (mode == SimulationStopMode.StopAndSave)
        {
            var prefix = outcome.Summary;
            Check(prefix?.Run.Reason == "SavedEarly" && prefix.Run.Shoes >= options.ShoesPerBatch &&
                prefix.Run.Shoes < scenario.Target.Count,
                outcome.Error?.ToString() ?? $"Unexpected stop-and-save result: {prefix?.Run.Reason}, {prefix?.Run.Shoes} shoes");
            var partial = await repository.OpenAsync(prefix!.Run.RunId);
            Check(Payload(partial.Data) == Payload(baseline.Data.Where(p => p.Batch < (ulong)prefix.Replay.Length)),
                "saved prefix payload differs from accepted native batches");
        }
        else Check(outcome is { Summary: null, Error: null }, "discarded spill was published");
    }
    Check(!Directory.EnumerateFiles(stagingPath,".blackjack-collection-*.tmp").Any(), "collection spool leaked");
    Console.WriteLine("Native forced spill, accepted prefix, discard, sibling failure and pricing checks passed.");
}

var broken = new RunRepository(At("interrupted"), afterRename: () => throw new IOException("test interruption"));
await Reject(() => broken.PublishAsync(saved));
var recovered = new RunRepository(At("interrupted"));
await recovered.RecoverAsync();
Check((await recovered.OpenAsync(id)).Summary.ArchiveId == saved.Summary.ArchiveId, "recovery after rename");
using var cancel = new CancellationTokenSource();
var cancelled = new RunRepository(At("cancelled"),beforeRename:cancel.Cancel);
await Reject(() => cancelled.PublishAsync(saved,cancel.Token));
Check((await cancelled.FindAsync()).Count == 0, "cancelled run registered");

var bytes = File.ReadAllBytes(file);
foreach (int offset in new[] { 0, 8, 16, 24, 32, 64, bytes.Length-1 })
{
    bytes[offset] ^= 0x80;
    File.WriteAllBytes(At("corrupt.bjarchive"),bytes);
    await Reject(() => imported.ImportAsync(At("corrupt.bjarchive")));
    bytes[offset] ^= 0x80;
}
File.WriteAllBytes(At("short.bjarchive"),bytes[..^1]);
await Reject(() => imported.ImportAsync(At("short.bjarchive")));
var conflict = saved with { Summary = saved.Summary with { ArchiveId = Guid.NewGuid(),
    Run = saved.Summary.Run with { SampleId = Guid.NewGuid() } } };
await Reject(() => imported.PublishAsync(conflict));
Check((await imported.OpenAsync(id)).Summary.Run.SampleId == saved.Summary.Run.SampleId, "run ID conflict");

// Reseal a valid manifest with a bad descriptor so failure cannot be attributed to a digest.
using (var input = File.OpenRead(file))
{
    var manifest = Envelope.Open(input,64L << 20,out long end);
    manifest.Schemas[0] = manifest.Schemas[0] with { Version = 42 };
    using var output = File.Create(At("schema.bjarchive"));
    output.Write(bytes.AsSpan(0,checked((int)end)));
    Envelope.Finish(output,manifest);
}
await Reject(() => imported.ImportAsync(At("schema.bjarchive")));
// Rebuild an empty catalog from an archive and prove an unrelated damaged frame
// doesn't prevent opening the requested player and group.
var scratch = At("rebuild");
Directory.CreateDirectory(scratch);
var copied = Path.Combine(scratch,"portable.bjarchive");
File.Copy(file,copied);
var rebuilt = new RunRepository(scratch);
await rebuilt.RebuildAsync();
Check((await rebuilt.FindAsync()).Single().State == ArchiveState.Pending,"unverified rebuild");
bytes[64] ^= 1;
File.WriteAllBytes(copied,bytes);
Check((await rebuilt.OpenAsync(id,player,1)).Data.Length == 1,"unrelated frame decoded");
await Reject(() => rebuilt.OpenAsync(id));
File.Move(copied,copied + ".missing");
await rebuilt.RecoverAsync();
Check((await rebuilt.FindAsync()).Single().State == ArchiveState.Missing,"lost archive identity");
await Reject(() => rebuilt.PublishAsync(saved with { Summary = saved.Summary with {
    Run = saved.Summary.Run with { RunId = Guid.NewGuid() } } }));
bytes[64] ^= 1;
bytes[8] = 3;
File.WriteAllBytes(Path.Combine(scratch,"future.bjarchive"),bytes);
Check((await rebuilt.RecoverAsync()).Issues.Any(i => i.State == ArchiveState.Invalid),"unknown version recovery");
await rebuilt.ImportAsync(file);
Check((await rebuilt.OpenAsync(id)).Summary.Run.RunId == id,"relink missing archive");
var frame = ZstdFrame.Compress(new byte[512]).ToArray();
await Reject(() => Task.Run(() => ZstdFrame.Decode([..frame,..frame],512)));
// An existing normalized observation must retain the original IEEE bits.
var coverage = new Coverage();
var spec = new PlayerSchema(Guid.NewGuid(),coverage,0,"normalizedBinary64",234,false);
const ulong n = (1UL << 32) + 17;
var legacyHeader = saved.Summary.Run with {
    RunId = Guid.NewGuid(), Config = new SimulationConfig { MaxShoes = n },
    Target = new(SimulationTargetKind.Shoes,n), Settings = new(new(1,n),1,n,false),
    Players = [spec], Shoes = n, DealerRounds = n, Scale = 1
};
var lineage = new BatchHeader(new(1,2,0,0,n),n,new() { [spec.PlayerId] = n });
double[] values = [1.2,-0.0,1.44,0.0,0.0];
var row = new ResultRow(new(1,0,0),n,n,0,[],null);
var legacy = new SavedRun(new(Guid.NewGuid(),legacyHeader,[lineage]),
    [new(0,new(coverage,0,[row],[]),[values])]);
await imported.PublishAsync(legacy);
var restored = (await imported.OpenAsync(legacyHeader.RunId)).Data.Single();
Check(restored.Data.Rows[0].Rounds == n && restored.Data.Rows[0].Moments.Length == 0 &&
    restored.Legacy![0].Select(BitConverter.DoubleToInt64Bits).SequenceEqual(values.Select(BitConverter.DoubleToInt64Bits)),
    "legacy binary64 bits and large counters");

// Profile strings are part of the frozen specification, including override line breaks.
// These metadata-only fixtures reuse the payload to exercise storage independently of simulation.
var baseline = catalog.Single().SpecificationId;
var profileIds = new HashSet<string> { baseline };
const string tags = "-1,1,1,1,1,1,0,0,0,-1";
const string strategy = "H 16 10 S 0\nP 8 10 H";
foreach (var profile in new[] {
    saved.Summary.Run.Config.Players[0] with { CountTags = tags },
    saved.Summary.Run.Config.Players[0] with { Strategy = strategy },
    saved.Summary.Run.Config.Players[0] with { CountTags = tags, Strategy = strategy }
})
{
    var config = saved.Summary.Run.Config;
    var players = config.Players.ToArray();
    players[0] = profile;
    var header = saved.Summary.Run with { RunId = Guid.NewGuid(), SampleId = Guid.NewGuid(),
        Config = config with { Players = players } };
    var fixture = saved with { Summary = saved.Summary with { ArchiveId = Guid.NewGuid(), Run = header } };
    await imported.PublishAsync(fixture);
    var roundTrip = await imported.OpenAsync(header.RunId);
    Check(roundTrip.Summary.Run.Config.Players[0] == profile, "profile archive round trip");
    var entry = (await imported.FindAsync(new RunQuery(RunId: header.RunId))).Single();
    Check(profileIds.Add(entry.SpecificationId), "profile specification identity collision");
    Check((await imported.FindAsync(new RunQuery(SpecificationId: entry.SpecificationId))).Single()
        .Summary.Run.RunId == header.RunId, "profile specification lookup");
}

// Null profile properties must be absent so old specification hashes remain stable.
using (var playerJson = JsonDocument.Parse(JsonSerializer.Serialize(new PlayerConfig())))
{
    Check(!playerJson.RootElement.TryGetProperty("CountTags", out _) &&
        !playerJson.RootElement.TryGetProperty("Strategy", out _), "legacy player JSON changed");
    var oldPlayer = JsonSerializer.Deserialize<PlayerConfig>(playerJson.RootElement.GetRawText());
    Check(oldPlayer == new PlayerConfig(), "legacy player JSON read");
}
Console.WriteLine("Offline exact round trip, selective reads, import, recovery and corruption checks passed.");
