using System.Diagnostics;

namespace Blackjack.Application;

public enum SimulationTargetKind { Shoes, MinimumDealerRounds }
public enum SimulationStopMode { StopAndSave, CancelAndDiscard }
public enum SimulationStatus { Completed, SavedEarly, StoppedEmpty, Discarded, Failed }

public readonly record struct SimulationTarget(SimulationTargetKind Kind, ulong Count)
{
    internal ulong Measure(ulong shoes, ulong dealerRounds) =>
        Kind == SimulationTargetKind.Shoes ? shoes : dealerRounds;
}

/// <summary>A stop request for a single submission. The first request before target completion wins.</summary>
public sealed class SimulationStop
{
    private int request;

    public void Request(SimulationStopMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        Interlocked.CompareExchange(ref request, (int)mode + 1, 0);
    }

    internal SimulationStopMode? Mode => Volatile.Read(ref request) switch
    {
        1 => SimulationStopMode.StopAndSave,
        2 => SimulationStopMode.CancelAndDiscard,
        _ => null
    };
}

/// <summary>FirstStream starts the stream range reserved for this scenario and seed.</summary>
public sealed record SimulationScenario(string Id, SimulationConfig Config, ulong Seed,
    ulong FirstStream, SimulationTarget Target, SimulationStop? Stop = null);

public sealed record SimulationRunOptions(int? WorkerCount = null, ulong? ShoesPerBatch = null,
    bool LowPriority = false)
{
    public const int MaxWorkerCount = 64;
    public static int AutomaticWorkerCount => Math.Clamp(Environment.ProcessorCount - 1, 1, MaxWorkerCount);
    public static bool IsValidWorkerCount(int count) => count is >= 1 and <= MaxWorkerCount;
}

/// <summary>WorkerCount is the effective worker pool size for the submission.</summary>
public sealed record SimulationExecutionSettings(SimulationRunOptions Requested, int WorkerCount,
    ulong ShoesPerBatch, bool LowPriority);

public sealed record SimulationRunResult(string Id, SimulationStatus Status, SimulationTarget Target,
    ulong Shoes, ulong DealerRounds, ulong Batches, SimulationExecutionSettings Settings, Exception? Error)
{
    public ulong Overshoot => Status == SimulationStatus.Completed &&
        Target.Kind == SimulationTargetKind.MinimumDealerRounds ? DealerRounds - Target.Count : 0;
}

public sealed record SimulationProgress(string Id, ulong Shoes, ulong DealerRounds, ulong Batches,
    TimeSpan Elapsed, double ShoesPerSecond, double DealerRoundsPerSecond, TimeSpan? EstimatedRemaining,
    int ActiveWorkers, double? ProcessCpuUsage, SimulationRunResult? Terminal);

public sealed class SimulationRunner
{
    private const ulong StreamLimit = 1UL << 63;
    private readonly Func<SimulationConfig, Plan> compile;

    public SimulationRunner()
    {
        compile = config =>
        {
            var native = new NativePlan(config);
            return new Plan(native.Run, native);
        };
    }

    /// <summary>The supplied batch function may be called concurrently on fixed background workers.</summary>
    public SimulationRunner(Func<SimulationConfig, Func<BatchRequest, BatchResult>> compileBatch)
    {
        ArgumentNullException.ThrowIfNull(compileBatch);
        compile = config => new Plan(compileBatch(config));
    }

