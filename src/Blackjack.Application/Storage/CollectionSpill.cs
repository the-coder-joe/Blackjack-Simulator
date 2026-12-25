namespace Blackjack.Application;

// Private scratch encoding. The archive writer still applies the portable archive schema and checks.
internal static class CollectionSpill
{
    private const int KeyBytes = 13;
    private const int HistogramBytes = KeyBytes + 24;

    internal static void Write(BinaryWriter writer, PlayerResult player)
    {
        writer.Write(player.Rows.Length);
        writer.Write(player.Histogram.Length);
        int momentCount = MomentCount(player.Coverage);
        foreach (var row in player.Rows)
        {
            WriteKey(writer, row.Key);
            writer.Write(row.Rounds);
            writer.Write(row.OriginalHands);
            writer.Write(row.SplitHands);
            if (row.Moments.Length != momentCount)
                throw new InvalidDataException("Unexpected staged moment count.");
            foreach (var moment in row.Moments)
            {
                writer.Write(unchecked((ulong)moment));
                writer.Write((long)(moment >> 64));
            }
            writer.Write(row.Extras.HasValue);
            if (row.Extras is { } counters)
            {
                writer.Write(counters.Negative);
                writer.Write(counters.Zero);
                writer.Write(counters.Positive);
                writer.Write(counters.Hit);
                writer.Write(counters.Stand);
                writer.Write(counters.Double);
                writer.Write(counters.Split);
                writer.Write(counters.Surrender);
                writer.Write(counters.Insurance);
            }
        }
        foreach (var row in player.Histogram)
        {
            WriteKey(writer, row.Key);
            writer.Write(row.X);
            writer.Write(row.Y);
            writer.Write(row.Frequency);
        }
    }

    internal static PlayerResult Read(BinaryReader reader, PlayerSchema player, long end)
    {
        int rowCount = reader.ReadInt32();
        int histogramCount = reader.ReadInt32();
        int momentCount = MomentCount(player.Coverage);
        long minimum = (long)rowCount * (KeyBytes + 25 + 16 * momentCount) + (long)histogramCount * HistogramBytes;
        if (rowCount < 0 || histogramCount < 0 || minimum > end - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid staged player lengths.");

        var rows = new ResultRow[rowCount];
        var histogram = new JointReturn[histogramCount];
        for (int i = 0; i < rows.Length; ++i)
        {
            var key = ReadKey(reader);
            ulong rounds = reader.ReadUInt64();
            ulong hands = reader.ReadUInt64();
            ulong splits = reader.ReadUInt64();
            var moments = new Int128[momentCount];
            for (int j = 0; j < moments.Length; ++j)
            {
                ulong low = reader.ReadUInt64();
                long high = reader.ReadInt64();
                moments[j] = ((Int128)high << 64) | low;
            }
            Counters? counters = reader.ReadBoolean() ? new(reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64(),
                reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64(),
                reader.ReadUInt64()) : null;
            rows[i] = new(key, rounds, hands, splits, moments, counters);
        }
        for (int i = 0; i < histogram.Length; ++i)
            histogram[i] = new(ReadKey(reader), reader.ReadInt64(), reader.ReadInt64(), reader.ReadUInt64());
        if (reader.BaseStream.Position != end)
            throw new InvalidDataException("Staged player length mismatch.");
        return new(player.Coverage, player.WideMask, rows, histogram);
    }

    private static int MomentCount(Coverage coverage) => coverage.Flags.HasFlag(CollectionFlags.Higher) ? 14 : 5;

    private static void WriteKey(BinaryWriter writer, Bucket key)
    {
        writer.Write(key.Activity);
        writer.Write(key.Count.HasValue);
        writer.Write(key.Count.GetValueOrDefault());
        writer.Write(key.Depth);
    }

    private static Bucket ReadKey(BinaryReader reader)
    {
        int activity = reader.ReadInt32();
        bool hasCount = reader.ReadBoolean();
        int count = reader.ReadInt32();
        return new(activity, hasCount ? count : null, reader.ReadInt32());
    }
}
