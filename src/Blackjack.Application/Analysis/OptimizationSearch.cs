namespace Blackjack.Application;

public static partial class Optimization
{
    private const int SpotLevels = 400;
    private const int PairLevels = 100;

    /// <summary>
    /// Finds a wager ramp for cases too large to enumerate. For a fixed charge on squared returns, dynamic
    /// programming finds the best legal ramp exactly. The search varies the charge, then improves the best ramp found.
    /// Ceiling is a mean profit no legal ramp within the risk budget can exceed, when the full chip grid was used.
    /// </summary>
    private static (decimal[] Wagers, double? Ceiling) Solve(MomentFit fit, Domain domain, RampObjective objective, double budget)
    {
        var bands = Enumerable.Range(0, domain.Low.Length / (2 * Cells)).Select(b => new Band(domain, b)).ToArray();
        double largest = 0, most = 0;
        foreach (var i in domain.Active)
        {
            var cell = fit.Cells[i / 2];
            var (first, second) = i % 2 == 0 ? (cell.X, cell.XX) : (cell.Y, cell.YY);
            var (low, high) = ((double)domain.Low[i], (double)domain.High[i]);
            if (second > 0 && low > 0) largest = Math.Max(largest, Math.Abs(first) / (second * low));
            most += Math.Max(first * low, first * high) / fit.Opportunities;
        }
        if (largest == 0) return (Improve(fit, domain, objective, budget, domain.Low), null);

        var best = (decimal[])domain.Low.Clone();
        var bestRank = RankOf(best);
        double limit = double.PositiveInfinity, center = Math.Log(largest);
        // A ramp within budget has square <= (budget + most) * mean, because mean cannot exceed most.
        var allowance = budget * (1 + 1e-12) + Math.Max(0, most);
        const int points = 40;
        var step = 16.0 / points;
        for (var i = 0; i <= points; i++) Try(Math.Log(largest) + 1 - i * step);
        for (var round = 0; round < 5; round++)
        {
            var middle = center;
            step /= 4;
            for (var i = -4; i <= 4; i++) if (i != 0) Try(middle + i * step);
        }
        var known = objective == RampObjective.ExpectedProfit && domain.Chip > 0 && bands.All(b => b.Complete) && double.IsFinite(limit);
        return (Improve(fit, domain, objective, budget, best), known ? limit : null);

        (int, double, double) RankOf(decimal[] candidate)
        {
            var (mean, square) = Moments(fit, candidate);
            return Rank(mean, square, objective, budget);
        }

        void Try(double logCharge)
        {
            var charge = Math.Exp(logCharge);
            var candidate = (decimal[])domain.Low.Clone();
            double total = 0;
            foreach (var band in bands) total += band.Best(fit, domain, charge, candidate);
            if (charge * allowance < 1)
                limit = Math.Min(limit, total / fit.Opportunities / (1 - charge * allowance));
            if (Check(domain, candidate) != null) return;
            var rank = RankOf(candidate);
            if (rank.CompareTo(bestRank) <= 0) return;
            (bestRank, best, center) = (rank, candidate, logCharge);
        }
    }

    /// <summary>One depth band. Its state is the last wager placed on each spot.</summary>
    private sealed class Band
    {
        private readonly int index;
        private readonly decimal[] x, y;
        private readonly (int From, int To)[] beforeX, beforeY;
        internal bool Complete { get; }

        internal Band(Domain domain, int index)
        {
            this.index = index;
            var pair = domain.Active.Any(i => i / (2 * Cells) == index && i % 2 == 1);
            (x, var completeX) = Levels(domain, 0, pair ? PairLevels : SpotLevels);
            (y, var completeY) = Levels(domain, 1, PairLevels);
            Complete = completeX && completeY;
            beforeX = Before(domain, x);
            beforeY = Before(domain, y);
        }

