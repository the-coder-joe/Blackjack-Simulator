namespace Blackjack.Application;

public enum ChipMethod { Nearest, RoundDown, RoundUp, ConstrainedRational }
public enum RampObjective { ExpectedProfit, DesirabilityIndex }
public sealed record SpotLimits(decimal? Minimum = null, decimal? Maximum = null);
public sealed record FrozenWager(int Count, int Spot, decimal Amount)
{
    public int MinimumDepth { get; init; }
}

public sealed record OptimizationSettings(decimal BaseUnit = 10, decimal Spread = 12, decimal Chip = 5,
    double Bankroll = 10_000, double TargetRisk = .135, double HandsPerHour = 100)
{
    public decimal? TableMinimum { get; init; }
    public decimal? TableMaximum { get; init; }
    public decimal? ForcedMinimum { get; init; }
    public SpotLimits X { get; init; } = new();
    public SpotLimits Y { get; init; } = new();
    public decimal? MaximumExposure { get; init; }
    public bool Nondecreasing { get; init; } = true;
    public decimal? MaximumIncrease { get; init; }
    public IReadOnlyList<FrozenWager> Frozen { get; init; } = [];
    public IReadOnlyList<int> DepthBoundaries { get; init; } = [];
    public ChipMethod Method { get; init; } = ChipMethod.ConstrainedRational;
    public RampObjective Objective { get; init; } = RampObjective.ExpectedProfit;
    public double KellyFraction { get; init; } = 1;
    public CountKey Signal { get; init; } = CountKey.Rounded;
    public CountRounding Rounding { get; init; } = CountRounding.Floor;
}

public sealed record OptimizationResult
{
    public BetRamp? Ramp { get; init; }
    public PriceResult? Price { get; init; }
    public BetRamp? ExactRamp { get; init; }
    public BetRamp? BenchmarkRamp { get; init; }
    public PriceResult? BenchmarkPrice { get; init; }
    public double? Ruin { get; init; }
    public double? StandardizedScore { get; init; }
    /// <summary>Grouped sampling error conditional on the fitted reference wagers.</summary>
    public double? FixedBenchmarkScoreStandardError { get; init; }
    public bool? MeetsTarget { get; init; }
    public bool ExhaustiveChipSearch { get; init; }
    /// <summary>
    /// The largest fraction of the best possible mean profit this ramp can be missing, on the fitted sample.
    /// Zero when proven best. Null when no limit was established.
    /// </summary>
    public double? MaximumShortfall { get; init; }
    public IReadOnlyList<string> Issues { get; init; } = [];
    public string Assumptions => Optimization.Assumptions;
}

public static partial class Optimization
{
    public const int Version = 2;
    public const string Assumptions = "Static money wagers for observed active spots in 41 whole-count cells per requested depth band. Counts the sample never reached repeat the nearest fitted wager, and stay at zero beyond a count where the spot was not played. The DI benchmark uses the same bounds and exposure cap with shape and freezes omitted. Its continuous candidate is rounded to cents before repricing, so the displayed benchmark is an approximation. The practical search uses the target ruin at bankroll times the Kelly fraction as a constraint. Displayed ruin uses the actual bankroll and selected chip wagers. Exhaustive chip search proves the chip objective for the represented cells. Larger problems use a bounded search. When available, MaximumShortfall limits how much more mean profit any legal chip ramp within the risk limit could earn on the same sample.";
    private const int Cells = 41;
    private const int EnumerationLimit = 30_000;

