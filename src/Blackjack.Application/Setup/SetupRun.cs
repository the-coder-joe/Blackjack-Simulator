using System.Collections.Immutable;
using System.Threading.Channels;

namespace Blackjack.Application;

public sealed class SetupRunBlockedException(ImmutableList<SetupIssue> issues)
    : InvalidOperationException(string.Join(Environment.NewLine,
        issues.Where(issue => issue.Severity == SetupSeverity.Error).Select(issue => issue.Message)))
{
    public ImmutableList<SetupIssue> Issues { get; } = issues;
}

public sealed record SetupRunResult(SimulationStatus Status, Guid? RunId, Exception? Error = null);
public sealed record SetupRunUpdate(SimulationProgress? Progress, SetupRunResult? Terminal = null);
public sealed record SetupQueueEntry(string Name, ulong Seed, SimulationTarget Target);

public sealed class SetupRun
{
    private const ulong FirstStream = 0;
    private readonly SimulationStop stop = new();
    private readonly Channel<SetupRunUpdate> updates = Channel.CreateBounded<SetupRunUpdate>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    private SetupRun(RunRepository repository, GameSetup setup, SetupLibrary library, ulong seed,
        SimulationRunOptions options)
        => Completion = Task.Run(() => ExecuteAsync(repository, () => Resolve(setup, library), seed, setup.Target, options));

    private SetupRun(RunRepository repository, SimulationConfig config, ulong seed, SimulationTarget target,
        SimulationRunOptions options)
        => Completion = Task.Run(() => ExecuteAsync(repository, () => config, seed, target, options));

    public Task<SetupRunResult> Completion { get; }

    /// <summary>One consumer can await updates on its own context. The last update includes publication's outcome.</summary>
    public IAsyncEnumerable<SetupRunUpdate> ReadUpdatesAsync(CancellationToken cancellationToken = default)
        => updates.Reader.ReadAllAsync(cancellationToken);

    public static SetupRun Start(RunRepository repository, GameSetup setup, SetupLibrary library, ulong seed,
        SimulationRunOptions options) => new(repository, setup, library, seed, options);

    public static SetupRun Start(RunRepository repository, SimulationConfig config, SetupQueueEntry? entry,
        ulong legacySeed, SimulationTarget legacyTarget, SimulationRunOptions options)
        => new(repository, config, entry?.Seed ?? legacySeed, entry?.Target ?? legacyTarget, options);

    public static SetupRun Start(RunRepository repository, SimulationConfig config, SetupQueueEntry entry,
        SimulationRunOptions options) => new(repository, config, entry.Seed, entry.Target, options);

    public void StopAndSave() => stop.Request(SimulationStopMode.StopAndSave);
    public void CancelAndDiscard() => stop.Request(SimulationStopMode.CancelAndDiscard);

    public static CatalogRun? FindMatch(SetupResolution resolution, IEnumerable<CatalogRun> candidates,
        Guid? selectedRunId = null)
        => resolution.Config is { } config ? WorkspaceAnalysis.Match(config, candidates, selectedRunId) : null;

    /// <summary>Freezes the setup as a queued scenario. Later edits to the setup or library do not reach it.</summary>
    public static WorkspaceSnapshot AppendToQueue(WorkspaceSnapshot workspace, GameSetup setup, SetupLibrary library,
        ulong seed, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var config = Resolve(setup, library);
        var metadata = workspace.QueueMetadata ?? [];
        if (metadata.Count > workspace.Queue.Count)
            throw new ArgumentException("Queue metadata exceeds the number of scenarios.", nameof(workspace));
        return workspace with
        {
            Queue = [.. workspace.Queue, config],
            QueueMetadata = metadata
                .AddRange(Enumerable.Repeat<SetupQueueEntry?>(null, workspace.Queue.Count - metadata.Count))
                .Add(new(name.Trim(), seed, setup.Target))
        };
    }

