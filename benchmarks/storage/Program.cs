using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

if (!BitConverter.IsLittleEndian)
    throw new PlatformNotSupportedException("This benchmark runs on little-endian hosts.");

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var codecs = new List<Codec> { new("Raw", data => data, (data, _) => data) };
if (Environment.GetEnvironmentVariable("BLACKJACK_ZSTD_DLL") is { } zstdPath)
{
    var zstd = new Zstd(zstdPath);
    foreach (var level in new[] { 1, 3, 9 })
        codecs.Add(new($"Zstd-{level}", data => zstd.Encode(data, level), zstd.Decode));
}
if (Environment.GetEnvironmentVariable("BLACKJACK_LZ4_DLL") is { } lz4Path)
    codecs.Add(Lz4.Open(lz4Path));
codecs.Add(new("Brotli-4", data => BrotliEncode(data, 4), BrotliDecode));

SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlite3());
var workspace = Directory.CreateTempSubdirectory("blackjack-storage-");
try
{
    Console.WriteLine($"Runtime {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}; {Environment.ProcessorCount} logical processors");
    PrintRow("Shape", "Layout / codec", "Bytes", "Write ms", "Full ms", "Slice ms");
    foreach (var fine in new[] { false, true })
    {
        var (data, candidates) = Workload.Create(fine);
        var shape = fine ? "fine" : "coarse";
        var rowCount = data.Sum(part => part.Data.Length / Workload.Widths.Length);
        var sliceCount = data[5].Data.Length / Workload.Widths.Length;
        Console.WriteLine($"{shape}: {rowCount:N0}/{candidates:N0} generated candidates occupied; {sliceCount:N0} selected rows");
        var path = Path.Combine(workspace.FullName, "archive");
        foreach (var byColumn in new[] { false, true })
        foreach (var codec in codecs)
        {
            void Write() => BinaryArchive.Write(path, data, byColumn, codec);
            long[][] Read(int? selection) => BinaryArchive.Read(path, byColumn, codec, selection);
            Measure(shape, $"{(byColumn ? "Columns" : "Rows")} / {codec.Name}", path, data, Write, Read);
        }
        var sqlitePath = Path.Combine(workspace.FullName, "rows.db");
        Measure(shape, "SQLite rows", sqlitePath, data,
            () => SqliteArchive.WriteRows(sqlitePath, data),
            selection => SqliteArchive.ReadRows(sqlitePath, selection));
        var zstdCodec = codecs.FirstOrDefault(codec => codec.Name == "Zstd-3");
        if (zstdCodec is not null)
        {
            var blobPath = Path.Combine(workspace.FullName, "blobs.db");
            Measure(shape, "SQLite column blobs / Zstd-3", blobPath, data,
                () => SqliteArchive.WriteBlobs(blobPath, data, zstdCodec),
                selection => SqliteArchive.ReadBlobs(blobPath, zstdCodec, selection));
        }
    }
}
finally
{
    workspace.Delete(recursive: true);
}

static void Measure(string shape, string label, string path, Workload.Partition[] expected,
    Action write, Func<int?, long[][]> read)
{
    const int trialCount = 5;
    const int selection = 5;
    var writes = new double[trialCount];
    var fullReads = new double[trialCount];
    var sliceReads = new double[trialCount];
    for (var trial = -2; trial < trialCount; trial++)
    {
        var start = Stopwatch.GetTimestamp();
        write();
        var writeMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = Stopwatch.GetTimestamp();
        var full = read(null);
        var fullMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = Stopwatch.GetTimestamp();
        var slice = read(selection);
        var sliceMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        if (full.Length != expected.Length || slice.Length != 1)
            throw new InvalidDataException($"Partition count mismatch: {label}");
        for (var i = 0; i < expected.Length; i++)
            if (!full[i].AsSpan().SequenceEqual(expected[i].Data))
                throw new InvalidDataException($"Full round trip failed: {label}, partition {i}");
        if (!slice[0].AsSpan().SequenceEqual(expected[selection].Data))
            throw new InvalidDataException($"Selective read failed: {label}");

        if (trial >= 0)
        {
            writes[trial] = writeMs;
            fullReads[trial] = fullMs;
            sliceReads[trial] = sliceMs;
        }
    }
    for (var i = 0; i < expected.Length; i++)
    {
        var partition = read(i);
        if (partition.Length != 1 || !partition[0].AsSpan().SequenceEqual(expected[i].Data))
            throw new InvalidDataException($"Directory lookup failed: {label}, partition {i}");
    }
    PrintRow(shape, label, new FileInfo(path).Length.ToString("N0"),
        Median(writes), Median(fullReads), Median(sliceReads));
}