        private (decimal[] Values, bool Complete) Levels(Domain domain, int spot, int limit)
        {
            var active = domain.Active.Where(i => i / (2 * Cells) == index && i % 2 == spot).ToArray();
            if (active.Length == 0) return ([0], true);
            var low = active.Min(i => domain.Low[i]);
            var high = active.Max(i => domain.High[i]);
            var step = (high - low) / limit;
            if (domain.Chip > 0) step = Math.Max(domain.Chip, Round(step, domain.Chip, ChipMethod.RoundUp));
            var values = new SortedSet<decimal>(active.SelectMany(i => new[] { domain.Low[i], domain.High[i] }));
            if (step > 0)
                for (var i = 0; i <= limit && low + i * step <= high; i++) values.Add(low + i * step);
            return (values.ToArray(), step == domain.Chip || low == high);
        }

        // Earlier wagers allowed before each wager, as an index range.
        private static (int, int)[] Before(Domain domain, decimal[] values) => values.Select((value, i) =>
            (domain.Increase == decimal.MaxValue ? 0 : Array.FindIndex(values, v => v >= value - domain.Increase),
                domain.Nondecreasing ? i : values.Length - 1)).ToArray();

        /// <summary>Writes the wagers that maximize profit minus the charge times squared returns.</summary>
        internal double Best(MomentFit fit, Domain domain, double charge, decimal[] wagers)
        {
            int nx = x.Length, ny = y.Length;
            var value = new double[nx * ny];
            var sources = new int[Cells][];
            var queue = new int[Math.Max(nx, ny)];
            for (var c = 0; c < Cells; c++)
            {
                var i = 2 * (index * Cells + c);
                var cell = fit.Cells[i / 2];
                if (!cell.ActiveX) continue;
                var source = new int[nx * ny];
                var next = new double[nx * ny];
                for (var b = 0; b < ny; b++) Slide(value, next, source, b, ny, beforeX);
                if (cell.ActiveY)
                {
                    var first = source;
                    (value, next, source) = (next, new double[nx * ny], new int[nx * ny]);
                    for (var a = 0; a < nx; a++) Slide(value, next, source, a * ny, 1, beforeY);
                    for (var s = 0; s < source.Length; s++) source[s] = first[source[s]];
                }
                for (var a = 0; a < nx; a++)
                for (var b = 0; b < ny; b++)
                {
                    var legal = x[a] >= domain.Low[i] && x[a] <= domain.High[i] && (!cell.ActiveY ||
                        (y[b] >= domain.Low[i + 1] && y[b] <= domain.High[i + 1] && x[a] + y[b] <= domain.Exposure));
                    double p = (double)x[a], q = cell.ActiveY ? (double)y[b] : 0;
                    next[a * ny + b] = !legal ? double.NegativeInfinity : next[a * ny + b] + cell.X * p + cell.Y * q
                        - charge * (cell.XX * p * p + 2 * cell.XY * p * q + cell.YY * q * q);
                }
                value = next;
                sources[c] = source;
            }
            var state = Array.IndexOf(value, value.Max());
            var total = value[state];
            for (var c = Cells - 1; c >= 0; c--)
            {
                if (sources[c] is not { } source) continue;
                var i = 2 * (index * Cells + c);
                wagers[i] = x[state / ny];
                if (fit.Cells[i / 2].ActiveY) wagers[i + 1] = y[state % ny];
                state = source[state];
            }
            return total;

            // Best earlier value in each allowed range. Range ends only move up, so each entry is queued once.
            void Slide(double[] from, double[] to, int[] source, int offset, int stride, (int From, int To)[] ranges)
            {
                int head = 0, tail = 0, added = 0;
                for (var v = 0; v < ranges.Length; v++)
                {
                    for (; added <= ranges[v].To; added++)
                    {
                        while (tail > head && from[offset + queue[tail - 1] * stride] <= from[offset + added * stride]) tail--;
                        queue[tail++] = added;
                    }
                    while (queue[head] < ranges[v].From) head++;
                    source[offset + v * stride] = offset + queue[head] * stride;
                    to[offset + v * stride] = from[offset + queue[head] * stride];
                }
            }
        }
    }
}
