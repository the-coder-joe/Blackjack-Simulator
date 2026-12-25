using System.Collections.Immutable;
using System.Text.Json;
using Blackjack.Application;

internal static class SetupChecks
{
    private static readonly BatchRequest Request = new(42, 54, 0, 0, 1);
    private static readonly byte[] Hard16 = [36, 37, 20, 32, 24, 28]; // T,6 against T, then 7,8. Running count is -1 at the decision.
    private static readonly StrategySquare Sixteen = new(HandKind.Hard, 16, 10);
    private static readonly SimulationConfig OneRound = new() { FixedRounds = 1,
        Coverage = [new(Flags: CollectionFlags.Actions)] };

    public static void Run()
    {
        NativeContract();
        Resolution();
        EditorHelpers();
        StripAgreesWithPlan();
        CountEdits();
        Library();
    }

    private static Counters Play(PlayerConfig player, SimulationConfig? game = null)
    {
        using var plan = new NativePlan((game ?? OneRound) with { Players = [player] });
        return plan.Scripted(Request, Hard16).Players[0].Rows.Single().Extras!.Value;
    }

    private static void NativeContract()
    {
        var s17 = StrategyChart.BuiltIn(6, false, true);
        var h17 = StrategyChart.BuiltIn(6, true, true);
        Check(s17[Sixteen].SequenceEqual([PlayAction.Surrender, PlayAction.Hit]) &&
            s17[new(HandKind.Soft, 19, 6)].SequenceEqual([PlayAction.Stand]) &&
            h17[new(HandKind.Soft, 19, 6)].SequenceEqual([PlayAction.Double, PlayAction.Stand]) &&
            s17[new(HandKind.Pair, 10, 6)].IsEmpty, "built-in chart");

        // Sending every built-in square explicitly must reproduce the default game exactly.
        foreach (var decks in new[] { 1, 2, 6 })
        foreach (var hits in new[] { false, true })
        foreach (var das in new[] { false, true })
        {
            var chart = StrategyChart.BuiltIn(decks, hits, das);
            var text = string.Join('\n', StrategyChart.Squares.Select(square =>
                $"= {"HSP"[(int)square.Hand]} {square.Row} {square.Upcard} " + (chart[square].IsEmpty ? "-" :
                    string.Concat(chart[square].Select(action => action switch { PlayAction.Hit => 'H',
                        PlayAction.Stand => 'S', PlayAction.Double => 'D', PlayAction.Split => 'P', _ => 'R' })))));
            var game = new SimulationConfig { Decks = decks, Cut = decks * 13, HitSoft17 = hits, DoubleAfterSplit = das,
                Coverage = [new(Flags: (CollectionFlags)15)] };
            using var standard = new NativePlan(game);
            using var sent = new NativePlan(game with { Players = [new(Strategy: text)] });
            var batch = Request with { Shoes = 64 };
            Check(JsonSerializer.Serialize(standard.Run(batch) with { Retries = 0 }) ==
                JsonSerializer.Serialize(sent.Run(batch) with { Retries = 0 }), $"explicit chart {decks} {hits} {das}");
        }

        Check(Play(new(Strategy: "= H 16 10 S")).Stand == 1, "base replacement");
        Check(Play(new(Strategy: "= H 16 10 DS")).Double == 1 &&
            Play(new(Strategy: "= H 16 10 DS"), OneRound with { DoubleHard = 0 }) is { Double: 0, Stand: 1 }, "custom backup");
        Check(Play(new(Strategy: "= H 16 10 S\n+ H 16 10 D >=-1")).Double == 1 &&
            Play(new(Strategy: "= H 16 10 S\n+ H 16 10 D >=0")).Stand == 1, "base and deviation on one square");
        Check(Play(new(Strategy: "+ H 16 10 D >=0\n+ H 16 10 S >=-1")).Stand == 1 &&
            Play(new(Strategy: "+ H 16 10 D >=-2\n+ H 16 10 S >=-3")).Double == 1, "several deviations, first match");

        // RC -1 with almost six decks left floors to TC -1. Truncation gives 0, running mode keeps -1.
        const string hiLo = "-1,1,1,1,1,1,0,0,0,-1";
        Check(Play(new(CountTags: hiLo + ";round=truncate", Strategy: "+ H 16 10 S >=0")).Stand == 1, "count rounding");
        var running = OneRound with { Coverage = [new(Flags: CollectionFlags.Actions, Signal: CountKey.Running)] };
        Check(Play(new(CountTags: hiLo + ";mode=running", InitialRunningCount: 5, Strategy: "+ H 16 10 S >=4"), running).Stand == 1 &&
            Play(new(CountTags: hiLo + ";mode=running", InitialRunningCount: 5, Strategy: "+ H 16 10 S >=5"), running).Stand == 0,
            "running count thresholds");
        using (var entry = new NativePlan(running with { Players = [new(CountTags: hiLo + ";mode=running", EnterAt: 2, LeaveAt: 0)] }))
            Check(entry.Scripted(Request, Hard16).DealerRounds == 1, "running count entry");
        using (var estimate = new NativePlan(OneRound with { Players = [new(CountTags: hiLo + ";estimate=52")] }))
            Check(estimate.Run(Request).DealerRounds == 1, "deck estimation");

        using (var both = new NativePlan(OneRound with { Players = [new(Counting: false, SecondAt: int.MinValue)],
            Seats = [new(0, 1), new(0, 2)], Coverage = [new(Signal: CountKey.None)] }))
            Check(both.Run(Request).Players[0].Rows.Sum(row => (long)row.OriginalHands) == 2, "non-counter plays two spots");

        foreach (var invalid in new PlayerConfig[]
        {
            new(CountTags: hiLo + ";"), new(CountTags: hiLo + ";mode=other"), new(CountTags: hiLo + ";estimate=0"),
            new(CountTags: hiLo + ";mode=true;mode=true"), new(Strategy: "= H 16 10 S >=1"), new(Strategy: "= H 16 10 D"),
            new(Strategy: "= H 16 10 S\n= H 16 10 H"), new(Strategy: "+ H 16 10 S"), new(Strategy: "= H 16 10 -"),
            new(Counting: false, Strategy: "+ H 16 10 S >=0")
        })
            Reject(() => new NativePlan(OneRound with { Players = [invalid] }).Dispose());
    }