static string Median(double[] samples)
{
    Array.Sort(samples);
    return samples[samples.Length / 2].ToString("F3");
}

static void PrintRow(string shape, string label, string bytes, string write, string full, string slice) =>
    Console.WriteLine($"{shape,-7} {label,-34} {bytes,12} {write,11} {full,10} {slice,10}");

static byte[] BrotliEncode(byte[] data, int quality)
{
    var output = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
    if (!BrotliEncoder.TryCompress(data, output, out var written, quality, window: 22))
        throw new InvalidDataException("Brotli encode failed.");
    return output.AsSpan(0, written).ToArray();
}

static byte[] BrotliDecode(byte[] data, int expectedLength)
{
    var output = new byte[expectedLength];
    if (!BrotliDecoder.TryDecompress(data, output, out var written) || written != expectedLength)
        throw new InvalidDataException("Brotli decode failed.");
    return output;
}

sealed record Codec(string Name, Func<byte[], byte[]> Encode, Func<byte[], int, byte[]> Decode);

static class Workload
{
    // Batch ID plus the logical 88-byte ABI row, without extra struct padding or a stored cut field.
    public static readonly int[] Widths = [4, 4, 4, 8, 4, 4, 8, 8, 8, 8, 8, 8, 8, 8];
    public const int BytesPerRow = 92;
    public const int Players = 4;
    public sealed record Partition(int Cut, int Player, long[] Data);

    public static (Partition[] Partitions, int Candidates) Create(bool fine)
    {
        uint random = 314159265;
        int Next(int limit)
        {
            random ^= random << 13;
            random ^= random >> 17;
            random ^= random << 5;
            return (int)(random % (uint)limit);
        }

        var result = new List<Partition>();
        var candidates = 0;
        foreach (var cut in new[] { 52, 78 })
        for (var player = 0; player < Players; player++)
        {
            var rows = new List<long>();
            for (var batch = 0; batch < 12; batch++)
            {
                for (var depth = 0; depth < 312 - cut; depth += fine ? 2 : 13)
                {
                    var countLimit = player == 0 ? 0 : 2 + depth / (fine ? 13 : 43);
                    for (var count = -countLimit; count <= countLimit; count++)
                    {
                        candidates++;
                        var wideCounter = player == 0 && batch == 0 && depth == 0;
                        if (Next(100) < 22 + 2 * Math.Abs(count) && !wideCounter)
                            continue;

                        var activity = player > 1 && count < 0 ? 0 : player > 1 && count >= 4 ? 2 : 1;
                        var rounds = 1 + Next(Math.Max(2, (fine ? 70 : 550) / (1 + Math.Abs(count))));
                        var hands = activity * rounds;
                        var splits = hands == 0 ? 0 : Next(1 + (hands + 3) / 9);
                        double sumX = 0, sumY = 0, sumXX = 0, sumYY = 0, sumXY = 0;
                        for (var round = 0; round < rounds && activity != 0; round++)
                        {
                            var x = Return(Next(32));
                            var y = activity == 2 ? Return(Next(32)) : 0;
                            sumX += x;
                            sumY += y;
                            sumXX += x * x;
                            sumYY += y * y;
                            sumXY += x * y;
                        }

                        if (wideCounter)
                        {
                            const long extraPushes = 1L << 33;
                            AddRow(rows, batch, player, 0, count, depth, activity,
                                rounds + extraPushes, hands + extraPushes, splits, sumX, sumY, sumXX, sumYY, sumXY);
                        }
                        else
                            AddRow(rows, batch, player, player == 0 ? 0 : 1, count, depth, activity,
                                rounds, hands, splits, sumX, sumY, sumXX, sumYY, sumXY);
                    }
                }
                if (player > 1)
                {
                    candidates += 2;
                    AddRow(rows, batch, player, 0, 0, 0, 3, 10 + Next(250), 0, 0, 0, 0, 0, 0, 0);
                    AddRow(rows, batch, player, 0, 0, 0, 4, 5 + Next(70), 0, 0, 0, 0, 0, 0, 0);
                }
            }
            result.Add(new(cut, player, rows.ToArray()));
        }
        return (result.ToArray(), candidates);
    }

