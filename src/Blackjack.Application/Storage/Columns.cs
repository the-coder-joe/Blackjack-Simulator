using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Blackjack.Application;

internal static class Columns
{
    private const string Standard = "standard";
    private const string Higher = "higherMoments";
    private const string Signs = "equalUnitSigns";
    private const string Actions = "actions";
    private const string Histogram = "jointHistogram";
    private const string Legacy = "normalizedBinary64";
    private const int MaxFrameBytes = 16 << 20;

    private static readonly ArchiveColumn[] BaseKey =
        [new("batchId", "u64"), new("hasCount", "u8"), new("countKey", "i64"),
         new("dealtBeforeRound", "u32"), new("activity", "u8")];
    private static readonly ArchiveColumn[] Counts =
        [new("rounds", "u64"), new("originalHands", "u64"), new("splitHands", "u64")];
    private static readonly (string Name, int A, int B)[] Moments =
        [("x", 1, 0), ("y", 0, 1), ("x2", 2, 0), ("y2", 0, 2), ("xy", 1, 1),
         ("x3", 3, 0), ("x2y", 2, 1), ("xy2", 1, 2), ("y3", 0, 3),
         ("x4", 4, 0), ("x3y", 3, 1), ("x2y2", 2, 2), ("xy3", 1, 3), ("y4", 0, 4)];

    internal static ArchiveColumn[] Describe(PlayerSchema player, string kind)
    {
        Require(player.Precision is "exactTicks" or Legacy, "Unsupported moment precision.");
        ArchiveColumn[] DescribeMoments(int first, int last) => Enumerable.Range(first, last - first)
            .Select(i => new ArchiveColumn(Moments[i].Name,
                player.Precision == Legacy ? "f64" : (player.WideMask & (1u << i)) == 0 ? "i64" : "i128",
                Moments[i].A, Moments[i].B)).ToArray();

        return kind switch
        {
            Standard => [.. BaseKey, .. Counts, .. DescribeMoments(0, 5)],
            Higher => [.. BaseKey, .. DescribeMoments(5, 14)],
            Signs => [.. BaseKey, new("negative", "u64"), new("zero", "u64"), new("positive", "u64")],
            Actions => [.. BaseKey, new("hit", "u64"), new("stand", "u64"), new("double", "u64"),
                        new("split", "u64"), new("surrender", "u64"), new("insurance", "u64")],
            Histogram => [new("batchId", "u64"), new("hasCount", "u8"), new("countBand", "u32"),
                          new("depthBand", "u32"), new("activity", "u8"), new("xTicks", "i64"),
                          new("yTicks", "i64"), new("frequency", "u64")],
            _ => throw new InvalidDataException($"Unknown column family '{kind}'.")
        };
    }

    internal static int Width(ArchiveColumn column) => column.Type switch
    {
        "u8" => 1, "u32" => 4, "i64" or "u64" or "f64" => 8, "i128" => 16,
        _ => throw new InvalidDataException("Unsupported column type.")
    };

    internal static IEnumerable<byte[]> Encode(PlayerSchema player, string kind,
        IEnumerable<StoredPlayer> batches, int maxDecodedBytes)
    {
        Require(Enabled(player, kind), "Cannot write a disabled column family.");
        Require(maxDecodedBytes is > 0 and <= MaxFrameBytes, "Invalid decoded frame size limit.");
        var layout = new ColumnLayout(Describe(player, kind));
        return kind == Histogram
            ? Chunk(HistogramRows(player, CheckedBatches()), layout, maxDecodedBytes, WriteHistogram)
            : Chunk(BaseRows(CheckedBatches(), kind), layout, maxDecodedBytes,
                (frame, index, input) => WriteBase(player, kind, frame, index, input));

        IEnumerable<StoredPlayer> CheckedBatches()
        {
            ulong? previous = null;
            foreach (var batch in batches)
            {
                Require(previous is null || previous.Value < batch.Batch, "Unsorted or duplicate player batch.");
                Require(batch.Data.Coverage == player.Coverage && batch.Data.WideMask == player.WideMask,
                    "Player coverage differs from the archive schema.");
                Require(player.Precision == Legacy
                    ? batch.Legacy?.Length == batch.Data.Rows.Length
                    : batch.Legacy is null, "Moment precision differs from the archive schema.");
                Require(Enabled(player, Histogram) || batch.Data.Histogram.Length == 0,
                    "Histogram data supplied outside its coverage.");
                previous = batch.Batch;
                yield return batch;
            }
        }
    }

