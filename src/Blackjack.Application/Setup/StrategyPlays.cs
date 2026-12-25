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

    /// <summary>The first plays a square of this hand can be set to. Null plays a pair as its total.</summary>
    public static ImmutableList<PlayAction?> Choices(HandKind hand) => hand == HandKind.Pair
        ? [PlayAction.Hit, PlayAction.Stand, PlayAction.Double, PlayAction.Surrender, PlayAction.Split, null]
        : [PlayAction.Hit, PlayAction.Stand, PlayAction.Double, PlayAction.Surrender];

    /// <summary>What can follow the plays chosen so far when the table does not allow the last one.
    /// Empty when nothing needs to follow.</summary>
    public static ImmutableList<PlayAction?> Backups(HandKind hand, params PlayAction?[] chosen)
    {
        var pair = hand == HandKind.Pair;
        var last = chosen[^1];
        var needed = chosen.Length == 1
            ? last is PlayAction.Double or PlayAction.Split or PlayAction.Surrender
            : last == PlayAction.Double || (pair && last == PlayAction.Split);
        if (!needed) return [];
        var result = ImmutableList.CreateBuilder<PlayAction?>();
        if (pair) result.Add(null);
        result.Add(PlayAction.Hit);
        result.Add(PlayAction.Stand);
        if (chosen.Length == 1 && last != PlayAction.Double) result.Add(PlayAction.Double);
        if (chosen.Length == 1 && pair && last == PlayAction.Surrender) result.Add(PlayAction.Split);
        return result.ToImmutable();
    }

    /// <summary>A square's plays after picking one as the first (level 0), second or third choice.</summary>
    public static ImmutableList<PlayAction> Choose(StrategySquare square, IReadOnlyList<PlayAction> current, int level,
        PlayAction? pick)
    {
        var picks = new PlayAction?[3];
        for (var index = 0; index < Math.Min(picks.Length, current.Count); index++) picks[index] = current[index];
        var pair = square.Hand == HandKind.Pair;
        if (level > 0)
        {
            picks[level] = pick;
            Array.Clear(picks, level + 1, picks.Length - level - 1);
        }
        else if (picks[0] != pick)
        {
            PlayAction? backup = pick == PlayAction.Surrender ? (pair ? PlayAction.Split : PlayAction.Hit) :
                pick == PlayAction.Double ? PlayAction.Hit : null;
            // A surrender or double keeps the old play as its backup.
            var old = current.FirstOrDefault(action => action is not (PlayAction.Double or PlayAction.Surrender));
            if (backup != null && old is PlayAction.Hit or PlayAction.Stand) backup = old;
            picks = [pick, backup, null];
        }
        var result = Sequence(picks);
        return pair || result is [.., PlayAction.Hit or PlayAction.Stand] ? result : result.Add(PlayAction.Hit);
    }

    /// <summary>The plays painting these choices writes on a square, or null when the square cannot use them.</summary>
    public static ImmutableList<PlayAction>? Painted(HandKind hand, PlayAction? first, PlayAction? second, PlayAction? third)
    {
        if (Backups(hand, first).IsEmpty) second = null;
        if (second == null || Backups(hand, first, second).IsEmpty) third = null;
        var result = Sequence(first, second, third);
        if (hand == HandKind.Pair) return result;
        return result is [.., PlayAction.Hit or PlayAction.Stand] && !result.Contains(PlayAction.Split) ? result : null;
    }

    // Nothing after a hit or stand is ever reached.
    private static ImmutableList<PlayAction> Sequence(params PlayAction?[] picks)
    {
        var result = ImmutableList.CreateBuilder<PlayAction>();
        foreach (var pick in picks)
        {
            if (pick is not { } action || result.Contains(action)) break;
            result.Add(action);
            if (action is PlayAction.Hit or PlayAction.Stand) break;
        }
        return result.ToImmutable();
    }

    /// <summary>The order the resolver lists a square's deviations in. The first one met is played.</summary>
    public static IEnumerable<Deviation> InPriority(IEnumerable<Deviation> deviations) =>
        deviations.Where(item => !item.AtMost).OrderByDescending(item => item.Threshold)
            .Concat(deviations.Where(item => item.AtMost).OrderBy(item => item.Threshold));

    /// <summary>A square's deviations under one soft 17 rule.</summary>
    public static ImmutableList<Deviation> On(CountingSystem count, StrategySquare square, bool hitSoft17) =>
        [.. count.Deviations.Where(item => item.Square == square && StrategyChart.Applies(item.When, hitSoft17))];

    /// <summary>For one square under one rule: numbers repeat, or "or higher" and "or lower" ranges meet.</summary>
    public static bool Overlap(IEnumerable<Deviation> deviations)
    {
        var high = deviations.Where(item => !item.AtMost).Select(item => item.Threshold).ToArray();
        var low = deviations.Where(item => item.AtMost).Select(item => item.Threshold).ToArray();
        return high.Distinct().Count() != high.Length || low.Distinct().Count() != low.Length ||
            (high.Length > 0 && low.Length > 0 && high.Min() <= low.Max());
    }

    /// <summary>The first choice at one count. Null plays a pair as its total.</summary>
    private static PlayAction? At(IEnumerable<Deviation> deviations, IReadOnlyList<PlayAction> basic, long count) =>
        InPriority(deviations).FirstOrDefault(item => item.AtMost ? count <= item.Threshold : count >= item.Threshold)?.Action
            ?? (basic.Count == 0 ? null : basic[0]);

    /// <summary>The counts worth showing for a square: a usual range, plus both sides of every threshold.</summary>
    public static ImmutableList<int> StripCounts(IEnumerable<Deviation> deviations) =>
    [
        .. Enumerable.Range(-5, 12).Concat(deviations.SelectMany(item => new long[] { -1, 0, 1 }
            .Select(step => (int)Math.Clamp(item.Threshold + step, int.MinValue, int.MaxValue)))).Distinct().Order()
    ];

    /// <summary>The deviation asks for the basic play, and removing it would change nothing at any count.</summary>
    public static bool NoEffect(Deviation item, IReadOnlyList<Deviation> onSquare, IReadOnlyList<PlayAction> basic)
    {
        if (basic.Count == 0 || basic[0] != item.Action) return false;
        var others = onSquare.Where(other => other != item).ToArray();
        return StripCounts(onSquare).All(count => At(onSquare, basic, count) == At(others, basic, count));
    }

    /// <summary>The first choice at each count, before table restrictions. Null result means a deviation cannot be
    /// played. A null action means play a pair as its total.</summary>
    public static ImmutableList<PlayAction?>? AtCounts(StrategySquare square, StrategyChart chart, CountingSystem? count,
        bool hitSoft17, IEnumerable<int> counts, bool useDeviations = true)
    {
        if (!StrategyChart.Contains(square)) throw new ArgumentOutOfRangeException(nameof(square));
        var deviations = useDeviations && count != null ? On(count, square, hitSoft17) : [];
        if (deviations.Any(item => !ValidDeviation(square, item.Action))) return null;
        return [.. counts.Select(value => At(deviations, chart[square], value))];
    }
}
