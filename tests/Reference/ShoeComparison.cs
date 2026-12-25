using Blackjack.Application;

namespace Blackjack.Reference;

/// <summary>
/// Gives both simulators the same shuffled shoe and compares every round. The engine reports totals per count
/// and depth. No two rounds in a shoe start at the same depth, so each total describes exactly one round.
/// </summary>
public static class ShoeComparison
{
    /// <summary>Everything compared for one player in one round. Money is in starting bets.</summary>
    private sealed record Line(int Player, int Depth, int Count, int Spots, decimal First, decimal Second,
        int Hits, int Stands, int Doubles, int Splits, int Surrenders, int InsuranceBets);

    /// <summary>Returns the rounds compared. Throws with a full account of the first round that differs.</summary>
    public static int Run(Game game, int shoes, int seed)
    {
        const CollectionFlags everything = CollectionFlags.Actions | CollectionFlags.Distribution;
        using var plan = new NativePlan(Engine.Configure(game, 1, depthWidth: 1, everything));
        var table = new Table(game.Rules, game.Players, game.Seats);
        int rounds = 0;
        for (int i = 0; i < shoes; i++)
        {
            var cards = Shoe.Shuffle(game.Rules.Decks, new Random(HashCode(seed, i)));
            List<Line> expected;
            try { expected = ReferenceLines(table.PlayShoe(cards)); }
            catch (ShoeEmptyException) { ExpectEngineRunsOut(plan, cards); continue; }
            var batch = Deal(plan, cards);
            var actual = EngineLines(batch);
            if (!expected.SequenceEqual(actual)) throw new MismatchException(Describe(game, cards, seed, i, expected, actual));
            rounds += (int)batch.DealerRounds;
        }
        return rounds;
    }

    private static BatchResult Deal(NativePlan plan, Card[] cards) =>
        plan.Scripted(new(1, 1, 0, 0, 1), cards.Select(card => card.Face).ToArray());

    private static void ExpectEngineRunsOut(NativePlan plan, Card[] cards)
    {
        try { Deal(plan, cards); }
        catch (NativeSimulationException) { return; }
        throw new MismatchException("The reference ran out of cards but the engine did not.");
    }

    /// <summary>A fixed mixing step, because System.HashCode changes between processes.</summary>
    private static int HashCode(int seed, int shoe) => unchecked(seed * 1_000_003 + shoe);

    private static List<Line> ReferenceLines(List<PlayerRound[]> rounds) => Sort(
        from round in rounds
        from item in round.Select((result, player) => (result, player))
        let r = item.result
        select new Line(item.player, r.Depth, Math.Clamp(r.Count, -Engine.MaxCount, Engine.MaxCount), !r.Played ? 0 : r.PlayedSecondSpot ? 2 : 1,
            r.FirstSpot, r.SecondSpot, r.Hits, r.Stands, r.Doubles, r.Splits, r.Surrenders, r.InsuranceBets));

    private static List<Line> EngineLines(BatchResult batch)
    {
        var lines = new List<Line>();
        foreach (var player in batch.Players)
        {
            var money = player.Histogram.ToDictionary(entry => entry.Key);
            foreach (var row in player.Rows)
            {
                if (row.Rounds != 1 || row.Key.Activity is not (0 or 1 or 2))
                    throw new InvalidDataException($"Expected one round per row, found {row}.");
                int spots = row.Key.Activity;      // 0 watched, 1 or 2 spots played
                var (x, y) = spots == 0 ? (0, 0) : (money[row.Key].X, money[row.Key].Y);
                var extra = row.Extras!.Value;
                CheckTotals(row, x, y, spots, extra);
                lines.Add(new(player.Coverage.Player, row.Key.Depth, row.Key.Count!.Value, spots,
                    (decimal)x / batch.Scale, (decimal)y / batch.Scale, (int)extra.Hit, (int)extra.Stand,
                    (int)extra.Double, (int)extra.Split, (int)extra.Surrender, (int)extra.Insurance));
            }
        }
        return Sort(lines);
    }

    /// <summary>The engine stores the same round several ways. They must agree with each other.</summary>
    private static void CheckTotals(ResultRow row, long x, long y, int spots, Counters extra)
    {
        Int128[] moments = [x, y, (Int128)x * x, (Int128)y * y, (Int128)x * y];
        if (!row.Moments.Take(5).SequenceEqual(moments) || row.OriginalHands != (ulong)spots || row.SplitHands != extra.Split)
            throw new InvalidDataException($"The engine's totals disagree with its own distribution: {row}.");
    }

    private static List<Line> Sort(IEnumerable<Line> lines) => lines.OrderBy(l => l.Player).ThenBy(l => l.Depth).ToList();

    private static string Describe(Game game, Card[] cards, int seed, int shoe, List<Line> expected, List<Line> actual)
    {
        // The earliest difference is the cause. Later rounds may differ only because more cards were used.
        int depth = expected.Except(actual).Concat(actual.Except(expected)).Min(line => line.Depth);
        string At(List<Line> lines) => string.Join("\n    ", lines.Where(line => line.Depth == depth).DefaultIfEmpty());
        var log = new List<string>();
        try { new Table(game.Rules, game.Players, game.Seats) { Log = log.Add }.PlayShoe(cards); }
        catch (Exception error) { log.Add(error.Message); }
        int start = log.FindIndex(line => line.StartsWith($"--- {depth} "));
        int end = log.FindIndex(start + 1, line => line.StartsWith("---"));
        // A round missing on one side means the round before it used a different number of cards.
        bool cardsDiffer = expected.All(line => line.Depth != depth) || actual.All(line => line.Depth != depth);
        if (cardsDiffer && start > 0) start = log.FindLastIndex(start - 1, line => line.StartsWith("---"));
        var story = log.Take(end < 0 ? log.Count : end).Skip(Math.Max(start, 0));
        return $"""
            {game.Name}, seed {seed}, shoe {shoe}: first difference after {depth} cards
              Rules: {Describe(game.Rules)}
              Cards from there: {string.Join(' ', cards.Skip(depth).Take(30))}
              Reference:
                {At(expected)}
              Engine:
                {At(actual)}
              Reference play:
                {string.Join("\n    ", story)}
            """;
    }

    private static string Describe(Rules rules) => System.Text.RegularExpressions.Regex.Replace(rules.ToString(), @"\w+ = System[^,]*, ", "") + $" DoubleHard=[{string.Join(',', rules.DoubleHardTotals)}]" +
        $" DoubleSoft=[{string.Join(',', rules.DoubleSoftTotals)}] Early=[{string.Join(',', rules.EarlySurrenderUpcards)}]" +
        $" Late=[{string.Join(',', rules.LateSurrenderUpcards)}]";
}

public sealed class MismatchException(string message) : Exception(message);
