using System.Collections.Immutable;

namespace Blackjack.Application;

/// <summary>Shared validation and count-dependent first choices for strategy editors.</summary>
public static class StrategyPlays
{
    public static bool ValidActions(StrategySquare square, IReadOnlyList<PlayAction> actions) =>
        StrategyChart.Contains(square) && actions.All(Enum.IsDefined) && actions.Distinct().Count() == actions.Count &&
        (square.Hand == HandKind.Pair || (!actions.Contains(PlayAction.Split) &&
            actions.Any(action => action is PlayAction.Hit or PlayAction.Stand)));

    public static bool ValidDeviation(StrategySquare square, PlayAction action) =>
        StrategyChart.Contains(square) && Enum.IsDefined(action) && (action != PlayAction.Split || square.Hand == HandKind.Pair);

    internal static bool Overlap(IEnumerable<Deviation> deviations)
    {
        var high = deviations.Where(item => !item.AtMost).OrderByDescending(item => item.Threshold).ToArray();
        var low = deviations.Where(item => item.AtMost).OrderBy(item => item.Threshold).ToArray();
        return high.Select(item => item.Threshold).Distinct().Count() != high.Length ||
            low.Select(item => item.Threshold).Distinct().Count() != low.Length ||
            (high.Length > 0 && low.Length > 0 && high[^1].Threshold <= low[^1].Threshold);
    }

    /// <summary>Null result means invalid deviations; a null action means play a pair as its total.
    /// Choices are first preferences, before table restrictions and fallback actions.</summary>
    public static ImmutableList<PlayAction?>? AtCounts(StrategySquare square, StrategyChart chart, CountingSystem? count,
        bool hitSoft17, int minimum, int maximum, bool useDeviations = true)
    {
        if (!StrategyChart.Contains(square)) throw new ArgumentOutOfRangeException(nameof(square));
        if (minimum > maximum) throw new ArgumentOutOfRangeException(nameof(minimum));
        var deviations = useDeviations && count != null
            ? count.Deviations.Where(item => item.Square == square && StrategyChart.Applies(item.When, hitSoft17)).ToArray()
            : [];
        if (deviations.Any(item => !ValidDeviation(square, item.Action)) || Overlap(deviations)) return null;
        var high = deviations.Where(item => !item.AtMost).OrderByDescending(item => item.Threshold).ToArray();
        var low = deviations.Where(item => item.AtMost).OrderBy(item => item.Threshold).ToArray();
        var basic = chart[square];
        var result = ImmutableList.CreateBuilder<PlayAction?>();
        for (long value = minimum; value <= maximum; value++)
        {
            var match = high.FirstOrDefault(item => value >= item.Threshold) ?? low.FirstOrDefault(item => value <= item.Threshold);
            result.Add(match?.Action ?? (basic.IsEmpty ? null : basic[0]));
        }
        return result.ToImmutable();
    }
}