    private static void Resolution()
    {
        var setup = GameSetup.Default();
        var player = setup.Players[0];
        var library = new SetupLibrary();
        var standard = Resolved(setup, library);
        Check(standard.Players.Single() == new PlayerConfig(InsuranceThreshold: 3), "default stays on built-in inputs");

        var strategy = new BasicStrategy(Guid.NewGuid(), "Stand 16") { Edits = [new(Sixteen, [PlayAction.Stand])] };
        var count = SetupLibrary.HiLo with { Id = Guid.NewGuid(), Name = "Mine", Deviations =
            [new(Sixteen, PlayAction.Hit, 0, AtMost: true), new(Sixteen, PlayAction.Double, 5), new(Sixteen, PlayAction.Stand, 4)] };
        library = library.Save(strategy).Save(count);
        var saved = new SavedPlayer(Guid.NewGuid(), "Counter", new(strategy.Id, count.Id));
        library = library.Save(saved);
        var placed = player with { SavedPlayerId = saved.Id, Overrides = null };
        var custom = setup with { Players = [placed] };
        Check(Resolved(custom, library).Players[0].Strategy ==
            "= H 16 10 S\n+ H 16 10 D >=5\n+ H 16 10 S >=4\n+ H 16 10 H <=0", "canonical strategy text");
        Check(Resolved(custom, library.Save(saved with { Settings = saved.Settings with { UseDeviations = false } }))
            .Players[0] is { Strategy: "= H 16 10 S", InsuranceThreshold: null }, "deviations and insurance off");

        // Saving a strategy reaches everyone using it. Restoring built-in play returns to the built-in inputs.
        var other = new TablePlayer(Guid.NewGuid(), "Other", Overrides: new(strategy.Id));
        var pair = custom with { Players = [placed, other], Seats = [new(5, player.Id), new(2, other.Id)] };
        var changed = library.Save(strategy with { Edits = [new(Sixteen, [PlayAction.Hit])] });
        var both = Resolved(pair, changed);
        Check(both.Players[0].Strategy == "= H 16 10 H" && both.Players[1].Strategy!.StartsWith("= H 16 10 H\n") &&
            !both.Players[0].Counting && both.Coverage.Single().Player == 1, "shared strategy and seat order");
        var restored = library.Save(strategy with { Edits = [new(Sixteen, [PlayAction.Surrender, PlayAction.Hit])] });
        Check(Resolved(pair, restored).Players[0].Strategy == null, "edit equal to built-in");

        var rule = library.Save(strategy with { Edits = [new(Sixteen, [PlayAction.Hit]),
            new(Sixteen, [PlayAction.Stand], Soft17.DealerHits)] });
        Check(Resolved(pair, rule).Players[0].Strategy == "= H 16 10 H" && Resolved(pair with
            { Game = pair.Game with { HitSoft17 = true } }, rule).Players[0].Strategy == "= H 16 10 S", "soft 17 edit");

        // Aces that follow soft 12 must still compile when split aces may only stand or resplit.
        var aces = library.Save(strategy with { Edits = [new(new(HandKind.Pair, 1, 6), [])] });
        using (var plan = new NativePlan(Resolved(custom with { Game = custom.Game with { ResplitAces = true } }, aces)))
            Check(plan.Run(Request).DealerRounds > 0, "unsplit aces");

        GameSetup With(Func<PlayerSettings, PlayerSettings> change) =>
            setup with { Players = [player with { Overrides = change(player.Overrides!) }] };
        var knockOut = Resolved(With(value => value with { CountId = SetupLibrary.KnockOutId }), library);
        Check(knockOut.Players[0].InitialRunningCount == -20 && knockOut.Coverage[0].Signal == CountKey.Running, "Knock-Out start");
        using (var plan = new NativePlan(knockOut)) Check(plan.Run(Request).DealerRounds > 0, "Knock-Out runs");
        var backCounter = With(value => value with { StartsPlaying = false, EnterAt = 2, LeaveAt = 0 });
        HasError(backCounter, library, "first round");
        var filled = backCounter with { Players = backCounter.Players.Add(other), Seats = setup.Seats.Add(new(2, other.Id)) };
        using (var plan = new NativePlan(Resolved(filled, library))) Check(plan.Run(Request).DealerRounds > 0, "back-counter with company");
        HasError(With(value => value with { CountId = null, EnterAt = 2 }), library, "counting system");
        HasError(With(value => value with { StrategyId = Guid.NewGuid() }), library, "no longer exists");
        HasError(setup with { Seats = [] }, library, "main seat");
        HasError(setup with { Game = setup.Game with { Cut = 312 } }, library, "cut");
        bool DeepCut(int cut) => SetupResolver.Resolve(setup with { Game = setup.Game with { Cut = cut } }, library)
            is { Config: not null } result && result.Issues.Any(issue => issue.Message.Contains("run out of cards"));
        Check(DeepCut(24) && !DeepCut(25), "deep cut warning");
        // Six decks and one seat: (312 - burns - 15) / 7.
        bool ManyRounds(int rounds, int burns) => SetupResolver.Resolve(setup with
            { Seats = [setup.Seats[0]], Players = [setup.Players.Find(player => player.Id == setup.Seats[0].PlayerId)!],
              FocalPlayerId = setup.Seats[0].PlayerId,
              Game = setup.Game with { Decks = 6, FixedRounds = rounds, Burns = burns } }, library)
            .Issues.Any(issue => issue is { Severity: SetupSeverity.Warning, Field: SetupField.FixedRounds });
        Check(ManyRounds(43, 0) && !ManyRounds(42, 0) && ManyRounds(42, 4), "fixed rounds warning");
        HasError(custom, library.Save(count with { Deviations = [new(Sixteen, PlayAction.Stand, 0), new(Sixteen, PlayAction.Hit, 0, true)] }), "overlap");
        var pointless = SetupResolver.Resolve(custom, library.Save(count with { Deviations = [new(Sixteen, PlayAction.Stand, 0)] }));
        Check(pointless.Config != null && pointless.Issues.Any(issue => issue.Square == Sixteen && issue.Severity == SetupSeverity.Note),
            "deviation without effect");
        Check(pointless.Issues.All(issue => issue.Field != null) && pointless.Issues.Any(issue => issue.ItemId == count.Id), "deviation identifies count and control");
        Check(Resolved(setup with { Game = setup.Game with { NaturalNumerator = 6, NaturalDenominator = 4 } }, library)
            is { NaturalNumerator: 3, NaturalDenominator: 2 }, "reduced payout");
    }

