using Blackjack.Application;

if (args is not ["fresh-shoe"])
{
    Console.WriteLine("Usage: Validation fresh-shoe (100 million rounds)");
    return 2;
}

const string name = "Fresh shoe S17 DAS no surrender no RSA";
const ulong seed = 20261223, batchShoes = 1024, rounds = 100_000_000;
var config = new SimulationConfig
{
    FixedRounds = 1, Insurance = Insurance.Disabled, LateUpcards = 0, MaxShoes = batchShoes,
    Coverage = [new(Signal: CountKey.Rounded, DepthWidth: 312)]
};
var scenario = new SimulationScenario(name, config, seed, 54, new(SimulationTargetKind.MinimumDealerRounds, rounds));

// Each stream is an independent group. The ratio estimator uses group residuals.
var groups = new List<(double N, double Sum)>();
var result = (await new SimulationRunner().RunAsync([scenario], new(null, batchShoes), (_, batch) =>
{
    double sum = 0;
    ulong count = 0;
    foreach (var row in batch.Players.Single().Rows)
    {
        if (row.Key.Activity != 1) throw new InvalidOperationException($"Unexpected activity {row.Key.Activity}");
        if (row.Key.Count != 0) throw new InvalidOperationException("Fresh shoe count must be zero.");
        count += row.Rounds;
        sum += (double)row.Moments[0] / batch.Scale;
    }
    if (count != batch.DealerRounds) throw new InvalidOperationException("Round count mismatch");
    groups.Add((count, sum));
})).Single();
if (result.Status != SimulationStatus.Completed)
    throw new InvalidOperationException(result.Error?.ToString() ?? result.Status.ToString());

double n = groups.Sum(g => g.N), total = groups.Sum(g => g.Sum), mean = total / n;
double se = Math.Sqrt(groups.Sum(g => Math.Pow(g.Sum - mean * g.N, 2)) * groups.Count / (groups.Count - 1)) / n;
Console.WriteLine($"{name}: rounds={n:F0}, groups={groups.Count}, player EV={mean * 100:F4}%, house edge={-mean * 100:F4}%, group SE={se * 100:F4} percentage points");
if (!double.IsFinite(se) || se <= 0 || n != result.DealerRounds)
    throw new InvalidOperationException("Invalid group uncertainty or total rounds.");

// https://wizardofodds.com/games/blackjack/appendix/15/ (six decks, total dependent)
double z = Math.Abs(-mean - 0.004062) / se;
Console.WriteLine($"Fresh shoe ({batchShoes} shoes/group) reference house edge 0.4062%, |difference|/group SE={z:F2}, {(z <= 4 ? "PASS" : "FAIL")}");
return z <= 4 ? 0 : 1;