    /// <summary>
    /// Delivers provisional contributions in batch order per scenario. Accept them only after a
    /// Completed or SavedEarly result. Callbacks run serially and may apply backpressure.
    /// </summary>
    public Task<IReadOnlyList<SimulationRunResult>> RunAsync(IReadOnlyList<SimulationScenario> scenarios,
        SimulationRunOptions options, Action<string, BatchResult> onBatchCommitted,
        Action<SimulationProgress>? onProgress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scenarios);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onBatchCommitted);

        int workerLimit = options.WorkerCount ?? SimulationRunOptions.AutomaticWorkerCount;
        if (!SimulationRunOptions.IsValidWorkerCount(workerLimit))
            throw new ArgumentOutOfRangeException(nameof(options),
                $"Worker count must be between 1 and {SimulationRunOptions.MaxWorkerCount}.");
        if (options.ShoesPerBatch == 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Batch size must be positive.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var frozenConfigs = new Dictionary<SimulationConfig, SimulationConfig>(ReferenceEqualityComparer.Instance);
        var members = new List<Member>(scenarios.Count);
        foreach (var scenario in scenarios)
        {
            ArgumentNullException.ThrowIfNull(scenario);
            ArgumentNullException.ThrowIfNull(scenario.Config);
            ArgumentException.ThrowIfNullOrWhiteSpace(scenario.Id);
            if (!ids.Add(scenario.Id))
                throw new ArgumentException($"Duplicate scenario ID '{scenario.Id}'.", nameof(scenarios));
            if (!Enum.IsDefined(scenario.Target.Kind) || scenario.Target.Count == 0)
                throw new ArgumentException($"Scenario '{scenario.Id}' needs a positive, known target.", nameof(scenarios));

            ulong shoesPerBatch = options.ShoesPerBatch ?? Math.Min(16UL, scenario.Config.MaxShoes);
            if (shoesPerBatch == 0 || shoesPerBatch > scenario.Config.MaxShoes)
                throw new ArgumentException($"Batch size for '{scenario.Id}' exceeds the plan's limit.", nameof(options));

            if (scenario.FirstStream >= StreamLimit)
                throw new ArgumentException($"The first stream for '{scenario.Id}' exceeds the generator's limit.", nameof(scenarios));

            if (!frozenConfigs.TryGetValue(scenario.Config, out var frozen))
            {
                frozen = scenario.Config with
                {
                    Players = Array.AsReadOnly(scenario.Config.Players.ToArray()),
                    Seats = Array.AsReadOnly(scenario.Config.Seats.ToArray()),
                    Coverage = Array.AsReadOnly(scenario.Config.Coverage.ToArray())
                };
                frozenConfigs.Add(scenario.Config, frozen);
            }

            members.Add(new Member(scenario with { Config = frozen }, shoesPerBatch));
        }

        foreach (var sameSeed in members.GroupBy(member => member.Scenario.Seed))
        {
            ulong nextStream = StreamLimit;
            foreach (var member in sameSeed.OrderByDescending(member => member.Scenario.FirstStream))
            {
                var scenario = member.Scenario;
                member.StreamCount = nextStream - scenario.FirstStream;
                if (member.StreamCount == 0 || (scenario.Target.Kind == SimulationTargetKind.Shoes &&
                    (scenario.Target.Count - 1) / member.ShoesPerBatch >= member.StreamCount))
                    throw new ArgumentException($"The requested stream range for '{scenario.Id}' overlaps another scenario or exceeds the generator's limit.", nameof(scenarios));
                nextStream = scenario.FirstStream;
            }
        }

        return Task.Run(() => Run(members, options, workerLimit, onBatchCommitted, onProgress, cancellationToken));
    }

    private IReadOnlyList<SimulationRunResult> Run(List<Member> members, SimulationRunOptions options,
        int workerLimit, Action<string, BatchResult> onBatchCommitted, Action<SimulationProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var gate = new object();
        var plans = new Dictionary<SimulationConfig, (Plan? Value, Exception? Error)>(ReferenceEqualityComparer.Instance);
        var workers = new List<Thread>();
        var elapsed = Stopwatch.StartNew();
        using var process = Process.GetCurrentProcess();
        TimeSpan? initialCpu = ReadCpu(process);
        int capacity = 0;
        int outstanding = 0;
        int activeWorkers = 0;
        int nextMember = 0;
        long workerUpdate = 0;
        bool shutdown = false;
        bool effectiveLowPriority = options.LowPriority;

        using var cancellation = cancellationToken.Register(() =>
        {
            foreach (var member in members)
                member.RequestedStop.Request(SimulationStopMode.CancelAndDiscard);
            lock (gate)
            {
                workerUpdate++;
                Monitor.PulseAll(gate);
            }
        });

        static void RefreshStop(Member member)
        {
            if (member.Stop is not null || member.ReachedTarget || member.Error is not null || member.Result is not null)
                return;
            member.Stop = member.RequestedStop.Mode;
        }

        bool TryClaim(out Member member, out BatchRequest request)
        {
            member = null!;
            request = default;
            if (outstanding >= capacity)
                return false;

            for (int offset = 0; offset < members.Count; offset++)
            {
                var candidate = members[nextMember];
                nextMember = (nextMember + 1) % members.Count;
                RefreshStop(candidate);
                if (candidate.Plan is null || candidate.Result is not null || candidate.Error is not null ||
                    candidate.Stop is not null || candidate.ReachedTarget)
                    continue;

                ulong shoes = candidate.ShoesPerBatch;
                if (candidate.Scenario.Target.Kind == SimulationTargetKind.Shoes)
                {
                    if (candidate.ShoesAssigned == candidate.Scenario.Target.Count)
                        continue;
                    shoes = Math.Min(shoes, candidate.Scenario.Target.Count - candidate.ShoesAssigned);
                }

                ulong batch = candidate.NextClaim;
                if (batch == candidate.StreamCount)
                {
                    // Previously assigned batches can still reach the target.
                    if (candidate.Active == 0 && candidate.Pending.Count == 0)
                    {
                        candidate.Error = new InvalidOperationException("The scenario exhausted its reserved batch streams.");
                        workerUpdate++;
                        Monitor.PulseAll(gate);
                    }
                    continue;
                }

                candidate.NextClaim++;
                if (candidate.Scenario.Target.Kind == SimulationTargetKind.Shoes)
                    candidate.ShoesAssigned += shoes;
                candidate.Active++;
                activeWorkers++;
                outstanding++;
                member = candidate;
                request = new BatchRequest(candidate.Scenario.Seed, candidate.Scenario.FirstStream + batch,
                    batch, batch, shoes);
                return true;
            }

            return false;
        }

        void Work()
        {
            while (true)
            {
                Member member = null!;
                BatchRequest request = default;
                lock (gate)
                {
                    while (!shutdown && !TryClaim(out member, out request))
                        Monitor.Wait(gate);
                    if (shutdown)
                        return;
                }

                BatchResult? batch = null;
                Exception? error = null;
                try
                {
                    batch = member.Plan!.Run(request);
                    if (batch.Identity != request)
                        throw new InvalidDataException("The native result has a different batch identity.");
                }
                catch (Exception exception)
                {
                    error = exception;
                }

                lock (gate)
                {
                    member.Active--;
                    activeWorkers--;
                    if (member.ReachedTarget || member.Error is not null ||
                        member.Stop == SimulationStopMode.CancelAndDiscard || shutdown)
                        outstanding--;
                    else
                        member.Pending.Add(request.Batch, (batch, error));
                    workerUpdate++;
                    Monitor.PulseAll(gate);
                }
            }
        }

        try
        {
            foreach (var member in members)
            {
                RefreshStop(member);
                if (member.Stop is not null)
                    continue;
                if (!plans.TryGetValue(member.Scenario.Config, out var compiled))
                {
                    try { compiled = (compile(member.Scenario.Config), null); }
                    catch (Exception exception) { compiled = (null, exception); }
                    plans.Add(member.Scenario.Config, compiled);
                }

                (member.Plan, member.Error) = compiled;
            }

            int workerCount = 0;
            foreach (var member in members)
            {
                RefreshStop(member);
                if (member.Plan is null || member.Stop is not null) continue;

                // A round target generally cannot be converted to a batch count before dealing.
                ulong batches = member.Scenario.Target.Kind == SimulationTargetKind.Shoes
                    ? (member.Scenario.Target.Count - 1) / member.ShoesPerBatch + 1
                    : member.StreamCount;
                workerCount += (int)Math.Min(batches, (ulong)(workerLimit - workerCount));
                if (workerCount == workerLimit) break;
            }

            capacity = 2 * workerCount;
            for (int i = 0; i < workerCount; i++)
            {
                var worker = new Thread(Work) { IsBackground = true, Name = $"Blackjack simulation {i + 1}" };
                if (options.LowPriority)
                {
                    try { worker.Priority = ThreadPriority.BelowNormal; }
                    catch (PlatformNotSupportedException) { effectiveLowPriority = false; }
                    catch (System.ComponentModel.Win32Exception) { effectiveLowPriority = false; }
                }

                worker.Start();
                workers.Add(worker);
            }

            int remaining = members.Count;
            TimeSpan lastCpu = TimeSpan.MinValue;
            double? cpuUsage = null;
            while (remaining > 0)
            {
                long observedUpdate;
                lock (gate)
                    observedUpdate = workerUpdate;
                bool changed = false;
                foreach (var member in members)
                {
                    BatchResult? committed = null;
                    lock (gate)
                    {
                        if (member.Result is not null)
                            continue;
                        RefreshStop(member);
                        bool discard = member.Stop == SimulationStopMode.CancelAndDiscard;
                        if (!discard && member.Error is null && !member.ReachedTarget &&
                            member.Pending.Remove(member.NextCommit, out var ready))
                        {
                            changed = true;
                            member.Error = ready.Error;
                            if (member.Error is null)
                            {
                                try
                                {
                                    ulong shoes = checked(member.Shoes + ready.Batch!.Identity.Shoes);
                                    ulong rounds = checked(member.DealerRounds + ready.Batch.DealerRounds);
                                    member.Shoes = shoes;
                                    member.DealerRounds = rounds;
                                    member.NextCommit++;
                                    member.ReachedTarget = member.ProgressValue >= member.Scenario.Target.Count;
                                    committed = ready.Batch;
                                }
                                catch (OverflowException exception) { member.Error = exception; }
                            }

                            if (committed is null)
                            {
                                outstanding--;
                                Monitor.PulseAll(gate);
                            }
                        }

                        if ((discard || member.Error is not null || member.ReachedTarget) && member.Pending.Count > 0)
                        {
                            outstanding -= member.Pending.Count;
                            member.Pending.Clear();
                            Monitor.PulseAll(gate);
                        }
                    }

                    if (committed is not null)
                    {
                        try { onBatchCommitted(member.Scenario.Id, committed); }
                        catch (Exception exception)
                        {
                            lock (gate)
                                member.Error = exception;
                        }
                        finally
                        {
                            lock (gate)
                            {
                                outstanding--;
                                Monitor.PulseAll(gate);
                            }
                        }
                    }

                    lock (gate)
                    {
                        RefreshStop(member);
                        if (member.Active == 0 && member.Pending.Count == 0 &&
                            (member.Error is not null || member.ReachedTarget || member.Stop is not null))
                        {
                            var status = GetStatus(member);
                            bool hasSample = status is SimulationStatus.Completed or SimulationStatus.SavedEarly;
                            var settings = new SimulationExecutionSettings(options, workerCount, member.ShoesPerBatch,
                                effectiveLowPriority);
                            member.Result = new SimulationRunResult(member.Scenario.Id, status, member.Scenario.Target,
                                hasSample ? member.Shoes : 0, hasSample ? member.DealerRounds : 0,
                                hasSample ? member.NextCommit : 0, settings, member.Error);
                            changed = true;
                            remaining--;
                        }
                    }

                    if (onProgress is not null)
                    {
                        var now = elapsed.Elapsed;
                        if (member.Result is not null || (now - member.LastProgress).TotalMilliseconds >= 100)
                        {
                            if (lastCpu == TimeSpan.MinValue || (now - lastCpu).TotalMilliseconds >= 100)
                            {
                                cpuUsage = now.TotalSeconds > 0 && (ReadCpu(process) - initialCpu) is { } used
                                    ? Math.Clamp(used.TotalSeconds / (now.TotalSeconds * Environment.ProcessorCount), 0, 1)
                                    : null;
                                lastCpu = now;
                            }

                            int active;
                            lock (gate)
                                active = activeWorkers;
                            member.LastProgress = now;
                            onProgress(CreateProgress(member, now, active, cpuUsage));
                        }
                    }
                }

                // Wake periodically even when native calls have yet to return, for progress and stop requests.
                if (!changed && remaining > 0)
                    lock (gate)
                        if (workerUpdate == observedUpdate)
                            Monitor.Wait(gate, TimeSpan.FromMilliseconds(100));
            }

            return members.Select(member => member.Result!).ToArray();
        }
        finally
        {
            lock (gate)
            {
                shutdown = true;
                Monitor.PulseAll(gate);
            }

            foreach (var worker in workers)
                worker.Join();
            foreach (var plan in plans.Values)
                plan.Value?.Lifetime?.Dispose();
        }
    }

    private static SimulationStatus GetStatus(Member member)
    {
        if (member.Error is not null)
            return SimulationStatus.Failed;
        if (member.ReachedTarget)
            return SimulationStatus.Completed;
        if (member.Stop == SimulationStopMode.CancelAndDiscard)
            return SimulationStatus.Discarded;
        return member.Shoes == 0 ? SimulationStatus.StoppedEmpty : SimulationStatus.SavedEarly;
    }

    private static SimulationProgress CreateProgress(Member member, TimeSpan elapsed, int activeWorkers,
        double? cpuUsage)
    {
        double seconds = elapsed.TotalSeconds;
        ulong completed = member.ProgressValue;
        ulong target = member.Scenario.Target.Count;
        double remaining = completed == 0 ? 0 : seconds * ((double)target / completed - 1);
        TimeSpan? estimated = member.Result is null && completed > 0 && remaining >= 0 &&
            remaining < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(remaining) : null;
        ulong shoes = member.Result?.Shoes ?? member.Shoes;
        ulong rounds = member.Result?.DealerRounds ?? member.DealerRounds;
        return new SimulationProgress(member.Scenario.Id, shoes, rounds, member.Result?.Batches ?? member.NextCommit,
            elapsed, seconds > 0 ? shoes / seconds : 0, seconds > 0 ? rounds / seconds : 0,
            estimated, activeWorkers, cpuUsage, member.Result);
    }

    private static TimeSpan? ReadCpu(Process process)
    {
        try { return process.TotalProcessorTime; }
        catch (Exception exception) when (exception is PlatformNotSupportedException or
            System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private sealed record Plan(Func<BatchRequest, BatchResult> Run, IDisposable? Lifetime = null);

    private sealed class Member(SimulationScenario scenario, ulong shoesPerBatch)
    {
        internal SimulationScenario Scenario { get; } = scenario;
        internal SimulationStop RequestedStop { get; } = scenario.Stop ?? new SimulationStop();
        internal ulong ShoesPerBatch { get; } = shoesPerBatch;
        internal ulong StreamCount;
        internal Dictionary<ulong, (BatchResult? Batch, Exception? Error)> Pending { get; } = new();
        internal Plan? Plan;
        internal Exception? Error;
        internal SimulationStopMode? Stop;
        internal SimulationRunResult? Result;
        internal ulong NextClaim;
        internal ulong NextCommit;
        internal ulong ShoesAssigned;
        internal ulong Shoes;
        internal ulong DealerRounds;
        internal int Active;
        internal bool ReachedTarget;
        internal TimeSpan LastProgress;
        internal ulong ProgressValue => Scenario.Target.Measure(Shoes, DealerRounds);
    }
}
