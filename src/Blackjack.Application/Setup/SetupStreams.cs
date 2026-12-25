namespace Blackjack.Application;

internal sealed class SetupStreams(ulong first, ulong count) : IDisposable
{
    internal const ulong Limit = 1UL << 63;
    internal const ulong MaxBatches = 65_536;
    // Leave room for speculative claims beyond the staging limit (up to twice the worker count).
    private const ulong BlockSize = 1UL << 32;
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly List<SetupStreams> Active = [];
    private static ulong next;

    internal ulong First { get; } = first;
    private ulong End { get; } = first + count;

    internal static async Task<SetupStreams> ReserveAsync(RunRepository repository,
        IReadOnlyList<SetupQueueEntry> queue, ulong? requested = null, bool enqueue = false,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var saved = await repository.ReadStreamsAsync(cancellationToken).ConfigureAwait(false);
            var occupied = Active.Select(run => (run.First, run.End))
                .Concat(queue.Where(entry => entry.FirstStream.HasValue)
                    .Select(entry => (entry.FirstStream!.Value, BlockEnd(entry.FirstStream.Value))))
                .Concat(saved.Select(stream => (stream, stream + 1)));
            ulong first = requested ?? next;
            foreach (var (start, end) in occupied.OrderBy(range => range.Item1))
            {
                if (end <= first) continue;
                if (start >= BlockEnd(first)) break;
                if (requested.HasValue)
                    throw new InvalidOperationException("The queued stream block overlaps a saved, queued or active run.");
                first = end;
            }
            BlockEnd(first);
            var reservation = new SetupStreams(first, BlockSize);
            if (!requested.HasValue) next = reservation.End;
            if (!enqueue) Active.Add(reservation);
            return reservation;
        }
        finally { Gate.Release(); }
    }

    internal static async Task<SetupStreams> ReserveRepeatAsync(ulong first, ulong count,
        CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var reservation = new SetupStreams(first, count);
            if (Active.Any(run => run.First < reservation.End && reservation.First < run.End))
                throw new InvalidOperationException("The saved streams overlap an active run.");
            Active.Add(reservation);
            return reservation;
        }
        finally { Gate.Release(); }
    }

    private static ulong BlockEnd(ulong first) => first <= Limit - BlockSize
        ? first + BlockSize : throw new InvalidOperationException("No stream block is available below the generator limit.");

    public void Dispose()
    {
        Gate.Wait();
        try { Active.Remove(this); }
        finally { Gate.Release(); }
    }
}