    public static OptimizationResult Optimize(SavedRun run, Guid playerId, OptimizationSettings settings)
    {
        if (settings.BaseUnit <= 0 || settings.Spread < 1 || settings.Chip <= 0 ||
            settings.BaseUnit > decimal.MaxValue / settings.Spread || settings.BaseUnit * settings.Spread > decimal.MaxValue / 4 ||
            !double.IsFinite(settings.Bankroll) || settings.Bankroll <= 0 || !(settings.TargetRisk > 0 && settings.TargetRisk < 1) ||
            !double.IsFinite(settings.HandsPerHour) || settings.HandsPerHour <= 0 || !(settings.KellyFraction > 0 && settings.KellyFraction <= 1) ||
            settings.MaximumIncrease < 0 || settings.MaximumExposure <= 0 ||
            !Enum.IsDefined(settings.Method) || !Enum.IsDefined(settings.Objective))
            throw new ArgumentOutOfRangeException(nameof(settings));

        decimal?[] money = [settings.BaseUnit, settings.Chip, settings.TableMinimum, settings.TableMaximum,
            settings.ForcedMinimum, settings.X.Minimum, settings.X.Maximum, settings.Y.Minimum, settings.Y.Maximum,
            settings.MaximumExposure, settings.MaximumIncrease];
        if (money.Any(value => value is decimal v && v % .01m != 0))
            return new() { Issues = ["Money limits and chip steps must be in whole cents."] };
        if (settings.DepthBoundaries == null || settings.DepthBoundaries.Any(d => d <= 0) ||
            !settings.DepthBoundaries.SequenceEqual(settings.DepthBoundaries.OrderBy(d => d).Distinct()))
            return new() { Issues = ["Depth boundaries must be positive, unique and increasing."] };
        var slots = 2 * Cells * (1 + settings.DepthBoundaries.Count);
        var fit = Pricing.GetMoments(run, playerId, ToRamp(new decimal[slots], settings));
        if (fit.UnavailableReason is { } reason) return new() { Issues = [reason] };
        if (fit.Opportunities == 0 || !fit.Cells.Any(cell => cell.ActiveX))
            return new() { Issues = ["The selected sample has no observed active wager cells."] };

        var benchmarkDomain = BuildDomain(fit, settings, shape: false, chips: false);
        if (benchmarkDomain.Issue is { } benchmarkIssue) return new() { Issues = [benchmarkIssue] };
        var benchmarkValues = Benchmark(fit, benchmarkDomain);
        // Pricing accepts whole cents; keep the rounded candidate inside every money bound.
        foreach (var i in benchmarkDomain.Active)
            benchmarkValues[i] = Math.Clamp(Round(benchmarkValues[i], .01m, ChipMethod.Nearest),
                Round(benchmarkDomain.Low[i], .01m, ChipMethod.RoundUp),
                Round(benchmarkDomain.High[i], .01m, ChipMethod.RoundDown));
        for (var i = 0; i < benchmarkValues.Length; i += 2)
        {
            var excess = Math.Max(0, benchmarkValues[i] + benchmarkValues[i + 1] - benchmarkDomain.Exposure);
            var reduction = Math.Min(excess, benchmarkValues[i] - benchmarkDomain.Low[i]);
            benchmarkValues[i] -= reduction;
            benchmarkValues[i + 1] -= excess - reduction;
        }
        var benchmark = ToRamp(Fill(fit, benchmarkValues), settings);
        var benchmarkPrice = Pricing.Evaluate(run, playerId, benchmark, settings.HandsPerHour);
        var exactDomain = BuildDomain(fit, settings, shape: true, chips: false);
        var result = new OptimizationResult
        {
            BenchmarkRamp = benchmark,
            BenchmarkPrice = benchmarkPrice,
            StandardizedScore = benchmarkPrice.Mean > 0 && benchmarkPrice.Variance > 0
                ? -2 * 10_000 * 100 * (benchmarkPrice.Mean / benchmarkPrice.Sd) * (benchmarkPrice.Mean / benchmarkPrice.Sd) / Math.Log(.135)
                : null,
            FixedBenchmarkScoreStandardError = benchmarkPrice.Mean > 0 && benchmarkPrice.PositiveScoreReplicates
                ? benchmarkPrice.ComparativeScoreStandardError * (-2 / Math.Log(.135))
                : null
        };
        if (exactDomain.Issue is { } exactIssue) return result with { Issues = [exactIssue] };
        var riskBudget = -2 * (settings.Bankroll * settings.KellyFraction) / Math.Log(settings.TargetRisk);
        var exact = Solve(fit, exactDomain, settings.Objective, riskBudget).Wagers;
        result = result with { ExactRamp = ToRamp(Fill(fit, exact), settings) };
        var chipDomain = BuildDomain(fit, settings, shape: true, chips: true);
        if (chipDomain.Issue is { } chipIssue) return result with { Issues = [chipIssue] };

        decimal[] wagers;
        var exhaustive = false;
        double? ceiling = null;
        if (settings.Method == ChipMethod.ConstrainedRational)
        {
            exhaustive = CanEnumerate(chipDomain);
            (wagers, ceiling) = exhaustive ? (Enumerate(fit, chipDomain, settings.Objective, riskBudget), null)
                : Solve(fit, chipDomain, settings.Objective, riskBudget);
        }
        else
        {
            wagers = exact.Select(value => Round(value, settings.Chip, settings.Method)).ToArray();
            if (Check(chipDomain, wagers) is { } roundingIssue)
                return result with { Issues = [$"{settings.Method} produced an invalid ramp. {roundingIssue}"] };
        }

        var ramp = ToRamp(Fill(fit, wagers), settings);
        var price = Pricing.Evaluate(run, playerId, ramp, settings.HandsPerHour);
        if (price.UnavailableReason is { } priceIssue) return result with { Issues = [priceIssue] };
        var ruin = Calculators.UnlimitedRuin(price.Mean, price.Variance, settings.Bankroll);
        var meets = Calculators.UnlimitedRuin(price.Mean, price.Variance, settings.Bankroll * settings.KellyFraction)
            <= settings.TargetRisk * (1 + 1e-12);
        IReadOnlyList<string> issues = meets ? [] : exhaustive
            ? ["No legal chip ramp met the requested modeled risk. Increase bankroll, adjust the minimum wagers, or change the risk ceiling."]
            : ["The selected chip ramp exceeds the requested modeled risk. Increase bankroll, adjust the minimum wagers, or change the risk ceiling."];
        return result with { Ramp = ramp, Price = price, Ruin = ruin, MeetsTarget = meets,
            ExhaustiveChipSearch = exhaustive, Issues = issues,
            MaximumShortfall = !meets ? null : exhaustive ? 0 : ceiling is > 0 ? Math.Max(0, 1 - price.Mean / ceiling.Value) : null };
    }

