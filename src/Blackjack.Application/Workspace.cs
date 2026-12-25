using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Blackjack.Application;

public sealed record ComparePin
{
    internal const int CurrentAnalysisVersion = Pricing.Version;
    private readonly BetRamp ramp;

    public ComparePin(string Name, Guid RunId, Guid PlayerId, BetRamp Ramp, double HandsPerHour = 100)
    {
        this.Name = Name;
        this.RunId = RunId;
        this.PlayerId = PlayerId;
        ramp = CopyRamp(Ramp);
        this.HandsPerHour = HandsPerHour;
    }

    public string Name { get; init; }
    public Guid RunId { get; init; }
    public Guid PlayerId { get; init; }
    public BetRamp Ramp => CopyRamp(ramp);
    public double HandsPerHour { get; init; }
    public double Bankroll { get; init; } = 10_000;
    public double Goal { get; init; } = 20_000;
    public double Hours { get; init; } = 100;
    public double TargetRisk { get; init; } = 0.05;
    public int AnalysisVersion { get; init; } = CurrentAnalysisVersion;
    private IReadOnlyList<Guid> members=[];
    public IReadOnlyList<Guid> AdditionalRuns { get=>members; init=>members=Array.AsReadOnly(value.ToArray()); }

    internal static BetRamp CopyRamp(BetRamp value) => value with
    {
        X = value.X.ToArray(), Y = value.Y.ToArray(),
        Depth = value.Depth.Select(depth => depth with { X = depth.X.ToArray(), Y = depth.Y.ToArray() }).ToArray()
    };
}

public sealed record WorkspaceSnapshot
{
    internal const int CurrentVersion = 2;
    private SimulationConfig config = FreezeConfig(new());
    private BetRamp ramp = new(Enumerable.Repeat(10m, 41).ToArray(), Enumerable.Repeat(10m, 41).ToArray());
    private bool[] locked = new bool[41];
    private IReadOnlyList<ComparePin> pins = Array.Empty<ComparePin>();

    public int SchemaVersion { get; init; } = CurrentVersion;
    public Guid Id { get; init; }
    public string Name { get; init; } = "Untitled";
    public DateTimeOffset SavedAtUtc { get; init; }
    /// <summary>Editable game setup. Config holds the inputs it last resolved to.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public GameSetup? Setup { get; init; }
    public SimulationConfig Config { get => config; init => config = FreezeConfig(value); }
    public BetRamp Ramp { get => ComparePin.CopyRamp(ramp); init => ramp = ComparePin.CopyRamp(value); }
    public bool[] Locked { get => locked.ToArray(); init => locked = value.ToArray(); }
    public IReadOnlyList<ComparePin> Pins { get => pins; init => pins = Array.AsReadOnly(value.ToArray()); }
    public Guid? SelectedRunId { get; init; }
    public Guid? SelectedPlayerId { get; init; }
    public double Bankroll { get; init; } = 10_000;
    public double Goal { get; init; } = 20_000;
    public double Hours { get; init; } = 100;
    public double HandsPerHour { get; init; } = 100;
    public double TargetRisk { get; init; } = 0.05;
    public int? Workers { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool LowPriority { get; init; }
    public ulong? BatchSize { get; init; }
    public ulong Shoes { get; init; } = 100;
    public ulong Seed { get; init; } = 42;
    public ulong FirstStream { get; init; }
    private IReadOnlyList<Guid> members=[];
    public IReadOnlyList<Guid> AdditionalRuns { get=>members; init=>members=Array.AsReadOnly(value.ToArray()); }
    public OptimizationSettings Solver { get; init; } = new();
    public ImmutableList<SetupQueueEntry> Queue { get; init; } = [];
    /// <summary>Local analysis settings for published runs, separate from their simulation archives.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<Guid, TableBetLimits>? RunBetLimits { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<Guid, ImmutableList<string>>? RunPlayerNames { get; init; }

    internal static SimulationConfig FreezeConfig(SimulationConfig config) => config with
    {
        Players = Array.AsReadOnly(config.Players.ToArray()),
        Seats = Array.AsReadOnly(config.Seats.ToArray()),
        Coverage = Array.AsReadOnly(config.Coverage.ToArray())
    };
}

public sealed record WorkspaceInfo(Guid Id, string Name, DateTimeOffset SavedAtUtc);

public sealed class WorkspaceStore(string directory)
{
    private readonly string directory = Path.GetFullPath(directory);

