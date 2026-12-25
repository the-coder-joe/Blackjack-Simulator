using Blackjack.Application;
using System.Text.Json;

internal static class CountTextChecks
{
    private const string Zero = "0,0,0,0,0,0,0,0,0,0";
    private static readonly BatchRequest Request = new(42, 54, 0, 0, 1);
    private static readonly Coverage HalfRunning = new(Flags: CollectionFlags.Actions,
        Signal: CountKey.Running, Steps: 2);

    public static void Run()
    {
        CheckHalves();
        CheckRunningStart();
        CheckRedSeven();
        CheckEquivalentTags();
        CheckWholeCountReclassification();
        CheckRejections();
    }

    private static void CheckHalves()
    {
        var config = new SimulationConfig
        {
            FixedRounds = 4,
            Players = [new(CountTags: "-1,.5,1,1,1.5,1,.5,0,-.5,-1")],
            Coverage = [HalfRunning]
        };
        // Exposure totals by round: T,A,7,8 = -1.5; 9,6,8,J,5 = +1;
        // 2,4,K,Q,3 = +0.5. The last pre-bet count is therefore zero.
        var rows = Script(config, [36, 0, 24, 28, 32, 20, 29, 40, 16,
            4, 12, 48, 44, 8, 37, 33, 1, 30]).Rows;
        Check(rows.OrderBy(r => r.Key.Depth).Select(r => (r.Key.Depth, r.Key.Count))
            .SequenceEqual(new (int, int?)[] { (0, 0), (4, -3), (9, -1), (14, 0) }),
            "Halves exposure totals and half-point running coverage");
    }

    private static void CheckRunningStart()
    {
        var config = new SimulationConfig
        {
            FixedRounds = 2,
            Players = [new(CountTags: $"{Zero};mode=running;cards=Tc:1/2;start=-3/2")],
            Coverage = [HalfRunning]
        };
        // Only the first round's Tc adds +0.5 to the -1.5 initial count.
        var rows = Script(config, [36, 0, 24, 28, 37, 1, 25, 29]).Rows;
        Check(rows.Single(r => r.Key.Depth == 0).Key.Count == -3 &&
              rows.Single(r => r.Key.Depth == 4).Key.Count == -2,
            "half-point unbalanced tag and fractional initial running count");

        var participation = config with { FixedRounds = 1, Players = [
            new(InitiallyPlaying: false, EnterAt: 1, CountTags: $"{Zero};mode=running;start=3/2")] };
        Check(Script(participation, [36, 0, 24, 28]).Rows.Single().Key.Activity == 1,
            "participation threshold uses running count after loading the profile");
    }

    private static void CheckRedSeven()
    {
        var config = new SimulationConfig
        {
            FixedRounds = 1,
            Players = [new(CountTags: "-1,1,1,1,1,1,0,0,0,-1;mode=running;cards=7R:1",
                Strategy: "H 17 10 R >=-1")],
            Coverage = [HalfRunning]
        };
        // Both visible tens subtract 1. The visible red seven reaches -1 and
        // surrenders. With the sevens swapped, the red hole card is still hidden.
        Check(Script(config, [36, 37, 26, 24]).Rows.Single().Extras?.Surrender == 1 &&
              Script(config, [36, 37, 24, 26]).Rows.Single().Extras?.Surrender == 0,
            "red seven tags apply only to visible red sevens");

        var overrides = config with { FixedRounds = 3, Players = [
            new(CountTags: $"{Zero};mode=running;cards=XB:1,Td:1/2")] };
        // Tc, Js and Kc count in the first round. Only Td counts in the second.
        var rows = Script(overrides, [36, 43, 48, 46, 37, 42, 50, 28, 38, 44, 49, 29]).Rows;
        Check(rows.Single(r => r.Key.Depth == 4).Key.Count == 6 &&
              rows.Single(r => r.Key.Depth == 8).Key.Count == 7,
            "black ten-value overrides and an individually tagged red ten");
    }

    private static void CheckEquivalentTags()
    {
        var config = new SimulationConfig { Coverage = [new(Flags: (CollectionFlags)15)] };
        string Seeded(string? tags)
        {
            using var plan = new NativePlan(config with { Players = [new(CountTags: tags)] });
            return JsonSerializer.Serialize(plan.Run(Request with { Shoes = 5 }) with { Retries = 0 });
        }

        const string hiLo = "-1,1,1,1,1,1,0,0,0,-1";
        var expected = Seeded(null);
        Check(Seeded(hiLo) == expected && Seeded("-1,2/2,1,1,1,1,0,0,0,-1") == expected &&
              Seeded("-1,1.0,1,1,1,1,0,0,0,-1") == expected,
            "integer, equivalent fraction and decimal tags reproduce seeded built-in Hi-Lo");
    }

