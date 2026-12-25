using System.Security.Cryptography;

namespace Blackjack.Application;

internal static class RunArchive
{
    internal const long MaterializationBudget = 256L << 20;
    private const int BlockSize = 4 << 20;
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    private static IEnumerable<string> Kinds(PlayerSchema player)
    {
        yield return "standard";
        var flags = player.Coverage.Flags;
        if (flags.HasFlag(CollectionFlags.Higher)) yield return "higherMoments";
        if (flags.HasFlag(CollectionFlags.Signs)) yield return "equalUnitSigns";
        if (flags.HasFlag(CollectionFlags.Actions)) yield return "actions";
        if (flags.HasFlag(CollectionFlags.Distribution)) yield return "jointHistogram";
    }

    private static int Width(ArchiveSchema schema) => schema.Columns.Sum(Columns.Width);

    private static void Validate(RunSummary summary)
    {
        var h = summary.Run;
        var c = h.Config;
        Require(summary.ArchiveId != Guid.Empty && h.RunId != Guid.Empty && h.JobId != Guid.Empty &&
            h.SampleId != Guid.Empty && h.CompletedAt.Offset == TimeSpan.Zero, "Invalid archive identity.");
        if (h.SpecVersion != 1) throw new NotSupportedException("Unsupported specification version.");
        Require(h.EngineVersion > 0 && h.RulesVersion > 0 && h.CountVersion > 0 && h.StrategyVersion > 0 &&
            h.GeneratorVersion > 0 && h.ShuffleVersion > 0 && h.TemplateVersion > 0, "Invalid producer versions.");
        Require(c.Decks is >= 1 and <= 8 && c.FixedRounds >= 0 && c.Cut >= 0 &&
            c.NaturalDenominator != 0 && c.NaturalNumerator != 0 && c.MaxHands > 0 &&
            c.Players.Count > 0 && c.Coverage.Count == h.Players.Length && h.Players.Length > 0 &&
            h.Scale > 0 && Enum.IsDefined(c.Insurance), "Invalid frozen configuration.");
        int depth = c.Decks * 52 - (c.FixedRounds == 0 ? c.Cut : 0);
        Require(c.Burns >= 0 && c.Burns < depth && c.Seats.Distinct().Count() == c.Seats.Count &&
            c.Seats.All(s => s.Player >= 0 && s.Player < c.Players.Count && s.Slot is 1 or 2) &&
            c.Seats.Count(s => s.Slot == 1) == c.Players.Count, "Invalid seats or stop.");
        var ids = new HashSet<Guid>();
        var indices = new HashSet<int>();
        for (int i = 0; i < h.Players.Length; ++i)
        {
            var p = h.Players[i];
            var v = p.Coverage;
            int columns = v.Flags.HasFlag(CollectionFlags.Higher) ? 14 : 5;
            Require(p.PlayerId != Guid.Empty && ids.Add(p.PlayerId) && indices.Add(v.Player) &&
                v.Player >= 0 && v.Player < c.Players.Count && v == c.Coverage[i] &&
                p.DepthLimit == depth && p.TwoSpots == c.Seats.Contains(new Seat(v.Player,2)) &&
                p.Precision is "exactTicks" or "normalizedBinary64" && p.WideMask >> columns == 0 &&
                (p.Precision == "exactTicks" || p.WideMask == 0) &&
                ((int)v.Flags & ~15) == 0 && Enum.IsDefined(v.Signal) && Enum.IsDefined(v.Rounding) &&
                (v.Signal == CountKey.None || c.Players[v.Player].Counting) &&
                v.Steps > 0 && v.Minimum <= v.Maximum && v.DepthWidth > 0 && v.DepthWidth <= c.Decks * 52 &&
                v.HistogramDepthFactor > 0 && v.HistogramDepthFactor <= 1 + (depth - 1) / v.DepthWidth &&
                v.HistogramCountWidth > 0 && v.HistogramCountWidth <= (long)v.Maximum - v.Minimum + 1 &&
                (v.Signal != CountKey.None || v.HistogramCountWidth == 1) &&
                (v.Signal != CountKey.Rounded || v.Steps == 1) &&
                (v.Flags.HasFlag(CollectionFlags.Distribution) ||
                    (v.HistogramDepthFactor == 1 && v.HistogramCountWidth == 1)),
                "Invalid player schema or coverage.");
        }
        var replay = summary.Replay;
        Require(replay.Length > 0 && h.Settings.WorkerCount > 0 && h.Settings.ShoesPerBatch > 0 &&
            h.Settings.ShoesPerBatch <= c.MaxShoes && h.Target.Count > 0 && Enum.IsDefined(h.Target.Kind),
            "Invalid run settings.");
        ulong shoes = 0, rounds = 0;
        for (int i = 0; i < replay.Length; i++)
        {
            var batch = replay[i];
            var b = batch.Identity;
            Require(b.Batch == (ulong)i && b.Seed == replay[0].Identity.Seed &&
                b.Stream < (1UL << 63) && b.Stream == checked(replay[0].Identity.Stream + b.Batch) &&
                b.Shoes > 0 && b.Shoes <= h.Settings.ShoesPerBatch &&
                (i == replay.Length - 1 || b.Shoes == h.Settings.ShoesPerBatch) &&
                batch.DealerRounds >= b.Shoes && batch.Opportunities.Count == ids.Count &&
                ids.All(id => batch.Opportunities.TryGetValue(id, out var n) && n >= batch.DealerRounds),
                "Invalid batch lineage or totals.");
            if (c.FixedRounds > 0) Require(batch.DealerRounds == checked(b.Shoes * (ulong)c.FixedRounds),
                "Fixed-round total mismatch.");
            Require(h.Target.Measure(shoes, rounds) < h.Target.Count, "Excess batch after target.");
            shoes = checked(shoes + b.Shoes);
            rounds = checked(rounds + batch.DealerRounds);
        }
        bool complete = h.Target.Measure(shoes, rounds) >= h.Target.Count;
        Require(shoes == h.Shoes && rounds == h.DealerRounds &&
            (h.Target.Kind != SimulationTargetKind.Shoes || shoes <= h.Target.Count) &&
            h.Reason == (complete ? "TargetReached" : "SavedEarly"), "Inconsistent completion totals.");
    }

