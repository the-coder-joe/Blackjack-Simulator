using ZstdSharp;
using ZstdSharp.Unsafe;

namespace Blackjack.Application;

internal static class ZstdFrame
{
    private const int CompressionLevel = 1;
    private const int MaxWindowLog = 24;

    internal static Span<byte> Compress(ReadOnlySpan<byte> decoded)
    {
        if (decoded.Length is <= 0 or > Envelope.MaxDecodedBytes)
            throw new InvalidDataException("Invalid decoded archive frame size.");

        using var compressor = new Compressor(CompressionLevel);
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_contentSizeFlag, 1);
        var stored = compressor.Wrap(decoded);
        Validate(stored, decoded.Length);
        return stored;
    }

    internal static byte[] Decode(ReadOnlySpan<byte> stored, int decodedSize)
    {
        Validate(stored, decodedSize);
        var decoded = new byte[decodedSize];
        using var decoder = new Decompressor();
        decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, MaxWindowLog);
        try
        {
            if (decoder.Unwrap(stored, decoded) != decodedSize)
                throw new InvalidDataException("Zstd produced a different byte count than the archive declares.");
        }
        catch (ZstdException exception)
        {
            throw new InvalidDataException("Invalid Zstd archive frame.", exception);
        }
        return decoded;
    }

    private static unsafe void Validate(ReadOnlySpan<byte> stored, int decodedSize)
    {
        if (stored.Length is <= 0 or > Envelope.MaxStoredBytes || decodedSize is <= 0 or > Envelope.MaxDecodedBytes)
            throw new InvalidDataException("Archive frame exceeds the format size limits.");

        fixed (byte* data = stored)
        {
            var length = (nuint)stored.Length;
            ZSTD_frameHeader header;
            if (Methods.ZSTD_getFrameHeader(&header, data, length) != 0 ||
                header.frameType != ZSTD_frameType_e.ZSTD_frame || header.dictID != 0)
                throw new InvalidDataException("Archive blocks require an ordinary Zstd frame without an external dictionary.");
            if (header.frameContentSize != (ulong)decodedSize || header.windowSize > (1UL << MaxWindowLog))
                throw new InvalidDataException("Invalid Zstd frame content size or window.");
            if (Methods.ZSTD_findFrameCompressedSize(data, length) != length)
                throw new InvalidDataException("Archive block does not contain exactly one complete Zstd frame.");
        }
    }
}