    private sealed class Domain
    {
        internal readonly decimal[] Low;
        internal readonly decimal[] High;
        internal readonly int[] Previous;
        internal readonly int[] Next;
        internal Domain(int slots)
        {
            Low = new decimal[slots]; High = new decimal[slots];
            Previous = Enumerable.Repeat(-1, slots).ToArray(); Next = Enumerable.Repeat(-1, slots).ToArray();
        }
        internal required int[] Active;
        internal decimal Chip, Exposure, Increase;
        internal bool Nondecreasing;
        internal string? Issue;
    }

    private static Domain BuildDomain(MomentFit fit, OptimizationSettings settings, bool shape, bool chips)
    {
        var active = Enumerable.Range(0, fit.Cells.Length * 2)
            .Where(i => i % 2 == 0 ? fit.Cells[i / 2].ActiveX : fit.Cells[i / 2].ActiveY).ToArray();
        var domain = new Domain(fit.Cells.Length * 2) { Active = active, Chip = chips ? settings.Chip : 0,
            Exposure = settings.MaximumExposure ?? decimal.MaxValue,
            Increase = shape ? settings.MaximumIncrease ?? decimal.MaxValue : decimal.MaxValue,
            Nondecreasing = shape && settings.Nondecreasing };
        var previous = Enumerable.Repeat(-1, 2 * (1 + settings.DepthBoundaries.Count)).ToArray();
        foreach (var index in active)
        {
            var spot = index % 2;
            var limits = spot == 0 ? settings.X : settings.Y;
            var low = Math.Max(Math.Max(settings.BaseUnit, settings.ForcedMinimum ?? 0),
                Math.Max(settings.TableMinimum ?? 0, limits.Minimum ?? 0));
            var high = Math.Min(Math.Min(settings.BaseUnit * settings.Spread, settings.TableMaximum ?? decimal.MaxValue),
                Math.Min(Math.Min(limits.Maximum ?? decimal.MaxValue, domain.Exposure), decimal.MaxValue / 4));
            if (high < low || (chips && settings.Chip > high))
            {
                domain.Issue = $"{Cell(index)} has no wager within the spread, table, spot and exposure bounds.";
                return domain;
            }
            domain.Low[index] = chips ? Round(low, domain.Chip, ChipMethod.RoundUp) : low;
            domain.High[index] = chips ? Round(high, domain.Chip, ChipMethod.RoundDown) : high;
            var sequence = index / (2 * Cells) * 2 + spot;
            domain.Previous[index] = previous[sequence];
            if (previous[sequence] >= 0) domain.Next[previous[sequence]] = index;
            previous[sequence] = index;
        }

        if (shape)
        {
            var frozen = new HashSet<int>();
            foreach (var cell in settings.Frozen)
            {
                if (cell.Count is < -20 or > 20 || cell.Spot is < 1 or > 2)
                {
                    domain.Issue = $"Frozen count {cell.Count}, spot {cell.Spot} is outside the ramp.";
                    return domain;
                }
                var depthIndex = cell.MinimumDepth == 0 ? 0 :
                    settings.DepthBoundaries.ToList().IndexOf(cell.MinimumDepth) + 1;
                if (cell.MinimumDepth != 0 && depthIndex == 0)
                {
                    domain.Issue = $"Frozen depth {cell.MinimumDepth} is outside the ramp.";
                    return domain;
                }
                var index = depthIndex * 2 * Cells + 2 * (cell.Count + 20) + cell.Spot - 1;
                if (!frozen.Add(index) || cell.Amount <= 0 || cell.Amount % settings.Chip != 0 ||
                    cell.Amount < domain.Low[index] || cell.Amount > domain.High[index])
                {
                    domain.Issue = $"{Cell(index)} has a duplicate or invalid freeze. Check the chip step, activity and wager bounds.";
                    return domain;
                }
                domain.Low[index] = domain.High[index] = cell.Amount;
            }
        }

        // Propagate nondecreasing and maximum-increase bounds in both directions.
        for (var pass = 0; pass < domain.Low.Length; pass++)
        {
            var changed = false;
            foreach (var i in active)
            {
                var j = domain.Previous[i];
                if (j >= 0)
                {
                    if (domain.Nondecreasing)
                    {
                        Raise(i, domain.Low[j]);
                        Lower(j, domain.High[i]);
                    }
                    Raise(j, domain.Low[i] - domain.Increase);
                    Lower(i, domain.High[j] + Math.Min(domain.Increase, decimal.MaxValue / 2));
                }
                Lower(i, domain.Exposure - domain.Low[i ^ 1]);
                if (domain.Low[i] > domain.High[i])
                {
                    domain.Issue = $"{Cell(i)} has no legal wager. Check bounds, chips, exposure, shape or freezes.";
                    return domain;
                }
            }
            if (!changed) break;

            void Raise(int index, decimal value)
            {
                if (value <= domain.Low[index]) return;
                domain.Low[index] = chips ? Round(value, domain.Chip, ChipMethod.RoundUp) : value;
                changed = true;
            }

            void Lower(int index, decimal value)
            {
                if (value >= domain.High[index]) return;
                domain.High[index] = chips ? Round(value, domain.Chip, ChipMethod.RoundDown) : value;
                changed = true;
            }
        }
        domain.Issue = Check(domain, domain.Low);
        return domain;
    }

