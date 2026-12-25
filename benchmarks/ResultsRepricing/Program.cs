using System.Diagnostics;
using Blackjack.Application;

if (args.Length != 2)
    throw new ArgumentException("Supply a round target and collection flags.");

ulong rounds = ulong.Parse(args[0]);
var flags = (CollectionFlags)int.Parse(args[1]);
string directory = Path.Combine(Path.GetTempPath(), $"results-repricing-{Guid.NewGuid():N}");
Directory.CreateDirectory(directory);
try
{
    var process = Process.GetCurrentProcess();
    var setup = GameSetup.Default();
    var player = setup.Players.Single() with { Record = flags };
    setup = setup with { Players = setup.Players.SetItem(0, player), Target = setup.Target with { Count = rounds } };
    var repository = new RunRepository(directory);
    var watch = Stopwatch.StartNew();
    var result = await SetupRun.Start(repository, setup, new SetupLibrary(), 20261224,
        new SimulationRunOptions(WorkerCount: 16)).Completion;
    Console.WriteLine($"rounds={rounds} flags={flags} simulation={watch.Elapsed.TotalSeconds:F2}s status={result.Status}");
    if (result.RunId is not Guid runId)
        throw new InvalidOperationException("Simulation did not publish a result.", result.Error);
    var catalog = (await repository.FindAsync(new RunQuery(RunId: runId))).Single();
    var savedPlayer = catalog.Summary.Run.Players.Single();
    if (savedPlayer.Coverage.Flags != flags)
        throw new InvalidOperationException("Published collection flags differ from the benchmark settings.");
    var ramp = SetupRun.DefaultResultsRamp(catalog.Summary.Run, savedPlayer.PlayerId);
    watch.Restart();
    var sample = await Pricing.CompactSample.LoadAsync(repository, runId, savedPlayer.PlayerId);
    Console.WriteLine($"load={watch.Elapsed.TotalMilliseconds:F1}ms groups={catalog.Summary.Replay.Select(b => b.Identity.Group).Distinct().Count()}");
    process.Refresh();
    Console.WriteLine($"working-set-after-load={process.WorkingSet64 / 1048576d:F1}MiB peak-working-set={process.PeakWorkingSet64 / 1048576d:F1}MiB");
    BetRamp Wagers(int i) => ramp with
    {
        X = ramp.X.Select(x => x + i / 100m).ToArray(),
        Y = ramp.Y.Select(y => y + i / 100m).ToArray()
    };
    var timings = new double[120];
    for (int i = -20; i < timings.Length; i++)
    {
        var wagers = Wagers(i + 20);
        watch.Restart();
        var price = sample.Evaluate(wagers);
        if (i >= 0)
            timings[i] = watch.Elapsed.TotalMilliseconds;
        if (price.UnavailableReason != null)
            throw new InvalidOperationException(price.UnavailableReason);
    }
    Array.Sort(timings);
    Console.WriteLine($"repricing p50={timings[59]:F2}ms p95={timings[113]:F2}ms min={timings[0]:F2}ms max={timings[^1]:F2}ms");
    foreach (int i in new[] { 0, 45, 139 })
    {
        var inputs = new AnalysisInputs(savedPlayer.PlayerId, Wagers(i), 100, 10_000, 1, 1_000, .135);
        var compact = await SavedRunAnalysis.EvaluateAsync(sample, inputs);
        var full = await SavedRunAnalysis.EvaluateAsync(repository, runId, inputs);
        bool omitted = compact.Price.Histogram == null && full.Price.Histogram != null;
        var expected = omitted ? full.Price with { Histogram = null,
            HistogramUnavailableReason = compact.Price.HistogramUnavailableReason } : full.Price;
        if (compact.Price with { Counts = expected.Counts, Histogram = expected.Histogram } != expected ||
            !compact.Price.Counts.SequenceEqual(expected.Counts) ||
            !((compact.Price.Histogram == null && expected.Histogram == null) ||
                compact.Price.Histogram != null && expected.Histogram != null &&
                    compact.Price.Histogram.SequenceEqual(expected.Histogram)) ||
            compact.Calculators != full.Calculators)
            throw new InvalidOperationException($"Compact and full pricing disagree for ramp {i}.");
        Console.WriteLine($"ramp={i} parity=true histogram-omitted={omitted}");
    }
    process.Refresh();
    Console.WriteLine($"final-peak-working-set={process.PeakWorkingSet64 / 1048576d:F1}MiB");
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
}
finally
{
    Directory.Delete(directory, recursive: true);
}
