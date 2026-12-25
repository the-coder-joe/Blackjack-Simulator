namespace Blackjack.Application;

public sealed record PlayerSchema(Guid PlayerId, Coverage Coverage, uint WideMask, string Precision,
    int DepthLimit, bool TwoSpots);
public sealed record BatchHeader(BatchRequest Identity, ulong DealerRounds, Dictionary<Guid, ulong> Opportunities);
public sealed record RunHeader(Guid RunId, Guid JobId, Guid SampleId, DateTimeOffset CompletedAt,
    SimulationConfig Config, SimulationTarget Target, SimulationExecutionSettings Settings,
    string Reason, ulong Shoes, ulong DealerRounds, long Scale, PlayerSchema[] Players,
    int SpecVersion = 1, int EngineVersion = 1, int RulesVersion = 1, int GeneratorVersion = 1,
    int ShuffleVersion = 1, int TemplateVersion = 1, int CountVersion = 1, int StrategyVersion = 1);
public sealed record RunSummary(Guid ArchiveId, RunHeader Run, BatchHeader[] Replay);
public sealed record StoredPlayer(ulong Batch, PlayerResult Data, double[][]? Legacy = null);
public sealed record SavedRun(RunSummary Summary, StoredPlayer[] Data)
{
    // Accept only ordered contributions whose terminal status permits publication.
    public static SavedRun FromCompleted(SimulationScenario scenario, SimulationRunResult result,
        IReadOnlyList<BatchResult> batches, Guid jobId, Guid? sampleId = null)
    {
        var summary = new CollectionSummary(scenario, jobId, sampleId);
        var data = new List<StoredPlayer>();
        foreach (var batch in batches)
        {
            summary.Add(batch);
            foreach (var player in batch.Players)
                data.Add(new(batch.Identity.Batch, player));
        }
        return new(summary.Complete(result), data.ToArray());
    }
}

internal sealed record ArchiveColumn(string Name, string Type, int? A = null, int? B = null);
internal sealed record ArchiveSchema(int Id, string Kind, int Version, string Precision, ArchiveColumn[] Columns);
internal sealed record Address(Guid RunId, Guid PlayerId, ulong Group, string Kind);
internal sealed record Partition(Address Address, int SchemaId, long Rows, int BlockCount);
internal sealed record ArchiveBlock(Address Address, int PartIndex, int SchemaId, int RowCount,
    long Offset, long StoredBytes, long DecodedBytes, string Digest);
internal sealed record ArchiveManifest(Guid ArchiveId, int ManifestVersion, RunHeader[] Runs,
    BatchHeader[] Replay, ArchiveSchema[] Schemas, Partition[] Partitions, ArchiveBlock[] Blocks);
