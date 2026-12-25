namespace Blackjack.Application;

internal sealed class CollectionSummary(SimulationScenario scenario, Guid jobId, Guid? sampleId = null)
{
    private readonly SimulationConfig config = scenario.Config with {
        Players = scenario.Config.Players.ToArray(), Seats = scenario.Config.Seats.ToArray(),
        Coverage = scenario.Config.Coverage.ToArray()
    };
    private readonly List<BatchHeader> replay = [];
    private PlayerSchema[]? players;
    private long scale;

    internal int Count => replay.Count;

    internal void Add(BatchResult batch)
    {
        var id = batch.Identity;
        if (batch.Scripted || id.Batch != (ulong)replay.Count || id.Seed != scenario.Seed ||
            id.Stream != checked(scenario.FirstStream + id.Batch))
            throw new InvalidDataException("Batch does not match the frozen scenario.");
        if (players is null)
        {
            scale = batch.Scale;
            int limit = checked(config.Decks * 52 - (config.FixedRounds == 0 ? config.Cut : 0));
            players = batch.Players.Select(p => new PlayerSchema(Guid.NewGuid(), p.Coverage, p.WideMask,
                "exactTicks", limit, config.Seats.Contains(new Seat(p.Coverage.Player,2)))).ToArray();
        }
        if (batch.Scale != scale || batch.Players.Length != players.Length)
            throw new InvalidDataException("Batch does not match the frozen scenario.");

        var opportunities = new Dictionary<Guid, ulong>(players.Length);
        for (int i = 0; i < players.Length; ++i)
        {
            var player = batch.Players[i];
            if (player.Coverage != players[i].Coverage || player.WideMask != players[i].WideMask)
                throw new InvalidDataException("Batch coverage changed.");
            ulong total = 0;
            foreach (var row in player.Rows)
                total = checked(total + row.Rounds);
            opportunities.Add(players[i].PlayerId, total);
        }
        replay.Add(new(id, batch.DealerRounds, opportunities));
    }

    internal RunSummary Complete(SimulationRunResult result)
    {
        if (result.Id != scenario.Id || result.Target != scenario.Target ||
            result.Status is not (SimulationStatus.Completed or SimulationStatus.SavedEarly) ||
            result.Error != null || players is null || (ulong)replay.Count != result.Batches)
            throw new InvalidOperationException("No completed sample for this scenario.");

        var header = new RunHeader(Guid.NewGuid(), jobId, sampleId ?? Guid.NewGuid(), DateTimeOffset.UtcNow,
            config, result.Target, result.Settings, result.Status == SimulationStatus.Completed ? "TargetReached" :
            "SavedEarly", result.Shoes, result.DealerRounds, scale, players);
        return new(Guid.NewGuid(), header, replay.ToArray());
    }
}