    private static IEnumerable<BaseInput> BaseRows(IEnumerable<StoredPlayer> batches, string kind)
    {
        foreach (var batch in batches)
        {
            var rows = batch.Data.Rows;
            var order = Enumerable.Range(0, rows.Length)
                .Where(i => kind == Standard || Played(rows[i].Key))
                .OrderBy(i => new RowKey(batch.Batch, rows[i].Key));
            RowKey? previous = null;
            foreach (int i in order)
            {
                var key = new RowKey(batch.Batch, rows[i].Key);
                Require(previous is null || previous.Value.CompareTo(key) < 0, "Duplicate base key.");
                previous = key;
                yield return new(key, rows[i], batch.Legacy?[i]);
            }
        }
    }

    private static IEnumerable<HistogramInput> HistogramRows(PlayerSchema player, IEnumerable<StoredPlayer> batches)
    {
        foreach (var batch in batches)
        {
            var rows = batch.Data.Histogram.Select(row =>
            {
                var band = BandFor(player, row.Key);
                Require(ResolveBand(player, band) == row.Key, "Histogram key is outside its declared bands.");
                Require(row.Key.Activity == 2 || row.Y == 0, "Unexpected second-spot histogram return.");
                Require(row.Frequency != 0, "Histogram frequency is zero.");
                return new HistogramInput(new(batch.Batch, band, row.X, row.Y), row.Frequency);
            }).OrderBy(row => row.Key);

            HistogramKey? previous = null;
            foreach (var row in rows)
            {
                Require(previous is null || previous.Value.CompareTo(row.Key) < 0, "Duplicate histogram key.");
                previous = row.Key;
                yield return row;
            }
        }
    }

    private static IEnumerable<byte[]> Chunk<T>(IEnumerable<T> input, ColumnLayout layout, int limit,
        Action<Frame, int, T> write)
    {
        int maxRows = limit / layout.RowBytes;
        Require(maxRows > 0, "A row exceeds the decoded frame limit.");
        var rows = new List<T>(Math.Min(maxRows, 1024));
        foreach (var row in input)
        {
            rows.Add(row);
            if (rows.Count < maxRows) continue;
            yield return EncodeRows();
            rows.Clear();
        }
        if (rows.Count != 0) yield return EncodeRows();

        byte[] EncodeRows()
        {
            var data = new byte[checked(rows.Count * layout.RowBytes)];
            var frame = new Frame(data, layout);
            for (int i = 0; i < rows.Count; i++) write(frame, i, rows[i]);
            return data;
        }
    }

