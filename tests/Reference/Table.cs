namespace Blackjack.Reference;

/// <summary>One person. They play a second spot when SecondSpotAt is set and the count is at least that high.</summary>
public sealed record Player(Strategy Strategy, CountSystem Count, int? SecondSpotAt = null, int? InsureAt = null,
    BackCounting? BackCounting = null);

/// <summary>
/// Playing only part of the shoe. A watching player sits down when the count reaches EnterAt. A playing player
/// stops when it falls to LeaveAt, but always plays at least one round first. They keep counting while watching.
/// </summary>
public sealed record BackCounting(bool StartsPlaying, int EnterAt, int LeaveAt);

/// <summary>A place at the table, in dealing order. Spot is 1 or 2.</summary>
public readonly record struct Seat(int Player, int Spot);

/// <summary>What one player did and won in one round, in units of the starting bet on each spot.</summary>
public sealed class PlayerRound
{
    /// <summary>Cards dealt, including burns, before the round.</summary>
    public required int Depth { get; init; }
    /// <summary>The count before the round.</summary>
    public required int Count { get; init; }
    /// <summary>False when they only watched.</summary>
    public required bool Played { get; init; }
    public bool PlayedSecondSpot { get; init; }
    public decimal FirstSpot { get; set; }
    public decimal SecondSpot { get; set; }
    public int Hits { get; set; }
    public int Stands { get; set; }
    public int Doubles { get; set; }
    public int Splits { get; set; }
    public int Surrenders { get; set; }
    public int InsuranceBets { get; set; }
}

/// <summary>
/// A blackjack table that plays one round at a time in the order a real dealer would.
/// It favors being easy to check over speed. Money is in units of the starting bet.
/// </summary>
public sealed class Table(Rules rules, IReadOnlyList<Player> players, IReadOnlyList<Seat> seats)
{
    private sealed class PlayerHand : Hand
    {
        public bool FromSplit;          // either half of a split
        public bool AddedBySplit;       // the half that needed a new bet
        public bool Doubled;
        public bool Surrendered;
        public decimal Bet => Doubled ? 2 : 1;
        public bool IsSplitAce => FromSplit && Cards[0].Value == 1;
    }

    /// <summary>One starting bet and every hand split from it.</summary>
    private sealed class Spot(Seat seat)
    {
        public readonly Seat Seat = seat;
        public readonly List<PlayerHand> Hands = [new()];
        public bool Insured;
        public bool SurrenderedEarly;
        public bool HasNatural => Hands.Count == 1 && Hands[0].IsTwoCard21 && !Hands[0].FromSplit;
    }

    private readonly int[] runningCounts = new int[players.Count];
    private readonly bool[] isPlaying = new bool[players.Count];
    private Shoe shoe = null!;
    private PlayerRound[] results = [];

    /// <summary>Optional play-by-play for investigating a difference.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>
    /// Plays until the cut card, the round limit or an empty table. Returns one array per round, indexed by player.
    /// </summary>
    public List<PlayerRound[]> PlayShoe(Card[] cards)
    {
        shoe = new(cards);
        for (int i = 0; i < players.Count; i++) runningCounts[i] = players[i].Count.Start;
        for (int i = 0; i < rules.BurnCards; i++) shoe.Draw();
        for (int i = 0; i < players.Count; i++) isPlaying[i] = players[i].BackCounting?.StartsPlaying ?? true;

        var rounds = new List<PlayerRound[]>();
        while (rules.RoundsPerShoe > 0 ? rounds.Count < rules.RoundsPerShoe : shoe.Remaining > rules.CutCards)
        {
            for (int i = 0; i < players.Count; i++)
                isPlaying[i] = WantsToPlay(i, isFirstRound: rounds.Count == 0);
            if (!isPlaying.Contains(true)) break;
            rounds.Add(PlayRound());
        }
        return rounds;
    }

    private bool WantsToPlay(int player, bool isFirstRound)
    {
        if (players[player].BackCounting is not { } plan) return true;
        if (isPlaying[player]) return isFirstRound || CurrentCount(player) > plan.LeaveAt;
        return CurrentCount(player) >= plan.EnterAt;
    }