    private static string Cell(int i) => $"Depth band {i / (2 * Cells)}, count {(i / 2) % Cells - 20}, spot {i % 2 + 1}";

    private static string? Check(Domain domain, decimal[] wagers)
    {
        foreach (var i in domain.Active)
        {
            var j = domain.Previous[i];
            if (wagers[i] < domain.Low[i] || wagers[i] > domain.High[i] ||
                (domain.Chip > 0 && wagers[i] % domain.Chip != 0))
                return $"{Cell(i)} violates the wager bounds, chip step or freeze.";
            if (wagers[i] + wagers[i ^ 1] > domain.Exposure) return $"{Cell(i)} violates maximum initial exposure.";
            if (j >= 0 && ((domain.Nondecreasing && wagers[i] < wagers[j]) || wagers[i] - wagers[j] > domain.Increase))
                return $"{Cell(i)} violates the shape constraint after {Cell(j)}.";
        }
        return null;
    }

    private static decimal Round(decimal value, decimal chip, ChipMethod method)
    {
        var remainder = value % chip;
        if (remainder == 0) return value;
        var down = value - remainder;
        return method == ChipMethod.RoundUp || (method == ChipMethod.Nearest && remainder >= chip - remainder)
            ? down + chip : down;
    }

    // A zero at an unseen count would tell the player to bet nothing there. It does not change the fitted sample's price.
    private static decimal[] Fill(MomentFit fit, decimal[] wagers)
    {
        var filled = (decimal[])wagers.Clone();
        for (var band = 0; band < fit.Cells.Length; band += Cells)
        for (var spot = 0; spot < 2; spot++)
        {
            Carry(Enumerable.Range(band, Cells));
            Carry(Enumerable.Range(band, Cells).Reverse());

            void Carry(IEnumerable<int> cells)
            {
                decimal last = 0;
                foreach (var cell in cells)
                {
                    var i = 2 * cell + spot;
                    if (fit.Cells[cell].Observed || filled[i] > 0) last = filled[i];
                    else filled[i] = last;
                }
            }
        }
        return filled;
    }

