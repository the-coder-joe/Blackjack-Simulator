using Blackjack.Application;

namespace Blackjack.Reference;

/// <summary>
/// Lets each simulator shuffle its own cards and compares long-run averages. This covers what a shared shoe
/// cannot: the engine's shuffler, its normal high-speed path and its totals over many shoes.
/// </summary>
public static class SampleComparison
{
    private const int ShoesPerGroup = 500, LowestCount = -8, HighestCount = 8, Counts = HighestCount - LowestCount + 1;

    /// <summary>Totals for a block of shoes, by true count. Extreme counts are included in the end columns.</summary>
    private sealed class Group
    {
        public readonly double[] Rounds = new double[Counts];
        public readonly double[] Profit = new double[Counts];
        public void Add(int count, double rounds, double profit)
        {
            int column = Math.Clamp(count, LowestCount, HighestCount) - LowestCount;
            Rounds[column] += rounds;
            Profit[column] += profit;
        }
    }

    /// <summary>Prints both results and returns the largest difference, in standard errors.</summary>
    public static double Run(Game game, int groups)
    {
        var reference = Collect(groups, () =>
        {
            var table = new Table(game.Rules, game.Players, game.Seats);
            return (index, group) =>
            {
                var random = new Random(1_000_000 + index);
                for (int shoe = 0; shoe < ShoesPerGroup; shoe++)
                    foreach (var round in table.PlayShoe(Shoe.Shuffle(game.Rules.Decks, random)))
                        group.Add(round[0].Count, 1, (double)(round[0].FirstSpot + round[0].SecondSpot));
            };
        });
        using var plan = new NativePlan(Engine.Configure(game, ShoesPerGroup, game.Rules.Decks * 52, CollectionFlags.Standard));
        var engine = Collect(groups, () => (index, group) =>
        {
            var batch = plan.Run(new(20261224, 1000 + (ulong)index, (ulong)index, (ulong)index, ShoesPerGroup));
            foreach (var row in batch.Players[0].Rows)
                group.Add(row.Key.Count!.Value, row.Rounds, (double)(row.Moments[0] + row.Moments[1]) / batch.Scale);
        });

        Console.WriteLine($"\n{game.Name}: {reference.Sum(g => g.Rounds.Sum()):N0} reference rounds, {engine.Sum(g => g.Rounds.Sum()):N0} engine rounds");
        Console.WriteLine("  Count   Share of rounds %                 Player result %");
        Console.WriteLine("          reference   engine  diff/SE       reference     engine  diff/SE");
        double worst = 0;
        for (int column = 0; column < Counts; column++)
        {
            int c = column;
            worst = Math.Max(worst, Print($"{c + LowestCount,5}", g => g.Rounds[c], g => g.Profit[c], g => g.Rounds[c]));
        }
        return Math.Max(worst, Print("  All", g => g.Rounds.Sum(), g => g.Profit.Sum(), g => g.Rounds.Sum()));

        double Print(string label, Func<Group, double> rounds, Func<Group, double> profit, Func<Group, double> played)
        {
            var (shareA, shareB, shareZ) = Compare(rounds, g => g.Rounds.Sum());
            var (resultA, resultB, resultZ) = Compare(profit, played);
            Console.WriteLine($"  {label}  {shareA,9:F4} {shareB,9:F4} {shareZ,8:F2}      {resultA,9:F4}  {resultB,9:F4} {resultZ,8:F2}");
            return Math.Max(Math.Abs(shareZ), Math.Abs(resultZ));
        }

        (double A, double B, double Z) Compare(Func<Group, double> top, Func<Group, double> bottom)
        {
            var a = Ratio(reference, top, bottom);
            var b = Ratio(engine, top, bottom);
            double error = Math.Sqrt(a.Error * a.Error + b.Error * b.Error);
            return (100 * a.Value, 100 * b.Value, error == 0 ? 0 : (a.Value - b.Value) / error);
        }
    }

    private static Group[] Collect(int groups, Func<Action<int, Group>> createWorker)
    {
        var results = new Group[groups];
        Parallel.For(0, groups, createWorker, (index, _, fill) =>
        {
            fill(index, results[index] = new());
            return fill;
        }, _ => { });
        return results;
    }

    /// <summary>Sum of top over sum of bottom, with a standard error that treats each group as one observation.</summary>
    private static (double Value, double Error) Ratio(Group[] groups, Func<Group, double> top, Func<Group, double> bottom)
    {
        double total = groups.Sum(bottom), ratio = groups.Sum(top) / total;
        double squares = groups.Sum(g => Math.Pow(top(g) - ratio * bottom(g), 2));
        return (ratio, Math.Sqrt(squares * groups.Length / (groups.Length - 1)) / total);
    }
}
