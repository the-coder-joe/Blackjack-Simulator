using Blackjack.Application;
using System.Globalization;

// Statistical checks against published figures. The exact round-by-round replay is in tests/Runner.
// Usage: Validation <minimum rounds> [profiles|edges|counts|optimizer|heldout|risk]
ulong target = args.Length > 0 ? ulong.Parse(args[0], CultureInfo.InvariantCulture) : 1_000_000;
if (target < 10000) throw new ArgumentOutOfRangeException(nameof(target), "Use at least 10000 rounds.");
string section = args.Length > 1 ? args[1] : "all";
if (section is not ("all" or "profiles" or "edges" or "counts" or "optimizer" or "heldout" or "risk")) throw new ArgumentException($"Unknown section {section}.");
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const ulong seed = 20261223;
var baseline = new SimulationConfig { Insurance = Insurance.Disabled, LateUpcards = 0, MaxShoes = 64,
    Coverage = [new(Signal: CountKey.Rounded, DepthWidth: 312)] };
Console.WriteLine($"seed={seed}, minimum rounds={target}, 3:2, American peek, 1 spot, max 4 hands");
if (section is "all" or "profiles") await Profiles();
if (section is "all" or "edges") await Edges();
if (section is "all" or "counts") await Counts();
if (section is "all" or "optimizer") { BetChecks.Small(2000); await BetChecks.Large(target, seed); }
if (section is "all" or "heldout") await BetChecks.HeldOut(target, seed);
if (section is "all" or "risk") await BetChecks.Risk(2_000_000, 40_000, seed);

// All 16 combinations with a cut card. These have no exact published counterpart.
async Task Profiles()
{
    Console.WriteLine("\nSix decks, 78 cards cut off, no insurance, 64 shoes/group: house edge %, SE");
    foreach (var game in from hits in new[] { false, true } from das in new[] { true, false }
             from late in new[] { 0u, 0x7feu } from resplit in new[] { false, true }
             select baseline with { HitSoft17 = hits, DoubleAfterSplit = das, LateUpcards = late, ResplitAces = resplit })
    {
        var sample = await Run(game, 54);
        Console.WriteLine($"{Name(game),-26} {-100 * sample.Mean,8:F4} {100 * sample.Error,7:F4}  rounds={sample.Rounds:F0}");
        if (game == baseline)
        {
            Console.WriteLine("  Hi-Lo floored true count: count, rounds, frequency %, player EV %");
            foreach (var (count, cell) in sample.Counts)
                Console.WriteLine($"  {count,4} {cell.N,12} {100.0 * cell.N / sample.Rounds,9:F4} {100.0 * cell.Sum / cell.N,10:F4}");
        }
    }
}

