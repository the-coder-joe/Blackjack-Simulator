using System.Collections.Immutable;
using System.Text.Json;
using Blackjack.Application;

internal static class SetupChecks
{
    private static readonly BatchRequest Request = new(42, 54, 0, 0, 1);
    private static readonly StrategySquare Sixteen = new(HandKind.Hard, 16, 10);

    public static void Run()
    {
        NativeContract();
        StripAgreesWithPlan();
        Library();
    }

    private static void NativeContract()
    {
        var resolved = Resolved(GameSetup.Default(), new SetupLibrary());
        var expected = new SimulationConfig { Players = [new(InsuranceThreshold: 3)] };
        using var setup = new NativePlan(resolved);
        using var direct = new NativePlan(expected);
        var batch = Request with { Shoes = 8 };
        Check(JsonSerializer.Serialize(setup.Run(batch) with { Retries = 0 }) ==
            JsonSerializer.Serialize(direct.Run(batch) with { Retries = 0 }), "ordinary resolved setup matches direct engine inputs");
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

    private static void Library()
    {
        var root = Path.Combine(Path.GetTempPath(), $"blackjack-setup-{Guid.NewGuid():N}");
        try
        {
            var strategy = new BasicStrategy(Guid.NewGuid(), "Mine") { Edits = [new(Sixteen, [PlayAction.Stand])] };
            var library = new SetupLibrary().Save(strategy).Save(strategy with { Name = "Renamed" })
                .Save(SetupLibrary.KnockOut with { Id = Guid.NewGuid(), Deviations = [new(Sixteen, PlayAction.Stand, 1)] })
                .Save(new SavedPlayer(Guid.NewGuid(), "Player", new(strategy.Id)));

            var store = new SetupLibraryStore(Path.Combine(root, "library.json"));
            store.Save(library);
            Check(JsonSerializer.Serialize(store.Load()) == JsonSerializer.Serialize(library), "library round trip");

            var setup = GameSetup.Default();
            var workspaces = new WorkspaceStore(root);
            var workspace = workspaces.Save(new() { Setup = setup, Config = Resolved(setup, library) });
            Check(JsonSerializer.Serialize(workspaces.Open(workspace.Id).Setup) == JsonSerializer.Serialize(setup), "workspace setup");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static SimulationConfig Resolved(GameSetup setup, SetupLibrary library)
    {
        var result = SetupResolver.Resolve(setup, library);
        return result.Config ?? throw new InvalidOperationException(string.Join(' ', result.Issues.Select(issue => issue.Message)));
    }

    private static void Check(bool passed, string reason)
    {
        if (!passed) throw new InvalidOperationException(reason);
    }

}
