using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Blackjack.Application;

public enum ArchiveState { Pending, Verified, Missing, Invalid }

public sealed record RunQuery(Guid? RunId = null, Guid? PlayerId = null, int? Cut = null,
    int? FixedRounds = null, ulong? StatisticalGroupId = null, string? SpecificationId = null);

public sealed record CatalogRun(RunSummary Summary, string ArchivePath, ArchiveState State, string SpecificationId);
public sealed record ArchiveIssue(string ArchivePath, ArchiveState State, string Reason);
public sealed record RunRecovery(int Registered, IReadOnlyList<ArchiveIssue> Issues);

/// <summary>Stores immutable simulation archives and their disposable search index.</summary>
public sealed partial class RunRepository
{
    private const string ArchiveExtension = ".bjarchive";
    private const string StagePrefix = ".blackjack-stage-";
    private static readonly TimeSpan WriterLockTimeout = TimeSpan.FromSeconds(5);
    private readonly string directory;
    private readonly string connectionString;
    private readonly Action? afterRename;
    private readonly Action? beforeRename;
    private readonly object startupGate = new();
    private Task<RunRecovery>? startup;

    static RunRepository() => SQLitePCL.Batteries_V2.Init();

    public RunRepository(string directory, Action? afterRename = null, Action? beforeRename = null)
    {
        this.directory = Path.GetFullPath(directory);
        this.afterRename = afterRename;
        this.beforeRename = beforeRename;
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(this.directory, "catalog.sqlite3"), Pooling = false
        }.ToString();
    }

    public Task<RunSummary> PublishAsync(SavedRun run, CancellationToken cancellationToken = default)
        => InBackground(() => Publish(path => RunArchive.Write(path, run, cancellationToken), cancellationToken),
            cancellationToken);

    internal Task<RunSummary> SaveAsync(RunSummary summary,
        Func<Guid, ulong, IEnumerable<StoredPlayer>> readPartition, CancellationToken cancellationToken,
        Action? beginPublication)
        => InBackground(() => Publish(path => RunArchive.Write(path, summary, readPartition, cancellationToken),
            cancellationToken, beginPublication), cancellationToken);

    public Task<RunSummary> ImportAsync(string archivePath, CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(archivePath);
        return InBackground(() => Publish(path => CopyAndFlush(source, path, cancellationToken), cancellationToken),
            cancellationToken);
    }

    public Task<IReadOnlyList<CatalogRun>> FindAsync(RunQuery? query = null,
        CancellationToken cancellationToken = default)
        => InBackground<IReadOnlyList<CatalogRun>>(() =>
        {
            using var db = OpenDatabase();
            return Select(db, query ?? new(), reportPayloadFailures: true)
                .DistinctBy(entry => entry.RunId)
                .Select(entry => new CatalogRun(ReadStoredSummary(db, entry.ArchiveId),
                    Path.Combine(directory, entry.FileName), entry.State, entry.Specification)).ToArray();
        }, cancellationToken);

    public async Task<CatalogRun?> FindMatchAsync(SetupResolution resolution, Guid? selectedRunId = null,
        CancellationToken cancellationToken = default)
    {
        if (resolution.Config is not { } config) return null;
        var specification = SpecificationId(config, 1, 1, 1, 1, 1, 1, 1, 1);
        var candidates = await FindAsync(new(SpecificationId: specification), cancellationToken).ConfigureAwait(false);
        return SetupRun.FindMatch(resolution, candidates, selectedRunId);
    }

    internal Task<ulong[]> ReadStreamsAsync(CancellationToken token) => InBackground(() =>
    {
        using var db = OpenDatabase();
        using var command = Command(db, "SELECT summary FROM archives;");
        using var reader = command.ExecuteReader();
        var streams = new HashSet<ulong>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var summary = DeserializeSummary(reader.GetString(0));
            foreach (var batch in summary.Replay)
            {
                if (batch.Identity.Stream >= SetupStreams.Limit)
                    throw new InvalidDataException("A saved stream exceeds the generator limit.");
                streams.Add(batch.Identity.Stream);
            }
        }
        return streams.ToArray();
    }, token);

    internal Task<RunSummary?> FindQueueResultAsync(Guid id, CancellationToken token) => InBackground(() =>
    {
        using var db = OpenDatabase();
        var result = Find();
        if (result != null) return result;
        using var pending = Command(db, "SELECT file_name FROM intents WHERE job_id = $job;", ("$job", Id(id)));
        if (pending.ExecuteScalar() is not string file || !File.Exists(Path.Combine(directory, file))) return null;
        Maintain(false, token);
        return Find();

        RunSummary? Find()
        {
            using var command = Command(db, """
                SELECT summary FROM archives
                WHERE json_extract(summary, '$.Run.JobId') = $job LIMIT 1;
                """, ("$job", Id(id)));
            return command.ExecuteScalar() is string summary ? DeserializeSummary(summary) : null;
        }
    }, token);

    public Task<SavedRun> OpenAsync(Guid runId, Guid? playerId = null, ulong? statisticalGroupId = null,
        CancellationToken cancellationToken = default)
        => InBackground(() => Open(new(runId, playerId, StatisticalGroupId: statisticalGroupId),
            reader => reader.Materialize(playerId, statisticalGroupId, cancellationToken),
            cancellationToken, externalConsumer: false), cancellationToken);

    /// <summary>Read selected player batches without materializing the selected result.</summary>
    /// <remarks>Consume batches inside the callback. Batches are ordered by player in the summary,
    /// then statistical group and batch ID. Enumerate sequentially. The repository validates all
    /// selected data before returning, even when the callback reads only a prefix.</remarks>
    public Task<T> VisitAsync<T>(Guid runId, Guid? playerId, ulong? group,
        Func<RunSummary, IEnumerable<StoredPlayer>, T> consume, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consume);
        return InBackground(() => Open(new(runId, playerId, StatisticalGroupId: group),
            reader => Visit(reader, playerId, group, consume, cancellationToken), cancellationToken,
            externalConsumer: true), cancellationToken);
    }

    public Task<RunRecovery> RecoverAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => Maintain(false, cancellationToken), cancellationToken);

    public Task<RunRecovery> RebuildAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => Maintain(true, cancellationToken), cancellationToken);

    private Task<T> InBackground<T>(Func<T> operation, CancellationToken token) => Task.Run(async () =>
    {
        Task<RunRecovery> initialization;
        lock (startupGate)
        {
            // A busy folder is temporary. Other callers may still need a shared recovery if this caller cancels.
            if (startup == null || startup.Exception?.InnerException is TimeoutException)
                startup = Task.Run(() => Maintain(false, CancellationToken.None));
            initialization = startup;
        }
        await initialization.WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return operation();
    }, token);

    private RunSummary Publish(Action<string> stage, CancellationToken token, Action? beginPublication = null)
    {
        using var writer = AcquireWriter(token);
        using var db = OpenDatabase();
        var stagedPath = Path.Combine(directory, $"{StagePrefix}{Guid.NewGuid():N}.tmp");
        try
        {
            stage(stagedPath);
            Entry candidate;
            string logicalHash;
            using (var reader = new RunArchive.Reader(stagedPath, token))
            {
                candidate = Inspect(reader, stagedPath);
                logicalHash = reader.ValidateAndHash(token);
            }
            token.ThrowIfCancellationRequested();
            var archiveId = candidate.Summary.ArchiveId;
            var existing = Select(db, new(), archiveId: archiveId).SingleOrDefault();
            if (existing != null) RequireSameArchive(existing, candidate);
            CompareIdentities(db, candidate, logicalHash, token);
            var canonicalName = archiveId.ToString("D") + ArchiveExtension;
            foreach (var name in new[] { existing?.FileName, canonicalName }.OfType<string>().Distinct())
            {
                var path = Path.Combine(directory, name);
                var inspected = TryInspect(path, token);
                if (inspected?.Summary.ArchiveId != archiveId)
                    continue;
                RequireSameArchive(candidate, inspected);
                if (TryValidate(path, token))
                {
                    token.ThrowIfCancellationRequested();
                    beginPublication?.Invoke();
                    Register(db, inspected, logicalHash);
                    return inspected.Summary;
                }
            }

            var finalName = File.Exists(Path.Combine(directory, canonicalName))
                ? $"{archiveId:D}-{Guid.NewGuid():N}{ArchiveExtension}" : canonicalName;
            var finalPath = Path.Combine(directory, finalName);
            beforeRename?.Invoke();
            token.ThrowIfCancellationRequested();
            beginPublication?.Invoke();
            Execute(db, null, """
                INSERT INTO intents (archive_id, job_id, file_name) VALUES ($archive, $job, $file)
                ON CONFLICT(archive_id) DO UPDATE SET job_id = excluded.job_id, file_name = excluded.file_name;
                """, ("$archive", Id(archiveId)), ("$job", Id(candidate.Summary.Run.JobId)), ("$file", finalName));
            if (beginPublication == null) token.ThrowIfCancellationRequested();
            MoveWithoutReplacement(stagedPath, finalPath);
            if (!OperatingSystem.IsWindows())
                SyncDirectory(directory);
            afterRename?.Invoke();
            Register(db, candidate with { FileName = finalName }, logicalHash);
            return candidate.Summary;
        }
        finally
        {
            TryDeleteStage(stagedPath);
        }
    }

    private T Open<T>(RunQuery query, Func<RunArchive.Reader, T> read, CancellationToken token, bool externalConsumer)
    {
        using var db = OpenDatabase();
        var entries = Select(db, query);
        if (entries.Count == 0)
            throw new KeyNotFoundException($"No saved run matches {query.RunId:D} and the requested coverage.");

        Exception? failure = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, entry.FileName);
            RunArchive.Reader reader;
            try
            {
                reader = OpenSameArchive(path, entry, token);
            }
            catch (Exception error) when (IsArchiveError(error))
            {
                failure = error;
                SetState(db, entry, FailureState(error));
                continue;
            }
            using (reader)
            {
                try
                {
                    var result = read(reader);
                    token.ThrowIfCancellationRequested();
                    if (query.PlayerId == null && query.StatisticalGroupId == null &&
                        (entry.State != ArchiveState.Verified || entry.LogicalHash == null))
                        SetVerified(db, entry, reader.LogicalHash(token));
                    else
                        ClearPayloadFailures(db, entry, query);
                    return result;
                }
                catch (ConsumerException error)
                {
                    ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
                    throw;
                }
                catch (Exception error) when (IsArchiveError(error))
                {
                    failure = error;
                    if (FailureState(error) == ArchiveState.Missing)
                        SetState(db, entry, ArchiveState.Missing);
                    else
                        Execute(db, null, "INSERT OR IGNORE INTO payload_failures VALUES ($archive, $player, $group);",
                            ("$archive", Id(entry.ArchiveId)), ("$player", query.PlayerId?.ToString("D") ?? ""),
                            ("$group", query.StatisticalGroupId?.ToString(CultureInfo.InvariantCulture) ?? ""));
                    if (externalConsumer)
                        break;
                }
            }
        }
        throw new InvalidDataException($"The archive for run {query.RunId:D} is unavailable.", failure);
    }

    private static T Visit<T>(RunArchive.Reader reader, Guid? playerId, ulong? group,
        Func<RunSummary, IEnumerable<StoredPlayer>, T> consume, CancellationToken token)
    {
        Exception? readError = null;
        bool complete = false;
        T result;
        try { result = consume(reader.Summary, Read()); }
        catch (Exception error) when (error != readError) { throw new ConsumerException(error); }
        if (readError != null)
            ExceptionDispatchInfo.Capture(readError).Throw();
        if (!complete)
            foreach (var _ in reader.Read(playerId, group, token)) { }
        return result;

        IEnumerable<StoredPlayer> Read()
        {
            using var batches = reader.Read(playerId, group, token).GetEnumerator();
            while (true)
            {
                bool next;
                try { next = batches.MoveNext(); }
                catch (Exception error)
                {
                    readError = error;
                    throw;
                }
                if (!next)
                {
                    complete = true;
                    yield break;
                }
                yield return batches.Current;
            }
        }
    }

    private sealed class ConsumerException(Exception error) : Exception("The archive visitor failed.", error);
    private RunRecovery Maintain(bool rebuild, CancellationToken token)
    {
        using var writer = AcquireWriter(token);
        using var db = OpenDatabase();
        EnsureSchema(db);
        UpdateSpecificationIndex(db, token);
        foreach (var path in Directory.EnumerateFiles(directory, StagePrefix + "*.tmp"))
            TryDeleteStage(path);
        RemoveAbandonedCollectionFiles();

        var issues = new List<ArchiveIssue>();
        var indexed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var existing in Select(db, new()))
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(directory, existing.FileName);
            try
            {
                using var archiveReader = OpenSameArchive(path, existing, token);
                indexed.Add(existing.FileName);
                if (rebuild) Register(db, Inspect(archiveReader, path), null);
                else if (existing.State is ArchiveState.Missing or ArchiveState.Invalid)
                    SetState(db, existing, ArchiveState.Pending);
            }
            catch (Exception error) when (IsArchiveError(error))
            {
                var state = FailureState(error);
                SetState(db, existing, state);
                issues.Add(new(path, state, error.Message));
            }
        }

        var registered = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*" + ArchiveExtension))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (indexed.Contains(name))
                continue;
            try
            {
                using var archiveReader = new RunArchive.Reader(path, token);
                var candidate = Inspect(archiveReader, path);
                var archive = Id(candidate.Summary.ArchiveId);
                var existing = Select(db, new(), archiveId: candidate.Summary.ArchiveId).SingleOrDefault();
                if (existing != null)
                {
                    RequireSameArchive(existing, candidate);
                    if (indexed.Contains(existing.FileName))
                        continue;
                }
                using var intent = Command(db, "SELECT job_id FROM intents WHERE archive_id = $archive;", ("$archive", archive));
                var job = intent.ExecuteScalar() as string;
                if (job != null && job != Id(candidate.Summary.Run.JobId))
                    throw new InvalidDataException("The archive has a different job ID from its publication intent.");
                var sharedRun = Select(db, new(candidate.Summary.Run.RunId))
                    .Any(entry => entry.ArchiveId != candidate.Summary.ArchiveId);
                var hash = !rebuild || job != null || sharedRun
                    ? archiveReader.ValidateAndHash(token) : null;
                if (hash != null)
                    CompareIdentities(db, candidate, hash, token);
                token.ThrowIfCancellationRequested();
                Register(db, candidate, hash);
                indexed.Add(name);
                registered++;
            }
            catch (Exception error) when (IsArchiveError(error))
            {
                issues.Add(new(path, FailureState(error), error.Message));
            }
            catch (ArchiveReadLimitException error)
            {
                issues.Add(new(path, ArchiveState.Pending, error.Message));
            }
        }

        using var pending = Command(db, "SELECT archive_id, file_name FROM intents;");
        using var reader = pending.ExecuteReader();
        var abandoned = new List<string>();
        while (reader.Read())
            if (!File.Exists(Path.Combine(directory, reader.GetString(1))))
                abandoned.Add(reader.GetString(0));
        reader.Close();
        foreach (var archive in abandoned)
            Execute(db, null, "DELETE FROM intents WHERE archive_id = $archive;", ("$archive", archive));
        return new(registered, issues);
    }

    private void CompareIdentities(SqliteConnection db, Entry candidate, string logicalHash, CancellationToken token)
    {
        foreach (var existing in Select(db, new(candidate.Summary.Run.RunId)))
        {
            if (existing.ArchiveId == candidate.Summary.ArchiveId)
            {
                RequireSameArchive(existing, candidate);
                continue;
            }
            var hash = existing.LogicalHash;
            if (hash == null)
            {
                var path = Path.Combine(directory, existing.FileName);
                using var reader = OpenSameArchive(path, existing, token);
                hash = reader.ValidateAndHash(token);
            }
            if (hash != logicalHash)
                throw new InvalidDataException($"Conflicting data claims run ID {candidate.Summary.Run.RunId:D}.");
        }
    }

    private static Entry Inspect(RunArchive.Reader reader, string path)
    {
        // A verified manifest commits to the exact bytes of each contiguous payload frame.
        return new(reader.Summary, Path.GetFileName(path), reader.ManifestDigest, SpecificationId(reader.Summary.Run));
    }

    private static Entry? TryInspect(string path, CancellationToken token)
    {
        try
        {
            using var reader = new RunArchive.Reader(path, token);
            return Inspect(reader, path);
        }
        catch (Exception error) when (IsArchiveError(error)) { return null; }
    }

    private static bool TryValidate(string path, CancellationToken token)
    {
        try
        {
            using var reader = new RunArchive.Reader(path, token);
            foreach (var _ in reader.Read(null, null, token)) { }
            return true;
        }
        catch (Exception error) when (IsArchiveError(error)) { return false; }
    }

    private static RunArchive.Reader OpenSameArchive(string path, IndexEntry expected, CancellationToken token)
    {
        var reader = new RunArchive.Reader(path, token);
        try
        {
            RequireSameArchive(expected.ArchiveId, expected.ManifestDigest, reader.Summary.ArchiveId, reader.ManifestDigest);
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private static void RequireSameArchive(IndexEntry expected, Entry actual) =>
        RequireSameArchive(expected.ArchiveId, expected.ManifestDigest, actual.Summary.ArchiveId, actual.ManifestDigest);

    private static void RequireSameArchive(Entry expected, Entry actual) =>
        RequireSameArchive(expected.Summary.ArchiveId, expected.ManifestDigest, actual.Summary.ArchiveId, actual.ManifestDigest);

    private static void RequireSameArchive(Guid expected, string expectedDigest, Guid actual, string actualDigest)
    {
        if (expected != actual || expectedDigest != actualDigest)
            throw new InvalidDataException($"Archive ID {expected:D} refers to different bytes.");
    }

    private static ArchiveState FailureState(Exception error)
        => error is FileNotFoundException or DirectoryNotFoundException ? ArchiveState.Missing : ArchiveState.Invalid;

    private static bool IsArchiveError(Exception error)
        => error is not ArchiveReadLimitException && (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or NotSupportedException or OverflowException);

    private static string Id(Guid id) => id.ToString("D");

    internal static string SpecificationId(RunHeader run) => SpecificationId(run.Config, run.SpecVersion,
        run.RulesVersion, run.TemplateVersion, run.CountVersion, run.StrategyVersion, run.EngineVersion,
        run.GeneratorVersion, run.ShuffleVersion);

    private static string SpecificationId(SimulationConfig inputs, int SpecVersion, int RulesVersion,
        int TemplateVersion, int CountVersion, int StrategyVersion, int EngineVersion, int GeneratorVersion,
        int ShuffleVersion)
    {
        uint numerator = inputs.NaturalNumerator, denominator = inputs.NaturalDenominator;
        uint divisor = denominator;
        for (uint remainder = numerator; remainder != 0;)
            (divisor, remainder) = (remainder, divisor % remainder);
        var config = inputs with
        {
            Cut = inputs.FixedRounds == 0 ? inputs.Cut : 0,
            MaxShoes = 0, BudgetBytes = 0, Coverage = [],
            NaturalNumerator = divisor == 0 ? numerator : numerator / divisor,
            NaturalDenominator = divisor == 0 ? denominator : denominator / divisor
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            config, SpecVersion, RulesVersion, TemplateVersion, CountVersion, StrategyVersion,
            EngineVersion, GeneratorVersion, ShuffleVersion
        })));
    }

    private static void UpdateSpecificationIndex(SqliteConnection db, CancellationToken token)
    {
        using var version = Command(db, "PRAGMA user_version;");
        if ((long)version.ExecuteScalar()! >= 1) return;

        using var tx = db.BeginTransaction();
        var updates = new List<(string Archive, string Specification)>();
        using (var read = Command(db, "SELECT archive_id, summary, specification FROM archives;"))
        {
            read.Transaction = tx;
            using var rows = read.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var specification = SpecificationId(DeserializeSummary(rows.GetString(1)).Run);
                if (specification != rows.GetString(2))
                    updates.Add((rows.GetString(0), specification));
            }
        }
        foreach (var (archive, specification) in updates)
            Execute(db, tx, "UPDATE archives SET specification = $spec WHERE archive_id = $archive;",
                ("$spec", specification), ("$archive", archive));
        Execute(db, tx, "PRAGMA user_version = 1;");
        tx.Commit();
    }

    private sealed record Entry(RunSummary Summary, string FileName, string ManifestDigest, string Specification);

    private sealed record IndexEntry(Guid ArchiveId, Guid RunId, string FileName, string ManifestDigest,
        string? LogicalHash, ArchiveState State, string Specification);

    private SqliteConnection OpenDatabase()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            Execute(db, null, "PRAGMA foreign_keys = ON; PRAGMA synchronous = FULL;");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private static void EnsureSchema(SqliteConnection db) => Execute(db, null, """
        CREATE TABLE IF NOT EXISTS archives (
            archive_id TEXT PRIMARY KEY, run_id TEXT NOT NULL, file_name TEXT NOT NULL,
            manifest_digest TEXT NOT NULL, logical_hash TEXT, state INTEGER NOT NULL, summary TEXT NOT NULL,
            specification TEXT NOT NULL, cut INTEGER, fixed_rounds INTEGER, completed_at TEXT NOT NULL,
            shoes TEXT NOT NULL, dealer_rounds TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS archives_run ON archives(run_id);
        CREATE INDEX IF NOT EXISTS archives_spec ON archives(specification);
        CREATE INDEX IF NOT EXISTS archives_cut ON archives(cut);
        CREATE INDEX IF NOT EXISTS archives_rounds ON archives(fixed_rounds);
        CREATE TABLE IF NOT EXISTS players (
            archive_id TEXT NOT NULL REFERENCES archives(archive_id), player_id TEXT NOT NULL,
            coverage INTEGER NOT NULL, PRIMARY KEY(player_id, archive_id)
        );
        CREATE TABLE IF NOT EXISTS groups (
            archive_id TEXT NOT NULL REFERENCES archives(archive_id), group_id TEXT NOT NULL,
            PRIMARY KEY(group_id, archive_id)
        );
        CREATE TABLE IF NOT EXISTS intents (
            archive_id TEXT PRIMARY KEY, job_id TEXT NOT NULL, file_name TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS payload_failures (
            archive_id TEXT NOT NULL REFERENCES archives(archive_id), player_id TEXT NOT NULL, group_id TEXT NOT NULL,
            PRIMARY KEY(archive_id, player_id, group_id)
        );
        """);

    private static void Register(SqliteConnection db, Entry entry, string? logicalHash)
    {
        var run = entry.Summary.Run;
        var archive = Id(entry.Summary.ArchiveId);
        var config = run.Config;
        using var tx = db.BeginTransaction();
        Execute(db, tx, """
            INSERT INTO archives VALUES ($archive, $run, $file, $digest, $hash, $state, $summary,
                $spec, $cut, $rounds, $completed, $shoes, $dealerRounds)
            ON CONFLICT(archive_id) DO UPDATE SET file_name = excluded.file_name,
                logical_hash = COALESCE(excluded.logical_hash, archives.logical_hash), state = excluded.state,
                summary = excluded.summary, specification = excluded.specification,
                cut = excluded.cut, fixed_rounds = excluded.fixed_rounds;
            """,
            ("$archive", archive), ("$run", Id(run.RunId)), ("$file", entry.FileName),
            ("$digest", entry.ManifestDigest), ("$hash", logicalHash),
            ("$state", (int)(logicalHash == null ? ArchiveState.Pending : ArchiveState.Verified)),
            ("$summary", JsonSerializer.Serialize(entry.Summary)), ("$spec", entry.Specification),
            ("$cut", config.FixedRounds == 0 ? config.Cut : null), ("$rounds", config.FixedRounds == 0 ? null : config.FixedRounds),
            ("$completed", run.CompletedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            ("$shoes", run.Shoes.ToString(CultureInfo.InvariantCulture)),
            ("$dealerRounds", run.DealerRounds.ToString(CultureInfo.InvariantCulture)));
        Execute(db, tx, "DELETE FROM players WHERE archive_id = $archive;", ("$archive", archive));
        Execute(db, tx, "DELETE FROM groups WHERE archive_id = $archive;", ("$archive", archive));
        foreach (var player in run.Players)
            Execute(db, tx, "INSERT OR IGNORE INTO players VALUES ($archive, $player, $coverage);",
                ("$archive", archive), ("$player", Id(player.PlayerId)), ("$coverage", (int)player.Coverage.Flags));
        foreach (var group in entry.Summary.Replay.Select(batch => batch.Identity.Group).Distinct())
            Execute(db, tx, "INSERT OR IGNORE INTO groups VALUES ($archive, $group);",
                ("$archive", archive), ("$group", group.ToString(CultureInfo.InvariantCulture)));
        Execute(db, tx, "DELETE FROM intents WHERE archive_id = $archive;", ("$archive", archive));
        if (logicalHash != null)
            Execute(db, tx, "DELETE FROM payload_failures WHERE archive_id = $archive;", ("$archive", archive));
        tx.Commit();
    }

    private static List<IndexEntry> Select(SqliteConnection db, RunQuery query, bool reportPayloadFailures = false,
        Guid? archiveId = null)
    {
        var specificationFilter = query.SpecificationId == null ? "1" : "a.specification = $spec";
        using var cmd = Command(db, $$"""
            SELECT a.archive_id, a.run_id, a.file_name, a.manifest_digest, a.logical_hash,
                CASE WHEN $report = 1 AND a.state IN (0, 1) AND EXISTS (
                    SELECT 1 FROM payload_failures f WHERE f.archive_id = a.archive_id
                        AND ($player IS NULL OR $player = f.player_id)
                        AND ($group IS NULL OR $group = f.group_id)
                ) THEN 3 ELSE a.state END AS availability, a.specification
            FROM archives a
            WHERE ($archive IS NULL OR $archive = a.archive_id)
                AND ($run IS NULL OR $run = a.run_id)
                AND ($cut IS NULL OR $cut = a.cut)
                AND ($rounds IS NULL OR $rounds = a.fixed_rounds)
                AND {{specificationFilter}}
                AND ($player IS NULL OR EXISTS (SELECT 1 FROM players p
                    WHERE p.archive_id = a.archive_id AND p.player_id = $player))
                AND ($group IS NULL OR EXISTS (SELECT 1 FROM groups g
                    WHERE g.archive_id = a.archive_id AND g.group_id = $group))
            ORDER BY a.completed_at DESC, CASE availability WHEN 1 THEN 0 WHEN 0 THEN 1 ELSE availability END, a.rowid;
            """, ("$archive", archiveId?.ToString("D")), ("$run", query.RunId?.ToString("D")),
            ("$cut", query.Cut), ("$rounds", query.FixedRounds),
            ("$spec", query.SpecificationId), ("$player", query.PlayerId?.ToString("D")),
            ("$group", query.StatisticalGroupId?.ToString(CultureInfo.InvariantCulture)),
            ("$report", reportPayloadFailures ? 1 : 0));
        using var reader = cmd.ExecuteReader();
        var entries = new List<IndexEntry>();
        while (reader.Read())
            entries.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), reader.GetString(2),
                reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                (ArchiveState)reader.GetInt32(5), reader.GetString(6)));
        return entries;
    }

    private static RunSummary ReadStoredSummary(SqliteConnection db, Guid archiveId)
    {
        using var command = Command(db, "SELECT summary FROM archives WHERE archive_id = $archive;",
            ("$archive", Id(archiveId)));
        return DeserializeSummary(command.ExecuteScalar() as string);
    }

    private static RunSummary DeserializeSummary(string? json)
        => json == null ? throw new InvalidDataException("Missing run catalog metadata.") :
            JsonSerializer.Deserialize<RunSummary>(json) ?? throw new InvalidDataException("Missing run catalog metadata.");
    private static void SetState(SqliteConnection db, IndexEntry entry, ArchiveState state)
    {
        if (entry.State != state)
            Execute(db, null, "UPDATE archives SET state = $state WHERE archive_id = $archive AND file_name = $file;",
                ("$state", (int)state), ("$archive", Id(entry.ArchiveId)), ("$file", entry.FileName));
    }

    private static void SetVerified(SqliteConnection db, IndexEntry entry, string logicalHash)
    {
        using var tx = db.BeginTransaction();
        Execute(db, tx, """
            UPDATE archives SET state = $state, logical_hash = $hash WHERE archive_id = $archive AND file_name = $file;
            """, ("$state", (int)ArchiveState.Verified), ("$hash", logicalHash),
            ("$archive", Id(entry.ArchiveId)), ("$file", entry.FileName));
        ClearPayloadFailures(db, entry, new(), tx);
        tx.Commit();
    }

    private static void ClearPayloadFailures(SqliteConnection db, IndexEntry entry, RunQuery query, SqliteTransaction? tx = null)
        => Execute(db, tx, """
            DELETE FROM payload_failures WHERE archive_id = $archive
                AND ($player IS NULL OR player_id = $player) AND ($group IS NULL OR group_id = $group);
            """, ("$archive", Id(entry.ArchiveId)), ("$player", query.PlayerId?.ToString("D")),
            ("$group", query.StatisticalGroupId?.ToString(CultureInfo.InvariantCulture)));

    private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(db, sql, parameters);
        command.Transaction = tx;
        command.ExecuteNonQuery();
    }

    private FileStream AcquireWriter(CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ".blackjack-writer.lock");
        var wait = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 32 or 33)
            {
                if (wait.Elapsed >= WriterLockTimeout)
                    throw new TimeoutException($"The run storage folder is busy. Wait for the other save to finish or " +
                        $"close the other application using this folder, then try again. Folder: {directory}");
                token.WaitHandle.WaitOne(25);
            }
        }
    }

    private static void CopyAndFlush(string source, string destination, CancellationToken token)
    {
        using var input = File.OpenRead(source);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyToAsync(output, token).GetAwaiter().GetResult();
        output.Flush(flushToDisk: true);
    }

    private static void TryDeleteStage(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void MoveWithoutReplacement(string source, string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.Move(source, destination, overwrite: false);
            return;
        }
        const uint writeThrough = 8;
        if (MoveFileEx(source, destination, writeThrough) == 0)
            throw new IOException($"Could not publish archive to {destination}.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    private static void SyncDirectory(string path)
    {
        var handle = OpenDirectory(path, 0);
        if (handle < 0)
            throw new IOException("Could not open publication directory for synchronization.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        try
        {
            if (Sync(handle) != 0 && Marshal.GetLastPInvokeError() is not (22 or 45 or 95))
                throw new IOException("Could not synchronize publication directory.",
                    new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        finally { Close(handle); }
    }

    [LibraryImport("kernel32", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int MoveFileEx(string existing, string destination, uint flags);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenDirectory(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int Sync(int handle);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int handle);
}