    public IReadOnlyList<WorkspaceInfo> List()
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory, "*.bjworkspace")
            .Where(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out _))
            .Select(path =>
            {
                using var stream = Read(path);
                var info = JsonSerializer.Deserialize<WorkspaceInfo>(stream);
                if (info == null || $"{info.Id:D}.bjworkspace" != Path.GetFileName(path))
                    throw new InvalidDataException($"Workspace {path} has an invalid identity.");
                return info;
            })
            .OrderByDescending(saved => saved.SavedAtUtc).ThenBy(saved => saved.Id).ToArray();
    }

    public WorkspaceSnapshot Open(Guid id)
    {
        using var stream = Read(PathFor(id));
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty(nameof(WorkspaceSnapshot.SchemaVersion), out var version) ||
            version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var schemaVersion) || schemaVersion is not (1 or WorkspaceSnapshot.CurrentVersion))
            throw new NotSupportedException($"Workspace {id:D} uses an unsupported snapshot version.");

        var snapshot = schemaVersion == 1 ? Upgrade(document.RootElement) : document.Deserialize<WorkspaceSnapshot>();
        if (snapshot == null || snapshot.Id != id)
            throw new InvalidDataException($"Workspace {id:D} has an invalid identity.");
        return snapshot;
    }

    private sealed record LegacyQueueMetadata(string Name, ulong Seed, SimulationTarget Target);

    private static WorkspaceSnapshot Upgrade(JsonElement root)
    {
        var properties = JsonNode.Parse(root.GetRawText())!.AsObject();
        var scenarios = properties["Queue"]?.Deserialize<SimulationConfig[]>() ?? [];
        var metadata = properties["QueueMetadata"]?.Deserialize<LegacyQueueMetadata?[]>() ?? [];
        properties.Remove("Queue");
        properties.Remove("QueueMetadata");
        var snapshot = properties.Deserialize<WorkspaceSnapshot>()!;
        var fallback = snapshot.Setup?.Target ?? new(SimulationTargetKind.Shoes, snapshot.Shoes);
        var queue = scenarios.Select((config, index) =>
        {
            var saved = index < metadata.Length ? metadata[index] : null;
            var name = string.IsNullOrWhiteSpace(saved?.Name) ? $"Scenario {index + 1}" : saved.Name;
            var identity = Encoding.UTF8.GetBytes(FormattableString.Invariant($"{snapshot.Id:D}/{index}"));
            var id = new Guid(SHA256.HashData(identity).AsSpan(0, 16));
            return new SetupQueueEntry(id, name, config, saved?.Seed ?? snapshot.Seed, null, saved?.Target ?? fallback);
        });
        return snapshot with { SchemaVersion = WorkspaceSnapshot.CurrentVersion, Queue = queue.ToImmutableList() };
    }

    public WorkspaceSnapshot Save(WorkspaceSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Name);
        if (snapshot.SchemaVersion != WorkspaceSnapshot.CurrentVersion)
            throw new NotSupportedException("Unsupported workspace version.");

        var saved = snapshot with
        {
            Id = snapshot.Id == Guid.Empty ? Guid.NewGuid() : snapshot.Id,
            Name = snapshot.Name.Trim(),
            SavedAtUtc = DateTimeOffset.UtcNow
        };
        Directory.CreateDirectory(directory);
        WriteAtomically(PathFor(saved.Id), stream => JsonSerializer.Serialize(stream, saved));
        return saved;
    }

    public WorkspaceSnapshot SaveAs(WorkspaceSnapshot snapshot, string name)
        => Save(snapshot with { Id = Guid.Empty, Name = name });

    private string PathFor(Guid id) => Path.Combine(directory, $"{id:D}.bjworkspace");

    private static FileStream Read(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete);

    internal static void WriteAtomically(string path, Action<FileStream> write)
    {
        var stage = Path.Combine(Path.GetDirectoryName(path)!, $".blackjack-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            // Windows refuses to replace a file while anything has it open, such as a virus scanner.
            for (var attempt = 1; ; attempt++)
            {
                try { File.Move(stage, path, overwrite: true); break; }
                catch (Exception error) when (attempt < 10 && error is (IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            try { File.Delete(stage); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}

public sealed record CompareRow(ComparePin Pin, RunSummary? Summary, PriceResult? Price, string? Error);

public static class WorkspaceAnalysis
{
    public static CatalogRun? Match(SimulationConfig config, IEnumerable<CatalogRun> candidates,
        Guid? selectedRunId = null, Guid? playerId = null, BetRamp? ramp = null)
    {
        var known = candidates.ToArray();
        var playerIndex = config.Coverage.FirstOrDefault()?.Player;
        if (playerId is Guid id)
        {
            // Player GUIDs identify an archive's payload. Match the same configured player across runs.
            playerIndex = known.Where(entry => selectedRunId == null || entry.Summary.Run.RunId == selectedRunId)
                .SelectMany(entry => entry.Summary.Run.Players)
                .FirstOrDefault(player => player.PlayerId == id)?.Coverage.Player;
        }
        var required = config.Coverage.FirstOrDefault(coverage => coverage.Player == playerIndex);
        if (required == null) return null;

        return known.Where(entry => entry.State is ArchiveState.Verified or ArchiveState.Pending &&
                    CompatibleGame(config, entry.Summary.Run) &&
                    entry.Summary.Run.Players.Any(player => Covers(player.Coverage, required) &&
                        (ramp == null || Pricing.CoverageIssue(player, ramp) == null)))
            .OrderByDescending(entry => entry.Summary.Run.RunId == selectedRunId)
            .ThenByDescending(entry => entry.Summary.Run.DealerRounds)
            .ThenByDescending(entry => entry.Summary.Run.CompletedAt)
            .ThenBy(entry => entry.Summary.Run.RunId.ToString("D"), StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public static async Task<CompareRow> PricePinAsync(RunRepository repository, ComparePin pin,
        CancellationToken cancellationToken = default)
    {
        if (pin.AnalysisVersion != ComparePin.CurrentAnalysisVersion)
            return new(pin, null, null, $"Analysis version {pin.AnalysisVersion} is unavailable.");

        RunSummary? summary = null;
        try
        {
            var run = await CombinedSample.OpenAsync(repository,pin.RunId,pin.AdditionalRuns,cancellationToken)
                .ConfigureAwait(false);
            summary = run.Summary;
            var price = Pricing.Evaluate(run, pin.PlayerId, pin.Ramp, pin.HandsPerHour);
            return price.UnavailableReason is { } unavailable
                ? new(pin, summary, null, unavailable) : new(pin, summary, price, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or KeyNotFoundException or NotSupportedException or SqliteException or ArgumentException
            or InvalidOperationException or OverflowException or JsonException)
        {
            return new(pin, summary, null, $"Could not price player {pin.PlayerId:D} from run {pin.RunId:D}. {error.Message}");
        }
    }

    public static async Task ExportCsvAsync(RunRepository repository, IEnumerable<ComparePin> pins, string path,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<CompareRow>();
        foreach (var pin in pins.ToArray())
            rows.Add(await PricePinAsync(repository, pin, cancellationToken).ConfigureAwait(false));
        var shares = rows.Where(row => row.Summary != null).GroupBy(row => row.Summary!.Run.SampleId)
            .ToDictionary(group => group.Key, group => group.Count() > 1);

        cancellationToken.ThrowIfCancellationRequested();
        WorkspaceStore.WriteAtomically(Path.GetFullPath(path), stream =>
        {
            using var writer = new StreamWriter(stream, leaveOpen: true);
            writer.WriteLine("Name,Run ID,Player ID,Sample ID,Shared sample,Stop reason,Shoes,Dealer rounds,Analysis version," +
                "Count signal,Count rounding,Ramp X (-20 to +20),Ramp Y (-20 to +20),Depth ramps," +
                "Bankroll,Goal,Hours,Hands per hour,Target risk,Profit," +
                "Mean,Variance,Standard deviation,Edge,Hourly,Hourly SD,Average bet,Precision,Standard error," +
                "Uncertainty unavailable reason," +
                "Opportunities,Played,Hands,Additional runs,Error," +
                "Original hand SD,Hourly SE,Edge SE,Positive played fraction,Positive fraction SE,Comparative score SE");
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (pin, summary, price, error) = row;
                var run = summary?.Run;
                var ramp = pin.Ramp;
                writer.WriteLine(string.Join(",", new object?[]
                {
                    pin.Name, pin.RunId, pin.PlayerId, run?.SampleId, run == null ? null : shares[run.SampleId],
                    run?.Reason, run?.Shoes, run?.DealerRounds, pin.AnalysisVersion,
                    ramp.Signal, ramp.Rounding, RampCells(ramp.X), RampCells(ramp.Y),
                    ramp.Depth.Length == 0 ? null : JsonSerializer.Serialize(ramp.Depth),
                    pin.Bankroll, pin.Goal, pin.Hours, pin.HandsPerHour,
                    pin.TargetRisk, price?.Profit, price?.Mean, price?.Variance, price?.Sd, price?.Edge, price?.Hourly,
                    price?.HourlySd, price?.AverageBet, price?.Precision, price?.StandardError,
                    price?.UncertaintyUnavailableReason, price?.Opportunities, price?.Played,
                    price?.Hands, string.Join("|",pin.AdditionalRuns), error,
                    price?.HandSd, price?.HourlyStandardError, price?.EdgeStandardError,
                    price?.Signs?.PositiveFraction, price?.PositiveFractionStandardError, price?.ComparativeScoreStandardError
                }.Select(CsvCell)));
            }
        });
    }

    private static string RampCells(decimal[] amounts) => string.Join("|", amounts.Select(amount =>
        amount.ToString(CultureInfo.InvariantCulture)));

    private static string CsvCell(object? value)
    {
        if (value is double number && !double.IsFinite(number)) return "";
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        return text.IndexOfAny([',', '"', '\r', '\n']) < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
    }

    internal static bool CurrentGameVersions(RunHeader run) =>
        run.SpecVersion == 1 && run.EngineVersion == 1 && run.RulesVersion == 1 &&
        run.GeneratorVersion == 1 && run.ShuffleVersion == 1 && run.TemplateVersion == 1 &&
        run.CountVersion == 1 && run.StrategyVersion == 1;

    private static bool CompatibleGame(SimulationConfig proposed, RunHeader run)
    {
        var actual = run.Config;
        return CurrentGameVersions(run) &&
            run.Reason is "TargetReached" or "SavedEarly" && run.DealerRounds > 0 &&
            proposed.NaturalDenominator != 0 &&
            (ulong)proposed.NaturalNumerator * actual.NaturalDenominator ==
                (ulong)actual.NaturalNumerator * proposed.NaturalDenominator &&
            proposed.Players.SequenceEqual(actual.Players) && proposed.Seats.SequenceEqual(actual.Seats) &&
            proposed with
            {
                Cut = proposed.FixedRounds == 0 ? proposed.Cut : actual.Cut,
                NaturalNumerator = actual.NaturalNumerator, NaturalDenominator = actual.NaturalDenominator,
                MaxShoes = actual.MaxShoes, BudgetBytes = actual.BudgetBytes,
                Players = actual.Players, Seats = actual.Seats, Coverage = actual.Coverage
            } == actual;
    }

    private static bool Covers(Coverage actual, Coverage required) =>
        actual.Player == required.Player && (actual.Flags & required.Flags) == required.Flags &&
        actual.Signal == required.Signal && actual.Steps == required.Steps && actual.Rounding == required.Rounding &&
        actual.Minimum <= required.Minimum && actual.Maximum >= required.Maximum &&
        actual.DepthWidth > 0 && required.DepthWidth % actual.DepthWidth == 0 &&
        (!required.Flags.HasFlag(CollectionFlags.Distribution) ||
            actual.HistogramCountWidth == required.HistogramCountWidth &&
            actual.HistogramDepthFactor == required.HistogramDepthFactor);
}
