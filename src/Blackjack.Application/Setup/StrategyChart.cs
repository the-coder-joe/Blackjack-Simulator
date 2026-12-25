using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Blackjack.Application;

/// <summary>The effective count-independent action list for every square under one rule set.</summary>
public sealed class StrategyChart
{
    private const int Slots = 5;
    private readonly ImmutableDictionary<StrategySquare, ImmutableList<PlayAction>> squares;

    private StrategyChart(ImmutableDictionary<StrategySquare, ImmutableList<PlayAction>> squares) => this.squares = squares;

    public static IEnumerable<StrategySquare> Squares { get; } = (
        from row in Enumerable.Range(4, 17).Select(total => (HandKind.Hard, total))
            .Concat(Enumerable.Range(12, 9).Select(total => (HandKind.Soft, total)))
            .Concat(Enumerable.Range(1, 10).Select(pair => (HandKind.Pair, pair)))
        from upcard in Enumerable.Range(1, 10)
        select new StrategySquare(row.Item1, row.Item2, upcard)).ToImmutableArray();

    public ImmutableList<PlayAction> this[StrategySquare square] => squares[square];
    public static bool Contains(StrategySquare square) => square.Upcard is >= 1 and <= 10 && square.Hand switch
    {
        HandKind.Hard => square.Row is >= 4 and <= 20,
        HandKind.Soft => square.Row is >= 12 and <= 20,
        HandKind.Pair => square.Row is >= 1 and <= 10,
        _ => false
    };

    public static unsafe StrategyChart BuiltIn(int decks, bool hitSoft17, bool doubleAfterSplit)
    {
        var codes = new byte[36 * 10 * Slots];
        byte* error = stackalloc byte[Native.ErrorSize];
        fixed (byte* output = codes)
            Native.Check(Native.BuiltInChart(decks, hitSoft17 ? 1 : 0, doubleAfterSplit ? 1 : 0, output,
                (ulong)codes.Length, error, Native.ErrorSize), error);
        return new(Squares.Select((square, index) => (square, actions: codes.Skip(index * Slots).Take(Slots)
                .TakeWhile(code => code != 0).Select(code => (PlayAction)code).ToImmutableList()))
            .ToImmutableDictionary(cell => cell.square, cell => cell.actions));
    }

    /// <summary>Applies edits for this soft 17 rule. A rule-specific edit beats one for any rule.</summary>
    public StrategyChart With(BasicStrategy strategy, bool hitSoft17) => new(squares.SetItems(strategy.Edits
        .Where(edit => Applies(edit.When, hitSoft17) && Contains(edit.Square))
        .GroupBy(edit => edit.Square)
        .Select(group => KeyValuePair.Create(group.Key, group.MaxBy(edit => edit.When != Soft17.Any)!.Actions))));

    internal static bool Applies(Soft17 when, bool hitSoft17) =>
        when == Soft17.Any || when == Soft17.DealerHits == hitSoft17;
}
