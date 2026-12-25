using Blackjack.Application;
using System.Security.Cryptography;

internal static class SplitFrames
{
    internal static void Verify()
    {
        const string standard = "standard";
        const string histogram = "jointHistogram";
        const int splitLimit = 192;
        const int unsplitLimit = 1024;
        string[] kinds = [standard, "higherMoments", "equalUnitSigns", "actions", histogram];
        var coverage = new Coverage(Flags: CollectionFlags.Higher | CollectionFlags.Signs |
            CollectionFlags.Actions | CollectionFlags.Distribution);
        var player = new PlayerSchema(Guid.NewGuid(), coverage, 1, "exactTicks", 3, false);
        var headers = new[] { 5UL, 6UL, 7UL }.Select(batch =>
            new BatchHeader(new(1, 2, batch, 9, 1), 3, new() { [player.PlayerId] = 3 })).ToArray();
        var batches = headers.Select(header => MakeBatch(header.Identity.Batch)).ToArray();
        var split = kinds.ToDictionary(kind => kind,
            kind => Columns.Encode(player, kind, batches, splitLimit).ToArray());
        var decoded = Columns.Decode(player, headers, kind => split[kind]).ToArray();
        if (!decoded.Select(batch => batch.Batch).SequenceEqual(batches.Select(batch => batch.Batch)))
            throw new InvalidOperationException("Split frames changed the batches in the group.");

        foreach (var kind in kinds)
        {
            if (split[kind].Length < 2)
                throw new InvalidOperationException($"The {kind} fixture did not split into multiple frames.");
            var unsplit = Columns.Encode(player, kind, batches, unsplitLimit).Single();
            var roundTrip = Columns.Encode(player, kind, decoded, unsplitLimit).Single();
            if (!roundTrip.AsSpan().SequenceEqual(unsplit))
                throw new InvalidOperationException($"Split frames changed the decoded {kind} payload.");

            using var expectedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var actualHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int expectedParts = Columns.HashCanonicalFrames(player, kind, [unsplit], unsplitLimit, true, expectedHash);
            int actualParts = Columns.HashCanonicalFrames(player, kind, split[kind], unsplitLimit, false, actualHash);
            if (expectedParts != 1 || actualParts != expectedParts ||
                !actualHash.GetHashAndReset().AsSpan().SequenceEqual(expectedHash.GetHashAndReset()))
                throw new InvalidOperationException($"Split frames changed the canonical {kind} hash.");
        }

        CheckDuplicate(standard, "Unsorted or duplicate standard key.");
        CheckDuplicate(histogram, "Unsorted or duplicate histogram key.");
        Console.WriteLine("Split frames preserved exact payloads and canonical hashes and rejected duplicate keys.");

        StoredPlayer MakeBatch(ulong batch)
        {
            var rows = new ResultRow[3];
            var returns = new JointReturn[rows.Length];
            for (int depth = 0; depth < rows.Length; depth++)
            {
                var key = new Bucket(1, -1, depth);
                long profit = (long)batch + depth;
                rows[depth] = new(key, 1, 1, 0,
                    [profit, 0, profit * profit, 0, 0, profit * profit * profit, 0, 0, 0,
                     profit * profit * profit * profit, 0, 0, 0, 0],
                    new(0, 0, 1, (ulong)depth, 1, 0, 0, 0, 0));
                returns[depth] = new(key, profit, 0, 1);
            }
            return new(batch, new(coverage, player.WideMask, rows, returns));
        }

        void CheckDuplicate(string kind, string expectedMessage)
        {
            int rowBytes = Columns.Describe(player, kind).Sum(Columns.Width);
            var frames = Columns.Encode(player, kind, batches, rowBytes).ToArray();
            byte[][] corrupt = [frames[0], .. frames];
            try
            {
                _ = Columns.Decode(player, headers, name => name == kind ? corrupt : split[name]).ToArray();
            }
            catch (InvalidDataException ex) when (ex.Message == expectedMessage)
            {
                return;
            }
            throw new InvalidOperationException($"Duplicate {kind} keys in adjacent frames were accepted.");
        }
    }
}