    private PlayerRound[] PlayRound()
    {
        results = new PlayerRound[players.Count];
        for (int i = 0; i < players.Count; i++)
        {
            int count = CurrentCount(i);
            results[i] = new() { Depth = shoe.Dealt, Count = count, Played = isPlaying[i],
                PlayedSecondSpot = isPlaying[i] && players[i].SecondSpotAt <= count };
        }
        Log?.Invoke($"--- {shoe.Dealt} cards dealt, counts {string.Join(", ", results.Select(r => r.Count))}");

        var spots = new List<Spot>();
        foreach (var seat in seats)
            if (seat.Spot == 1 ? results[seat.Player].Played : results[seat.Player].PlayedSecondSpot) spots.Add(new(seat));

        var dealer = new Hand();
        foreach (var spot in spots) spot.Hands[0].Cards.Add(DrawFaceUp());
        dealer.Cards.Add(DrawFaceUp());
        int upcard = dealer.Cards[0].Value;
        foreach (var spot in spots) spot.Hands[0].Cards.Add(DrawFaceUp());
        Card? holeCard = rules.DealerHasHoleCard ? shoe.Draw() : null;

        if (upcard == 1) OfferInsurance(spots);
        if (rules.EarlySurrenderUpcards.Contains(upcard)) OfferEarlySurrender(spots, upcard);

        bool dealerHasNatural = false;
        if (upcard is 1 or 10 && holeCard is Card hole && upcard + hole.Value == 11)
        {
            // The dealer checked and found a blackjack, so nobody plays.
            dealer.Cards.Add(TurnUp(hole));
            dealerHasNatural = true;
        }
        else
        {
            foreach (var spot in spots)
                if (!spot.HasNatural && !spot.SurrenderedEarly) PlaySpot(spot, upcard);
            dealerHasNatural = FinishDealer(dealer, holeCard, spots);
        }

        foreach (var spot in spots)
        {
            decimal net = Settle(spot, dealerHasNatural, dealer);
            if (spot.Seat.Spot == 1) results[spot.Seat.Player].FirstSpot = net;
            else results[spot.Seat.Player].SecondSpot = net;
            Log?.Invoke($"Player {spot.Seat.Player} spot {spot.Seat.Spot}: {string.Join(" | ", spot.Hands)} " +
                $"against {dealer} nets {net}");
        }
        return results;
    }

    // ----- Decisions -----

    private void OfferInsurance(List<Spot> spots)
    {
        foreach (var spot in spots)
        {
            bool offered = rules.Insurance == InsuranceOffer.AnyHand ||
                (rules.Insurance == InsuranceOffer.NaturalsOnly && spot.HasNatural);
            if (!offered || !(players[spot.Seat.Player].InsureAt <= CurrentCount(spot.Seat.Player))) continue;
            spot.Insured = true;
            results[spot.Seat.Player].InsuranceBets++;
        }
    }

    private void OfferEarlySurrender(List<Spot> spots, int upcard)
    {
        foreach (var spot in spots)
        {
            var hand = spot.Hands[0];
            if (!BasicStrategy.SurrendersEarly(hand, upcard, rules.DealerHitsSoft17, rules.MaxHandsPerSpot > 1)) continue;
            spot.SurrenderedEarly = true;
            results[spot.Seat.Player].Surrenders++;
        }
    }

    /// <summary>Plays hands left to right. A split puts the new hand directly after the current one.</summary>
    private void PlaySpot(Spot spot, int upcard)
    {
        for (int i = 0; i < spot.Hands.Count; i++) PlayHand(spot, i, upcard);
    }

    private void PlayHand(Spot spot, int index, int upcard)
    {
        var hand = spot.Hands[index];
        var result = results[spot.Seat.Player];
        if (hand.Cards.Count == 1) hand.Cards.Add(DrawFaceUp());    // second half of an earlier split

        while (hand.Total < 21)
        {
            var allowed = AllowedPlays(spot, hand, upcard);
            if (allowed == Play.Stand) return;                      // a split ace that gets no more cards
            var play = Choose(spot, hand, upcard, allowed);
            Log?.Invoke($"Player {spot.Seat.Player} spot {spot.Seat.Spot} {hand} against {upcard}, " +
                $"count {CurrentCount(spot.Seat.Player)}: {play}");
            switch (play)
            {
                case Play.Stand:
                    result.Stands++;
                    return;
                case Play.Surrender:
                    result.Surrenders++;
                    hand.Surrendered = true;
                    return;
                case Play.Double:
                    result.Doubles++;
                    hand.Doubled = true;
                    hand.Cards.Add(DrawFaceUp());
                    return;
                case Play.Hit:
                    result.Hits++;
                    hand.Cards.Add(DrawFaceUp());
                    break;
                case Play.Split:
                    result.Splits++;
                    var added = new PlayerHand { FromSplit = true, AddedBySplit = true };
                    added.Cards.Add(hand.Cards[1]);
                    spot.Hands.Insert(index + 1, added);
                    hand.FromSplit = true;
                    hand.Cards.RemoveAt(1);
                    hand.Cards.Add(DrawFaceUp());
                    break;
            }
        }
    }