    private static void EditorHelpers()
    {
        var chart = StrategyChart.BuiltIn(6, false, true).With(
            new BasicStrategy(Guid.NewGuid(), "Edited") { Edits = [new(Sixteen, [PlayAction.Stand])] }, false);
        var count = SetupLibrary.HiLo with { Deviations = [
            new(Sixteen, PlayAction.Hit, -2, true), new(Sixteen, PlayAction.Surrender, -4, true),
            new(Sixteen, PlayAction.Double, 2), new(Sixteen, PlayAction.Hit, 4),
            new(Sixteen, PlayAction.Surrender, 1, When: Soft17.DealerHits)] };
        var plays = StrategyPlays.AtCounts(Sixteen, chart, count, false, Enumerable.Range(-5, 11))!;
        Check(plays.SequenceEqual(new PlayAction?[] { PlayAction.Surrender, PlayAction.Surrender, PlayAction.Hit,
            PlayAction.Hit, PlayAction.Stand, PlayAction.Stand, PlayAction.Stand, PlayAction.Double,
            PlayAction.Double, PlayAction.Hit, PlayAction.Hit }), "count strip boundaries and ordering");
        Check(StrategyPlays.AtCounts(Sixteen, chart, count, true, [1])![0] == PlayAction.Surrender &&
            StrategyPlays.AtCounts(Sixteen, chart, count, false, [1])![0] == PlayAction.Stand &&
            StrategyPlays.AtCounts(Sixteen, chart, count, true, [1], false)![0] == PlayAction.Stand, "rule and deviations off");
        var pair = new StrategySquare(HandKind.Pair, 10, 6);
        Check(StrategyPlays.AtCounts(pair, chart, count, false, [0])![0] == null, "pair as total");
        Check(StrategyPlays.ValidActions(pair, []) && !StrategyPlays.ValidActions(Sixteen, [PlayAction.Split, PlayAction.Hit]) &&
            !StrategyPlays.ValidDeviation(Sixteen, PlayAction.Split), "allowed plays");
        Check(StrategyPlays.Overlap([new(Sixteen, PlayAction.Hit, 0), new(Sixteen, PlayAction.Stand, 0, true)]) &&
            StrategyPlays.Overlap([new(Sixteen, PlayAction.Hit, 0), new(Sixteen, PlayAction.Stand, 0)]) &&
            !StrategyPlays.Overlap([new(Sixteen, PlayAction.Hit, 1), new(Sixteen, PlayAction.Stand, 0, true)]),
            "overlap and duplicates");
        var nativeCount = count with { Deviations = [new(Sixteen, PlayAction.Double, -1)] };
        Check(StrategyPlays.AtCounts(Sixteen, chart, nativeCount, false, [-1])![0] == PlayAction.Double &&
            Play(new(Strategy: "= H 16 10 S\n+ H 16 10 D >=-1")).Double == 1, "count strip matches scripted decision");
    }