    private static void WriteBase(PlayerSchema player, string kind, Frame frame, int i, BaseInput input)
    {
        var row = input.Row;
        ValidateBucket(player, row.Key);
        frame.WriteU64(0, i, input.Key.Batch);
        frame.Cell(1, i)[0] = row.Key.Count.HasValue ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(frame.Cell(2, i), row.Key.Count.GetValueOrDefault());
        frame.WriteU32(3, i, (uint)row.Key.Depth);
        frame.Cell(4, i)[0] = (byte)row.Key.Activity;

        int momentCount = Enabled(player, Higher) ? 14 : 5;
        switch (kind)
        {
            case Standard:
                ValidateStandard(row);
                Require(player.Precision == Legacy
                    ? row.Moments.Length == 0 && input.Legacy?.Length == momentCount
                    : row.Moments.Length == momentCount, "Unexpected moment count.");
                ValidateUnused(row, input.Legacy);
                ValidateCounterCoverage(player, row);
                frame.WriteU64(5, i, row.Rounds);
                frame.WriteU64(6, i, row.OriginalHands);
                frame.WriteU64(7, i, row.SplitHands);
                WriteMoments(0, 5, 8);
                break;
            case Higher:
                WriteMoments(5, 14, 5);
                break;
            case Signs:
            case Actions:
                var counters = row.Extras ?? throw new InvalidDataException("Missing enabled counters.");
                if (kind == Signs)
                {
                    ValidateSigns(row, counters);
                    frame.WriteU64(5, i, counters.Negative);
                    frame.WriteU64(6, i, counters.Zero);
                    frame.WriteU64(7, i, counters.Positive);
                }
                else
                {
                    ValidateActions(row, counters);
                    frame.WriteU64(5, i, counters.Hit);
                    frame.WriteU64(6, i, counters.Stand);
                    frame.WriteU64(7, i, counters.Double);
                    frame.WriteU64(8, i, counters.Split);
                    frame.WriteU64(9, i, counters.Surrender);
                    frame.WriteU64(10, i, counters.Insurance);
                }
                break;
        }

        void WriteMoments(int first, int last, int column)
        {
            for (int j = first; j < last; j++, column++)
            {
                var cell = frame.Cell(column, i);
                if (input.Legacy is not null)
                {
                    var value = input.Legacy[j];
                    Require(double.IsFinite(value), "Nonfinite binary64 moment.");
                    BinaryPrimitives.WriteInt64LittleEndian(cell, BitConverter.DoubleToInt64Bits(value));
                }
                else if (cell.Length == sizeof(long))
                {
                    var value = row.Moments[j];
                    Require(value >= long.MinValue && value <= long.MaxValue, "Moment exceeds its schema width.");
                    BinaryPrimitives.WriteInt64LittleEndian(cell, (long)value);
                }
                else BinaryPrimitives.WriteInt128LittleEndian(cell, row.Moments[j]);
            }
        }
    }

    private static void WriteHistogram(Frame frame, int i, HistogramInput input)
    {
        var (batch, band, x, y) = input.Key;
        frame.WriteU64(0, i, batch);
        frame.Cell(1, i)[0] = band.Count.HasValue ? (byte)1 : (byte)0;
        frame.WriteU32(2, i, band.Count.GetValueOrDefault());
        frame.WriteU32(3, i, band.Depth);
        frame.Cell(4, i)[0] = band.Activity;
        BinaryPrimitives.WriteInt64LittleEndian(frame.Cell(5, i), x);
        BinaryPrimitives.WriteInt64LittleEndian(frame.Cell(6, i), y);
        frame.WriteU64(7, i, input.Frequency);
    }

