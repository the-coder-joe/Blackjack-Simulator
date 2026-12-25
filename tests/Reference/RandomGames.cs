namespace Blackjack.Reference;

/// <summary>
/// Invents unusual games. Random rules and deliberately bad strategies reach situations that basic strategy
/// almost never does, such as surrendering a split hand or doubling a soft 20.
/// </summary>
public static class RandomGames
{
    public static Game Create(int seed)
    {
        var random = new Random(seed);
        bool Chance(double probability) => random.NextDouble() < probability;
        T Pick<T>(params T[] options) => options[random.Next(options.Length)];
        HashSet<int> Subset(IEnumerable<int> values) => values.Where(_ => Chance(0.5)).ToHashSet();

        int playerCount = random.Next(1, 4);
        bool h17 = Chance(0.5);
        var players = Enumerable.Range(0, playerCount).Select(index => new Player(
            Chance(0.3) ? BasicStrategy.ForShoe(Chance(0.5), Chance(0.5)) : RandomStrategy(random),
            RandomCount(random),
            SecondSpotAt: Chance(0.5) ? random.Next(-2, 3) : null,
            InsureAt: Chance(0.7) ? random.Next(-3, 4) : null,
            // Somebody must open the table, so the first player always starts in their seat.
            BackCounting: Chance(0.4) ? new(index == 0 || Chance(0.5), random.Next(-1, 4), random.Next(-4, 1)) : null)).ToArray();
        // Every player keeps a place for the second spot, so shuffling the places tests dealing order.
        var seats = players.SelectMany((player, index) => player.SecondSpotAt is null
            ? new Seat[] { new(index, 1) } : [new(index, 1), new(index, 2)]).ToArray();
        random.Shuffle(seats);

        bool holeCard = Chance(0.6);
        var early = Chance(0.3) ? Subset(Rules.AnyUpcard) : [];
        var late = Chance(0.7) ? Subset(Rules.AnyUpcard.Except(early)) : [];
        int decks = random.Next(1 + seats.Length / 3, 9);
        int cut = Math.Min(random.Next(20, 40) + 16 * (seats.Length - 1), 26 * decks);
        var rules = new Rules
        {
            Decks = decks, CutCards = cut, RoundsPerShoe = Chance(0.2) ? random.Next(1, 4) : 0,
            BurnCards = random.Next(0, 4), DealerHitsSoft17 = h17, DealerHasHoleCard = holeCard,
            Liability = holeCard ? NaturalLiability.AllBets : Pick(Enum.GetValues<NaturalLiability>()),
            DoubleHardTotals = Chance(0.5) ? Rules.AnyTotal : Subset(Rules.AnyTotal),
            DoubleSoftTotals = Chance(0.5) ? Rules.AnyTotal : Subset(Rules.AnyTotal),
            DoubleAfterSplit = Chance(0.6), MaxHandsPerSpot = random.Next(1, 6), SplitUnlikeTens = Chance(0.5),
            ResplitAces = Chance(0.5), PlaySplitAces = Chance(0.5),
            EarlySurrenderUpcards = early, LateSurrenderUpcards = late,
            SurrenderAfterSplit = late.Count > 0 && Chance(0.5), SurrenderAfterHit = late.Count > 0 && Chance(0.5),
            Insurance = Pick(Enum.GetValues<InsuranceOffer>()), BlackjackPays = Pick((3, 2), (6, 5), (1, 1), (7, 5), (2, 1))
        };
        return new($"Random game {seed}", rules, players, seats);
    }

    private static CountSystem RandomCount(Random random)
    {
        if (random.Next(3) == 0) return CountSystem.HiLo;
        var tags = Enumerable.Range(0, 10).Select(_ => random.Next(-3, 4)).ToArray();
        return new(tags, (Rounding)random.Next(4), UsesTrueCount: random.Next(4) != 0, Start: random.Next(-8, 9));
    }

    private static Strategy RandomStrategy(Random random)
    {
        var chart = new Dictionary<Square, Play[]>();
        var deviations = new List<Deviation>();
        foreach (var square in BasicStrategy.ForShoe(false, true).Chart.Keys)
        {
            // Hitting or standing is always allowed, so ending with one of them means a play always exists.
            Play last = random.Next(2) == 0 ? Play.Hit : Play.Stand;
            Play[] special = [Play.Double, Play.Surrender, Play.Split];
            var plays = special.Where(play => (play != Play.Split || square.Grid == Grid.Pair) && random.Next(3) == 0).ToArray();
            random.Shuffle(plays);
            if (square is { Grid: Grid.Pair, Row: 1 }) chart[square] = [.. plays, Play.Split, Play.Stand];
            else if (square.Grid == Grid.Pair) chart[square] = random.Next(3) == 0 ? plays : [Play.Split, .. plays.Where(p => p != Play.Split)];
            else chart[square] = [.. plays, last];

            while (random.Next(5) == 0)
            {
                Play[] options = square.Grid == Grid.Pair ? [Play.Hit, Play.Stand, .. special] : [Play.Hit, Play.Stand, Play.Double, Play.Surrender];
                deviations.Add(new(square, options[random.Next(options.Length)], random.Next(2) == 0, random.Next(-4, 5)));
            }
        }
        chart = chart.ToDictionary(e => e.Key, e => e.Value.Distinct().ToArray());
        return new(chart, deviations);
    }
}