    // The strip and the resolved, compiled plan must pick the same play on both sides of every threshold. All tags
    // are zero, so the count at the decision is the starting count.
    private static void StripAgreesWithPlan()
    {
        var strategy = new BasicStrategy(Guid.NewGuid(), "Stand on 16")
            { Edits = [new(Sixteen, [PlayAction.Stand])] };
        // T,6 against T with a 9 underneath, then a 5 for a hit or double.
        byte[] cards = [36, 37, 20, 32, 16];
        foreach (var deviations in new ImmutableList<Deviation>[]
        {
            [new(Sixteen, PlayAction.Surrender, 5), new(Sixteen, PlayAction.Double, 2)],
            [new(Sixteen, PlayAction.Hit, -2, true), new(Sixteen, PlayAction.Surrender, 3)]
        })
        {
            var seen = new HashSet<PlayAction>();
            foreach (var value in StrategyPlays.StripCounts(deviations))
            {
                var count = new CountingSystem(Guid.NewGuid(), "Fixed count")
                {
                    Tags = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0], Mode = CountMode.RunningCount,
                    StartingCounts = ImmutableDictionary<int, int>.Empty.Add(6, value), Deviations = deviations
                };
                var library = new SetupLibrary().Save(strategy).Save(count);
                var player = new TablePlayer(Guid.NewGuid(), "Player", Overrides: new(strategy.Id, count.Id))
                    { Record = CollectionFlags.Standard };
                var setup = new GameSetup
                {
                    Game = new() { FixedRounds = 1 }, Players = [player], Seats = [new(1, player.Id)],
                    FocalPlayerId = player.Id
                };
                var chart = StrategyChart.BuiltIn(6, false, true).With(strategy, false);
                var shown = StrategyPlays.AtCounts(Sixteen, chart, count, false, [value])![0]!.Value;
                using var plan = new NativePlan(Resolved(setup, library));
                var profit = plan.Scripted(Request, cards).Players[0].Rows.Single().Moments[0];
                // In half bets: 16 loses to 19 when it stands, and the 5 makes 21.
                var expected = shown switch
                {
                    PlayAction.Surrender => -1, PlayAction.Stand => -2, PlayAction.Hit => 2, _ => 4
                };
                Check(profit == expected, $"strip shows {shown} at {value}, the plan paid {profit}");
                seen.Add(shown);
            }
            Check(seen.Count == 3, "the basic change and both deviations each play somewhere on the strip");
        }
    }

    private static void CountEdits()
    {
        Check(StrategyPlays.StripCounts([]).SequenceEqual(Enumerable.Range(-5, 12)) &&
            StrategyPlays.StripCounts([new(Sixteen, PlayAction.Stand, 20), new(Sixteen, PlayAction.Hit, -8, true)])
                .SequenceEqual(new[] { -9, -8, -7 }.Concat(Enumerable.Range(-5, 12)).Concat([19, 20, 21])), "strip counts");
        var stand = new Deviation(Sixteen, PlayAction.Stand, 2);
        ImmutableList<PlayAction> basic = [PlayAction.Stand];
        Check(StrategyPlays.NoEffect(stand, [stand], basic) && !StrategyPlays.NoEffect(stand, [stand], [PlayAction.Hit]) &&
            StrategyPlays.NoEffect(stand, [stand, new(Sixteen, PlayAction.Hit, 5)], basic) &&
            !StrategyPlays.NoEffect(stand, [stand, new(Sixteen, PlayAction.Hit, 1, true), new(Sixteen, PlayAction.Hit, -1)], basic),
            "a deviation that changes no play");

        var count = SetupLibrary.HiLo with { Id = Guid.NewGuid() };
        var both = SetupEditing.PutDeviation(count, stand);
        Check(ReferenceEquals(SetupEditing.PutDeviation(both, stand), both) &&
            ReferenceEquals(SetupEditing.PutDeviation(both, stand with { When = Soft17.DealerHits }), both),
            "adding what is there changes nothing");
        var split = SetupEditing.PutDeviation(both, stand with { Action = PlayAction.Hit, When = Soft17.DealerHits });
        Check(split.Deviations.SequenceEqual([stand with { When = Soft17.DealerStands },
            stand with { Action = PlayAction.Hit, When = Soft17.DealerHits }]), "one rule replaces its half of a shared deviation");
        Check(SetupEditing.PutDeviation(split, stand).Deviations.SequenceEqual([stand]) &&
            SetupEditing.EraseDeviations(both, [Sixteen], Soft17.Any).Deviations.IsEmpty &&
            SetupEditing.EraseDeviations(both, [Sixteen], Soft17.DealerStands).Deviations
                .SequenceEqual([stand with { When = Soft17.DealerHits }]), "replace and erase");
        Check(SetupEditing.SameCount(split, split with { Deviations = split.Deviations.Reverse() }) &&
            SetupEditing.SameCount(count, count with { StartingCounts = count.StartingCounts.Add(6, 0) }) &&
            !SetupEditing.SameCount(count, count with { InsuranceAt = null }) && !SetupEditing.SameCount(count, both),
            "same counting system");
        var retagged = both with { Tags = both.Tags.SetItem(0, 0) };
        Check(SetupEditing.NumbersInDoubt(both, retagged) && !SetupEditing.NumbersInDoubt(retagged, retagged) &&
            SetupEditing.NumbersInDoubt(both, both with { Mode = CountMode.RunningCount }) &&
            !SetupEditing.NumbersInDoubt(both, both with { InsuranceAt = 9 }) &&
            !SetupEditing.NumbersInDoubt(count, count with { Mode = CountMode.RunningCount }), "numbers in doubt");
        Check(SetupEditing.DeckSum(count) == 0 && SetupEditing.DeckSum(SetupLibrary.KnockOut) == 4 &&
            SetupEditing.DeckSum(retagged) == 4, "deck sum");
    }

    private static void Library()
    {
        var root = Path.Combine(Path.GetTempPath(), $"blackjack-setup-{Guid.NewGuid():N}");
        try
        {
            var strategy = new BasicStrategy(Guid.NewGuid(), "Mine") { Edits = [new(Sixteen, [PlayAction.Stand])] };
            var library = new SetupLibrary().Save(strategy).Save(strategy with { Name = "Renamed" })
                .Save(SetupLibrary.KnockOut with { Id = Guid.NewGuid(), Deviations = [new(Sixteen, PlayAction.Stand, 1)] })
                .Save(new SavedPlayer(Guid.NewGuid(), "Player", new(strategy.Id)));
            Check(library.Strategies.Single() is { Name: "Renamed", Revision: 2 }, "save replaces by ID");
            try { library.Save(SetupLibrary.Basic); throw new InvalidOperationException("Built-in was replaced."); }
            catch (ArgumentException) { }

            var store = new SetupLibraryStore(Path.Combine(root, "library.json"));
            Check(store.Load().Strategies.IsEmpty, "missing library is empty");
            store.Save(library);
            Check(JsonSerializer.Serialize(store.Load()) == JsonSerializer.Serialize(library), "library round trip");

            var setup = GameSetup.Default();
            var workspaces = new WorkspaceStore(root);
            var workspace = workspaces.Save(new() { Setup = setup, Config = Resolved(setup, library) });
            Check(JsonSerializer.Serialize(workspaces.Open(workspace.Id).Setup) == JsonSerializer.Serialize(setup), "workspace setup");
            var older = workspaces.Save(new());
            Check(!File.ReadAllText(Path.Combine(root, $"{older.Id:D}.bjworkspace")).Contains("\"Setup\"") &&
                workspaces.Open(older.Id).Setup == null, "workspace without a setup");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static SimulationConfig Resolved(GameSetup setup, SetupLibrary library)
    {
        var result = SetupResolver.Resolve(setup, library);
        Check(result.Issues.All(issue => issue.Field != null), "all issues identify a control");
        return result.Config ?? throw new InvalidOperationException(string.Join(' ', result.Issues.Select(issue => issue.Message)));
    }

    private static void HasError(GameSetup setup, SetupLibrary library, string text)
    {
        var result = SetupResolver.Resolve(setup, library);
        Check(result.Issues.All(issue => issue.Field != null), "all issues identify a control");
        Check(result.Config == null && result.Issues.Any(issue => issue.Severity == SetupSeverity.Error &&
            issue.Message.Contains(text)), $"expected error about {text}");
    }

    private static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

    private static void Reject(Action operation)
    {
        try { operation(); } catch (NativeSimulationException) { return; }
        throw new InvalidOperationException("Expected the native library to reject the profile.");
    }
}