    internal static IEnumerable<StoredPlayer> Decode(PlayerSchema player, IEnumerable<BatchHeader> batches,
        Func<string, IEnumerable<byte[]>> frames)
    {
        bool legacy = player.Precision == Legacy;
        int momentCount = Enabled(player, Higher) ? 14 : 5;
        Counters? emptyCounters = Enabled(player, Signs) || Enabled(player, Actions) ? default(Counters) : null;
        using var standard = Open(Standard)!;
        using var higher = Open(Higher);
        using var signs = Open(Signs);
        using var actions = Open(Actions);
        using var histogram = Open(Histogram);

        RowKey? previousStandard = null;
        HistogramKey? previousHistogram = null;
        foreach (var batch in batches)
        {
            var state = new BatchData(legacy);
            ulong batchId = batch.Identity.Batch;
            while (standard.HasRow)
            {
                var key = ReadBaseKey(player, standard.Current, standard.Index);
                if (key.Batch > batchId) break;
                Require(key.Batch == batchId, "Standard key refers to a batch outside the partition.");
                Require(previousStandard is null || previousStandard.Value.CompareTo(key) < 0,
                    "Unsorted or duplicate standard key.");
                previousStandard = key;
                int i = standard.Index;
                var frame = standard.Current;
                var row = new ResultRow(key.Bucket, frame.ReadU64(5, i), frame.ReadU64(6, i), frame.ReadU64(7, i),
                    legacy ? [] : new Int128[momentCount], emptyCounters);
                double[]? binary = legacy ? new double[momentCount] : null;
                ReadMoments(frame, i, row.Moments, binary, 0, 5, 8);
                ValidateStandard(row);
                state.Reserve(standard.RowBytes);
                if (Played(row.Key))
                {
                    var counters = row.Extras.GetValueOrDefault();
                    if (higher is not null)
                    {
                        RequireKey(higher, key, Higher);
                        ReadMoments(higher.Current, higher.Index, row.Moments, binary, 5, 14, 5);
                        state.Reserve(higher.RowBytes);
                        higher.Advance();
                    }
                    if (signs is not null)
                    {
                        RequireKey(signs, key, Signs);
                        counters = counters with { Negative = signs.ReadU64(5), Zero = signs.ReadU64(6),
                            Positive = signs.ReadU64(7) };
                        ValidateSigns(row, counters);
                        state.Reserve(signs.RowBytes);
                        signs.Advance();
                    }
                    if (actions is not null)
                    {
                        RequireKey(actions, key, Actions);
                        counters = counters with { Hit = actions.ReadU64(5), Stand = actions.ReadU64(6),
                            Double = actions.ReadU64(7), Split = actions.ReadU64(8),
                            Surrender = actions.ReadU64(9), Insurance = actions.ReadU64(10) };
                        ValidateActions(row, counters);
                        state.Reserve(actions.RowBytes);
                        actions.Advance();
                    }
                    if (emptyCounters is not null)
                        row = row with { Extras = counters };
                    if (histogram is not null)
                    {
                        var band = BandFor(player, row.Key);
                        state.HistogramRemaining[band] = Add(state.HistogramRemaining.GetValueOrDefault(band), row.Rounds);
                    }
                }
                ValidateUnused(row, binary);
                state.Rows.Add(row);
                state.Legacy?.Add(binary!);
                if (row.Key.Activity != 4)
                    state.DealerRounds = Add(state.DealerRounds, row.Rounds);
                state.Opportunities = Add(state.Opportunities, row.Rounds);
                standard.Advance();
            }
            Require(state.DealerRounds == batch.DealerRounds &&
                batch.Opportunities.TryGetValue(player.PlayerId, out ulong opportunities) &&
                state.Opportunities == opportunities, "Player rows do not reconcile with batch totals.");

            while (histogram is { HasRow: true })
            {
                ulong id = histogram.ReadU64(0);
                if (id > batchId) break;
                Require(id == batchId, "Histogram key refers to a batch outside the partition.");
                var frame = histogram.Current;
                int i = histogram.Index;
                byte hasCount = frame.Cell(1, i)[0];
                uint count = frame.ReadU32(2, i);
                Require(hasCount == 1 || hasCount == 0 && count == 0, "Invalid histogram count presence flag.");
                var band = new Band(hasCount == 1 ? count : null, frame.ReadU32(3, i), frame.Cell(4, i)[0]);
                var key = new HistogramKey(id, band, frame.ReadI64(5, i), frame.ReadI64(6, i));
                Require(previousHistogram is null || previousHistogram.Value.CompareTo(key) < 0,
                    "Unsorted or duplicate histogram key.");
                previousHistogram = key;
                var bucket = ResolveBand(player, band);
                Require(bucket.Activity == 2 || key.Y == 0, "Unexpected second-spot histogram return.");
                var frequency = frame.ReadU64(7, i);
                Require(frequency != 0 && frequency <= state.HistogramRemaining.GetValueOrDefault(band),
                    "Histogram frequency exceeds the band's played observations.");
                state.HistogramRemaining[band] -= frequency;
                state.Reserve(histogram.RowBytes);
                state.Histogram.Add(new(bucket, key.X, key.Y, frequency));
                histogram.Advance();
            }
            Require(state.HistogramRemaining.Values.All(remaining => remaining == 0),
                "Histogram is missing played observations.");
            Require(NoRemainingBatchRows(higher, batchId) && NoRemainingBatchRows(signs, batchId) &&
                NoRemainingBatchRows(actions, batchId), "Unexpected optional row for a played observation.");

            yield return new(batchId,
                new(player.Coverage, player.WideMask, state.Rows.ToArray(), state.Histogram.ToArray()),
                state.Legacy?.ToArray());
        }
        Require(!standard.HasRow && higher?.HasRow != true && signs?.HasRow != true &&
            actions?.HasRow != true && histogram?.HasRow != true, "Rows refer to batches outside the partition.");

        PartitionCursor? Open(string kind) => Enabled(player, kind)
            ? new(Describe(player, kind), frames(kind)) : null;

        void RequireKey(PartitionCursor cursor, RowKey key, string kind) =>
            Require(cursor.HasRow && ReadBaseKey(player, cursor.Current, cursor.Index) == key,
                $"{kind} keys do not match played rows.");
    }