    private static Dictionary<(Guid, string), ArchiveSchema> Schemas(RunSummary summary)
    {
        var schemas = new Dictionary<(Guid, string), ArchiveSchema>();
        foreach (var player in summary.Run.Players)
        foreach (var kind in Kinds(player))
            schemas.Add((player.PlayerId, kind),
                new(schemas.Count, kind, 1, player.Precision, Columns.Describe(player, kind)));
        return schemas;
    }

    private static IGrouping<ulong, BatchHeader>[] Groups(RunSummary summary) =>
        summary.Replay.GroupBy(batch => batch.Identity.Group).OrderBy(group => group.Key).ToArray();

    internal static void Write(string path, SavedRun run, CancellationToken token)
    {
        var data = run.Data.ToDictionary(player => (player.Batch, player.Data.Coverage.Player));
        var summary = run.Summary;
        Require(data.Count == checked(summary.Replay.Length * summary.Run.Players.Length), "Incomplete sample.");
        var players = summary.Run.Players.ToDictionary(player => player.PlayerId);
        var groups = summary.Replay.ToLookup(batch => batch.Identity.Group);
        Write(path, summary, ReadPartition, token);

        IEnumerable<StoredPlayer> ReadPartition(Guid playerId, ulong group)
        {
            foreach (var header in groups[group])
            {
                Require(data.TryGetValue((header.Identity.Batch, players[playerId].Coverage.Player), out var batch),
                    "Sample is missing a player batch.");
                yield return batch!;
            }
        }
    }

    internal static void Write(string path, RunSummary summary,
        Func<Guid, ulong, IEnumerable<StoredPlayer>> readPartition, CancellationToken token)
    {
        Validate(summary);
        var schemas = Schemas(summary);
        var prefix = new ArchiveManifest(summary.ArchiveId, 1, [summary.Run], summary.Replay,
            schemas.Values.ToArray(), [], []);
        long manifestBytes = Envelope.Measure(prefix, token);
        var groups = Groups(summary);
        var partitions = new List<Partition>();
        var blocks = new List<ArchiveBlock>();

        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Envelope.Begin(file);
        foreach (var player in summary.Run.Players)
        foreach (var group in groups)
        foreach (var kind in Kinds(player))
        {
            token.ThrowIfCancellationRequested();
            var address = new Address(summary.Run.RunId, player.PlayerId, group.Key, kind);
            var schema = schemas[(player.PlayerId, kind)];
            var members = ReadExpectedBatches(group, readPartition(player.PlayerId, group.Key), token);
            int part = 0;
            long rows = 0;
            int width = Width(schema);
            foreach (var bytes in Columns.Encode(player, kind, members, BlockSize))
            {
                token.ThrowIfCancellationRequested();
                int count = bytes.Length / width;
                var frame = Envelope.WriteFrame(file, bytes);
                AddMetadata(blocks, new(address, part, schema.Id, count,
                    frame.Offset, frame.StoredBytes, bytes.Length, frame.Digest));
                rows = checked(rows + count);
                part++;
            }
            AddMetadata(partitions, new(address, schema.Id, rows, part));
        }
        Envelope.Finish(file, prefix with { Partitions = partitions.ToArray(), Blocks = blocks.ToArray() }, token);
        file.Flush(true);

        void AddMetadata<T>(List<T> records, T record)
        {
            manifestBytes += Envelope.Measure(record, token) + (records.Count == 0 ? 0 : 1);
            Require(manifestBytes <= Envelope.MaxManifestBytes, "Archive manifest exceeds the format size limit.");
            records.Add(record);
        }
    }

