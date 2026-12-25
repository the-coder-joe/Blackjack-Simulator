namespace Blackjack.Reference;

/// <summary>Ordinary casino games, played with published basic strategy and Hi-Lo.</summary>
public static class StandardGames
{
    /// <summary>Every combination of soft 17, double after split, late surrender and resplit aces at 1 to 8 decks.</summary>
    public static IReadOnlyList<Game> All { get; } = (
        from decks in new[] { 1, 2, 6, 8 }
        from h17 in new[] { false, true }
        from das in new[] { false, true }
        from surrender in new[] { false, true }
        from rsa in new[] { false, true }
        select Create(decks, h17, das, surrender, rsa)).ToArray();

    public static Game Create(int decks, bool h17, bool das, bool surrender, bool rsa) => Game.OnePlayer(
        $"{decks} deck {(h17 ? "H17" : "S17")}{(das ? " DAS" : "")}{(surrender ? " LS" : "")}{(rsa ? " RSA" : "")}",
        new Rules
        {
            Decks = decks, CutCards = 13 * decks + (decks < 3 ? 13 : 0), DealerHitsSoft17 = h17, DoubleAfterSplit = das,
            LateSurrenderUpcards = surrender ? Rules.AnyUpcard : Rules.Nothing, ResplitAces = rsa,
            Insurance = InsuranceOffer.AnyHand
        },
        new Player(BasicStrategy.ForShoe(h17, das), CountSystem.HiLo, InsureAt: 3));
}
