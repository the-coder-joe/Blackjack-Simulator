using Blackjack.Application;
using System.Globalization;

// Each stream is an independent group of freshly shuffled shoes. The ratio
// estimator uses group residuals, allowing both group sizes and returns to vary.
ulong target = args.Length > 0 ? ulong.Parse(args[0], CultureInfo.InvariantCulture) : 1_000_000;
if (target < 10000) throw new ArgumentOutOfRangeException(nameof(target), "Use at least 10000 rounds.");
const ulong seed = 20261223, batchShoes = 64;
var baseline = new SimulationConfig { Insurance = Insurance.Disabled, LateUpcards = 0, MaxShoes = batchShoes,
    Coverage = [new(Signal: CountKey.Rounded, DepthWidth: 312)] };
var variants = new (string Name, SimulationConfig Config)[] {
    ("S17 DAS no surrender no RSA", baseline),
    ("H17 DAS no surrender no RSA", baseline with { HitSoft17 = true }),
    ("S17 no DAS no surrender no RSA", baseline with { DoubleAfterSplit = false }),
    ("S17 DAS LS no RSA", baseline with { LateUpcards = 0x7fe }),
    ("S17 DAS no surrender RSA", baseline with { ResplitAces = true }),
    ("Fresh shoe S17 DAS no surrender no RSA", baseline with { FixedRounds = 1, MaxShoes = 1024 })
};
Console.WriteLine($"seed={seed}, minimum rounds={target}, {batchShoes} shoes/group, cut=78 cards, 3:2, American peek, 1 spot, max 4 hands, no insurance");
foreach (var (name, config) in variants)
{
    var bins = new SortedDictionary<int, (ulong N, double Sum)>();
    var groups = new List<(double N, double Sum)>();
    // Avoid comparing a cut-card game to an off-the-top reference. The fresh-shoe check always plays enough
    // rounds to notice an error the size of one rule. Late surrender, the smallest here, is worth about 0.06%.
    bool fresh = config.FixedRounds == 1;
    ulong rounds = fresh ? 100_000_000UL : target;
    var scenario = new SimulationScenario(name, config, seed, 54, new(SimulationTargetKind.MinimumDealerRounds, rounds));
    var result = (await new SimulationRunner().RunAsync([scenario], new(null, config.MaxShoes), (_, batch) => {
        double sum = 0; ulong count = 0;
        foreach (var row in batch.Players.Single().Rows)
        {
            if (row.Key.Activity != 1) throw new InvalidOperationException($"Unexpected activity {row.Key.Activity}");
            if (row.Key.Count is not int tc) throw new InvalidOperationException("Missing count");
            double value = (double)row.Moments[0] / batch.Scale;
            count += row.Rounds; sum += value;
            bins.TryGetValue(tc, out var old);
            bins[tc] = (old.N + row.Rounds, old.Sum + value);
        }
        if (count != batch.DealerRounds) throw new InvalidOperationException("Round count mismatch");
        groups.Add((count, sum));
    })).Single();
    if (result.Status != SimulationStatus.Completed) throw new InvalidOperationException(result.Error?.ToString() ?? result.Status.ToString());
    double n = groups.Sum(g => g.N), total = groups.Sum(g => g.Sum), mean = total / n;
    double se = Math.Sqrt(groups.Sum(g => Math.Pow(g.Sum - mean * g.N, 2)) * groups.Count / (groups.Count - 1)) / n;
    Console.WriteLine($"\n{name}: rounds={n:F0}, groups={groups.Count}, player EV={mean * 100:F4}%, house edge={-mean * 100:F4}%, group SE={se * 100:F4} percentage points");
    if (!double.IsFinite(se) || se <= 0 || n != result.DealerRounds)
        throw new InvalidOperationException("Invalid group uncertainty or total rounds.");
    if (fresh)
    {
        if (bins.Count != 1 || !bins.ContainsKey(0)) throw new InvalidOperationException("Fresh shoe count must be zero.");
        // https://wizardofodds.com/games/blackjack/appendix/15/ (six decks, total dependent)
        double z = Math.Abs(-mean - 0.004062) / se;
        Console.WriteLine($"Fresh shoe (1024 shoes/group) reference house edge 0.4062%, |difference|/group SE={z:F2}, {(z <= 4 ? "PASS" : "FAIL")}");
        if (z > 4) Environment.ExitCode = 1;
    }
    if (name == variants[0].Name)
    {
        Console.WriteLine("Hi-Lo floored true count: count, rounds, frequency %, player EV %");
        foreach (var (tc, cell) in bins)
            Console.WriteLine($"{tc,4} {cell.N,10} {100.0 * cell.N / n,9:F4} {100.0 * cell.Sum / cell.N,10:F4}");
    }
}