    private static double Return(int draw) => draw switch
    {
        < 13 => -1,
        < 26 => 1,
        < 28 => 0,
        28 => -2,
        29 => 2,
        30 => 1.5,
        _ => -0.5,
    };

    private static void AddRow(List<long> rows, int batch, int player, int hasCount, int count,
        int depth, int activity, long rounds, long hands, long splits,
        double x, double y, double xx, double yy, double xy)
    {
        rows.AddRange([batch, player, hasCount, count, depth, activity, rounds, hands, splits,
            BitConverter.DoubleToInt64Bits(x), BitConverter.DoubleToInt64Bits(y),
            BitConverter.DoubleToInt64Bits(xx), BitConverter.DoubleToInt64Bits(yy),
            BitConverter.DoubleToInt64Bits(xy)]);
    }
}

static class BinaryArchive
{
    private const int DirectoryEntryBytes = 24;
    private const int Magic = 0x314B4A42;

    public static byte[] Pack(long[] data, bool columns)
    {
        var rowCount = data.Length / Workload.Widths.Length;
        var bytes = new byte[rowCount * Workload.BytesPerRow];
        int columnOffset = 0;
        for (var field = 0; field < Workload.Widths.Length; field++)
        {
            var width = Workload.Widths[field];
            var stride = columns ? width : Workload.BytesPerRow;
            var offset = columns ? columnOffset * rowCount : columnOffset;
            for (var row = 0; row < rowCount; row++, offset += stride)
            {
                var value = data[row * Workload.Widths.Length + field];
                if (width == 4)
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), checked((int)value));
                else
                    BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(offset), value);
            }
            columnOffset += width;
        }
        return bytes;
    }

    public static long[] Unpack(byte[] bytes, bool columns)
    {
        if (bytes.Length % Workload.BytesPerRow != 0)
            throw new InvalidDataException("Wrong payload size.");
        var rowCount = bytes.Length / Workload.BytesPerRow;
        var data = new long[rowCount * Workload.Widths.Length];
        int columnOffset = 0;
        for (var field = 0; field < Workload.Widths.Length; field++)
        {
            var width = Workload.Widths[field];
            var stride = columns ? width : Workload.BytesPerRow;
            var offset = columns ? columnOffset * rowCount : columnOffset;
            for (var row = 0; row < rowCount; row++, offset += stride)
                data[row * Workload.Widths.Length + field] = width == 4
                    ? BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset))
                    : BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset));
            columnOffset += width;
        }
        return data;
    }

    public static void Write(string path, Workload.Partition[] data, bool columns, Codec codec)
    {
        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);
        writer.Write(Magic);
        writer.Write(data.Length);
        var offset = 8L + data.Length * DirectoryEntryBytes;
        foreach (var part in data)
        {
            var raw = Pack(part.Data, columns);
            var encoded = codec.Encode(raw);
            writer.Write(part.Cut);
            writer.Write(part.Player);
            writer.Write(offset);
            writer.Write(encoded.Length);
            writer.Write(raw.Length);
            var directoryPosition = file.Position;
            file.Position = offset;
            writer.Write(encoded);
            offset = file.Position;
            file.Position = directoryPosition;
        }
    }

    public static long[][] Read(string path, bool columns, Codec codec, int? selection)
    {
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        if (reader.ReadInt32() != Magic)
            throw new InvalidDataException("Wrong archive magic.");
        var count = reader.ReadInt32();
        var rows = new List<long[]>(selection.HasValue ? 1 : count);
        for (var i = 0; i < count; i++)
        {
            var cut = reader.ReadInt32();
            var player = reader.ReadInt32();
            var offset = reader.ReadInt64();
            var length = reader.ReadInt32();
            var rawLength = reader.ReadInt32();
            if (selection is int selected && (cut != SelectedCut(selected) || player != selected % Workload.Players))
                continue;
            var directoryPosition = file.Position;
            file.Position = offset;
            rows.Add(Unpack(codec.Decode(reader.ReadBytes(length), rawLength), columns));
            file.Position = directoryPosition;
        }
        return rows.ToArray();
    }

    public static int SelectedCut(int selection) => selection < Workload.Players ? 52 : 78;
}