// Reshuffling every round removes the cut-card effect, which the published edges leave out.
async Task Edges()
{
    // House edge % for total-dependent strategy, no surrender, no resplitting aces:
    // https://wizardofodds.com/games/blackjack/appendix/15/
    // Rows are H17 no DAS, H17 DAS, S17 no DAS, S17 DAS. The page does not state its hand limit.
    var published = new (int Decks, double[] Edge)[] {
        (1, [0.1881, 0.0438, -0.0026, -0.1442]), (2, [0.5365, 0.3911, 0.3350, 0.1923]),
        (4, [0.7067, 0.5617, 0.4951, 0.3530]), (6, [0.7629, 0.6184, 0.5480, 0.4062]), (8, [0.7911, 0.6468, 0.5744, 0.4329]) };
    Console.WriteLine("\nFirst round of a fresh shoe: house edge %, SE, published, difference, difference/SE");
    ulong stream = 1;
    foreach (var (decks, edges) in published)
        for (int i = 0; i < 4; i++)
        {
            var game = Fresh(baseline with { Decks = decks, HitSoft17 = i < 2, DoubleAfterSplit = i % 2 == 1 });
            // The usual six-deck game always plays enough rounds to notice an error the size of one rule.
            // Late surrender, the smallest here, is worth about 0.06%.
            var sample = await Run(game, stream++ << 40, least: decks == 6 && i == 3 ? 100_000_000UL : 0);
            if (sample.Counts.Count != 1 || !sample.Counts.ContainsKey(0)) throw new InvalidOperationException("Fresh shoe count must be zero.");
            double gap = -100 * sample.Mean - edges[i], z = gap / (100 * sample.Error);
            // Allow for rounding and small strategy differences as well as chance.
            bool pass = Math.Abs(gap) <= 0.01 + 4 * 100 * sample.Error;
            Console.WriteLine($"{decks} decks {Name(game),-26} {-100 * sample.Mean,8:F4} {100 * sample.Error,7:F4} {edges[i],8:F4} {gap,8:F4} {z,6:F2} {(pass ? "PASS" : "FAIL")}");
            if (!pass) Environment.ExitCode = 1;
        }

    // Eight-deck S17 DAS effects on the player's return, rounded to 0.01:
    // https://wizardofodds.com/games/blackjack/rule-variations/
    var eight = Fresh(baseline with { Decks = 8 });
    var basis = await Run(eight, 101UL << 40);
    Console.WriteLine("\nEight-deck rule effects on player return: effect %, SE, published");
    foreach (var (name, game, effect) in new (string, SimulationConfig, double)[] {
        ("Dealer hits soft 17", eight with { HitSoft17 = true }, -0.22),
        ("No double after split", eight with { DoubleAfterSplit = false }, -0.14),
        ("Late surrender against ten", eight with { LateUpcards = 1 << 10 }, 0.07),
        ("Resplit aces", eight with { ResplitAces = true }, 0.08) })
    {
        var sample = await Run(game, stream++ + 200 << 40);
        double actual = 100 * (sample.Mean - basis.Mean), error = 100 * Math.Sqrt(sample.Error * sample.Error + basis.Error * basis.Error);
        bool pass = Math.Abs(actual - effect) <= 0.01 + 4 * error;
        Console.WriteLine($"{name,-28} {actual,8:F4} {error,7:F4} {effect,6:F2} {(pass ? "PASS" : "FAIL")}");
        if (!pass) Environment.ExitCode = 1;
    }
}

// Compare with a published simulation of Hi-Lo: six decks, S17, DAS, LS, 4.81 decks dealt, truncated
// true counts and half-deck estimates. Values were measured from the pixels of three charts:
// https://www.blackjackincolor.com/truecount1.htm and https://www.blackjackincolor.com/truecount2.htm
async Task Counts()
{
    // Published hands at each count, in %. One pixel is 0.15 points.
    var frequency = new Dictionary<int, double> { [-4] = 2.8, [-3] = 3.7, [-2] = 7.8, [2] = 7.7, [3] = 3.7, [4] = 2.8 };
    // Published gain in player advantage over the count below, in points. One pixel is 0.003.
    var gain = new Dictionary<int, double> { [-4] = 0.456, [-3] = 0.474, [-2] = 0.501, [-1] = 0.459, [0] = 0.718,
        [1] = 0.790, [2] = 0.593, [3] = 0.590, [4] = 0.659, [5] = 0.692, [6] = 0.727 };
    // The published run used over 100 playing deviations. These are the well-known 18 plus four surrenders.
    const string deviations = """
        + P 10 5 P >=5
        + P 10 6 P >=4
        + H 16 10 R >=-40
        + H 16 10 S >=0
        + H 16 9 R >=-40
        + H 16 9 S >=5
        + H 15 10 H <=-1
        + H 15 10 R >=0
        + H 15 10 S >=4
        + H 15 9 R >=2
        + H 15 1 R >=1
        + H 14 10 R >=3
        + H 13 2 H <=-2
        + H 13 3 H <=-3
        + H 12 2 S >=3
        + H 12 3 S >=2
        + H 12 4 H <=-1
        + H 12 5 H <=-3
        + H 12 6 H <=-2
        + H 11 1 D >=1
        + H 10 10 D >=4
        + H 10 1 D >=4
        + H 9 2 D >=1
        + H 9 7 D >=3
        """;
    string tags = "-1,1,1,1,1,1,0,0,0,-1;round=truncate;estimate=26;depth=even";
    // The published run does not state its number of players. Alone, the dealer's hole card often stays
    // unseen because the player has already busted, which pulls the observed count down.
    foreach (int others in new[] { 0, 1, 3 })
    {
        var game = baseline with { Cut = 62, LateUpcards = 0x7fe, Insurance = Insurance.All,
            Players = [new(CountTags: tags, Strategy: deviations, InsuranceThreshold: 3), .. Enumerable.Repeat(new PlayerConfig(Counting: false), others)],
            Seats = [.. Enumerable.Range(0, others + 1).Select(seat => new Seat(seat, 1))],
            Coverage = [new(Rounding: CountRounding.Truncate, DepthWidth: 312)] };
        var sample = await Run(game, 7UL << 50);
        double Share(int count) => 100 * sample.Counts[count].N / sample.Rounds;
        // About 1.15 wagers of standard deviation per round.
        double GainError(int count) => 115 * Math.Sqrt(1 / sample.Counts[count].N + 1 / sample.Counts[count - 1].N);
        double Advantage(int count) => 100 * sample.Counts[count].Sum / sample.Counts[count].N;
        Console.WriteLine($"\nHi-Lo by count, {others} other players: rounds={sample.Rounds:F0}, " +
            $"zero or lower {sample.Counts.Where(cell => cell.Key <= 0).Sum(cell => 100 * cell.Value.N / sample.Rounds):F2}% (published about 71%)");
        Console.WriteLine("count, frequency %, published, advantage %, gain, SE, published");
        for (int count = -6; count <= 6; count++)
            Console.WriteLine($"{count,4} {Share(count),8:F3} {(frequency.TryGetValue(count, out double f) ? f : double.NaN),6:F1} " +
                $"{Advantage(count),8:F3} {Advantage(count) - Advantage(count - 1),7:F3} {GainError(count),6:F3} {(gain.TryGetValue(count, out double g) ? g : double.NaN),6:F3}");
    }
}

