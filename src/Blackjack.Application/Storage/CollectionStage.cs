namespace Blackjack.Application;

// The runner calls Add serially. Publication starts after its terminal outcomes and reads
// a single player contribution at a time, possibly several times for its column families.
internal sealed class CollectionStage(SimulationScenario scenario, Guid jobId, CollectionMemory memory,
    Func<FileStream> openSpill) : IDisposable
{
    private const int MaxReplayBatches = 65_536;
    private const long MaxBatchBytes = 256L << 20;
    private readonly CollectionSummary summary = new(scenario, jobId);
    private readonly List<StagedBatch> batches = [];
    private readonly Dictionary<ulong, List<int>> groups = [];
    private FileStream? spill;
    private RunSummary? completed;
    private long retainedBytes;

    internal void Add(BatchResult batch)
    {
        if (summary.Count >= MaxReplayBatches)
            throw new InvalidOperationException("The run exceeds the 65,536-batch replay staging limit.");

        long bytes = 256;
        foreach (var p in batch.Players)
            bytes = checked(bytes + 256L + p.Histogram.LongLength * 64 +
                p.Rows.LongLength * (256 + (p.Coverage.Flags.HasFlag(CollectionFlags.Higher) ? 224 : 80)));
        if (bytes > MaxBatchBytes)
            throw new InvalidOperationException("One batch exceeds the 256 MiB staging estimate. Use fewer shoes per batch.");

        summary.Add(batch);
        int batchIndex = batches.Count;
        if (spill is null && memory.TryRetain(bytes))
        {
            retainedBytes += bytes;
            batches.Add(new(batch, null));
        }
        else
        {
            spill ??= openSpill();
            var slices = new PlayerSlice[batch.Players.Length];
            using var writer = new BinaryWriter(spill, System.Text.Encoding.UTF8, leaveOpen: true);
            for (int i = 0; i < batch.Players.Length; ++i)
            {
                long start = spill.Position;
                CollectionSpill.Write(writer, batch.Players[i]);
                slices[i] = new(start, checked(spill.Position - start));
            }
            batches.Add(new(null, slices));
        }

        if (!groups.TryGetValue(batch.Identity.Group, out var group))
            groups.Add(batch.Identity.Group, group = []);
        group.Add(batchIndex);
    }

    internal RunSummary Complete(SimulationRunResult result)
    {
        spill?.Flush();
        return completed = summary.Complete(result);
    }

    internal IEnumerable<StoredPlayer> ReadPartition(Guid playerId, ulong group)
    {
        var players = completed?.Run.Players ?? throw new InvalidOperationException("Collection is still provisional.");
        int playerIndex = Array.FindIndex(players, p => p.PlayerId == playerId);
        if (playerIndex < 0 || !groups.TryGetValue(group, out var members))
            throw new InvalidDataException("The requested player or group was not staged.");

        foreach (int index in members)
        {
            var batch = batches[index];
            yield return new((ulong)index, batch.Retained is { } retained
                ? retained.Players[playerIndex] : ReadPlayer(players[playerIndex], batch.Slices![playerIndex]));
        }
    }

    private PlayerResult ReadPlayer(PlayerSchema player, PlayerSlice slice)
    {
        spill!.Position = slice.Offset;
        using var reader = new BinaryReader(spill, System.Text.Encoding.UTF8, leaveOpen: true);
        return CollectionSpill.Read(reader, player, checked(slice.Offset + slice.Length));
    }

    public void Dispose()
    {
        var file = spill;
        spill = null;
        try { file?.Dispose(); }
        catch (IOException) { }
        batches.Clear();
        groups.Clear();
        memory.Release(retainedBytes);
        retainedBytes = 0;
    }

    private readonly record struct PlayerSlice(long Offset, long Length);
    private readonly record struct StagedBatch(BatchResult? Retained, PlayerSlice[]? Slices);
}

internal sealed class CollectionMemory(long budget)
{
    private long retained;

    internal bool TryRetain(long bytes)
    {
        if (bytes > budget - retained) return false;
        retained += bytes;
        return true;
    }

    internal void Release(long bytes) => retained -= bytes;
}
