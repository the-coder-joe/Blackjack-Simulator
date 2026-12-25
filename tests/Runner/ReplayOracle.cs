using Blackjack.Application;

/// <summary>One settled round, in original wagers.</summary>
internal readonly record struct OracleRound(int Dealt, int TrueCount, decimal Net, int Splits,
    int Hits, int Stands, int Doubles, int Surrenders, int Insurances);

/// <summary>
/// Replays a known shoe with rules written separately from the engine. It takes only the count-free
/// chart from the engine. One Hi-Lo player holds one spot and buys insurance at a floored count.
/// The delayed-dealer losses follow the table in Round-Execution.md.
/// </summary>
internal sealed class ReplayOracle(SimulationConfig game, StrategyChart chart, int? insureAt)
{
    private enum End { Playing, Standing, Bust, GaveUp }
    private sealed class Box
    {
        public List<int> Ranks = [];
        public int Bet = 1;
        public bool Split, AddedBySplit, AcePair;
        public End End = End.Playing;
    }

    private byte[] shoe = [];
    private int next, running;

    public List<OracleRound> Play(byte[] faces)
    {
        (shoe, next, running) = (faces, 0, 0);
        var rounds = new List<OracleRound>();
        while (shoe.Length - next > game.Cut) rounds.Add(Round());
        return rounds;
    }

    private int Take() => shoe[next++] / 4 + 1;
    private void See(int rank) => running += rank is >= 2 and <= 6 ? 1 : rank is 1 or >= 10 ? -1 : 0;
    private int TakeSeen() { int rank = Take(); See(rank); return rank; }
    private int TrueCount()
    {
        int top = running * 52, bottom = shoe.Length - next;
        return top >= 0 ? top / bottom : -((-top + bottom - 1) / bottom);
    }

    private static int Points(int rank) => Math.Min(rank, 10);
    private static (int Total, bool Soft) Value(List<int> ranks)
    {
        int hard = ranks.Sum(Points);
        bool soft = ranks.Contains(1) && hard + 10 <= 21;
        return (soft ? hard + 10 : hard, soft);
    }
    private static bool Natural(List<int> ranks) => ranks.Count == 2 && Value(ranks).Total == 21;
    private static bool Allows(uint mask, int bit) => (mask >> bit & 1) == 1;

