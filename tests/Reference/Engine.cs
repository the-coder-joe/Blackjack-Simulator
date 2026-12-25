using Blackjack.Application;

namespace Blackjack.Reference;

/// <summary>A complete table description that both simulators can play.</summary>
public sealed record Game(string Name, Rules Rules, IReadOnlyList<Player> Players, IReadOnlyList<Seat> Seats)
{
    public static Game OnePlayer(string name, Rules rules, Player player) => new(name, rules, [player], [new(0, 1)]);
}

/// <summary>Translates a <see cref="Game"/> to the C++ engine's settings and reads its results back.</summary>
public static class Engine
{
    public static SimulationConfig Configure(Game game, ulong maxShoes, int depthWidth, CollectionFlags collect)
    {
        var rules = game.Rules;
        return new()
        {
            Decks = rules.Decks, Cut = rules.CutCards, FixedRounds = rules.RoundsPerShoe, Burns = rules.BurnCards,
            HitSoft17 = rules.DealerHitsSoft17, DoubleAfterSplit = rules.DoubleAfterSplit,
            ResplitAces = rules.ResplitAces, HitSplitAces = rules.PlaySplitAces,
            MaxHands = rules.MaxHandsPerSpot, EqualValuePairs = rules.SplitUnlikeTens,
            DealerSequence = rules.DealerHasHoleCard ? DealerSequence.AmericanPeek : DealerSequence.Delayed,
            Liability = rules.Liability switch
            {
                NaturalLiability.AllBets => Liability.All,
                NaturalLiability.OriginalBet => Liability.Original,
                NaturalLiability.OriginalAndBustedSplits => Liability.OriginalAndBustedSplitBases,
                _ => Liability.BustedPlusOne
            },
            Insurance = rules.Insurance switch
            {
                InsuranceOffer.None => Insurance.Disabled,
                InsuranceOffer.AnyHand => Insurance.All,
                _ => Insurance.NaturalsOnly
            },
            DoubleHard = Mask(rules.DoubleHardTotals), DoubleSoft = Mask(rules.DoubleSoftTotals),
            EarlyUpcards = Mask(rules.EarlySurrenderUpcards), LateUpcards = Mask(rules.LateSurrenderUpcards),
            SurrenderAfterSplit = rules.SurrenderAfterSplit, SurrenderMulti = rules.SurrenderAfterHit,
            NaturalNumerator = (uint)rules.BlackjackPays.Win, NaturalDenominator = (uint)rules.BlackjackPays.Per,
            MaxShoes = maxShoes,
            Players = game.Players.Select(player => new PlayerConfig(
                SecondAt: player.SecondSpotAt, CountTags: CountText(player.Count), Strategy: StrategyText(player.Strategy),
                InitialRunningCount: player.Count.Start, InsuranceThreshold: player.InsureAt,
                InitiallyPlaying: player.BackCounting?.StartsPlaying ?? true,
                EnterAt: player.BackCounting?.EnterAt ?? int.MinValue, LeaveAt: player.BackCounting?.LeaveAt ?? int.MinValue)).ToArray(),
            Seats = game.Seats.Select(seat => new Application.Seat(seat.Player, seat.Spot)).ToArray(),
            Coverage = game.Players.Select((player, index) => new Coverage(index, collect,
                player.Count.UsesTrueCount ? CountKey.Rounded : CountKey.Running, DepthWidth: depthWidth,
                Minimum: -MaxCount, Maximum: MaxCount)).ToArray()
        };
    }

    /// <summary>The engine groups counts beyond this limit with the limit.</summary>
    public const int MaxCount = 60;

    private static uint Mask(IEnumerable<int> values) => values.Aggregate(0u, (mask, value) => mask | 1u << value);

    private static string CountText(CountSystem count) => string.Join(',', count.Tags) +
        (!count.UsesTrueCount ? ";mode=running" : ";round=" + count.Rounding switch
        {
            Rounding.Floor => "floor", Rounding.Truncate => "truncate", Rounding.NearestTiesUp => "up", _ => "even"
        });

    /// <summary>Writes out every square, so the engine's own built-in chart is never used.</summary>
    private static string StrategyText(Strategy strategy)
    {
        var chart = strategy.Chart.Select(entry =>
            $"= {Name(entry.Key)} {(entry.Value.Length == 0 ? "-" : string.Concat(entry.Value.Select(Letter)))}");
        var deviations = strategy.Deviations.Select(d =>
            $"+ {Name(d.Square)} {Letter(d.Play)} {(d.AtLeast ? ">=" : "<=")}{d.Limit}");
        return string.Join('\n', chart.Concat(deviations));
    }

    private static string Name(Square square) => $"{square.Grid.ToString()[0]} {square.Row} {square.Upcard}";
    private static char Letter(Play play) => play switch
    {
        Play.Hit => 'H', Play.Stand => 'S', Play.Double => 'D', Play.Split => 'P', _ => 'R'
    };
}