    public static WorkspaceSnapshot RemoveFromQueue(WorkspaceSnapshot workspace, int index) => workspace with
    {
        Queue = workspace.Queue.Where((_, position) => position != index).ToArray(),
        QueueMetadata = workspace.QueueMetadata is { } metadata && index < metadata.Count ? metadata.RemoveAt(index) : workspace.QueueMetadata
    };

    public static BetRamp DefaultOutlookRamp(RunHeader run, Guid playerId)
    {
        var coverage = run.Players.Single(player => player.PlayerId == playerId).Coverage;
        var wagers = Enumerable.Range(-20, 41).Select(count => (decimal)(coverage.Signal == CountKey.None ? 10 :
            count switch { <= 0 => 10, 1 => 20, 2 => 30, 3 => 50, 4 => 80, _ => 120 })).ToArray();
        return new(wagers, wagers.ToArray()) { Signal = coverage.Signal, Rounding = coverage.Rounding };
    }

    private async Task<SetupRunResult> ExecuteAsync(RunRepository repository, Func<SimulationConfig> resolve,
        ulong seed, SimulationTarget target, SimulationRunOptions options)
    {
        SetupRunResult outcome;
        SimulationProgress? last = null;
        try
        {
            var config = resolve();
            if (options.ShoesPerBatch == null)
            {
                var shoes = BatchShoes(config, target);
                options = options with { ShoesPerBatch = shoes };
                config = config with { MaxShoes = Math.Max(config.MaxShoes, shoes) };
            }

            var jobId = Guid.NewGuid();
            var scenario = new SimulationScenario(jobId.ToString("N"), config, seed, FirstStream, target, stop);
            var saved = await repository.RunAndSaveAsync(scenario, options, jobId, progress =>
            {
                last = progress;
                if (progress.Terminal == null) updates.Writer.TryWrite(new(progress));
            }).ConfigureAwait(false);
            outcome = new(last!.Terminal!.Status, saved?.Run.RunId);
        }
        catch (Exception error)
        {
            outcome = new(SimulationStatus.Failed, null, error);
        }

        updates.Writer.TryWrite(new(last is null ? null : last with { Terminal = null }, outcome));
        updates.Writer.Complete();
        return outcome;
    }

    /// <summary>
    /// Every batch is saved as one statistical group. Too many groups make a result too large to save or open,
    /// and very long batches make stopping slow. Short trials measure this game's rounds and rows.
    /// </summary>
    private static ulong BatchShoes(SimulationConfig config, SimulationTarget target)
    {
        const double groups = 400, savedBytes = 160 << 20, batchRounds = 3_000_000;
        BatchResult Try(ulong shoes)
        {
            using var plan = new NativePlan(config with { MaxShoes = shoes });
            return plan.Run(new(0, 0, 0, 0, shoes));
        }

        var rounds = Try(64).DealerRounds / 64.0;
        var targetShoes = target.Kind == SimulationTargetKind.Shoes ? target.Count : target.Count / rounds;
        if (targetShoes <= 16 * groups) return 16;
        // Row sizes are rounded up from the archive's columns.
        var bytes = Try((ulong)Math.Min(targetShoes / groups, 4096)).Players.Sum(player => player.Histogram.Length * 64.0 +
            player.Rows.Length * (100.0 + (player.Coverage.Flags.HasFlag(CollectionFlags.Higher) ? 150 : 0) +
                (player.Coverage.Flags.HasFlag(CollectionFlags.Signs) ? 50 : 0) +
                (player.Coverage.Flags.HasFlag(CollectionFlags.Actions) ? 80 : 0)));
        var shoes = targetShoes / Math.Clamp(savedBytes / bytes, 20, groups);
        return (ulong)Math.Ceiling(Math.Min(shoes, batchRounds / rounds));
    }

    private static SimulationConfig Resolve(GameSetup setup, SetupLibrary library)
    {
        var resolution = SetupResolver.Resolve(setup, library);
        return resolution.Config ?? throw new SetupRunBlockedException(resolution.Issues);
    }
}