    private static BetRamp ToRamp(decimal[] wagers, OptimizationSettings settings)
    {
        decimal[] Spot(int depth, int spot) => Enumerable.Range(0, Cells)
            .Select(i => wagers[depth * 2 * Cells + 2 * i + spot]).ToArray();
        return new(Spot(0, 0), Spot(0, 1))
        {
            Signal = settings.Signal, Rounding = settings.Rounding,
            Depth = settings.DepthBoundaries.Select((d, i) => new DepthWagers(d, Spot(i + 1, 0), Spot(i + 1, 1))).ToArray()
        };
    }

    private static (double Mean, double Square) Moments(MomentFit fit, decimal[] wagers)
    {
        double mean = 0, square = 0;
        for (var i = 0; i < fit.Cells.Length; i++)
        {
            var cell = fit.Cells[i];
            var x = (double)wagers[2 * i];
            var y = (double)wagers[2 * i + 1];
            mean += cell.X * x + cell.Y * y;
            square += cell.XX * x * x + 2 * cell.XY * x * y + cell.YY * y * y;
        }
        return (mean / fit.Opportunities, square / fit.Opportunities);
    }

    private static (int Feasible, double Value, double Tie) Rank(double mean, double square, RampObjective objective, double budget)
    {
        var variance = Math.Max(0, square - mean * mean);
        var riskRatio = mean > 0 ? variance / mean : (mean == 0 && variance == 0 ? 0 : double.PositiveInfinity);
        var value = objective == RampObjective.DesirabilityIndex && square > 0 ? mean / Math.Sqrt(square) : mean;
        return riskRatio <= budget * (1 + 1e-12) ? (1, value, mean) : (0, -riskRatio, value);
    }

