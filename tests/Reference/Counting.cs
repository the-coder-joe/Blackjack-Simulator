namespace Blackjack.Reference;

public enum Rounding { Floor, Truncate, NearestTiesUp, NearestTiesEven }

/// <summary>A card-counting system. Tags are listed A, 2, 3 ... 9, ten.</summary>
public sealed record CountSystem(int[] Tags, Rounding Rounding = Rounding.Floor, bool UsesTrueCount = true, int Start = 0)
{
    public static readonly CountSystem HiLo = new([-1, 1, 1, 1, 1, 1, 0, 0, 0, -1]);

    public int Tag(Card card) => Tags[card.Value - 1];

    /// <summary>
    /// The number the player acts on. A true count is the running count divided by the decks not yet dealt.
    /// Unseen cards such as burns and the hole card have been dealt.
    /// </summary>
    public int Signal(int runningCount, int cardsRemaining) =>
        UsesTrueCount ? Divide(runningCount * 52, cardsRemaining, Rounding) : runningCount;

    /// <summary>Exact integer division with the chosen rounding. The divisor is positive.</summary>
    public static int Divide(int value, int divisor, Rounding rounding)
    {
        int floor = (int)Math.Floor((decimal)value / divisor);
        int left = value - floor * divisor;       // 0 <= left < divisor
        bool up = rounding switch
        {
            Rounding.Floor => false,
            Rounding.Truncate => value < 0 && left > 0,
            Rounding.NearestTiesUp => 2 * left >= divisor,
            Rounding.NearestTiesEven => 2 * left > divisor || (2 * left == divisor && floor % 2 != 0),
            _ => throw new ArgumentOutOfRangeException(nameof(rounding))
        };
        return up ? floor + 1 : floor;
    }
}
