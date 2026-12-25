using System.Text.Json.Serialization;

namespace Blackjack.Application;

[Flags]
public enum CollectionFlags { Standard = 0, Higher = 1, Signs = 2, Actions = 4, Distribution = 8 }
public enum CountKey { None, Running, Raw, Rounded }
public enum CountRounding { Floor = 1, Truncate, NearestUp, NearestEven }
public enum Insurance { Disabled, All, NaturalsOnly }
public enum DealerSequence { AmericanPeek, Delayed }
public enum Liability { All, Original, OriginalAndBustedSplitBases, BustedPlusOne }
public sealed record PlayerConfig(bool Counting = true, int? SecondAt = null,
    bool InitiallyPlaying = true, int EnterAt = int.MinValue, int LeaveAt = int.MinValue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CountTags = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Strategy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int InitialRunningCount = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? InsuranceThreshold = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Participation = null);
public readonly record struct Seat(int Player, int Slot);
public sealed record Coverage(int Player = 0, CollectionFlags Flags = CollectionFlags.Standard,
    CountKey Signal = CountKey.Rounded, int Steps = 1, CountRounding Rounding = CountRounding.Floor,
    int Minimum = -40, int Maximum = 40, int DepthWidth = 1,
    int HistogramCountWidth = 1, int HistogramDepthFactor = 1);

public sealed record SimulationConfig
{
    public int Decks { get; init; } = 6;
    public int Cut { get; init; } = 78;
    public int FixedRounds { get; init; }
    public int Burns { get; init; }
    public bool HitSoft17 { get; init; }
    public bool DoubleAfterSplit { get; init; } = true;
    public bool ResplitAces { get; init; }
    public Insurance Insurance { get; init; } = Insurance.All;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public uint? DoubleHard { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public uint? DoubleSoft { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public uint EarlyUpcards { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool SurrenderAfterSplit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool SurrenderMulti { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public DealerSequence DealerSequence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public Liability Liability { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool HitSplitAces { get; init; }
    public int MaxHands { get; init; } = 4;
    public bool EqualValuePairs { get; init; }
    public uint LateUpcards { get; init; } = 0x7fe;
    public uint NaturalNumerator { get; init; } = 3;
    public uint NaturalDenominator { get; init; } = 2;
    public ulong MaxShoes { get; init; } = 100;
    public ulong BudgetBytes { get; init; } = 128UL << 20;
    public IReadOnlyList<PlayerConfig> Players { get; init; } = [new()];
    public IReadOnlyList<Seat> Seats { get; init; } = [new(0, 1)];
    public IReadOnlyList<Coverage> Coverage { get; init; } = [new()];
}

public readonly record struct BatchRequest(ulong Seed, ulong Stream, ulong Batch, ulong Group, ulong Shoes);
public readonly record struct Bucket(int Activity, int? Count, int Depth);
public readonly record struct Counters(ulong Negative, ulong Zero, ulong Positive, ulong Hit,
    ulong Stand, ulong Double, ulong Split, ulong Surrender, ulong Insurance);
public sealed record ResultRow(Bucket Key, ulong Rounds, ulong OriginalHands, ulong SplitHands,
    Int128[] Moments, Counters? Extras);
public readonly record struct JointReturn(Bucket Key, long X, long Y, ulong Frequency);
public sealed record PlayerResult(Coverage Coverage, uint WideMask, ResultRow[] Rows, JointReturn[] Histogram);
public sealed record BatchResult(BatchRequest Identity, ulong DealerRounds, long Scale,
    PlayerResult[] Players, bool Scripted = false, int Retries = 0);
public sealed record PlanInfo(int Player, int Columns, uint WideMask, ulong Slots, ulong DenseBytes);
public sealed class NativeSimulationException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
