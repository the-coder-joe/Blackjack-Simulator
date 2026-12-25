using System.Text.Json.Serialization;

namespace Blackjack.Application;

/// <summary>A frozen scenario. Legacy entries receive a stream block on first start.</summary>
public sealed record SetupQueueEntry(Guid Id, string Name, SimulationConfig Config, ulong Seed,
    ulong? FirstStream, SimulationTarget Target)
{
    public SimulationConfig Config { get; } = WorkspaceSnapshot.FreezeConfig(Config);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public TableBetLimits BetLimits { get; init; }
    public string? LastError { get; init; }
}
