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
public enum SetupRunStage { Simulating, PreparingArchive, Publishing }
public sealed record SetupRunUpdate(SimulationProgress? Progress, SetupRunResult? Terminal = null)
{
    public SetupRunStage Stage { get; init; }
}

public sealed class SetupRun
{
    private readonly SimulationStop stop = new();
    private readonly object stopGate = new();
    private readonly CancellationTokenSource discard = new();
    private bool publishing, finished;
    private readonly Channel<SetupRunUpdate> updates = Channel.CreateBounded<SetupRunUpdate>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

    private SetupRun(RunRepository repository, Func<SimulationConfig> resolve, ulong seed,
        SimulationTarget target, SimulationRunOptions options, IReadOnlyList<SetupQueueEntry> queue,
        ulong? firstStream = null, RunSummary? repeat = null, Guid? queueId = null)
        => Completion = Task.Run(() => ExecuteAsync(repository, resolve, seed, target, options, queue, firstStream, repeat,
            queueId));

    public Task<SetupRunResult> Completion { get; }

    /// <summary>One consumer can await updates on its own context. The last update includes publication's outcome.</summary>
    public IAsyncEnumerable<SetupRunUpdate> ReadUpdatesAsync(CancellationToken cancellationToken = default)
        => updates.Reader.ReadAllAsync(cancellationToken);

    public static SetupRun Start(RunRepository repository, GameSetup setup, SetupLibrary library, ulong seed,
        SimulationRunOptions options) => Start(repository, setup, library, seed, options, []);

    public static SetupRun Start(RunRepository repository, GameSetup setup, SetupLibrary library, ulong seed,
        SimulationRunOptions options, IReadOnlyList<SetupQueueEntry> queue)
        => new(repository, () => Resolve(setup, library).Config!, seed, setup.Target, options, queue.ToArray());

    public static SetupRun Start(RunRepository repository, SetupQueueEntry entry, SimulationRunOptions options,
        IReadOnlyList<SetupQueueEntry>? queue = null)
        => new(repository, () => entry.Config, entry.Seed, entry.Target, options,
            queue?.Where(other => other.Id != entry.Id).ToArray() ?? [], entry.FirstStream, queueId: entry.Id);

    /// <summary>Runs the saved inputs again. The saved batch size overrides the supplied batch size.</summary>
    public static SetupRun Repeat(RunRepository repository, RunSummary saved, SimulationRunOptions options)
        => new(repository, () => WorkspaceSnapshot.FreezeConfig(saved.Run.Config), 0, RepeatTarget(saved.Run), options, [],
            repeat: saved);

    /// <summary>A run that was saved early repeats the shoes it finished.</summary>
    public static SimulationTarget RepeatTarget(RunHeader run)
        => run.Reason == "SavedEarly" ? new(SimulationTargetKind.Shoes, run.Shoes) : run.Target;

    public void StopAndSave() => TryStop(SimulationStopMode.StopAndSave);
    public void CancelAndDiscard() => TryStop(SimulationStopMode.CancelAndDiscard);

    /// <summary>Requests a stop if the run has not begun publication or handled a previous request.</summary>
    public bool TryStop(SimulationStopMode mode)
    {
        lock (stopGate)
        {
            if (publishing || finished || stop.Mode != null) return false;
            stop.Request(mode);
            if (mode == SimulationStopMode.CancelAndDiscard) discard.Cancel();
            return true;
        }
    }

    public static CatalogRun? FindMatch(SetupResolution resolution, IEnumerable<CatalogRun> candidates,
        Guid? selectedRunId = null)
        => resolution.Config is { } config ? WorkspaceAnalysis.Match(config, candidates, selectedRunId) : null;

    /// <summary>Freezes the setup as a queued scenario. Later edits to the setup or library do not reach it.</summary>
    public static async Task<WorkspaceSnapshot> AppendToQueueAsync(RunRepository repository, WorkspaceSnapshot workspace,
        GameSetup setup, SetupLibrary library, ulong seed, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var resolution = Resolve(setup, library);
        var streams = await SetupStreams.ReserveAsync(repository, workspace.Queue, enqueue: true).ConfigureAwait(false);
        return workspace with
        {
            Queue = workspace.Queue.Add(new(Guid.NewGuid(), name.Trim(), resolution.Config!, seed, streams.First, setup.Target)
            {
                BetLimits = new(setup.TableMinimum, setup.TableMaximum), PlayerNames = resolution.PlayerNames
            })
        };
    }

    public static WorkspaceSnapshot RemoveFromQueue(WorkspaceSnapshot workspace, int index)
        => workspace with { Queue = workspace.Queue.RemoveAt(index) };

    public static BetRamp DefaultResultsRamp(RunHeader run, Guid playerId, TableBetLimits limits = default)
    {
        var coverage = run.Players.Single(player => player.PlayerId == playerId).Coverage;
        var bets = Enumerable.Range(-20, 41).Select(count =>
        {
            decimal bet = coverage.Signal == CountKey.None ? 10 :
                count switch { <= 0 => 10, 1 => 20, 2 => 30, 3 => 50, 4 => 80, _ => 120 };
            return Math.Clamp(bet, limits.TableMinimum ?? 0, limits.TableMaximum ?? decimal.MaxValue);
        }).ToArray();
        return new(bets, bets.ToArray()) { Signal = coverage.Signal, Rounding = coverage.Rounding };
    }