static class SqliteArchive
{
    private const string Fields = "batch, player, has_count, count_key, depth, activity, rounds, original_hands, split_hands, x, y, xx, yy, xy";

    public static void WriteRows(string path, Workload.Partition[] data)
    {
        using var connection = Reset(path, "CREATE TABLE rows(cut INTEGER, sequence INTEGER, batch INTEGER, player INTEGER, has_count INTEGER, count_key INTEGER, depth INTEGER, activity INTEGER, rounds INTEGER, original_hands INTEGER, split_hands INTEGER, x REAL, y REAL, xx REAL, yy REAL, xy REAL, PRIMARY KEY(cut, player, sequence)) WITHOUT ROWID");
        using var transaction = connection.BeginTransaction();
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"INSERT INTO rows(cut, sequence, {Fields}) VALUES ({string.Join(", ", Enumerable.Range(0, 16).Select(i => $"$v{i}"))})";
        for (var i = 0; i < 16; i++)
            insert.Parameters.AddWithValue($"$v{i}", 0);
        foreach (var part in data)
        {
            insert.Parameters[0].Value = part.Cut;
            for (var offset = 0; offset < part.Data.Length; offset += Workload.Widths.Length)
            {
                insert.Parameters[1].Value = offset / Workload.Widths.Length;
                for (var field = 0; field < Workload.Widths.Length; field++)
                {
                    var value = part.Data[offset + field];
                    if (field < 9)
                        insert.Parameters[field + 2].Value = value;
                    else
                        insert.Parameters[field + 2].Value = BitConverter.Int64BitsToDouble(value);
                }
                insert.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    public static long[][] ReadRows(string path, int? selection)
    {
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        using var query = connection.CreateCommand();
        query.CommandText = $"SELECT cut, {Fields} FROM rows {Filter(query, selection)} ORDER BY cut, player, sequence";
        using var reader = query.ExecuteReader();
        var partitions = new List<long[]>();
        var active = new List<long>();
        (int Cut, int Player) partition = (-1, -1);
        while (reader.Read())
        {
            var next = (reader.GetInt32(0), reader.GetInt32(2));
            if (next != partition && active.Count > 0)
            {
                partitions.Add(active.ToArray());
                active.Clear();
            }
            partition = next;
            for (var field = 0; field < Workload.Widths.Length; field++)
                active.Add(field < 9 ? reader.GetInt64(field + 1) : BitConverter.DoubleToInt64Bits(reader.GetDouble(field + 1)));
        }
        if (active.Count > 0)
            partitions.Add(active.ToArray());
        return partitions.ToArray();
    }

    public static void WriteBlobs(string path, Workload.Partition[] data, Codec codec)
    {
        using var connection = Reset(path, "CREATE TABLE blobs(cut INTEGER, player INTEGER, raw_length INTEGER, payload BLOB, PRIMARY KEY(cut, player)) WITHOUT ROWID");
        using var transaction = connection.BeginTransaction();
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO blobs VALUES ($cut, $player, $length, $payload)";
        foreach (var name in new[] { "$cut", "$player", "$length", "$payload" })
            insert.Parameters.AddWithValue(name, 0);
        foreach (var part in data)
        {
            var raw = BinaryArchive.Pack(part.Data, columns: true);
            insert.Parameters[0].Value = part.Cut;
            insert.Parameters[1].Value = part.Player;
            insert.Parameters[2].Value = raw.Length;
            insert.Parameters[3].Value = codec.Encode(raw);
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public static long[][] ReadBlobs(string path, Codec codec, int? selection)
    {
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        using var query = connection.CreateCommand();
        query.CommandText = $"SELECT raw_length, payload FROM blobs {Filter(query, selection)} ORDER BY cut, player";
        using var reader = query.ExecuteReader();
        var partitions = new List<long[]>();
        while (reader.Read())
            partitions.Add(BinaryArchive.Unpack(codec.Decode(reader.GetFieldValue<byte[]>(1), reader.GetInt32(0)), columns: true));
        return partitions.ToArray();
    }

    private static string Filter(SqliteCommand command, int? selection)
    {
        if (selection is not int selected)
            return "";
        command.Parameters.AddWithValue("$cut", BinaryArchive.SelectedCut(selected));
        command.Parameters.AddWithValue("$player", selected % Workload.Players);
        return "WHERE cut = $cut AND player = $player";
    }

    private static SqliteConnection Reset(string path, string schema)
    {
        File.Delete(path);
        var connection = Open(path, SqliteOpenMode.ReadWriteCreate);
        try
        {
            using var command = connection.CreateCommand();
            // These disposable archives use the same non-durable timing scope as the binary files.
            command.CommandText = $"PRAGMA journal_mode = OFF; PRAGMA synchronous = OFF; {schema}";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }
}

sealed class Zstd
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Bound(nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Compress([Out] byte[] destination, nuint capacity, byte[] source, nuint size, int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Decompress([Out] byte[] destination, nuint capacity, byte[] source, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Version();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint IsError(nuint size);

    private readonly Bound bound;
    private readonly Compress compress;
    private readonly Decompress decompress;
    private readonly IsError isError;

    public Zstd(string path)
    {
        var library = NativeLibrary.Load(path);
        T Bind<T>(string symbol) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, symbol));
        bound = Bind<Bound>("ZSTD_compressBound");
        compress = Bind<Compress>("ZSTD_compress");
        decompress = Bind<Decompress>("ZSTD_decompress");
        isError = Bind<IsError>("ZSTD_isError");
        Console.WriteLine($"Native Zstd version number: {Bind<Version>("ZSTD_versionNumber")()}");
    }

    public byte[] Encode(byte[] data, int level)
    {
        var output = new byte[checked((int)bound((nuint)data.Length))];
        var written = compress(output, (nuint)output.Length, data, (nuint)data.Length, level);
        if (isError(written) != 0)
            throw new InvalidDataException("Zstd encode failed.");
        Array.Resize(ref output, checked((int)written));
        return output;
    }

    public byte[] Decode(byte[] data, int expectedLength)
    {
        var output = new byte[expectedLength];
        var written = decompress(output, (nuint)output.Length, data, (nuint)data.Length);
        if (isError(written) != 0 || written != (nuint)expectedLength)
            throw new InvalidDataException("Zstd decode failed.");
        return output;
    }
}

static class Lz4
{
    public static Codec Open(string path)
    {
        var assembly = Assembly.LoadFrom(path);
        var codec = assembly.GetType("K4os.Compression.LZ4.LZ4Codec", throwOnError: true)!;
        var level = assembly.GetType("K4os.Compression.LZ4.LZ4Level", throwOnError: true)!;
        Type[] arguments = [typeof(byte[]), typeof(int), typeof(int), typeof(byte[]), typeof(int), typeof(int)];
        var encode = codec.GetMethod("Encode", [.. arguments, level])!;
        var decode = codec.GetMethod("Decode", arguments)!;
        var bound = codec.GetMethod("MaximumOutputSize", [typeof(int)])!;
        var fastLevel = Enum.Parse(level, "L00_FAST");
        Console.WriteLine($"K4os LZ4 version: {assembly.GetName().Version}");
        return new Codec("LZ4-fast", data =>
        {
            var output = new byte[(int)bound.Invoke(null, [data.Length])!];
            var written = (int)encode.Invoke(null, [data, 0, data.Length, output, 0, output.Length, fastLevel])!;
            if (written <= 0)
                throw new InvalidDataException("LZ4 encode failed.");
            Array.Resize(ref output, written);
            return output;
        }, (data, length) =>
        {
            var output = new byte[length];
            var written = (int)decode.Invoke(null, [data, 0, data.Length, output, 0, length])!;
            if (written != length)
                throw new InvalidDataException("LZ4 decode failed.");
            return output;
        });
    }
}