    private static IEnumerable<StoredPlayer> ReadExpectedBatches(IEnumerable<BatchHeader> expected,
        IEnumerable<StoredPlayer> source, CancellationToken token)
    {
        using var batches = source.GetEnumerator();
        foreach (var header in expected)
        {
            token.ThrowIfCancellationRequested();
            Require(batches.MoveNext() && batches.Current.Batch == header.Identity.Batch,
                "Sample batches do not match partition lineage.");
            yield return batches.Current;
        }
        Require(!batches.MoveNext(), "Unexpected batch in partition.");
    }

    internal sealed class Reader : IDisposable
    {
        private readonly FileStream file;
        private readonly ArchiveManifest manifest;
        private readonly IGrouping<ulong, BatchHeader>[] groups;
        private readonly int[] starts;

        internal RunSummary Summary { get; }
        internal string ManifestDigest { get; }

        internal Reader(string path, CancellationToken token = default)
        {
            file = File.OpenRead(path);
            try
            {
                manifest = Envelope.Open(file, Envelope.MaxManifestBytes, out long end, out var digest, token);
                ManifestDigest = digest;
                Require(!manifest.Runs.Contains(null!) && !manifest.Replay.Contains(null!) &&
                    !manifest.Blocks.Contains(null!) && !manifest.Partitions.Contains(null!) &&
                    !manifest.Schemas.Contains(null!) && manifest.Runs.All(h => !h.Players.Contains(null!) &&
                        !h.Config.Players.Contains(null!) && !h.Config.Coverage.Contains(null!)), "Null manifest entry.");
                if (manifest.ManifestVersion != 1 || manifest.Runs.Length != 1)
                    throw new NotSupportedException("Expected one run in manifest v1.");
                Summary = new(manifest.ArchiveId, manifest.Runs[0], manifest.Replay);
                Validate(Summary);
                groups = Groups(Summary);
                starts = CheckDirectory(end, token);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        private int[] CheckDirectory(long end, CancellationToken token)
        {
            var schemas = Schemas(Summary);
            Require(manifest.Schemas.Length == schemas.Count, "Incorrect number of schemas.");
            foreach (var (expected, actual) in schemas.Values.Zip(manifest.Schemas))
                Require(actual.Id == expected.Id && actual.Kind == expected.Kind && actual.Version == 1 &&
                    actual.Precision == expected.Precision && actual.Columns.SequenceEqual(expected.Columns),
                    "Schema mismatch.");
            var offsets = new int[manifest.Partitions.Length + 1];
            long offset = Envelope.HeaderSize;
            int part = 0, block = 0;
            foreach (var player in Summary.Run.Players)
            foreach (var group in groups)
            foreach (var kind in Kinds(player))
            {
                token.ThrowIfCancellationRequested();
                var schema = schemas[(player.PlayerId, kind)];
                int width = Width(schema);
                Require(part < manifest.Partitions.Length, "Missing partition.");
                offsets[part] = block;
                var entry = manifest.Partitions[part++];
                var address = new Address(Summary.Run.RunId, player.PlayerId, group.Key, kind);
                Require(entry.Address == address && entry.SchemaId == schema.Id && entry.BlockCount >= 0,
                    "Partition does not match coverage.");
                long rows = 0;
                for (int i = 0; i < entry.BlockCount; i++)
                {
                    Require(block < manifest.Blocks.Length, "Missing directory entry.");
                    var frame = manifest.Blocks[block++];
                    Require(frame.Address == address && frame.PartIndex == i && frame.SchemaId == schema.Id &&
                        frame.Offset == offset && frame.RowCount > 0 &&
                        frame.StoredBytes is > 0 and <= Envelope.MaxStoredBytes &&
                        frame.DecodedBytes == (long)width * frame.RowCount && frame.DecodedBytes <= Envelope.MaxDecodedBytes &&
                        Envelope.IsDigest(frame.Digest), "Invalid frame directory.");
                    rows = checked(rows + frame.RowCount);
                    offset = checked(offset + frame.StoredBytes);
                }
                Require(rows == entry.Rows && (kind != "standard" || rows > 0), "Invalid partition totals.");
            }
            Require(part == manifest.Partitions.Length && block == manifest.Blocks.Length && offset == end,
                "Directory does not cover the payload exactly.");
            offsets[part] = block;
            return offsets;
        }

        private static bool Selected(Address address, Guid? playerId, ulong? group) =>
            (!playerId.HasValue || address.PlayerId == playerId) && (!group.HasValue || address.Group == group);

        internal SavedRun Materialize(Guid? playerId, ulong? group, CancellationToken token)
        {
            long bytes = 0;
            foreach (var block in manifest.Blocks)
            {
                if (!Selected(block.Address, playerId, group)) continue;
                bytes += block.DecodedBytes;
                if (bytes > MaterializationBudget)
                    throw new ArchiveReadLimitException("Selected results exceed the materialization budget. Use VisitAsync to read batches.");
            }
            return new(Summary, Read(playerId, group, token)
                .OrderBy(player => player.Batch).ThenBy(player => player.Data.Coverage.Player).ToArray());
        }

        internal IEnumerable<StoredPlayer> Read(Guid? playerId, ulong? group, CancellationToken token)
        {
            Require((playerId == null || Summary.Run.Players.Any(player => player.PlayerId == playerId)) &&
                (group == null || groups.Any(entry => entry.Key == group)),
                "Requested player or group is absent.");
            int partition = 0;
            foreach (var player in Summary.Run.Players)
            {
                var kinds = Kinds(player).ToArray();
                foreach (var entry in groups)
                {
                    int first = partition;
                    partition += kinds.Length;
                    if ((playerId != null && player.PlayerId != playerId) || (group != null && entry.Key != group))
                        continue;
                    IEnumerable<byte[]> Frames(string kind) => ReadFrames(first + Array.IndexOf(kinds, kind), token);
                    foreach (var batch in Columns.Decode(player, entry, Frames))
                    {
                        token.ThrowIfCancellationRequested();
                        yield return batch;
                    }
                }
            }
        }

        private IEnumerable<byte[]> ReadFrames(int partition, CancellationToken token)
        {
            for (int i = starts[partition]; i < starts[partition + 1]; i++)
            {
                token.ThrowIfCancellationRequested();
                yield return Envelope.ReadFrame(file, manifest.Blocks[i], Envelope.MaxStoredBytes + Envelope.MaxDecodedBytes);
            }
        }

        internal string ValidateAndHash(CancellationToken token)
        {
            foreach (var _ in Read(null, null, token)) { }
            return LogicalHash(token);
        }

        internal string LogicalHash(CancellationToken token)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var replay = Summary.Replay.Select(batch => batch with {
                Opportunities = batch.Opportunities.OrderBy(pair => pair.Key).ToDictionary()
            }).ToArray();
            Envelope.HashJson(hash, Summary with { ArchiveId = Guid.Empty, Replay = replay }, token);
            var players = Summary.Run.Players.ToDictionary(player => player.PlayerId);
            var canonical = new Partition[manifest.Partitions.Length];
            for (int i = 0; i < canonical.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var partition = manifest.Partitions[i];
                int maxRows = BlockSize / Width(manifest.Schemas[partition.SchemaId]);
                bool canonicalSize = true;
                for (int r = starts[i]; r < starts[i + 1]; r++)
                {
                    int rows = manifest.Blocks[r].RowCount;
                    if (rows > maxRows || (r < starts[i + 1] - 1 && rows != maxRows))
                        canonicalSize = false;
                }
                var player = players[partition.Address.PlayerId];
                int count = Columns.HashCanonicalFrames(player, partition.Address.Kind, ReadFrames(i, token),
                    BlockSize, canonicalSize, hash);
                canonical[i] = partition with { BlockCount = count };
            }
            Envelope.HashJson(hash, canonical, token);
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        public void Dispose() => file.Dispose();
    }
}

internal sealed class ArchiveReadLimitException(string message) : IOException(message);
