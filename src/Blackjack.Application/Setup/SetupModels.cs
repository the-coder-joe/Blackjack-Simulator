using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blackjack.Application;

public enum HandKind { Hard, Soft, Pair }
public enum PlayAction { Hit = 1, Stand = 2, Double = 4, Split = 8, Surrender = 16 }
public enum CountMode { TrueCount, RunningCount }
public enum Soft17 { Any, DealerStands, DealerHits }

/// <summary>Row is the hand total, or the pair value with an ace as 1. Upcard is 1 (ace) through 10.</summary>
public readonly record struct StrategySquare(HandKind Hand, int Row, int Upcard);

/// <summary>Actions are in preference order. An empty list on a pair plays its hard or soft total.</summary>
public sealed record SquareEdit(StrategySquare Square, ImmutableList<PlayAction> Actions, Soft17 When = Soft17.Any);

/// <summary>Changes on top of the built-in chart, which already adapts to decks, soft 17 and DAS. Count-independent.</summary>
public sealed record BasicStrategy(Guid Id, string Name)
{
    public int Revision { get; init; }
    public ImmutableList<SquareEdit> Edits { get; init; } = [];
}

/// <summary>Play Action once the count is at least Threshold, or at most Threshold when AtMost is set.</summary>
public sealed record Deviation(StrategySquare Square, PlayAction Action, int Threshold, bool AtMost = false,
    Soft17 When = Soft17.Any);

public sealed record CountingSystem(Guid Id, string Name)
{
    public int Revision { get; init; }
    /// <summary>Ten tags: ace, 2 through 9, then every ten-value card.</summary>
    public ImmutableList<int> Tags { get; init; } = [];
    public CountMode Mode { get; init; }
    public CountRounding Rounding { get; init; } = CountRounding.Floor;
    /// <summary>Cards per deck-estimation step. 1 is exact, 26 is half decks.</summary>
    public int EstimateCards { get; init; } = 1;
    /// <summary>Starting running count by deck count. Missing deck counts start at zero.</summary>
    public ImmutableDictionary<int, int> StartingCounts { get; init; } = ImmutableDictionary<int, int>.Empty;
    public ImmutableList<Deviation> Deviations { get; init; } = [];
    /// <summary>Take insurance at this count or higher. Null never insures.</summary>
    public int? InsuranceAt { get; init; }
}

/// <summary>Everything that travels with a player to another seat or setup. No bets, seat or recording choices.</summary>
public sealed record PlayerSettings(Guid StrategyId, Guid? CountId = null)
{
    /// <summary>Off keeps the count for bets and entry but plays plain basic strategy and never insures.</summary>
    public bool UseDeviations { get; init; } = true;
    /// <summary>Applies when the player owns two seats. Null always plays both.</summary>
    public int? SecondSpotAt { get; init; }
    public bool StartsPlaying { get; init; } = true;
    /// <summary>Null enters at any count.</summary>
    public int? EnterAt { get; init; }
    /// <summary>Null never leaves.</summary>
    public int? LeaveAt { get; init; }
}

public sealed record SavedPlayer(Guid Id, string Name, PlayerSettings Settings)
{
    public int Revision { get; init; }
}

/// <summary>Overrides null follows the saved player. Both present means "modified".</summary>
public sealed record TablePlayer(Guid Id, string Name, Guid? SavedPlayerId = null, PlayerSettings? Overrides = null)
{
    /// <summary>Null records nothing for this player.</summary>
    public CollectionFlags? Record { get; init; }
}

/// <summary>Position orders the deal. Gaps have no effect. Slot 2 is a player's second spot.</summary>
public sealed record TableSeat(int Position, Guid PlayerId, int Slot = 1);

/// <summary>Optional limits for the initial bet on each spot.</summary>
public readonly record struct TableBetLimits(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? TableMinimum,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? TableMaximum)
{
    [JsonIgnore] public bool IsSet => TableMinimum != null || TableMaximum != null;
}