    private static bool NoRemainingBatchRows(PartitionCursor? cursor, ulong batch) =>
        cursor?.HasRow != true || cursor.ReadU64(0) > batch;

    // Older writers and other readers may use different frame boundaries.
    // Identity comparisons use the original writer's fixed row boundary.
    internal static int HashCanonicalFrames(PlayerSchema player, string kind, IEnumerable<byte[]> frames,
        int limit, bool alreadyCanonical, IncrementalHash hash)
    {
        var layout = new ColumnLayout(Describe(player, kind));
        int maxRows = limit / layout.RowBytes;
        int written = 0, parts = 0;
        Frame pending = default;
        Span<byte> digest = stackalloc byte[32];
        foreach (var bytes in frames)
        {
            var frame = new Frame(bytes, layout);
            if (alreadyCanonical || written == 0 && frame.Rows == maxRows)
            {
                SHA256.HashData(bytes, digest);
                hash.AppendData(digest);
                parts++;
                continue;
            }
            for (int row = 0; row < frame.Rows;)
            {
                if (pending.Rows == 0)
                    pending = new Frame(new byte[maxRows * layout.RowBytes], layout);
                int count = Math.Min(maxRows - written, frame.Rows - row);
                frame.CopyRows(row, pending, written, count);
                written += count;
                row += count;
                if (written == maxRows)
                {
                    SHA256.HashData(pending.Bytes, digest);
                    hash.AppendData(digest);
                    parts++;
                    written = 0;
                }
            }
        }
        if (written > 0)
        {
            var last = new Frame(new byte[written * layout.RowBytes], layout);
            pending.CopyRows(0, last, 0, written);
            SHA256.HashData(last.Bytes, digest);
            hash.AppendData(digest);
            parts++;
        }
        return parts;
    }
    private static RowKey ReadBaseKey(PlayerSchema player, Frame frame, int i)
    {
        byte hasCount = frame.Cell(1, i)[0];
        long count = frame.ReadI64(2, i);
        uint depth = frame.ReadU32(3, i);
        Require((hasCount == 1 || hasCount == 0 && count == 0) && count is >= int.MinValue and <= int.MaxValue &&
            depth <= int.MaxValue, "Invalid base key encoding.");
        var bucket = new Bucket(frame.Cell(4, i)[0], hasCount == 1 ? (int)count : null, (int)depth);
        ValidateBucket(player, bucket);
        return new(frame.ReadU64(0, i), bucket);
    }

