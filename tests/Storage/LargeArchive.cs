using Blackjack.Application;
using System.Diagnostics;
using System.Text.Json;

internal static class LargeArchive
{
    private const ulong Seed = 42;
    private const ulong FirstStream = 54;

    internal static async Task MeasureArchiveSave(RunRepository repository, string directory, ulong shoes, ulong batchSize)
    {
        var config = new SimulationConfig {
            Players = [new(SecondAt: 0)], Seats = [new(0,1),new(0,2)],
            Coverage = [new(0,(CollectionFlags)15)], MaxShoes = Math.Max(shoes, batchSize)
        };
        var scenario = new SimulationScenario("large-storage", config, Seed, FirstStream,
            new(SimulationTargetKind.Shoes, shoes));
        var elapsed = Stopwatch.StartNew();
        var options = new SimulationRunOptions(Math.Min(4, Environment.ProcessorCount), batchSize);
        Console.WriteLine($"Save: seed={Seed} stream={FirstStream} shoes={shoes} batchShoes={batchSize} workers={options.WorkerCount}");

        long peakDisk = 0;
        long peakSpill = 0;
        using var monitorStop = new CancellationTokenSource();
        async Task SampleDisk()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try
            {
                while (await timer.WaitForNextTickAsync(monitorStop.Token))
                {
                    if (!Directory.Exists(directory)) continue;
                    long total = 0;
                    foreach (string path in Directory.EnumerateFiles(directory))
                    {
                        try
                        {
                            long bytes = new FileInfo(path).Length;
                            total += bytes;
                            if (Path.GetFileName(path).StartsWith(".blackjack-collection-", StringComparison.Ordinal))
                                peakSpill = Math.Max(peakSpill, bytes);
                        }
                        catch (IOException) { }
                    }
                    peakDisk = Math.Max(peakDisk, total);
                }
            }
            catch (OperationCanceledException) when (monitorStop.IsCancellationRequested) { }
        }

        var monitor = SampleDisk();
        RunSummary? summary;
        try { summary = await repository.RunAndSaveAsync(scenario, options, Guid.NewGuid()); }
        finally
        {
            monitorStop.Cancel();
            await monitor;
        }
        Require(summary?.Run.Shoes == shoes, "Large native sample did not publish all shoes.");
        long saveTime = elapsed.ElapsedMilliseconds;
        var run = summary!.Run;
        var player = run.Players[0].PlayerId;
        using var engine = new NativePlan(config);
        foreach (var sample in new[] { summary.Replay[0], summary.Replay[^1] }.Distinct())
        {
            var group = sample.Identity.Group;
            var native = engine.Run(sample.Identity).Players.Single();
            var restored = (await repository.OpenAsync(run.RunId, player, group)).Data.Single();
            Require(restored.Batch == sample.Identity.Batch && Canonical(native) == Canonical(restored.Data),
                "Large archive selection differs from an independent native replay.");
        }
        var entry = (await repository.FindAsync(new RunQuery(RunId: run.RunId))).Single();
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"Published in {saveTime} ms, rounds={run.DealerRounds} groups={summary.Replay.Length} " +
            $"archiveBytes={new FileInfo(entry.ArchivePath).Length} sampledPeakDiskBytes={peakDisk} " +
            $"sampledPeakSpillBytes={peakSpill} peakWorkingSetBytes={process.PeakWorkingSet64} " +
            $"peakPagedBytes={process.PeakPagedMemorySize64}");
        File.WriteAllText(Path.Combine(directory, "large-run.txt"), run.RunId.ToString("D"));
    }

    internal static async Task MeasureArchiveReopen(RunRepository repository, string directory, bool requireLarge,
        string? importDirectory)
    {
        var elapsed = Stopwatch.StartNew();
        var id = Guid.Parse(File.ReadAllText(Path.Combine(directory, "large-run.txt")));
        var entry = (await repository.FindAsync(new RunQuery(RunId: id))).Single();
        var summary = entry.Summary;
        var run = summary.Run;
        var player = run.Players[0].PlayerId;
        using var file = File.OpenRead(entry.ArchivePath);
        var manifest = Envelope.Open(file, 64L << 20, out _);
        long decoded = manifest.Blocks.Sum(b => b.DecodedBytes);
        Require(!requireLarge || decoded > (256L << 20), "Decoded payload did not exceed 256 MiB.");
        if (decoded > RunArchive.MaterializationBudget)
        {
            try
            {
                await repository.OpenAsync(id);
                throw new InvalidOperationException("The large archive unexpectedly materialized.");
            }
            catch (ArchiveReadLimitException) { }
            Require((await repository.FindAsync(new RunQuery(RunId: id))).Single().State == ArchiveState.Verified,
                "The materialization limit marked a healthy archive invalid.");
        }
        var first = (await repository.OpenAsync(id, player, summary.Replay[0].Identity.Group)).Data.Single();
        Require(first.Data.Coverage == run.Players[0].Coverage &&
            first.Data.Rows.Aggregate(0UL, (total,row) => checked(total + row.Rounds)) == summary.Replay[0].Opportunities[player],
            "Large archive selection disagrees with replay metadata.");
        var ramp = new BetRamp(Enumerable.Range(0,41).Select(i => i > 20 ? 5m + i - 20 : 5m).ToArray(),
            Enumerable.Range(0,41).Select(i => i > 20 ? 7m + (i - 20) * 2 : 7m).ToArray());
        var price = await Pricing.EvaluateAsync(repository, id, player, ramp);
        Require(price.UnavailableReason is null && price.DealerRounds == run.DealerRounds &&
            price.Opportunities == summary.Replay.Aggregate(0UL, (total,batch) => checked(total + batch.Opportunities[player])) &&
            double.IsFinite(price.Profit) && double.IsFinite(price.Variance) && price.StandardError is > 0,
            "Large repricing did not reconcile with replay metadata.");
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"Reopened offline in {elapsed.ElapsedMilliseconds} ms, decodedBytes={decoded} " +
            $"rounds={run.DealerRounds} opportunities={price.Opportunities} profit={price.Profit:R} " +
            $"variance={price.Variance:R} groupedSE={price.StandardError:R} " +
            $"peakWorkingSetBytes={process.PeakWorkingSet64} peakPagedBytes={process.PeakPagedMemorySize64}");
        if (importDirectory is not null)
        {
            var imported = new RunRepository(importDirectory);
            var import = Stopwatch.StartNew();
            var copy = await imported.ImportAsync(entry.ArchivePath);
            Require(copy.ArchiveId == summary.ArchiveId && copy.Run.RunId == id &&
                (await imported.FindAsync(new RunQuery(RunId: id))).Single().State == ArchiveState.Verified,
                "Large portable import lost identity or validation state.");
            process.Refresh();
            Console.WriteLine($"Imported offline in {import.ElapsedMilliseconds} ms, peakWorkingSetBytes={process.PeakWorkingSet64} " +
                $"peakPagedBytes={process.PeakPagedMemorySize64}");
        }
    }

    private static string Canonical(PlayerResult player) => JsonSerializer.Serialize(new
    {
        player.Coverage, player.WideMask,
        Rows = player.Rows.OrderBy(r => r.Key.Activity).ThenBy(r => r.Key.Count).ThenBy(r => r.Key.Depth),
        Histogram = player.Histogram.OrderBy(r => r.Key.Activity).ThenBy(r => r.Key.Count)
            .ThenBy(r => r.Key.Depth).ThenBy(r => r.X).ThenBy(r => r.Y)
    });

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