/// <summary>Editable setup. Players, seats and coverage inside Game are ignored and rebuilt when resolved.</summary>
public sealed record GameSetup
{
    public SimulationConfig Game { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public decimal? TableMinimum { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public decimal? TableMaximum { get; init; }
    public ImmutableList<TablePlayer> Players { get; init; } = [];
    public ImmutableList<TableSeat> Seats { get; init; } = [];
    public Guid FocalPlayerId { get; init; }
    public SimulationTarget Target { get; init; } = new(SimulationTargetKind.MinimumDealerRounds, 100_000_000);

    public static GameSetup Default()
    {
        var player = new TablePlayer(Guid.NewGuid(), "Player 1",
            Overrides: new(SetupLibrary.BasicId, SetupLibrary.HiLoId)) { Record = CollectionFlags.Standard };
        return new() { Players = [player], Seats = [new(1, player.Id)], FocalPlayerId = player.Id };
    }
}

/// <summary>Reusable items. Setups refer to them by ID, so saving an item updates every player that uses it.</summary>
public sealed record SetupLibrary
{
    public static readonly Guid BasicId = new("b1ac0000-0000-4000-8000-000000000001");
    public static readonly Guid HiLoId = new("b1ac0000-0000-4000-8000-000000000101");
    public static readonly Guid KnockOutId = new("b1ac0000-0000-4000-8000-000000000102");

    public static BasicStrategy Basic { get; } = new(BasicId, "Basic strategy");
    public static CountingSystem HiLo { get; } = new(HiLoId, "Hi-Lo")
        { Tags = [-1, 1, 1, 1, 1, 1, 0, 0, 0, -1], InsuranceAt = 3 };
    public static CountingSystem KnockOut { get; } = new(KnockOutId, "Knock-Out")
    {
        Tags = [-1, 1, 1, 1, 1, 1, 1, 0, 0, -1], Mode = CountMode.RunningCount, InsuranceAt = 3,
        StartingCounts = Enumerable.Range(1, 8).ToImmutableDictionary(decks => decks, decks => 4 - 4 * decks)
    };

    public ImmutableList<BasicStrategy> Strategies { get; init; } = [];
    public ImmutableList<CountingSystem> Counts { get; init; } = [];
    public ImmutableList<SavedPlayer> Players { get; init; } = [];

    public BasicStrategy? Strategy(Guid id) => id == BasicId ? Basic : Strategies.Find(item => item.Id == id);
    public CountingSystem? Count(Guid id) => id == HiLoId ? HiLo : id == KnockOutId ? KnockOut :
        Counts.Find(item => item.Id == id);
    public SavedPlayer? Player(Guid id) => Players.Find(item => item.Id == id);
    public PlayerSettings? Settings(TablePlayer player) => player.Overrides ??
        (player.SavedPlayerId is Guid id ? Player(id)?.Settings : null);
    public static bool IsBuiltIn(Guid id) => id == BasicId || id == HiLoId || id == KnockOutId;

    /// <summary>Adds the item or replaces the one with the same ID. Use a new ID for "Save as new".</summary>
    public SetupLibrary Save(BasicStrategy item)
    {
        Validate(item.Id, item.Name);
        var old = Strategies.Find(value => value.Id == item.Id);
        item = item with { Revision = (old?.Revision ?? 0) + 1 };
        return this with { Strategies = old == null ? Strategies.Add(item) : Strategies.Replace(old, item) };
    }

    public SetupLibrary Save(CountingSystem item)
    {
        Validate(item.Id, item.Name);
        var old = Counts.Find(value => value.Id == item.Id);
        item = item with { Revision = (old?.Revision ?? 0) + 1 };
        return this with { Counts = old == null ? Counts.Add(item) : Counts.Replace(old, item) };
    }

    public SetupLibrary Save(SavedPlayer item)
    {
        Validate(item.Id, item.Name);
        var old = Players.Find(value => value.Id == item.Id);
        item = item with { Revision = (old?.Revision ?? 0) + 1 };
        return this with { Players = old == null ? Players.Add(item) : Players.Replace(old, item) };
    }

    private static void Validate(Guid id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (id == Guid.Empty || IsBuiltIn(id)) throw new ArgumentException("Built-in items cannot be replaced.", nameof(id));
    }
}

public sealed class SetupLibraryStore(string path)
{
    private const int CurrentVersion = 1;
    private readonly string path = Path.GetFullPath(path);
    private sealed record Document(int SchemaVersion, SetupLibrary Library);

    public SetupLibrary Load()
    {
        using var stream = Open();
        if (stream == null) return new();
        var document = JsonSerializer.Deserialize<Document>(stream);
        if (document?.SchemaVersion != CurrentVersion || document.Library == null)
            throw new NotSupportedException("Unsupported setup library version.");
        var library = document.Library;
        if (library.Strategies == null || library.Counts == null || library.Players == null ||
            library.Strategies.Any(item => item?.Edits == null || item.Edits.Any(edit => edit?.Actions == null)) ||
            library.Counts.Any(item => item?.Tags == null || item.StartingCounts == null ||
                item.Deviations == null || item.Deviations.Any(deviation => deviation == null)) ||
            library.Players.Any(item => item?.Settings == null))
            throw new InvalidDataException("The setup library is incomplete.");
        return library;
    }

    private FileStream? Open()
    {
        try { return File.OpenRead(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public void Save(SetupLibrary library)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WorkspaceStore.WriteAtomically(path, stream =>
            JsonSerializer.Serialize(stream, new Document(CurrentVersion, library)));
    }
}