    private static bool CanEnumerate(Domain domain)
    {
        decimal possibilities = 1;
        foreach (var i in domain.Active)
        {
            var difference = domain.High[i] - domain.Low[i];
            if (difference / EnumerationLimit > domain.Chip) return false;
            possibilities *= 1 + difference / domain.Chip;
            if (possibilities > EnumerationLimit) return false;
        }
        return true;
    }

    private static decimal[] Enumerate(MomentFit fit, Domain domain, RampObjective objective, double budget)
    {
        var wagers = (decimal[])domain.Low.Clone();
        var best = (decimal[])wagers.Clone();
        var bestRank = Rank(double.NegativeInfinity, 0, objective, budget);
        Visit(0);
        return best;

        void Visit(int offset)
        {
            if (offset == domain.Active.Length)
            {
                var (mean, square) = Moments(fit, wagers);
                var rank = Rank(mean, square, objective, budget);
                if (rank.CompareTo(bestRank) > 0)
                {
                    bestRank = rank;
                    Array.Copy(wagers, best, wagers.Length);
                }
                return;
            }
            var i = domain.Active[offset];
            var j = domain.Previous[i];
            var low = j >= 0 && domain.Nondecreasing ? Math.Max(domain.Low[i], wagers[j]) : domain.Low[i];
            var high = Math.Min(domain.High[i], domain.Exposure - wagers[i ^ 1]);
            if (j >= 0) high = Math.Min(high, wagers[j] + Math.Min(domain.Increase, decimal.MaxValue / 2));
            for (var value = low; value <= high; value += domain.Chip)
            {
                wagers[i] = value;
                Visit(offset + 1);
                if (high - value < domain.Chip) break;
            }
            wagers[i] = domain.Low[i];
        }
    }

