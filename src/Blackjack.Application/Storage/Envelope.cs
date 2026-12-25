using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blackjack.Application;

internal static class Envelope
{
    internal const int HeaderSize = 64;
    internal const int MaxManifestBytes = 64 << 20;
    internal const int MaxDecodedBytes = 16 << 20;
    internal const int MaxStoredBytes = 20 << 20;
    private const ushort MajorVersion = 2;
    private const ushort MinorVersion = 0;
    private static ReadOnlySpan<byte> Magic => "BJARCHV2"u8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new IntegerString<long>(), new IntegerString<ulong>(),
            new IntegerString<Int128>(), new IntegerString<UInt128>(), new IntegerString<BigInteger>(),
            new DecimalString(), new GuidString(), new UtcTimestamp()
        }
    };

    internal static void Begin(FileStream file)
    {
        file.SetLength(HeaderSize);
        file.Position = HeaderSize;
    }

    internal static (long Offset, int StoredBytes, string Digest) WriteFrame(FileStream file, byte[] decoded)
    {
        var offset = file.Position;
        var stored = ZstdFrame.Compress(decoded);
        file.Write(stored);
        return (offset, stored.Length, Convert.ToHexStringLower(SHA256.HashData(stored)));
    }

    internal static void Finish(FileStream file, ArchiveManifest manifest, CancellationToken token = default)
    {
        var offset = file.Position;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var manifestBytes = new ManifestStream(file, digest, token);
        JsonSerializer.Serialize(manifestBytes, manifest, JsonOptions);
        var end = file.Position;
        Span<byte> header = stackalloc byte[HeaderSize];
        header.Clear();
        Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], MajorVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], MinorVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], (ulong)offset);
        BinaryPrimitives.WriteUInt64LittleEndian(header[24..], (ulong)manifestBytes.Length);
        digest.GetHashAndReset(header[32..]);
        file.Position = 0;
        file.Write(header);
        file.Position = end;
    }

    internal static ArchiveManifest Open(FileStream file, long budget) => Open(file, budget, out _);

    internal static ArchiveManifest Open(FileStream file, long budget, out long manifestOffset)
        => Open(file, budget, out manifestOffset, out _, default);

    internal static ArchiveManifest Open(FileStream file, long budget, out long manifestOffset,
        out string manifestDigest, CancellationToken token)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        ReadAt(file, 0, header);
        if (!header[..8].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid archive signature.");
        var major = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        var minor = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        if (major != MajorVersion || minor != MinorVersion)
            throw new NotSupportedException($"Archive envelope version {major}.{minor} is unsupported.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) != 0)
            throw new NotSupportedException("Archive envelope flags are unsupported.");

        var offset = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        var length = BinaryPrimitives.ReadUInt64LittleEndian(header[24..]);
        var fileLength = (ulong)file.Length;
        if (offset < HeaderSize || offset > fileLength || length == 0 || length != fileLength - offset)
            throw new InvalidDataException("Invalid archive manifest range.");
        if (length > MaxManifestBytes || budget < (long)length)
            throw new InvalidDataException("Archive manifest exceeds the reader size limit.");

        manifestOffset = (long)offset;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(64 << 10);
        try
        {
            for (long position = manifestOffset; position < file.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(buffer.Length, file.Length - position);
                ReadAt(file, position, buffer.AsSpan(0, count));
                hash.AppendData(buffer.AsSpan(0, count));
                position += count;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        if (!digest.SequenceEqual(header[32..]))
            throw new InvalidDataException("Archive manifest digest does not match.");
        manifestDigest = Convert.ToHexStringLower(digest);

        token.ThrowIfCancellationRequested();
        file.Position = manifestOffset;
        try
        {
            return JsonSerializer.Deserialize<ArchiveManifest>(file, JsonOptions)
                ?? throw new InvalidDataException("Archive JSON must contain a value.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid archive JSON.", exception);
        }
    }

    internal static byte[] ReadFrame(FileStream file, ArchiveBlock block, long budget)
    {
        if (block.StoredBytes is <= 0 or > MaxStoredBytes || block.DecodedBytes is <= 0 or > MaxDecodedBytes)
            throw new InvalidDataException("Archive frame exceeds the format size limits.");
        if (block.StoredBytes + block.DecodedBytes > budget)
            throw new InvalidDataException("Archive frame exceeds the reader memory budget.");
        if (block.Offset < HeaderSize || block.Offset > file.Length - block.StoredBytes)
            throw new InvalidDataException("Invalid archive frame range.");
        if (!IsDigest(block.Digest))
            throw new InvalidDataException("Archive frame digest must be lowercase hexadecimal SHA-256.");

        var stored = new byte[(int)block.StoredBytes];
        ReadAt(file, block.Offset, stored);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(stored, digest);
        if (!digest.SequenceEqual(Convert.FromHexString(block.Digest)))
            throw new InvalidDataException("Archive frame digest does not match.");
        return ZstdFrame.Decode(stored, (int)block.DecodedBytes);
    }

    internal static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);

    internal static long Measure<T>(T value, CancellationToken token)
    {
        using var stream = new ManifestStream(null, null, token);
        JsonSerializer.Serialize(stream, value, JsonOptions);
        return stream.Length;
    }

    internal static void HashJson<T>(IncrementalHash hash, T value, CancellationToken token)
    {
        using var stream = new ManifestStream(null, hash, token);
        JsonSerializer.Serialize(stream, value, JsonOptions);
    }

    internal static T Deserialize<T>(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, JsonOptions)
                ?? throw new InvalidDataException("Archive JSON must contain a value.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid archive JSON.", exception);
        }
    }

    internal static bool IsDigest(string? value) => value is { Length: 64 } &&
        value.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0;

    private static void ReadAt(FileStream file, long offset, Span<byte> destination)
    {
        var handle = file.SafeFileHandle;
        while (!destination.IsEmpty)
        {
            var count = RandomAccess.Read(handle, destination, offset);
            if (count == 0)
                throw new InvalidDataException("Archive ended before the declared data could be read.");
            offset += count;
            destination = destination[count..];
        }
    }

    private sealed class ManifestStream(FileStream? file, IncrementalHash? digest, CancellationToken token) : Stream
    {
        private int written;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => written;
        public override long Position { get => written; set => throw new NotSupportedException(); }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (buffer.Length > MaxManifestBytes - written)
                throw new InvalidDataException("Archive manifest exceeds the format size limit.");
            file?.Write(buffer);
            digest?.AppendData(buffer);
            written += buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() => file?.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class IntegerString<T> : JsonConverter<T> where T : IBinaryInteger<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } text &&
                T.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) &&
                text == value.ToString("D", CultureInfo.InvariantCulture))
                return value;
            throw new JsonException("Expected a canonical decimal integer string.");
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D", CultureInfo.InvariantCulture));
    }

    private sealed class DecimalString : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } text &&
                decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out var value) &&
                text == value.ToString(CultureInfo.InvariantCulture))
                return value;
            throw new JsonException("Expected an exactly representable decimal string.");
        }

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }

    private sealed class GuidString : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Expected a lowercase hyphenated GUID.");
            return Parse(reader.GetString());
        }

        public override Guid ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options) => Parse(reader.GetString());

        private static Guid Parse(string? text)
        {
            if (Guid.TryParseExact(text, "D", out var value) && text == value.ToString("D"))
                return value;
            throw new JsonException("Expected a lowercase hyphenated GUID.");
        }

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D"));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WritePropertyName(value.ToString("D"));
    }

    private sealed class UtcTimestamp : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } text &&
                (text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal)) &&
                reader.TryGetDateTimeOffset(out var value))
                return value;
            throw new JsonException("Expected a UTC ISO 8601 timestamp.");
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime);
    }
}
