namespace Blackjack.Reference;

/// <summary>One physical card. Faces 0-51 are A,A,A,A,2,2,2,2 ... K,K,K,K, the order used by scripted shoes.</summary>
public readonly record struct Card(byte Face)
{
    /// <summary>Ace 1, two 2 ... jack 11, queen 12, king 13.</summary>
    public int Rank => Face / 4 + 1;

    /// <summary>Blackjack value with the ace low: ace 1, all ten-valued cards 10.</summary>
    public int Value => Math.Min(Rank, 10);

    public override string ToString() => "A23456789TJQK"[Rank - 1].ToString();
}

/// <summary>A set of cards held by the dealer or a player.</summary>
public class Hand
{
    public List<Card> Cards { get; } = [];

    /// <summary>Total counting every ace as 1.</summary>
    private int HardTotal { get { int sum = 0; foreach (var card in Cards) sum += card.Value; return sum; } }
    private bool HasAce { get { foreach (var card in Cards) if (card.Value == 1) return true; return false; } }

    /// <summary>True when one ace can count as 11 without busting.</summary>
    public bool IsSoft => HasAce && HardTotal + 10 <= 21;
    public int Total => IsSoft ? HardTotal + 10 : HardTotal;
    public bool IsBust => Total > 21;

    /// <summary>An ace and a ten-valued card. Whether it is paid as a blackjack depends on splitting.</summary>
    public bool IsTwoCard21 => Cards.Count == 2 && Total == 21;

    public override string ToString() => string.Concat(Cards) + $" ({(IsSoft ? "soft " : "")}{Total})";
}

/// <summary>A round needed more cards than were left behind the cut card.</summary>
public sealed class ShoeEmptyException() : Exception("The shoe ran out of cards.");

/// <summary>A shuffled shoe, dealt from the front.</summary>
public sealed class Shoe(Card[] cards)
{
    public int Size => cards.Length;
    public int Dealt { get; private set; }
    public int Remaining => Size - Dealt;
    public Card Draw() => Dealt < Size ? cards[Dealt++] : throw new ShoeEmptyException();

    /// <summary>Fisher-Yates shuffle of the given number of decks.</summary>
    public static Card[] Shuffle(int decks, Random random)
    {
        var cards = new Card[decks * 52];
        for (int i = 0; i < cards.Length; i++) cards[i] = new((byte)(i % 52));
        for (int last = cards.Length - 1; last > 0; last--)
        {
            int chosen = random.Next(last + 1);
            (cards[last], cards[chosen]) = (cards[chosen], cards[last]);
        }
        return cards;
    }
}