    private static void ReadMoments(Frame frame, int i, Int128[] exact, double[]? legacy,
        int first, int last, int column)
    {
        for (int j = first; j < last; j++, column++)
        {
            var cell = frame.Cell(column, i);
            if (legacy is not null)
            {
                var value = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(cell));
                Require(double.IsFinite(value), "Nonfinite binary64 moment.");
                legacy[j] = value;
            }
            else exact[j] = cell.Length == sizeof(long) ? BinaryPrimitives.ReadInt64LittleEndian(cell)
                : BinaryPrimitives.ReadInt128LittleEndian(cell);
        }
    }

    private static Band BandFor(PlayerSchema player, Bucket bucket)
    {
        var coverage = player.Coverage;
        ValidateBucket(player, bucket);
        Require(Played(bucket), "Histogram band must have played activity.");
        uint? count = bucket.Count is int n ? (uint)(((long)n - coverage.Minimum) / coverage.HistogramCountWidth) : null;
        return new(count, (uint)(bucket.Depth / coverage.DepthWidth / coverage.HistogramDepthFactor), (byte)bucket.Activity);
    }

    private static Bucket ResolveBand(PlayerSchema player, Band band)
    {
        var coverage = player.Coverage;
        long? count = band.Count is uint n ? coverage.Minimum + (long)n * coverage.HistogramCountWidth : null;
        long depthBands = 1 + (player.DepthLimit - 1L) / coverage.DepthWidth / coverage.HistogramDepthFactor;
        Require((count is null || count >= coverage.Minimum && count <= coverage.Maximum) && band.Depth < depthBands,
            "Histogram band is outside its coverage.");
        int depth = checked((int)band.Depth * coverage.DepthWidth * coverage.HistogramDepthFactor);
        var bucket = new Bucket(band.Activity, (int?)count, depth);
        ValidateBucket(player, bucket);
        Require(Played(bucket), "Histogram band must have played activity.");
        return bucket;
    }

    private static void ValidateBucket(PlayerSchema player, Bucket bucket)
    {
        var coverage = player.Coverage;
        Require(bucket.Activity is >= 0 and <= 4 && (bucket.Activity != 2 || player.TwoSpots), "Invalid activity.");
        if (bucket.Activity >= 3)
        {
            Require(bucket.Count is null && bucket.Depth == 0, "Idle row has an observed count or depth.");
            return;
        }
        Require(coverage.Signal == CountKey.None ? bucket.Count is null :
            bucket.Count is int count && count >= coverage.Minimum && count <= coverage.Maximum,
            "Row count key is outside coverage.");
        Require(bucket.Depth >= 0 && bucket.Depth < player.DepthLimit && bucket.Depth % coverage.DepthWidth == 0,
            "Row depth is outside coverage.");
    }

    private static void ValidateStandard(ResultRow row)
    {
        ulong spots = Played(row.Key) ? (ulong)row.Key.Activity : 0;
        Require(row.Rounds != 0 && row.OriginalHands == (UInt128)row.Rounds * spots &&
            (spots != 0 || row.SplitHands == 0), "Standard row counters are inconsistent with its activity.");
    }

    private static void ValidateUnused(ResultRow row, double[]? legacy)
    {
        if (row.Key.Activity == 2) return;
        int length = legacy?.Length ?? row.Moments.Length;
        for (int i = 0; i < length; i++)
            if (!Played(row.Key) || Moments[i].B != 0)
                Require(legacy is null ? row.Moments[i] == 0 : legacy[i] == 0,
                    "Row contains a return for an unplayed spot.");
    }

    private static void ValidateSigns(ResultRow row, Counters counters) =>
        Require((UInt128)counters.Negative + counters.Zero + counters.Positive == row.Rounds,
            "Outcome signs do not reconcile with played rounds.");

    private static void ValidateCounterCoverage(PlayerSchema player, ResultRow row)
    {
        var counters = row.Extras.GetValueOrDefault();
        if (!Played(row.Key) || !Enabled(player, Signs))
            Require((counters.Negative | counters.Zero | counters.Positive) == 0, "Outcome signs are outside coverage.");
        if (!Played(row.Key) || !Enabled(player, Actions))
            Require((counters.Hit | counters.Stand | counters.Double | counters.Split | counters.Surrender |
                counters.Insurance) == 0, "Action counters are outside coverage.");
    }

    private static void ValidateActions(ResultRow row, Counters counters) =>
        Require(counters.Split == row.SplitHands, "Executed splits do not reconcile with additional hands.");

    private static bool Played(Bucket bucket) => bucket.Activity is 1 or 2;

    internal static bool Enabled(PlayerSchema player, string kind) => kind switch
    {
        Standard => true,
        Higher => player.Coverage.Flags.HasFlag(CollectionFlags.Higher),
        Signs => player.Coverage.Flags.HasFlag(CollectionFlags.Signs),
        Actions => player.Coverage.Flags.HasFlag(CollectionFlags.Actions),
        Histogram => player.Coverage.Flags.HasFlag(CollectionFlags.Distribution),
        _ => false
    };

    private static ulong Add(ulong first, ulong second)
    {
        Require(second <= ulong.MaxValue - first, "Archive counter exceeds 64 bits.");
        return first + second;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private readonly record struct BaseInput(RowKey Key, ResultRow Row, double[]? Legacy);
    private readonly record struct HistogramInput(HistogramKey Key, ulong Frequency);

    private readonly record struct RowKey(ulong Batch, Bucket Bucket) : IComparable<RowKey>
    {
        public int CompareTo(RowKey other) => (Batch, Bucket.Count, Bucket.Depth, Bucket.Activity)
            .CompareTo((other.Batch, other.Bucket.Count, other.Bucket.Depth, other.Bucket.Activity));
    }

    private readonly record struct Band(uint? Count, uint Depth, byte Activity);

    private readonly record struct HistogramKey(ulong Batch, Band Band, long X, long Y) : IComparable<HistogramKey>
    {
        public int CompareTo(HistogramKey other) => (Batch, Band.Count, Band.Depth, Band.Activity, X, Y)
            .CompareTo((other.Batch, other.Band.Count, other.Band.Depth, other.Band.Activity, other.X, other.Y));
    }

    private sealed class BatchData(bool legacy)
    {
        private long decodedBytes;
        internal List<ResultRow> Rows { get; } = [];
        internal List<double[]>? Legacy { get; } = legacy ? [] : null;
        internal List<JointReturn> Histogram { get; } = [];
        internal Dictionary<Band, ulong> HistogramRemaining { get; } = [];
        internal ulong DealerRounds { get; set; }
        internal ulong Opportunities { get; set; }

        internal void Reserve(int rowBytes)
        {
            decodedBytes += rowBytes;
            if (decodedBytes > RunArchive.MaterializationBudget)
                throw new ArchiveReadLimitException("A single player batch exceeds the archive decoding budget.");
        }
    }

    private sealed class PartitionCursor : IDisposable
    {
        private readonly ColumnLayout layout;
        private readonly IEnumerator<byte[]> frames;
        internal Frame Current { get; private set; }
        internal int Index { get; private set; }
        internal int RowBytes => layout.RowBytes;
        internal bool HasRow => Current.Rows != 0;

        internal PartitionCursor(ArchiveColumn[] columns, IEnumerable<byte[]> source)
        {
            layout = new(columns);
            frames = source.GetEnumerator();
            try { NextFrame(); }
            catch
            {
                frames.Dispose();
                throw;
            }
        }

        internal ulong ReadU64(int column) => Current.ReadU64(column, Index);

        internal void Advance()
        {
            if (++Index == Current.Rows) NextFrame();
        }

        private void NextFrame()
        {
            Current = default;
            Index = 0;
            if (frames.MoveNext()) Current = new Frame(frames.Current, layout);
        }

        public void Dispose() => frames.Dispose();
    }

    private sealed class ColumnLayout
    {
        internal int RowBytes { get; }
        internal int[] Offsets { get; }
        internal int[] Widths { get; }

        internal ColumnLayout(ArchiveColumn[] columns)
        {
            Offsets = new int[columns.Length];
            Widths = new int[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                Offsets[i] = RowBytes;
                Widths[i] = Width(columns[i]);
                RowBytes += Widths[i];
            }
        }
    }

    private readonly struct Frame
    {
        private readonly byte[] bytes;
        private readonly ColumnLayout layout;
        internal int Rows { get; }
        internal byte[] Bytes => bytes;

        internal Frame(byte[] bytes, ColumnLayout layout)
        {
            Require(bytes.Length is > 0 and <= MaxFrameBytes && bytes.Length % layout.RowBytes == 0,
                "Invalid decoded columnar frame length.");
            this.bytes = bytes;
            this.layout = layout;
            Rows = bytes.Length / layout.RowBytes;
        }

        internal Span<byte> Cell(int column, int row)
        {
            int width = layout.Widths[column];
            return bytes.AsSpan(layout.Offsets[column] * Rows + row * width, width);
        }

        internal void CopyRows(int sourceRow, Frame destination, int destinationRow, int count)
        {
            for (int column = 0; column < layout.Widths.Length; column++)
            {
                int width = layout.Widths[column];
                int offset = layout.Offsets[column];
                bytes.AsSpan(offset * Rows + sourceRow * width, count * width).CopyTo(
                    destination.bytes.AsSpan(offset * destination.Rows + destinationRow * width, count * width));
            }
        }

        internal uint ReadU32(int column, int row) => BinaryPrimitives.ReadUInt32LittleEndian(Cell(column, row));
        internal ulong ReadU64(int column, int row) => BinaryPrimitives.ReadUInt64LittleEndian(Cell(column, row));
        internal long ReadI64(int column, int row) => BinaryPrimitives.ReadInt64LittleEndian(Cell(column, row));
        internal void WriteU32(int column, int row, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Cell(column, row), value);
        internal void WriteU64(int column, int row, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Cell(column, row), value);
    }
}
