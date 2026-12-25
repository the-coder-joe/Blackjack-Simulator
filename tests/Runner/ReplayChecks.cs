using Blackjack.Application;

// Plays random shoes through the engine and through ReplayOracle, then compares every round exactly.
internal static class ReplayChecks
{
    private static readonly SimulationConfig Six = new() { MaxShoes = 1, LateUpcards = 0 };

    public static void Run(int shoes = 250)
    {
        long rounds = 0;
        int seed = 20261224, profiles = 0;
        void Agree(string name, SimulationConfig game, int? insureAt = null)
        {
            var (compared, difference) = Compare(game, game, insureAt, shoes, seed++);
            if (difference != null) throw new InvalidOperationException($"{name}: {difference}");
            rounds += compared;
            profiles++;
        }

        // Every combination of the four common rules, by shoe size.
        foreach (int decks in new[] { 6, 1, 2, 8 })
            foreach (var game in Sixteen(Six with { Decks = decks, Cut = decks * 13 }))
                Agree($"{decks} decks {Name(game)}", game, insureAt: 3);

        Agree("3 decks", Six with { Decks = 3, Cut = 40 });
        Agree("insure always", Six, -100);
        Agree("insure naturals only", Six with { Insurance = Insurance.NaturalsOnly }, -100);
        Agree("insurance off", Six with { Insurance = Insurance.Disabled }, null);
        Agree("6:5", Six with { NaturalNumerator = 6, NaturalDenominator = 5 });
        Agree("double hard 10 or 11 only", Six with { DoubleHard = 0xc00, DoubleSoft = 0 });
        Agree("double 9 to 11 only, no DAS", Six with { DoubleHard = 0xe00, DoubleSoft = 0, DoubleAfterSplit = false });
        Agree("mixed tens split", Six with { EqualValuePairs = true, ResplitAces = true });
        Agree("two hands", Six with { MaxHands = 2, ResplitAces = true });
        Agree("no splits", Six with { MaxHands = 1 });
        Agree("eight hands, hit split aces", Six with { MaxHands = 8, ResplitAces = true, HitSplitAces = true });
        Agree("late surrender against ten only", Six with { LateUpcards = 1 << 10 });
        Agree("late surrender any time", Six with { LateUpcards = 0x7fe, SurrenderAfterSplit = true, SurrenderMulti = true,
            HitSoft17 = true });
        Agree("late surrender after split", Six with { LateUpcards = 0x7fe, SurrenderAfterSplit = true });
        foreach (bool hits in new[] { false, true })
        {
            Agree($"early surrender H17={hits}", Six with { EarlyUpcards = 0x7fe, HitSoft17 = hits }, 3);
            Agree($"early against ten, late against ace H17={hits}", Six with { EarlyUpcards = 1 << 10, LateUpcards = 2,
                HitSoft17 = hits }, 3);
        }
        foreach (var liability in Enum.GetValues<Liability>())
        {
            var delayed = Six with { DealerSequence = DealerSequence.Delayed, Liability = liability, ResplitAces = true };
            Agree($"delayed {liability}", delayed, 3);
            Agree($"delayed {liability}, late surrender, H17", delayed with { LateUpcards = 0x7fe, HitSoft17 = true });
            Agree($"delayed {liability}, early surrender", delayed with { EarlyUpcards = 0x7fe }, -100);
            Agree($"delayed {liability}, two decks", delayed with { Decks = 2, Cut = 26 }, 3);
        }

        // Prove the shoes reach each rule: replaying with one rule wrong has to disagree.
        var peek = Six with { LateUpcards = 0x7fe };
        var european = Six with { DealerSequence = DealerSequence.Delayed };
        foreach (var (name, right, wrong) in new (string, SimulationConfig, SimulationConfig)[]
        {
            ("soft 17", peek, peek with { HitSoft17 = true }),
            ("double after split", peek, peek with { DoubleAfterSplit = false }),
            ("late surrender", peek, peek with { LateUpcards = 0 }),
            ("resplit aces", peek, peek with { ResplitAces = true }),
            ("delayed dealer", peek, peek with { DealerSequence = DealerSequence.Delayed }),
            ("original only", european, european with { Liability = Liability.Original }),
            ("original and split bases", european with { Liability = Liability.Original },
                european with { Liability = Liability.OriginalAndBustedSplitBases }),
            ("busted plus one", european with { Liability = Liability.Original }, european with { Liability = Liability.BustedPlusOne })
        })
            if (Compare(right, wrong, 3, 2000, 7).Difference == null)
                throw new InvalidOperationException($"The replay did not notice a wrong rule: {name}");
        Console.WriteLine($"Replay matched {rounds:N0} rounds in {profiles} rule profiles.");
    }

    public static IEnumerable<SimulationConfig> Sixteen(SimulationConfig game) =>
        from hits in new[] { false, true }
        from das in new[] { true, false }
        from late in new[] { 0u, 0x7feu }
        from resplit in new[] { false, true }
        select game with { HitSoft17 = hits, DoubleAfterSplit = das, LateUpcards = late, ResplitAces = resplit };

    public static string Name(SimulationConfig game) =>
        $"{(game.HitSoft17 ? "H17" : "S17")} {(game.DoubleAfterSplit ? "DAS" : "no DAS")} " +
        $"{(game.LateUpcards != 0 ? "LS" : "no LS")} {(game.ResplitAces ? "RSA" : "no RSA")}";

    private static (long Rounds, string? Difference) Compare(SimulationConfig engine, SimulationConfig rules, int? insureAt,
        int shoes, int seed)
    {
        // One bucket per card depth gives every round its own row.
        using var plan = new NativePlan(engine with { Players = [new(InsuranceThreshold: insureAt)],
            Coverage = [new(Flags: CollectionFlags.Signs | CollectionFlags.Actions, Minimum: -200, Maximum: 200)] });
        var oracle = new ReplayOracle(rules, StrategyChart.BuiltIn(rules.Decks, rules.HitSoft17, rules.DoubleAfterSplit), insureAt);
        var random = new Random(seed);
        var faces = Enumerable.Range(0, engine.Decks * 52).Select(card => (byte)(card % 52)).ToArray();
        long total = 0;
        for (int shoe = 0; shoe < shoes; shoe++)
        {
            random.Shuffle(faces);
            var batch = plan.Scripted(new(1, 1, 0, 0, 1), faces);
            var actual = batch.Players.Single().Rows.OrderBy(row => row.Key.Depth).Select(row => new OracleRound(
                row.Key.Depth, row.Key.Count!.Value, (decimal)(long)row.Moments[0] / batch.Scale, (int)row.SplitHands,
                (int)row.Extras!.Value.Hit, (int)row.Extras.Value.Stand, (int)row.Extras.Value.Double,
                (int)row.Extras.Value.Surrender, (int)row.Extras.Value.Insurance)).ToList();
            var expected = oracle.Play(faces);
            for (int i = 0; i < Math.Max(actual.Count, expected.Count); i++)
                if (i >= actual.Count || i >= expected.Count || actual[i] != expected[i])
                    return (total, $"shoe {shoe} round {i}: engine {(i < actual.Count ? actual[i] : null)}, " +
                        $"replay {(i < expected.Count ? expected[i] : null)}, cards from depth " +
                        string.Join(',', faces.Skip(expected[Math.Min(i, expected.Count - 1)].Dealt).Take(16).Select(face => face / 4 + 1)));
            if (batch.DealerRounds != (ulong)expected.Count) return (total, "round count");
            total += expected.Count;
        }
        return (total, null);
    }
}