    private OracleRound Round()
    {
        int dealt = next, count = TrueCount(), hits = 0, stands = 0, doubles = 0, splits = 0, gaveUp = 0;
        bool peeks = game.DealerSequence == DealerSequence.AmericanPeek;
        var boxes = new List<Box> { new() };
        var dealer = new List<int>();
        boxes[0].Ranks.Add(TakeSeen());
        dealer.Add(TakeSeen());
        boxes[0].Ranks.Add(TakeSeen());
        if (peeks) dealer.Add(Take()); // The hole card stays uncounted until it is turned over.
        int up = Points(dealer[0]);
        bool natural = Natural(boxes[0].Ranks);

        bool insured = up == 1 && (game.Insurance == Insurance.All || game.Insurance == Insurance.NaturalsOnly && natural) &&
            insureAt is { } limit && TrueCount() >= limit;
        bool early = !natural && Allows(game.EarlyUpcards, up) && EarlySurrender(boxes[0].Ranks, up);
        if (early) gaveUp++;

        bool dealerNatural = peeks && Natural(dealer);
        if (dealerNatural) See(dealer[1]);
        else
        {
            if (!natural && !early) PlayAll();
            bool compare = boxes.Any(box => box.End == End.Standing);
            if (peeks) { if (compare) See(dealer[1]); }
            else if (compare || up is 1 or 10 && (insured || natural || !early && LostToNatural(boxes) != boxes.Sum(Loss)))
            {
                dealer.Add(TakeSeen());
                dealerNatural = Natural(dealer);
            }
            if (compare && !dealerNatural)
                while (Value(dealer) is var (total, soft) && (total < 17 || total == 17 && soft && game.HitSoft17))
                    dealer.Add(TakeSeen());
        }

        decimal net = insured ? dealerNatural ? 1 : -0.5m : 0;
        if (early) net -= 0.5m;
        else if (natural) net += dealerNatural ? 0 : (decimal)game.NaturalNumerator / game.NaturalDenominator;
        else if (dealerNatural) net -= LostToNatural(boxes);
        else net += boxes.Sum(box => box.End switch
        {
            End.GaveUp or End.Bust => -Loss(box),
            _ => box.Bet * Compare(Value(box.Ranks).Total, Value(dealer).Total)
        });
        return new(dealt, count, net, splits, hits, stands, doubles, gaveUp, insured ? 1 : 0);

        void PlayAll()
        {
            // The added hand from a split plays directly after the hand it came from.
            for (int i = 0; i < boxes.Count; i++)
            {
                var box = boxes[i];
                while (box.End == End.Playing)
                {
                    if (box.Ranks.Count == 1) box.Ranks.Add(TakeSeen());
                    int total = Value(box.Ranks).Total;
                    if (total >= 21) { box.End = total == 21 ? End.Standing : End.Bust; continue; }
                    var allowed = Allowed(box, boxes.Count);
                    if (allowed.Count == 1) { box.End = End.Standing; continue; } // No choice is offered.
                    switch (Choose(box.Ranks, up, allowed))
                    {
                        case PlayAction.Hit: hits++; box.Ranks.Add(TakeSeen()); break;
                        case PlayAction.Stand: stands++; box.End = End.Standing; break;
                        case PlayAction.Surrender: gaveUp++; box.End = End.GaveUp; break;
                        case PlayAction.Double:
                            doubles++;
                            box.Bet = 2;
                            box.Ranks.Add(TakeSeen());
                            box.End = Value(box.Ranks).Total > 21 ? End.Bust : End.Standing;
                            break;
                        case PlayAction.Split:
                            splits++;
                            bool aces = box.Ranks[0] == 1;
                            boxes.Insert(i + 1, new() { Ranks = [box.Ranks[1]], Split = true, AddedBySplit = true, AcePair = aces });
                            box.Ranks.RemoveAt(1);
                            (box.Split, box.AcePair) = (true, aces);
                            break;
                    }
                }
            }
        }

        HashSet<PlayAction> Allowed(Box box, int hands)
        {
            var (total, soft) = Value(box.Ranks);
            bool two = box.Ranks.Count == 2, frozen = box.AcePair && !game.HitSplitAces;
            HashSet<PlayAction> allowed = [PlayAction.Stand];
            if (Pair(box.Ranks) && hands < game.MaxHands && (!box.AcePair || game.ResplitAces)) allowed.Add(PlayAction.Split);
            if (frozen) return allowed;
            allowed.Add(PlayAction.Hit);
            if (two && (!box.Split || game.DoubleAfterSplit) &&
                Allows((soft ? game.DoubleSoft : game.DoubleHard) ?? 0x1ffffc, total)) allowed.Add(PlayAction.Double);
            if (Allows(game.LateUpcards, up) && (two || game.SurrenderMulti) && (!box.Split || game.SurrenderAfterSplit))
                allowed.Add(PlayAction.Surrender);
            return allowed;
        }
    }

    private bool Pair(List<int> ranks) => ranks.Count == 2 &&
        (ranks[0] == ranks[1] || game.EqualValuePairs && Points(ranks[0]) == Points(ranks[1]));

    private PlayAction Choose(List<int> ranks, int up, HashSet<PlayAction> allowed)
    {
        var (total, soft) = Value(ranks);
        var pair = Pair(ranks) ? chart[new(HandKind.Pair, Points(ranks[0]), up)] : [];
        return pair.Concat(chart[new(soft ? HandKind.Soft : HandKind.Hard, total, up)]).First(allowed.Contains);
    }

    /// <summary>What a busted or surrendered hand costs when the dealer has no blackjack.</summary>
    private static decimal Loss(Box box) => box.End == End.GaveUp ? 0.5m : box.Bet;

    /// <summary>Early choices from https://wizardofodds.com/games/blackjack/surrender/ for four to eight decks.</summary>
    private bool EarlySurrender(List<int> ranks, int up)
    {
        var (total, soft) = Value(ranks);
        return !soft && up switch
        {
            1 => total is 5 or 6 or 7 or (>= 12 and <= 17) || total == 4 && game.HitSoft17,
            10 => total is 14 or 15 or 16,
            9 => total == 16 && !(ranks[0] == 8 && ranks[1] == 8 && game.MaxHands > 1),
            _ => false
        };
    }

    private decimal LostToNatural(List<Box> boxes)
    {
        int everything = boxes.Sum(box => box.Bet), busted = boxes.Where(box => box.End == End.Bust).Sum(box => box.Bet);
        return game.Liability switch
        {
            Liability.All => everything,
            Liability.Original => 1,
            Liability.OriginalAndBustedSplitBases => 1 + boxes.Count(box => box.AddedBySplit && box.End == End.Bust),
            _ => Math.Min(everything, busted + 1)
        };
    }

    private static int Compare(int player, int dealer) => dealer > 21 || player > dealer ? 1 : player == dealer ? 0 : -1;
}