    private static void CheckWholeCountReclassification()
    {
        byte[] faces = [36, 0, 24, 28, 37, 1, 25, 29, 38, 2, 26, 30];
        var config = new SimulationConfig
        {
            Decks = 1, Cut = 0, FixedRounds = 3,
            Players = [new(CountTags: $"{Zero};start=-1/2;cards=7c:1,7d:-2")]
        };
        // RC at depths 0, 4, 8 is -1/2, 1/2, -3/2. Raw TC is -1/2,
        // 13/24, -39/22. All three rounds lose a single original stake.
        foreach (var rounding in new[] { CountRounding.Floor, CountRounding.Truncate })
        {
            var coverage = new Coverage(Signal: CountKey.Raw, Steps: 2, Rounding: rounding, DepthWidth: 52);
            var half = Script(config with { Coverage = [coverage] }, faces).Rows;
            var whole = Script(config with { Coverage = [coverage with { Steps = 1 }] }, faces).Rows;
            bool floor = rounding == CountRounding.Floor;
            Check(half.Select(r => r.Key.Count!.Value).Order()
                .SequenceEqual(floor ? [-4, -1, 1] : [-3, -1, 1]), $"{rounding} half-count keys");
            Check(whole.Select(r => (r.Key.Count!.Value, r.Rounds)).Order()
                .SequenceEqual(floor ? [(-2, 1UL), (-1, 1UL), (0, 1UL)] : [(-1, 1UL), (0, 2UL)]),
                $"{rounding} direct whole-count keys and frequencies");
            var rolled = half.GroupBy(r => floor ? (int)Math.Floor(r.Key.Count!.Value / 2m) : r.Key.Count!.Value / 2)
                .ToDictionary(g => g.Key, g => (Rounds: g.Sum(r => (long)r.Rounds),
                    Moments: Enumerable.Range(0, g.First().Moments.Length)
                        .Select(i => g.Aggregate((Int128)0, (sum, r) => sum + r.Moments[i])).ToArray()));
            Check(rolled.Count == whole.Length && whole.All(r =>
                rolled.TryGetValue(r.Key.Count!.Value, out var bin) &&
                bin.Rounds == (long)r.Rounds && bin.Moments.SequenceEqual(r.Moments)),
                $"{rounding} half-count aggregation matches direct whole-count rounds and moments");
        }
    }

    private static void CheckRejections()
    {
        foreach (var (tags, message) in new (string, string)[]
        {
            ("0.0000001,0,0,0,0,0,0,0,0,0", "six decimal places"),
            ("1.,0,0,0,0,0,0,0,0,0", "decimal"),
            ("1e0,0,0,0,0,0,0,0,0,0", "profile number"),
            ("1/0,0,0,0,0,0,0,0,0,0", "denominator"),
            ("1/-2,0,0,0,0,0,0,0,0,0", "denominator"),
            ("1/1000001,0,0,0,0,0,0,0,0,0", "denominator"),
            ("1/2/3,0,0,0,0,0,0,0,0,0", "denominator"),
            ("9223372036854775808,0,0,0,0,0,0,0,0,0", "64-bit precision"),
            ("9223372036854775807,0,0,0,0,0,0,0,0,0", "64-bit precision"),
            ($"{Zero};cards=", "SPEC:NUMBER"),
            ($"{Zero};cards=1:2", "rank"),
            ($"{Zero};cards=7x:2", "suit or color"),
            ($"{Zero};cards=7R:1,7h:2", "same face"),
            ($"{Zero};cards=XR:1,Td:2", "same face"),
            ($"{Zero};cards=7R:1,", "SPEC:NUMBER"),
            ($"{Zero};start=", "missing profile number"),
            ($"{Zero};start=1/2;start=0", "duplicate count setting"),
            ($"{Zero};cards=7R:1;cards=7B:2", "duplicate count setting")
        })
            Reject(new(CountTags: tags), message);
        Reject(new(CountTags: $"{Zero};start=0", InitialRunningCount: 1), "initial_running_count");
    }

    private static void Reject(PlayerConfig player, string message)
    {
        try
        {
            using var plan = new NativePlan(new SimulationConfig { Players = [player] });
        }
        catch (NativeSimulationException error) when (error.Status == 2 && error.Message.Contains(message))
        {
            return;
        }
        throw new InvalidOperationException($"Expected invalid input with '{message}' for {player}");
    }

    private static PlayerResult Script(SimulationConfig config, byte[] faces)
    {
        using var plan = new NativePlan(config);
        return plan.Scripted(Request, faces).Players.Single();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
