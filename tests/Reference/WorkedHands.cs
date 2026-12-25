namespace Blackjack.Reference;

/// <summary>Hands worked out on paper. They test the reference simulator without involving the engine.</summary>
public static class WorkedHands
{
    private static readonly Rules Any = new() { RoundsPerShoe = 1, LateSurrenderUpcards = Rules.AnyUpcard };
    private static readonly Rules Early = Any with { LateSurrenderUpcards = Rules.Nothing, EarlySurrenderUpcards = Rules.AnyUpcard };
    private static readonly Rules NoHoleCard = Any with { DealerHasHoleCard = false, LateSurrenderUpcards = Rules.Nothing };

    public static int Run()
    {
        // Cards are dealt in this order: player, dealer upcard, player, dealer hole card (if any), then draws.
        (string Why, string Cards, Rules Rules, decimal Net)[] hands =
        [
            ("20 beats 19", "T9TT", Any, 1),
            ("equal totals push", "T9 9T", Any, 0),
            ("blackjack pays 3 to 2", "A9KT", Any, 1.5m),
            ("blackjack pays 6 to 5", "A9KT", Any with { BlackjackPays = (6, 5) }, 1.2m),
            ("two blackjacks push", "ATKA", Any, 0),
            ("dealer blackjack beats 20", "TTTA", Any, -1),
            ("late surrender loses half", "TT69", Any, -0.5m),
            ("late surrender does not escape a blackjack", "TT6A", Any, -1),
            ("early surrender does", "TT6A", Early, -0.5m),
            ("early surrender gives up hard 5 against an ace", "2A3 9", Early, -0.5m),
            // Two eights split into 18 and 18 against the dealer's 19.
            ("early surrender still splits eights against a 9", "8 9 8 T T T", Early, -2),
            ("double 11 and win, dealer 16 busts", "665TTT", Any, 2),
            ("double 11 and lose", "6T5T2", Any, -2),
            ("a player bust loses even if the dealer would bust", "T7 6 9 T", Any with { LateSurrenderUpcards = Rules.Nothing }, -1),
            ("dealer stands on soft 17", "T6 8A", Any, 1),
            ("dealer hits soft 17 and reaches 20", "T6 8A3", Any with { DealerHitsSoft17 = true }, -1),
            // 8+3 doubles and draws T for 21, 8+T is 18. Dealer 6+T draws 4 for 20.
            ("split, double one half: +2 and -1", "8 6 8 T 3 T T 4", Any, 1),
            ("split aces get one card, 21 pays even money", "A 6 A T K 5 T", Any, 2),
            // Resplit: 8,8 -> 8+8 again -> 8+T, 8+T, 8+T. Dealer 6+T draws T and busts.
            ("three split hands win", "8 6 8 T 8 T T T T", Any, 3),
            ("the hand limit stops a second split, 16 stands against 6", "8 6 8 T 8 T T", Any with { MaxHandsPerSpot = 2 }, 2),
            ("no hole card: a doubled bet is lost to a blackjack", "6T5 9 A", NoHoleCard, -2),
            ("no hole card: only the original bet is lost", "6T5 9 A", NoHoleCard with { Liability = NaturalLiability.OriginalBet }, -1),
            ("no hole card: two blackjacks push", "ATK A", NoHoleCard, 0),
        ];
        foreach (var hand in hands)
            Expect(hand.Why, hand.Net, Play(hand.Cards, hand.Rules, null).FirstSpot);

        var insured = Any with { Insurance = InsuranceOffer.AnyHand };
        Expect("insurance pays 2 to 1 on half a bet", 0, Play("TAT T", insured, 0 - 9).FirstSpot);
        Expect("losing insurance costs half a bet", 0.5m, Play("TAT 8", insured, -9).FirstSpot);
        Expect("insured blackjack against blackjack is even money", 1, Play("KAA T", insured, -9).FirstSpot);

        CheckCounts();
        return hands.Length + 3;
    }

    private static PlayerRound Play(string text, Rules rules, int? insureAt)
    {
        var cards = text.Where(c => c != ' ').Select(c => new Card((byte)("A23456789TJQK".IndexOf(c) * 4))).ToArray();
        var filler = Enumerable.Repeat(new Card(4), 100);
        var player = new Player(BasicStrategy.ForShoe(rules.DealerHitsSoft17, true), CountSystem.HiLo, InsureAt: insureAt);
        return new Table(rules, [player], [new(0, 1)]).PlayShoe([.. cards, .. filler])[0][0];
    }

    private static void CheckCounts()
    {
        // Running count -3 with two decks left is -1.5.
        foreach (var (rounding, expected) in new[] { (Rounding.Floor, -2), (Rounding.Truncate, -1),
            (Rounding.NearestTiesUp, -1), (Rounding.NearestTiesEven, -2) })
            Expect($"-1.5 with {rounding}", expected, new CountSystem(CountSystem.HiLo.Tags, rounding).Signal(-3, 104));
        Expect("+7 with 2.5 decks left is 2.8", 2, CountSystem.HiLo.Signal(7, 130));
        Expect("+7 with 2.5 decks left rounds to 3", 3, (CountSystem.HiLo with { Rounding = Rounding.NearestTiesUp }).Signal(7, 130));
    }

    private static void Expect(string why, decimal expected, decimal actual)
    {
        if (expected != actual) throw new InvalidOperationException($"Worked hand failed: {why}. Expected {expected}, got {actual}.");
    }
}
