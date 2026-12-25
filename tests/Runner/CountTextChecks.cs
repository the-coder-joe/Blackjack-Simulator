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
        CheckAlternativeCounts();
        CheckConversions();
        CheckStrategyLimits();
        CheckStrategyComposition();
        CheckStrategyPrecedence();
        CheckStrategyRoundTrip();
        CheckStrategyRejections();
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
            ($"{Zero};cards=7R:1;cards=7B:2", "duplicate count setting"),
            ($"{Zero};mode=running;shift=1", "true-count system"), ($"{Zero};min=26;mode=running", "true-count system"),
            ($"{Zero};unit=0", "1 to 52"), ($"{Zero};unit=53", "1 to 52"), ($"{Zero};basis=tray", "seen, dealt"),
            ($"{Zero};depth=near", "rounding"), ($"{Zero};min=0", "divisor"), ($"{Zero};min=313", "divisor"),
            ($"{Zero};segments=312", "FIRST-LAST"), ($"{Zero};segments=1-300/2", "segments"),
            ($"{Zero};segments=1-200/2,200-312/2", "segments"), ($"{Zero};segments=1-312/0", "positive"),
            ($"{Zero};segments=1-312/", "missing profile number"),
            ($"{Zero};bet=", "ten tags"), ($"{Zero};bet=1,2", "ten tags"),
            ($"{Zero};bet=A", "ten tags"), ($"{Zero};insurance=Z:1", "rank"),
            ($"{Zero};insurance=A:", "missing profile number"),
            ($"{Zero};bet=A:1;bet=A:2", "duplicate count setting"),
            ($"{Zero};bet=A:9223372036854775807", "precision")
        })
            Reject(new(CountTags: tags), message);
        Reject(new(CountTags: $"{Zero};start=0", InitialRunningCount: 1), "initial_running_count");
    }

    private static void CheckAlternativeCounts()
    {
        var config = new SimulationConfig { FixedRounds = 2, Seats = [new(0, 1), new(0, 2)],
            Coverage = [new(Flags: CollectionFlags.Actions, Signal: CountKey.Running, Steps: 13)] };
        ResultRow Second(string tags, byte dealerUp, string play)
        {
            var player = new PlayerConfig(CountTags: $"{Zero};mode=running{tags}", Strategy: play,
                Participation: "band 0 second=rc>=4/13");
            var rows = Script(config with { Players = [player] },
                [36, dealerUp, 32, 28, 37, 38, 20, 41, 21, 33, 34]).Rows;
            return rows.Single(r => r.Key.Depth == 4);
        }
        // Round one shows T,9,8 and either a ten or an ace. With no ace among four cards the
        // surplus is -4/13. With one it is 9/13. A weight of -1 reverses the sign.
        var missing = Second(";bet=A:-1", 39, "+ H 16 10 S rc<=0");
        Check(missing.Key.Count == 4 && missing.OriginalHands == 2 && missing.Extras?.Surrender == 0,
            "a missing ace raises the betting count and opens a second spot");
        var extra = Second(";bet=A:-1", 0, "+ H 16 10 S rc>=0");
        Check(extra.Key.Count == -9 && extra.OriginalHands == 1 && extra.Extras?.Surrender == 0,
            "an extra ace lowers the betting count while plays use the primary count");
        Check(Second("", 0, "+ H 16 10 S rc>=0").Key.Count == 0, "no betting count uses the primary count");

        // T, A and 6 are seen at the offer, so the ace surplus is 1 - 3/13 = 10/13.
        var offer = config with { FixedRounds = 1, Seats = [new(0, 1)] };
        ResultRow Offer(string tags) => Script(offer with { Players = [new(CountTags: $"{Zero};mode=running{tags}",
            Strategy: "+ I * 1 Y rc>=10/13\n+ H 16 1 S rc>=1/2")] }, [36, 0, 20, 32]).Rows.Single();
        var plain = Offer("");
        var insured = Offer(";insurance=A:1");
        Check(plain.Extras is { Insurance: 0, Surrender: 1 } && insured.Key == plain.Key &&
            insured.Extras == plain.Extras!.Value with { Insurance = 1 },
            "an insurance count changes only the insurance decision");
        Check(Offer(";bet=A:1").Extras?.Insurance == 0, "a betting count leaves insurance alone");

        var seeded = new SimulationConfig { Seats = [new(0, 1), new(0, 2)],
            Coverage = [new(Flags: (CollectionFlags)15, Signal: CountKey.Raw, Steps: 2)] };
        string Run(string tags, string? strategy = null)
        {
            using var plan = new NativePlan(seeded with { Players = [
                new(CountTags: tags, SecondAt: 1, EnterAt: 0, LeaveAt: -3, Strategy: strategy)] });
            return JsonSerializer.Serialize(plan.Run(Request with { Shoes = 10 }) with { Retries = 0 });
        }
        const string hiLo = "-1,1,1,1,1,1,0,0,0,-1";
        // Hi-Lo less one ace surplus: aces gain -12/13 and every other card gains 1/13.
        const string adjusted = "-25/13,14/13,14/13,14/13,14/13,14/13,1/13,1/13,1/13,-12/13";
        const string insure = "+ I * 1 Y raw>=3";
        Check(Run(hiLo + ";bet=A:0;insurance=A:0", insure) == Run(hiLo, insure), "zero weights change nothing");
        Check(Run(hiLo + ";bet=A:-1") == Run(adjusted) && Run($"{hiLo};bet={adjusted}") == Run(adjusted) &&
            Run(adjusted) != Run(hiLo), "surplus weights match hand-expanded tags");
        Check(Run(hiLo + ";insurance=A:-1", insure) == Run($"{hiLo};insurance={adjusted}", insure),
            "insurance weights match hand-expanded tags");
        // A threshold near the middle gives ten shoes enough close decisions to differ.
        const string often = "+ I * 1 Y raw>=0";
        Check(Run(hiLo + ";insurance=A:-1", often) != Run(hiLo, often), "insurance weights change seeded decisions");
        Check(Run($"{Zero};bet=A:-1;cards=7R:1") == Run($"{Zero};cards=7R:1;bet=A:-1"), "setting order does not matter");
    }

    private static void CheckConversions()
    {
        // Two rounds of T,9 against T,8 start with a full shoe and then with four cards gone.
        byte[] faces = [36, 37, 32, 28, 38, 39, 33, 29];
        int[] Keys(string tags, int decks = 1, int steps = 0) => Script(new() { Decks = decks, Cut = 0, FixedRounds = 2,
            Players = [new(CountTags: tags)], Coverage = [steps == 0 ? new() : new(Signal: CountKey.Raw, Steps: steps,
                Minimum: -100, Maximum: 100)] }, faces).Rows.OrderBy(r => r.Key.Depth).Select(r => r.Key.Count!.Value).ToArray();
        void Expect(string tags, int[] expected, string message, int decks = 1, int steps = 0) =>
            Check(Keys(tags, decks, steps).SequenceEqual(expected), message);

        foreach (var (unit, count) in new[] { (52, 4), (26, 2), (13, 1) })
            Check(Keys($"{Zero};start=8;unit={unit}", 2)[0] == count, $"RC +8 with two decks left, {unit}-card unit");
        Expect($"{Zero};start=6;segments=1-51/3,52-52/2", [3, 2], "segment boundary between 52 and 51 cards");
        Expect($"{Zero};start=5;segments=1-52*1/2", [5, 5], "multiplying by one half", steps: 2);
        Expect($"{Zero};start=5;segments=1-52/2", [5, 5], "dividing by two", steps: 2);
        Check(Keys($"{Zero};start=7;segments=1-52", steps: 10).SequenceEqual(Keys($"{Zero};start=7", steps: 10)),
            "a segment without an operator divides by decks");
        // 48 cards are 1.85 half decks: two when rounded to the nearest, one when rounded down.
        Expect($"{Zero};start=2;estimate=26", [2, 2], "nearest half-deck estimate");
        Expect($"{Zero};start=2;depth=floor;estimate=26", [2, 4], "rounded-down half-deck estimate");
        Expect($"{Zero};start=2;min=52;depth=floor;estimate=26", [2, 2], "minimum remaining cards");

        // KO tags gain four per deck. RC -26 with 308 cards left is -4.39, or -0.39 once shifted.
        const string ko = "-1,1,1,1,1,1,1,0,0,-1;start=-24";
        Expect(ko, [-4, -5], "unbalanced count measured from its pivot", 6);
        Expect(ko + ";shift=4", [0, -1], "unbalanced count with its drift removed", 6);
        Expect($"{Zero};shift=-5/2;round=truncate", [-2, -2], "shift applies before final rounding");

        // At the first decision four cards are dealt, three are seen and none are in the tray.
        // RC 12 converts to 13, 12.73 and 12.
        ulong Stands(string basis, string limit) => Script(new() { Decks = 1, Cut = 0, FixedRounds = 1,
            Coverage = [HalfRunning], Players = [new(CountTags: $"{Zero};start=12;basis={basis}",
                Strategy: $"+ H 16 10 S raw>={limit}")] }, [36, 37, 20, 32]).Rows.Single().Extras!.Value.Stand;
        Check(Stands("dealt", "13") == 1 && Stands("seen", "13") == 0 && Stands("seen", "12.5") == 1 &&
            Stands("discarded", "12.5") == 0 && Stands("discarded", "12") == 1, "dealt, seen and discarded estimates");
    }

    private static void CheckStrategyLimits()
    {
        var config = new SimulationConfig { Decks = 1, Cut = 0, FixedRounds = 1,
            Coverage = [HalfRunning] };
        byte[] cards = [36, 0, 20, 32];
        ulong Insured(string start, string strategy)
        {
            var player = new PlayerConfig(CountTags: $"{Zero};start={start}", Strategy: strategy);
            return Script(config with { Players = [player] }, cards).Rows.Single().Extras!.Value.Insurance;
        }

        // At the offer 48 cards remain. Multiplying RC by 52/48 converts
        // 747/325 and 30/13 to raw 2.49 and 2.50. Both floor to 2.
        const string raw = "+ I H16 1 Y cards=6X raw>=2.5";
        Check(Insured("747/325", raw) == 0 && Insured("30/13", raw) == 1,
            "raw insurance compares 2.49 and 2.50 before final rounding");
        Check(Insured("30/13", "+ I * 1 Y rc>=2.5") == 0 &&
              Insured("30/13", "+ I * 1 Y rc<=30/13") == 1 &&
              Insured("30/13", "+ I * 1 Y >=4/2") == 1 &&
              Insured("30/13", "+ I * 1 Y >=3") == 0,
            "explicit running count and default rounded true-count thresholds");

        var running = config with { Players = [
            new(CountTags: $"{Zero};mode=running;start=1/2", Strategy: "+ I * 1 Y >=.5")] };
        Check(Script(running, cards).Rows.Single().Extras?.Insurance == 1,
            "default limit in running mode can match a fractional RC");
        var soft = config with { Players = [new(Counting: false, Strategy: "+ I S21 1 Y faces=TsAd")],
            Coverage = [new(Flags: CollectionFlags.Actions, Signal: CountKey.None)] };
        Check(Script(soft, [1, 0, 39, 32]).Rows.Single().Extras?.Insurance == 1,
            "soft natural insurance supports exact faces without a counting system");
    }

    private static void CheckStrategyComposition()
    {
        var config = new SimulationConfig { FixedRounds = 1, Coverage = [HalfRunning] };
        Counters Play(string strategy, byte[] cards) =>
            Script(config with { Players = [new(Strategy: strategy)] }, cards).Rows.Single().Extras!.Value;

        foreach (byte ten in new byte[] { 36, 40, 44, 48 })
            Check(Play("+ H 16 10 S cards=X6", [ten, 37, 20, 32]).Surrender == 0,
                "X matches all four ten-value ranks");
        Check(Play("+ H 16 10 S cards=T6", [40, 37, 20, 32]).Surrender == 1,
            "T matches the ten rank alone");
        Check(Play("+ H 16 10 S faces=6hTc", [36, 37, 22, 32]).Surrender == 0 &&
              Play("+ H 16 10 S faces=6hTc", [36, 37, 23, 32]).Surrender == 1,
            "exact faces ignore order but distinguish suits");
        Check(Play("+ H 15 10 S hand=original cards=564 rc>=-10", [12, 36, 20, 32, 16, 48]).Hit == 1,
            "unordered three-card entry changes the decision after one hit");
        Check(Play("+ H 20 10 H cards=XX", [40, 37, 44, 32, 16]).Hit == 1 &&
              Play("+ H 20 10 H cards=XX", [44, 37, 40, 32, 16]).Hit == 1,
            "two wildcards match unordered mixed ten-value ranks");
        Check(Play("+ P 10 10 H cards=XX", [40, 37, 41, 32, 16]).Hit == 1 &&
              Play("+ P 10 10 H cards=XX", [40, 37, 44, 32, 16]).Hit == 0,
            "pair wildcard follows the configured same-rank rule");
    }

    private static void CheckStrategyPrecedence()
    {
        var config = new SimulationConfig { FixedRounds = 1, Coverage = [HalfRunning] };
        const string baseLine = "= H 10 10 S\n";
        const string ordinary = "+ H 18 10 S rc>=-10\n";
        const string splitOnly = "+ H 18 10 H hand=split\n";
        const string originalExact = "+ H 18 10 H faces=Td8c hand=original\n";
        const string splitExact = "+ H 18 10 H faces=Td8c hand=split\n";
        const string illegalExact = "+ H 18 10 R faces=Td8c hand=split\n";
        byte[] splitCards = [28, 36, 29, 32, 37, 4, 33];
        byte[] originalCards = [28, 36, 37, 32, 4];
        Counters Play(string strategy, byte[] cards) =>
            Script(config with { Players = [new(Strategy: baseLine + strategy)] }, cards).Rows.Single().Extras!.Value;

        // 8s split against a ten. The first child is 8c,Td, and hits only
        // when its exception wins. The sibling stands with either 8d,2c or 8d,9d.
        Check(Play(ordinary + splitOnly, splitCards) is { Split: 1, Hit: 0 } &&
              Play(splitOnly + ordinary, splitCards) is { Split: 1, Hit: 1 },
            "split-only and ordinary deviations in the same cell follow file order");
        Check(Play(ordinary + splitOnly + splitExact, splitCards) is { Split: 1, Hit: 1 } &&
              Play(ordinary + splitOnly + originalExact, splitCards) is { Split: 1, Hit: 0 } &&
              Play(illegalExact + splitOnly + ordinary, splitCards) is { Split: 1, Hit: 1 },
            "a legal exact match for the current origin precedes ordinary deviations");
        Check(Play(splitOnly + splitExact, originalCards).Hit == 0 &&
              Play(ordinary + originalExact, originalCards).Hit == 1,
            "original and split selectors apply to different hands");
        Check(Play("+ H 18 10 S cards=8X\n" + originalExact, originalCards).Hit == 0 &&
              Play(originalExact + "+ H 18 10 S cards=8X", originalCards).Hit == 1,
            "rank and face exceptions in the same exact group follow file order");

        byte[] offer = [36, 0, 20, 32];
        Check(Play("+ I * 1 Y\n+ I H16 1 N", offer).Insurance == 0 &&
              Play("+ I * 1 N\n+ I H16 1 N\n+ I * 1 Y cards=X6", offer).Insurance == 1,
            "specific insurance totals precede generic offers and exact insurance precedes both");
        Check(Play("+ I H16 1 N\n+ I H16 1 Y", offer).Insurance == 0 &&
              Play("+ I H16 1 Y\n+ I H16 1 N", offer).Insurance == 1,
            "insurance entries in the same cell follow file order");
    }

    private static void CheckStrategyRoundTrip()
    {
        const string ranks = "A23456789TJQK";
        const string suits = "cdhs";
        static int Value(int face) => Math.Min(face / 4 + 1, 10);
        static string Faces(int face) => string.Concat(ranks[face / 4], suits[face % 4]);
        static IEnumerable<(int Total, string Faces)> HardHands(int length)
        {
            for (int a = 4; a < 52; a++)
                for (int b = a; b < 52; b++)
                    if (length == 2)
                        yield return (Value(a) + Value(b), Faces(a) + Faces(b));
                    else
                        for (int c = b; c < 52; c++)
                            yield return (Value(a) + Value(b) + Value(c), Faces(a) + Faces(b) + Faces(c));
        }
        static IEnumerable<string> PlayEntries(string up, string action, int length, int min, int max, int take) =>
            HardHands(length).Where(h => h.Total >= min && h.Total <= max).Take(take)
                .Select(h => $"+ H {h.Total} {up} {action} faces={h.Faces}");

        string[] hit = ["+ H 18 6 H faces=8cTc", .. PlayEntries("4", "H", 2, 12, 20, 50),
            .. PlayEntries("4", "H", 3, 12, 20, 49)];
        string[] stand = ["+ H 15 9 S faces=6c9c", .. PlayEntries("5", "S", 2, 12, 20, 50),
            .. PlayEntries("5", "S", 3, 12, 20, 49)];
        string[] surrender = ["+ H 16 6 R faces=7c9c", .. PlayEntries("10", "R", 2, 14, 17, 99)];
        string[] doubling = ["+ H 10 10 D faces=4c6c", .. PlayEntries("6", "D", 2, 9, 11, 99)];
        string[] insurance = ["+ I H16 1 Y faces=Tc6c",
            .. HardHands(2).Take(99).Select(h => $"+ I * 1 Y faces={h.Faces}")];
        string[][] sections = [hit, stand, surrender, doubling, insurance];
        Check(sections.All(s => s.Length == 100 && s.Distinct().Count() == 100),
            "round-trip fixture has 100 distinct entries in each of five categories");
        var config = new SimulationConfig { FixedRounds = 1, Coverage = [HalfRunning],
            Players = [new(Strategy: string.Join('\n', sections.SelectMany(s => s)))] };
        var reopened = JsonSerializer.Deserialize<SimulationConfig>(JsonSerializer.Serialize(config))!;
        Check(reopened.Players.Single() == config.Players.Single(), "500-entry strategy survives JSON exactly");
        Check(Script(reopened, [28, 20, 36, 44, 4, 32]).Rows.Single().Extras?.Hit == 1 &&
              Script(reopened, [20, 33, 32, 40]).Rows.Single().Extras?.Stand == 1 &&
              Script(reopened, [24, 20, 32, 40]).Rows.Single().Extras?.Surrender == 1 &&
              Script(reopened, [12, 36, 20, 32, 40]).Rows.Single().Extras?.Double == 1 &&
              Script(reopened, [36, 0, 20, 32, 40]).Rows.Single().Extras?.Insurance == 1,
            "reopened strategy compiles and executes an exception from every category");

        const int maxBytes = 65536;
        const string entry = "+ H 20 10 H cards=XX\n";
        var maxText = string.Concat(Enumerable.Repeat(entry, maxBytes / entry.Length)).PadRight(maxBytes);
        using var atLimit = new NativePlan(config with { EarlyUpcards = 1u << 10, LateUpcards = 0, Players = [
            new(Strategy: maxText, InsuranceThreshold: 1)] });
        Reject(new(Strategy: maxText + " "), "invalid profile text");
    }

    private static void CheckStrategyRejections()
    {
        foreach (var (strategy, message) in new (string, string)[]
        {
            ("+ H 16 10 S", "deviation needs"),
            ("+ H 16 10 S >=2.5", "use raw"),
            ("+ H 16 10 S raw2", "requires >= or <="),
            ("H 16 10 S 1/2", "profile integer"),
            ("+ H 16 10 S >= 1", "duplicate strategy limit"),
            ("+ H 16 10 S >=1 rc<=2", "duplicate strategy limit"),
            ("+ H 16 10 S hand=split hand=original", "duplicate strategy hand"),
            ("+ H 16 10 S hand=any", "hand must be"),
            ("+ H 16 10 S cards=X6 faces=Tc6c", "at most once"),
            ("+ H 16 10 S cards=X6 cards=J6", "at most once"),
            ("+ H 16 10 S cards=6", "two or three"),
            ("+ H 16 10 S cards=2347", "two or three"),
            ("+ H 16 10 S cards=10", "composition rank"),
            ("+ H 16 10 S cards=7T", "cannot match"),
            ("+ H 16 10 S faces=Xc6c", "composition rank"),
            ("+ H 16 10 S faces=T76c", "composition suit"),
            ("+ H 16 10 S faces=Tc6", "two or three"),
            ("+ H 16 10 S cards=X6 1", "requires >= or <="),
            ("= H 16 10 S cards=X6", "cannot have modifiers"),
            ("H 16 10 S hand=split", "profile integer"),
            ("+ I * 10 Y", "requires + I ROW 1"),
            ("I * 1 Y", "requires + I ROW 1"),
            ("+ I P1 1 Y", "insurance row"),
            ("+ I H99 1 Y", "hard strategy total"),
            ("+ I H16 1 S", "must be Y or N"),
            ("+ I H16 1 Y hand=original", "cannot use hand"),
            ("+ I * 1 Y cards=456", "cannot match"),
            ("+ I * 1 Y 1", "requires >= or <="),
            ("+ I * 1 Y raw>=1/1000001", "denominator")
        })
            Reject(new(Strategy: strategy), message);
        Reject(new(Strategy: "+ H 16 10 S rc>=1", Counting: false), "requires a counting player");
        Reject(new(Strategy: "+ H 16 10 S raw>=1/2", CountTags: $"{Zero};mode=running"),
            "requires a true-count system");
        Reject(new(Strategy: "+ I * 1 N", InsuranceThreshold: 0), "conflicts with insurance_enabled");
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
