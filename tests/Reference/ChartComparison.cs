using Blackjack.Application;

namespace Blackjack.Reference;

/// <summary>Compares the engine's built-in basic strategy with the published chart in <see cref="BasicStrategy"/>.</summary>
public static class ChartComparison
{
    public static void Run(int decks, bool h17, bool das)
    {
        var published = BasicStrategy.ForShoe(h17, das).Chart;
        var builtIn = StrategyChart.BuiltIn(decks, h17, das);
        var differences = published.Where(entry => !Agrees(entry.Value, Convert(builtIn, entry.Key)))
            .Select(entry => $"{entry.Key}: published {string.Join(", ", entry.Value)}; engine {string.Join(", ", Convert(builtIn, entry.Key))}")
            .ToArray();
        if (differences.Length > 0)
            throw new MismatchException($"Built-in chart, {decks} decks, H17={h17}, DAS={das}:\n  {string.Join("\n  ", differences)}");
    }

    /// <summary>The engine may list extra backups after the published plays, such as for two aces that cannot be split.</summary>
    private static bool Agrees(Play[] published, IEnumerable<Play> engine) =>
        published.Length == 0 ? !engine.Any() : engine.Take(published.Length).SequenceEqual(published);

    private static IEnumerable<Play> Convert(StrategyChart chart, Square square) =>
        chart[new((HandKind)square.Grid, square.Row, square.Upcard)].Select(action => (Play)(int)action);
}
