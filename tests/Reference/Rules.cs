namespace Blackjack.Reference;

public enum InsuranceOffer { None, AnyHand, NaturalsOnly }

/// <summary>What a spot loses when a dealer without a hole card turns out to have a blackjack.</summary>
public enum NaturalLiability
{
    /// <summary>Every bet on the spot.</summary>
    AllBets,
    /// <summary>Only the original bet.</summary>
    OriginalBet,
    /// <summary>The original bet, plus the base bet of each split-off hand that busted.</summary>
    OriginalAndBustedSplits,
    /// <summary>Everything on busted hands, plus one more bet if any is left.</summary>
    BustedPlusOne
}

/// <summary>The rules of one table. Upcards are blackjack values, with ace as 1.</summary>
public sealed record Rules
{
    public int Decks { get; init; } = 6;

    /// <summary>No round starts with this many cards or fewer left. Ignored when RoundsPerShoe is set.</summary>
    public int CutCards { get; init; } = 78;
    /// <summary>Zero plays to the cut card.</summary>
    public int RoundsPerShoe { get; init; }
    /// <summary>Unseen cards removed after each shuffle.</summary>
    public int BurnCards { get; init; }

    public bool DealerHitsSoft17 { get; init; }
    /// <summary>True: American game, the dealer checks for blackjack. False: the second card is dealt last.</summary>
    public bool DealerHasHoleCard { get; init; } = true;
    public NaturalLiability Liability { get; init; }

    /// <summary>Two-card totals that may be doubled.</summary>
    public IReadOnlySet<int> DoubleHardTotals { get; init; } = AnyTotal;
    public IReadOnlySet<int> DoubleSoftTotals { get; init; } = AnyTotal;
    public bool DoubleAfterSplit { get; init; } = true;

    public int MaxHandsPerSpot { get; init; } = 4;
    /// <summary>True lets a ten and a king be split. False requires equal ranks.</summary>
    public bool SplitUnlikeTens { get; init; }
    public bool ResplitAces { get; init; }
    /// <summary>False gives each split ace exactly one card.</summary>
    public bool PlaySplitAces { get; init; }

    /// <summary>Upcards against which a hand may be given up before the dealer checks for blackjack.</summary>
    public IReadOnlySet<int> EarlySurrenderUpcards { get; init; } = Nothing;
    /// <summary>Upcards against which a hand may be given up after the dealer checks for blackjack.</summary>
    public IReadOnlySet<int> LateSurrenderUpcards { get; init; } = Nothing;
    public bool SurrenderAfterSplit { get; init; }
    public bool SurrenderAfterHit { get; init; }

    public InsuranceOffer Insurance { get; init; }
    public (int Win, int Per) BlackjackPays { get; init; } = (3, 2);

    public static readonly IReadOnlySet<int> Nothing = new HashSet<int>();
    public static readonly IReadOnlySet<int> AnyTotal = Enumerable.Range(2, 19).ToHashSet();
    public static readonly IReadOnlySet<int> AnyUpcard = Enumerable.Range(1, 10).ToHashSet();
}