    private static decimal[] Improve(MomentFit fit, Domain domain, RampObjective objective, double budget, decimal[] from)
    {
        var wagers = (decimal[])from.Clone();
        var start = Moments(fit, wagers);
        var bestRank = Rank(start.Mean, start.Square, objective, budget);
        for (var pass = 0; pass < 16; pass++)
        {
            var oldRank = bestRank;
            for (var index = domain.Active.Length - 1; index >= 0; index--)
                OptimizeLine([domain.Active[index]]);
            foreach (var i in domain.Active)
                if (i % 2 == 0 && domain.Low[i + 1] > 0) OptimizeLine([i], i + 1);
            // Equal wagers can only move apart together: the upper part up or the lower part down.
            foreach (var i in domain.Active)
            {
                OptimizeLine(Run(i, domain.Next));
                var lower = Run(i, domain.Previous);
                lower.Reverse();
                OptimizeLine(lower);
            }
            if (domain.Chip > 0) Trade();
            if (bestRank == oldRank) break;
        }
        return wagers;

        List<int> Run(int first, int[] link)
        {
            var run = new List<int> { first };
            for (var j = link[first]; j >= 0 && wagers[j] == wagers[first]; j = link[j]) run.Add(j);
            return run;
        }

        // At the risk limit, raising one wager can require lowering another.
        void Trade()
        {
            foreach (var up in domain.Active)
            foreach (var down in domain.Active)
            {
                if (up == down) continue;
                var old = (decimal[])wagers.Clone();
                foreach (var i in domain.Nondecreasing ? Run(up, domain.Next) : [up]) wagers[i] += domain.Chip;
                foreach (var i in domain.Nondecreasing ? Run(down, domain.Previous) : [down]) wagers[i] -= domain.Chip;
                var (mean, square) = Moments(fit, wagers);
                var rank = Rank(mean, square, objective, budget);
                if (rank.CompareTo(bestRank) > 0 && Check(domain, wagers) == null) bestRank = rank;
                else wagers = old;
            }
        }

        void OptimizeLine(IReadOnlyList<int> block, int partner = -1)
        {
            var origin = wagers[block[0]];
            var low = block.Max(i => domain.Low[i]);
            var high = block.Min(i => domain.High[i]);
            (low, high) = ApplyShape(low, high, block[0], block[^1]);
            var pairTotal = partner >= 0 ? origin + wagers[partner] : 0;
            if (partner >= 0)
            {
                var (partnerLow, partnerHigh) = ApplyShape(domain.Low[partner], domain.High[partner], partner, partner);
                low = Math.Max(low, pairTotal - partnerHigh);
                high = Math.Min(high, pairTotal - partnerLow);
            }
            else high = Math.Min(high, block.Min(i => domain.Exposure - wagers[i ^ 1]));
            if (domain.Chip > 0)
            {
                low = Round(low, domain.Chip, ChipMethod.RoundUp);
                high = Round(high, domain.Chip, ChipMethod.RoundDown);
            }
            if (low >= high) return;

            var selected = origin;
            var lower = SetAndMeasure(low);
            var middle = SetAndMeasure(low + (high - low) / 2);
            var upper = SetAndMeasure(high);
            var m = lower.Mean;
            var a = upper.Mean - m;
            var s = lower.Square;
            var c = 2 * (s + upper.Square - 2 * middle.Square);
            var b = upper.Square - s - c;
            Test(low);
            Test(high);
            TestFraction((.5 * m * b - a * s) / (.5 * a * b - m * c));
            // Risk constraint and the minimum variance-to-mean ratio along this line.
            Roots(c - a * a, b - 2 * m * a - budget * a, s - m * m - budget * m);
            Roots(a * (c - a * a), 2 * m * (c - a * a), m * (b - 2 * m * a) - a * (s - m * m));
            Set(selected);

            (double Mean, double Square) SetAndMeasure(decimal value)
            {
                Set(value);
                return Moments(fit, wagers);
            }

            void Set(decimal value)
            {
                foreach (var i in block) wagers[i] = value;
                if (partner >= 0) wagers[partner] = pairTotal - value;
            }

            void Test(decimal wager)
            {
                var (mean, square) = SetAndMeasure(wager);
                var rank = Rank(mean, square, objective, budget);
                if (rank.CompareTo(bestRank) <= 0) return;
                selected = wager;
                bestRank = rank;
            }

            void TestFraction(double fraction)
            {
                if (!(fraction > 0 && fraction < 1)) return;
                var value = low + (high - low) * (decimal)fraction;
                if (domain.Chip == 0) Test(value);
                else
                {
                    Test(Round(value, domain.Chip, ChipMethod.RoundDown));
                    Test(Round(value, domain.Chip, ChipMethod.RoundUp));
                }
            }

            void Roots(double quadratic, double linear, double constant)
            {
                if (quadratic == 0)
                {
                    TestFraction(-constant / linear);
                    return;
                }
                var discriminant = linear * linear - 4 * quadratic * constant;
                if (discriminant < 0) return;
                var twiceOneRoot = -linear - Math.CopySign(Math.Sqrt(discriminant), linear);
                TestFraction(twiceOneRoot / (2 * quadratic));
                TestFraction(2 * constant / twiceOneRoot);
            }
        }

        (decimal Low, decimal High) ApplyShape(decimal low, decimal high, int first, int last)
        {
            var previous = domain.Previous[first];
            var next = domain.Next[last];
            if (previous >= 0)
            {
                if (domain.Nondecreasing) low = Math.Max(low, wagers[previous]);
                high = Math.Min(high, wagers[previous] + Math.Min(domain.Increase, decimal.MaxValue / 2));
            }
            if (next >= 0)
            {
                low = Math.Max(low, wagers[next] - domain.Increase);
                if (domain.Nondecreasing) high = Math.Min(high, wagers[next]);
            }
            return (low, high);
        }
    }