    private async Task<SetupRunResult> ExecuteAsync(RunRepository repository, Func<SimulationConfig> resolve,
        ulong seed, SimulationTarget target, SimulationRunOptions options, IReadOnlyList<SetupQueueEntry> queue,
        ulong? firstStream, RunSummary? repeat, Guid? queueId)
    {
        SetupRunResult outcome;
        SimulationProgress? last = null;
        var token = discard.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            // The archive may have been published just before the queue file was updated.
            var published = queueId is Guid id ? await repository.FindQueueResultAsync(id, token).ConfigureAwait(false) : null;
            if (published == null) outcome = await Execute().ConfigureAwait(false);
            else
            {
                var run = published.Run;
                last = new(run.JobId.ToString("N"), run.Shoes, run.DealerRounds, (ulong)published.Replay.Length,
                    TimeSpan.Zero, 0, 0, null, 0, null, null);
                outcome = new(run.Reason == "SavedEarly" ? SimulationStatus.SavedEarly : SimulationStatus.Completed, run.RunId);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = new(SimulationStatus.Discarded, null);
        }
        catch (Exception error)
        {
            outcome = new(SimulationStatus.Failed, null, error);
        }

        lock (stopGate)
        {
            finished = true;
            discard.Dispose();
        }
        updates.Writer.TryWrite(new(last is null ? null : last with { Terminal = null }, outcome));
        updates.Writer.Complete();
        return outcome;

        async Task<SetupRunResult> Execute()
        {
            token.ThrowIfCancellationRequested();
            var config = resolve();
            if (repeat != null)
            {
                var first = ValidateReplay(repeat);
                seed = first.Seed;
                firstStream = first.Stream;
                options = options with { ShoesPerBatch = repeat.Run.Settings.ShoesPerBatch };
            }
            else if (options.ShoesPerBatch == null)
            {
                var shoes = BatchShoes(config, target);
                options = options with { ShoesPerBatch = shoes };
                config = config with { MaxShoes = Math.Max(config.MaxShoes, shoes) };
            }

            if (target.Kind == SimulationTargetKind.Shoes && options.ShoesPerBatch is > 0 &&
                target.Count > 0 && (target.Count - 1) / options.ShoesPerBatch.Value >= SetupStreams.MaxBatches)
                throw new InvalidOperationException("The shoe target exceeds the saved batch limit at this batch size.");

            using var streams = repeat == null
                ? await SetupStreams.ReserveAsync(repository, queue, firstStream, cancellationToken: token).ConfigureAwait(false)
                : await SetupStreams.ReserveRepeatAsync(firstStream!.Value,
                    target.Kind == SimulationTargetKind.Shoes ? (ulong)repeat.Replay.Length :
                    Math.Min(SetupStreams.Limit - firstStream.Value, SetupStreams.MaxBatches + int.MaxValue), token)
                    .ConfigureAwait(false);
            var jobId = queueId ?? Guid.NewGuid();
            var scenario = new SimulationScenario(jobId.ToString("N"), config, seed, streams.First, target, stop);
            var saved = await repository.RunAndSaveAsync(scenario, options, jobId, progress =>
            {
                last = progress;
                if (progress.Terminal == null) updates.Writer.TryWrite(new(progress));
                else if (progress.Terminal.Status is SimulationStatus.Completed or SimulationStatus.SavedEarly)
                    updates.Writer.TryWrite(new(progress with { Terminal = null }) { Stage = SetupRunStage.PreparingArchive });
            }, token, BeginPublication).ConfigureAwait(false);
            return new(last!.Terminal!.Status, saved?.Run.RunId);
        }

        void BeginPublication()
        {
            lock (stopGate)
            {
                token.ThrowIfCancellationRequested();
                publishing = true;
                updates.Writer.TryWrite(new(last! with { Terminal = null }) { Stage = SetupRunStage.Publishing });
            }
        }
    }

    private static BatchRequest ValidateReplay(RunSummary saved)
    {
        var run = saved.Run;
        if (!WorkspaceAnalysis.CurrentGameVersions(run) ||
            run.Reason is not ("TargetReached" or "SavedEarly") || saved.ArchiveId == Guid.Empty ||
            saved.Replay.Length == 0 || (ulong)saved.Replay.Length > SetupStreams.MaxBatches ||
            run.Settings.ShoesPerBatch == 0 || run.Players.Any(player => player.Precision != "exactTicks"))
            throw new NotSupportedException("Only individual saved runs with current replay settings can be repeated.");

        var first = saved.Replay[0].Identity;
        ulong remaining = run.Shoes;
        if (first.Stream >= SetupStreams.Limit || (ulong)saved.Replay.Length > SetupStreams.Limit - first.Stream)
            throw new NotSupportedException("Saved replay streams exceed the generator limit.");
        for (int index = 0; index < saved.Replay.Length; index++)
        {
            var batch = (ulong)index;
            var shoes = Math.Min(remaining, run.Settings.ShoesPerBatch);
            if (shoes == 0 || saved.Replay[index].Identity != new BatchRequest(first.Seed,
                first.Stream + batch, batch, batch, shoes))
                throw new NotSupportedException("The saved batch identities cannot be reproduced by the current runner.");
            remaining -= shoes;
        }
        if (remaining != 0 || (run.Reason == "TargetReached" &&
            (run.Target.Kind == SimulationTargetKind.Shoes ? run.Target.Count != run.Shoes :
                run.Target.Count > run.DealerRounds || saved.Replay[^1].Identity.Shoes != run.Settings.ShoesPerBatch)))
            throw new NotSupportedException("The saved target and replay disagree.");
        return first;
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

    private static SetupResolution Resolve(GameSetup setup, SetupLibrary library)
    {
        var resolution = SetupResolver.Resolve(setup, library);
        if (resolution.Config == null) throw new SetupRunBlockedException(resolution.Issues);
        return resolution;
    }
}