    private Play AllowedPlays(Spot spot, PlayerHand hand, int upcard)
    {
        var allowed = Play.Stand;
        bool twoCards = hand.Cards.Count == 2;

        bool isAces = hand.Cards[0].Value == 1;
        if (IsPair(hand) && spot.Hands.Count < rules.MaxHandsPerSpot &&
            (!hand.FromSplit || !isAces || rules.ResplitAces))
            allowed |= Play.Split;

        if (hand.IsSplitAce && !rules.PlaySplitAces) return allowed;
        allowed |= Play.Hit;

        var doubleTotals = hand.IsSoft ? rules.DoubleSoftTotals : rules.DoubleHardTotals;
        if (twoCards && doubleTotals.Contains(hand.Total) && (!hand.FromSplit || rules.DoubleAfterSplit))
            allowed |= Play.Double;

        if (rules.LateSurrenderUpcards.Contains(upcard) &&
            (twoCards || rules.SurrenderAfterHit) && (!hand.FromSplit || rules.SurrenderAfterSplit))
            allowed |= Play.Surrender;
        return allowed;
    }

    private bool IsPair(Hand hand) => hand.Cards.Count == 2 && (rules.SplitUnlikeTens
        ? hand.Cards[0].Value == hand.Cards[1].Value
        : hand.Cards[0].Rank == hand.Cards[1].Rank);

    private Play Choose(Spot spot, Hand hand, int upcard, Play allowed) =>
        players[spot.Seat.Player].Strategy.Choose(hand, IsPair(hand), upcard, CurrentCount(spot.Seat.Player), allowed);

    // ----- Dealer -----

    /// <summary>
    /// Completes the dealer's hand if anybody's result still depends on it. Returns true for a blackjack,
    /// which can only happen here in a game without a hole card.
    /// </summary>
    private bool FinishDealer(Hand dealer, Card? holeCard, List<Spot> spots)
    {
        bool totalMatters = spots.Any(spot => !spot.HasNatural && !spot.SurrenderedEarly &&
            spot.Hands.Any(hand => !hand.IsBust && !hand.Surrendered));

        if (holeCard is Card hole)
        {
            if (!totalMatters) return false;                        // the hole card is never shown
            dealer.Cards.Add(TurnUp(hole));
        }
        else
        {
            // With every hand finished, draw only if a blackjack would still change a payout or settle insurance.
            bool naturalMatters = !totalMatters && dealer.Cards[0].Value is 1 or 10 && spots.Any(spot =>
                spot.Insured || Settle(spot, true, dealer) != Settle(spot, false, dealer));
            if (!totalMatters && !naturalMatters) return false;
            dealer.Cards.Add(DrawFaceUp());
            if (dealer.IsTwoCard21) return true;
            if (!totalMatters) return false;
        }

        while (dealer.Total < 17 || (dealer.Total == 17 && dealer.IsSoft && rules.DealerHitsSoft17))
            dealer.Cards.Add(DrawFaceUp());
        return false;
    }

    // ----- Money -----

    /// <summary>Net result of a spot. The dealer's total is used only for hands that are still standing.</summary>
    private decimal Settle(Spot spot, bool dealerHasNatural, Hand dealer)
    {
        decimal insurance = !spot.Insured ? 0 : dealerHasNatural ? 1 : -0.5m;
        if (spot.SurrenderedEarly) return insurance - 0.5m;
        if (spot.HasNatural)
            return insurance + (dealerHasNatural ? 0 : (decimal)rules.BlackjackPays.Win / rules.BlackjackPays.Per);
        if (dealerHasNatural) return insurance - LossToNatural(spot);

        decimal net = insurance;
        foreach (var hand in spot.Hands)
        {
            if (hand.Surrendered) net -= 0.5m;
            else if (hand.IsBust) net -= hand.Bet;
            else if (dealer.IsBust || hand.Total > dealer.Total) net += hand.Bet;
            else if (hand.Total < dealer.Total) net -= hand.Bet;
        }
        return net;
    }

    /// <summary>With a hole card this is always one bet, because nobody has split or doubled yet.</summary>
    private decimal LossToNatural(Spot spot)
    {
        decimal all = spot.Hands.Sum(hand => hand.Bet);
        decimal busted = spot.Hands.Where(hand => hand.IsBust).Sum(hand => hand.Bet);
        int bustedSplits = spot.Hands.Count(hand => hand.IsBust && hand.AddedBySplit);
        return rules.Liability switch
        {
            NaturalLiability.AllBets => all,
            NaturalLiability.OriginalBet => 1,
            NaturalLiability.OriginalAndBustedSplits => 1 + bustedSplits,
            NaturalLiability.BustedPlusOne => Math.Min(all, busted + 1),
            _ => throw new InvalidOperationException()
        };
    }

    // ----- Cards and counts -----

    private int CurrentCount(int player) => players[player].Count.Signal(runningCounts[player], shoe.Remaining);

    private Card DrawFaceUp() => TurnUp(shoe.Draw());

    /// <summary>Everyone sees the card and counts it once.</summary>
    private Card TurnUp(Card card)
    {
        for (int i = 0; i < players.Count; i++) runningCounts[i] += players[i].Count.Tag(card);
        return card;
    }
}