    private static decimal[] Benchmark(MomentFit fit, Domain domain)
    {
        // With y = t*w, maximizing 2 E[y] - E[y²] yields the squared positive mean-to-RMS ratio.
        // The wager bounds scale linearly with t. At fixed t, count cells are independent 2D quadratics.
        var lowMoments = Moments(fit, domain.Low);
        var second = lowMoments.Square;
        var hi = second > 0 ? 1 / Math.Sqrt(second) : 1;
        var best = At(hi);
        var smaller = At(hi / 2);
        if (smaller.Value > best.Value) best = smaller;
        else
            for (var i = 0; i < 32; i++)
            {
                hi *= 2;
                var next = At(hi);
                if (next.Value <= best.Value) break;
                best = next;
            }

        double lo = 0;
        for (var i = 0; i < 96; i++)
        {
            var left = lo + .3819660112501051 * (hi - lo);
            var right = hi - .3819660112501051 * (hi - lo);
            var a = At(left);
            var b = At(right);
            if (a.Value > best.Value) best = a;
            if (b.Value > best.Value) best = b;
            if (a.Value < b.Value) lo = left;
            else hi = right;
        }
        return best.Value > 0 ? best.Wagers : Solve(fit, domain, RampObjective.DesirabilityIndex, double.PositiveInfinity).Wagers;

        (double Value, decimal[] Wagers) At(double scale)
        {
            var wagers = new decimal[domain.Low.Length];
            for (var i = 0; i < fit.Cells.Length; i++)
            {
                var j = 2 * i;
                var p = fit.Cells[i];
                var lowX = (double)domain.Low[j];
                var highX = (double)domain.High[j];
                var lowY = (double)domain.Low[j + 1];
                var highY = (double)domain.High[j + 1];
                var exposure = (double)domain.Exposure;
                var xWinner = lowX;
                var yWinner = lowY;
                var score = double.NegativeInfinity;
                var a = p.X / scale;
                var b = p.Y / scale;
                var determinant = p.XX * p.YY - p.XY * p.XY;
                if (determinant > 0)
                    Candidate((a * p.YY - b * p.XY) / determinant, (b * p.XX - a * p.XY) / determinant);
                FixedX(lowX);
                FixedX(highX);
                FixedY(lowY);
                FixedY(highY);
                var left = Math.Max(lowX, exposure - highY);
                var right = Math.Min(highX, exposure - lowY);
                if (left <= right)
                {
                    var curvature = p.XX + p.YY - 2 * p.XY;
                    var gradient = a - b + (p.YY - p.XY) * exposure;
                    var x = Maximum(left, right, gradient, curvature);
                    Candidate(x, exposure - x);
                }
                var xMoney = Math.Clamp((decimal)xWinner, domain.Low[j], domain.High[j]);
                var yMoney = Math.Clamp((decimal)yWinner, domain.Low[j + 1], domain.High[j + 1]);
                xMoney = Math.Min(xMoney, domain.Exposure - domain.Low[j + 1]);
                wagers[j] = xMoney;
                wagers[j + 1] = Math.Min(yMoney, domain.Exposure - xMoney);

                void Candidate(double x, double y)
                {
                    if (x < lowX || x > highX || y < lowY || y > highY || x + y > exposure * (1 + 1e-15)) return;
                    var value = 2 * (a * x + b * y) - (p.XX * x * x + 2 * p.XY * x * y + p.YY * y * y);
                    if (!(value > score)) return;
                    (xWinner, yWinner, score) = (x, y, value);
                }

                void FixedX(double x)
                {
                    var end = Math.Min(highY, exposure - x);
                    if (end >= lowY) Candidate(x, Maximum(lowY, end, b - p.XY * x, p.YY));
                }

                void FixedY(double y)
                {
                    var end = Math.Min(highX, exposure - y);
                    if (end >= lowX) Candidate(Maximum(lowX, end, a - p.XY * y, p.XX), y);
                }
            }
            var (mean, square) = Moments(fit, wagers);
            return (scale * (2 * mean - scale * square), wagers);
        }

        static double Maximum(double start, double end, double slope, double curvature) =>
            curvature > 0 ? Math.Clamp(slope / curvature, start, end) : (slope > 0 ? end : start);
    }
}
