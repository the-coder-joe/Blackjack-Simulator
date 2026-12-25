namespace Blackjack.Application;

public static class RunPublication
{
    // One archive per scenario. Only the scheduler's accepted prefix is eligible.
    public static Task<RunSummary?> RunAndSaveAsync(this RunRepository repository,
        SimulationScenario scenario, SimulationRunOptions options, Guid jobId,
        Action<SimulationProgress>? progress = null, CancellationToken cancellationToken = default)
        => repository.RunAndSaveAsync(scenario, options, jobId, progress, cancellationToken, beginPublication: null);

    internal static async Task<RunSummary?> RunAndSaveAsync(this RunRepository repository,
        SimulationScenario scenario, SimulationRunOptions options, Guid jobId,
        Action<SimulationProgress>? progress, CancellationToken cancellationToken, Action? beginPublication)
    {
        var outcome = (await repository.RunGroupAsync([scenario], options, jobId, 16L << 20, progress, cancellationToken,
                beginPublication: beginPublication)
            .ConfigureAwait(false)).Single();
        if (outcome.Error != null) throw new InvalidOperationException("Simulation failed before publication.", outcome.Error);
        return outcome.Summary;
    }

    public sealed record Outcome(string Id, RunSummary? Summary, Exception? Error);

    public static Task<IReadOnlyList<Outcome>> RunGroupAsync(this RunRepository repository,
        IReadOnlyList<SimulationScenario> scenarios, SimulationRunOptions options, Guid jobId,
        Action<SimulationProgress>? progress = null, CancellationToken cancellationToken = default)
        => repository.RunGroupAsync(scenarios, options, jobId, 16L << 20, progress, cancellationToken);

    internal static async Task<IReadOnlyList<Outcome>> RunGroupAsync(this RunRepository repository,
        IReadOnlyList<SimulationScenario> scenarios, SimulationRunOptions options, Guid jobId,
        long retainedBatchBudget, Action<SimulationProgress>? progress = null,
        CancellationToken cancellationToken = default, Action<string>? onSpillOpened = null,
        Action? beginPublication = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentOutOfRangeException.ThrowIfNegative(retainedBatchBudget);
        if (jobId == Guid.Empty) throw new ArgumentException("A job ID is required.", nameof(jobId));
        var frozen = scenarios.Select(s => s with { Config = s.Config with {
            Players = s.Config.Players.ToArray(), Seats = s.Config.Seats.ToArray(), Coverage = s.Config.Coverage.ToArray()
        }}).ToDictionary(s => s.Id);
        var memory = new CollectionMemory(retainedBatchBudget);
        var stages = frozen.ToDictionary(pair => pair.Key, pair => new CollectionStage(pair.Value, jobId, memory,
            () => repository.OpenCollectionSpill(() => onSpillOpened?.Invoke(pair.Key))));
        try
        {
            var results = await new SimulationRunner().RunAsync(frozen.Values.ToArray(), options,
                (id, batch) => stages[id].Add(batch), progress, cancellationToken).ConfigureAwait(false);
            var outcomes = new List<Outcome>(results.Count);
            foreach (var result in results)
            {
                using var stage = stages[result.Id];
                if (result.Status is not (SimulationStatus.Completed or SimulationStatus.SavedEarly))
                {
                    outcomes.Add(new(result.Id, null, result.Error));
                    continue;
                }
                try
                {
                    // Setup can discard a completed simulation until publication begins.
                    var saveToken = beginPublication == null ? CancellationToken.None : cancellationToken;
                    saveToken.ThrowIfCancellationRequested();
                    var summary = stage.Complete(result);
                    var saved = await repository.SaveAsync(summary, stage.ReadPartition, saveToken, beginPublication)
                        .ConfigureAwait(false);
                    outcomes.Add(new(result.Id, saved, null));
                }
                catch (Exception error) when (scenarios.Count > 1)
                {
                    outcomes.Add(new(result.Id, null, error));
                }
            }
            return outcomes;
        }
        finally
        {
            foreach (var stage in stages.Values)
                stage.Dispose();
        }
    }
}