static SimulationConfig Fresh(SimulationConfig game) => game with { FixedRounds = 1, Cut = 0,
    MaxShoes = 65536, Coverage = [new(DepthWidth: game.Decks * 52)] };
static string Name(SimulationConfig game) =>
    $"{(game.HitSoft17 ? "H17" : "S17")} {(game.DoubleAfterSplit ? "DAS" : "no DAS")} " +
    $"{(game.LateUpcards != 0 ? "LS" : "no LS")} {(game.ResplitAces ? "RSA" : "no RSA")}";

// Each stream is an independent group of freshly shuffled shoes. The ratio estimator uses group
// residuals, allowing both group sizes and returns to vary.
async Task<Sample> Run(SimulationConfig config, ulong stream, ulong least = 0)
{
    var counts = new SortedDictionary<int, (double N, double Sum)>();
    var groups = new List<(double N, double Sum)>();
    var scenario = new SimulationScenario("validation", config, seed, stream, new(SimulationTargetKind.MinimumDealerRounds, Math.Max(target, least)));
    var result = (await new SimulationRunner().RunAsync([scenario], new(null, config.MaxShoes), (_, batch) => {
        double sum = 0; ulong count = 0;
        foreach (var row in batch.Players.Single().Rows)
        {
            if (row.Key.Activity != 1) throw new InvalidOperationException($"Unexpected activity {row.Key.Activity}");
            if (row.Key.Count is not int key) throw new InvalidOperationException("Missing count");
            double value = (double)row.Moments[0] / batch.Scale;
            count += row.Rounds; sum += value;
            counts.TryGetValue(key, out var old);
            counts[key] = (old.N + row.Rounds, old.Sum + value);
        }
        if (count != batch.DealerRounds) throw new InvalidOperationException("Round count mismatch");
        groups.Add((count, sum));
    })).Single();
    if (result.Status != SimulationStatus.Completed) throw new InvalidOperationException(result.Error?.ToString() ?? result.Status.ToString());
    double n = groups.Sum(group => group.N), mean = groups.Sum(group => group.Sum) / n;
    double error = groups.Count < 2 ? double.NaN :
        Math.Sqrt(groups.Sum(group => Math.Pow(group.Sum - mean * group.N, 2)) * groups.Count / (groups.Count - 1)) / n;
    if (!double.IsFinite(error) || error <= 0 || n != result.DealerRounds)
        throw new InvalidOperationException("Invalid group uncertainty or total rounds.");
    return new(n, mean, error, counts);
}

internal sealed record Sample(double Rounds, double Mean, double Error, SortedDictionary<int, (double N, double Sum)> Counts);
