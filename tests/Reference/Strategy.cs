namespace Blackjack.Reference;

[Flags]
public enum Play { None = 0, Hit = 1, Stand = 2, Double = 4, Split = 8, Surrender = 16 }

public enum Grid { Hard, Soft, Pair }

/// <summary>One square of a strategy chart. Row is a total, or a card value (ace 1) for pairs. Upcard ace is 1.</summary>
public readonly record struct Square(Grid Grid, int Row, int Upcard);

/// <summary>Use this play instead of the chart when the count is at or beyond the limit.</summary>
public sealed record Deviation(Square Square, Play Play, bool AtLeast, int Limit)
{
    public bool Applies(int count) => AtLeast ? count >= Limit : count <= Limit;
}

/// <summary>
/// A complete playing strategy. Each square lists plays in order of preference, for example double, then hit.
/// An empty pair square means "play it as an ordinary total".
/// </summary>
public sealed class Strategy(IReadOnlyDictionary<Square, Play[]> chart, IReadOnlyList<Deviation>? deviations = null)
{
    private readonly Play[]?[] squares = Index(chart);
    private readonly ILookup<Square, Deviation> bySquare = (deviations ?? []).ToLookup(d => d.Square);

    public IReadOnlyDictionary<Square, Play[]> Chart => chart;
    public IReadOnlyList<Deviation> Deviations => deviations ?? [];

    /// <summary>The first preferred play that the rules allow, looking at the pair first and then the total.</summary>
    public Play Choose(Hand hand, bool isPair, int upcard, int count, Play allowed)
    {
        if (isPair)
        {
            var play = FromSquare(new(Grid.Pair, hand.Cards[0].Value, upcard), count, allowed);
            if (play != Play.None) return play;
        }
        var total = FromSquare(new(hand.IsSoft ? Grid.Soft : Grid.Hard, hand.Total, upcard), count, allowed);
        return total != Play.None ? total
            : throw new InvalidOperationException($"No allowed play for {hand} against {upcard}.");
    }

    private Play FromSquare(Square square, int count, Play allowed)
    {
        if (deviations is not null)
            foreach (var deviation in bySquare[square])
                if (deviation.Applies(count) && allowed.HasFlag(deviation.Play)) return deviation.Play;
        foreach (var play in squares[Position(square)] ?? [])
            if (allowed.HasFlag(play)) return play;
        return Play.None;
    }

    private static int Position(Square square) => ((int)square.Grid * 21 + square.Row) * 11 + square.Upcard;
    private static Play[]?[] Index(IReadOnlyDictionary<Square, Play[]> chart)
    {
        var result = new Play[]?[3 * 21 * 11];
        foreach (var (square, plays) in chart) result[Position(square)] = plays;
        return result;
    }
}

/// <summary>
/// Published basic strategy for four to eight decks, typed out as charts so it can be compared by eye with
/// https://wizardofodds.com/games/blackjack/strategy/4-decks/.
/// </summary>
public static class BasicStrategy
{
    // H hit, S stand, D double or hit, d double or stand, P split, R surrender or hit, r surrender or stand,
    // p surrender or split, . play as an ordinary total.
    //                    2345 6789 TA
    private const string Hard = """
         4                HHHH HHHH HH
         5                HHHH HHHH HH
         6                HHHH HHHH HH
         7                HHHH HHHH HH
         8                HHHH HHHH HH
         9                HDDD DHHH HH
        10                DDDD DDDD HH
        11                DDDD DDDD DH
        12                HHSS SHHH HH
        13                SSSS SHHH HH
        14                SSSS SHHH HH
        15                SSSS SHHH RH
        16                SSSS SHHR RR
        17                SSSS SSSS SS
        18                SSSS SSSS SS
        19                SSSS SSSS SS
        20                SSSS SSSS SS
        """;
    private const string Soft = """
        12                HHHH HHHH HH
        13                HHHD DHHH HH
        14                HHHD DHHH HH
        15                HHDD DHHH HH
        16                HHDD DHHH HH
        17                HDDD DHHH HH
        18                Sddd dSSH HH
        19                SSSS SSSS SS
        20                SSSS SSSS SS
        """;
    private const string PairsWithDoubleAfterSplit = """
         1                PPPP PPPP PP
         2                PPPP PP.. ..
         3                PPPP PP.. ..
         4                ...P P... ..
         5                .... .... ..
         6                PPPP P... ..
         7                PPPP PP.. ..
         8                PPPP PPPP PP
         9                PPPP P.PP ..
        10                .... .... ..
        """;

    /// <summary>
    /// Published early surrender for four to eight decks: https://wizardofodds.com/games/blackjack/surrender/.
    /// Against 2 through 9 the dealer cannot have a blackjack, so the choice matches late surrender.
    /// </summary>
    public static bool SurrendersEarly(Hand hand, int upcard, bool dealerHitsSoft17, bool canSplit)
    {
        if (hand.IsSoft) return false;
        int total = hand.Total;
        bool pairOfEights = hand.Cards.All(card => card.Rank == 8);
        return upcard switch
        {
            1 => total is >= 5 and <= 7 or >= 12 and <= 17 || (total == 4 && dealerHitsSoft17),
            10 => total is >= 14 and <= 16,
            9 => total == 16 && !(pairOfEights && canSplit),
            _ => false
        };
    }

    public static Strategy ForShoe(bool dealerHitsSoft17, bool doubleAfterSplit)
    {
        var chart = new Dictionary<Square, Play[]>();
        Read(chart, Grid.Hard, Hard);
        Read(chart, Grid.Soft, Soft);
        Read(chart, Grid.Pair, PairsWithDoubleAfterSplit);
        const int ace = 1;
        if (dealerHitsSoft17)
        {
            chart[new(Grid.Hard, 11, ace)] = Plays('D');
            chart[new(Grid.Hard, 15, ace)] = Plays('R');
            chart[new(Grid.Hard, 17, ace)] = Plays('r');
            chart[new(Grid.Soft, 18, 2)] = Plays('d');
            chart[new(Grid.Soft, 19, 6)] = Plays('d');
            chart[new(Grid.Pair, 8, ace)] = Plays('p');
        }
        if (!doubleAfterSplit)
            foreach (var (row, upcard) in new[] { (2, 2), (2, 3), (3, 2), (3, 3), (4, 5), (4, 6), (6, 2) })
                chart[new(Grid.Pair, row, upcard)] = Plays('.');
        return new(chart);
    }

    private static void Read(Dictionary<Square, Play[]> chart, Grid grid, string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string cells = string.Concat(parts[1..]);
            for (int column = 0; column < 10; column++)
            {
                int upcard = column == 9 ? 1 : column + 2;
                chart[new(grid, int.Parse(parts[0]), upcard)] = Plays(cells[column]);
            }
        }
    }

    private static Play[] Plays(char code) => code switch
    {
        'H' => [Play.Hit],
        'S' => [Play.Stand],
        'D' => [Play.Double, Play.Hit],
        'd' => [Play.Double, Play.Stand],
        'P' => [Play.Split],
        'R' => [Play.Surrender, Play.Hit],
        'r' => [Play.Surrender, Play.Stand],
        'p' => [Play.Surrender, Play.Split],
        '.' => [],
        _ => throw new ArgumentException($"Unknown chart code {code}.")
    };
}
