namespace Blackjack.Application;

public readonly record struct ReturnModel(double Mean, double Variance, double RoundsPerHour);
public readonly record struct OutcomeInterval(double Lower, double Upper);
public enum OutcomeDirection { AtLeast, AtMost }
public enum BankrollTarget { SuccessProbability, RuinCeiling }

public sealed record CalculatorOptions(double Coverage = .95, double SuccessProbability = .5,
    double OutcomeProbability = .5, double? ObservedProfit = null,
    OutcomeDirection OutcomeDirection = OutcomeDirection.AtLeast, double RiskToleranceFraction = 1);

public sealed record CalculatorResult
{
    public double? Ruin { get; init; }
    public double? RuinBeforeLimit { get; init; }
    public double? RuinBeforeGoalAndLimit { get; init; }
    public double? RuinBeforeGoal { get; init; }
    public double? GoalBeforeRuinAndLimit { get; init; }
    public double? GoalBeforeRuin { get; init; }
    public double? Unresolved { get; init; }
    public OutcomeInterval? OutcomeInterval { get; init; }
    public double? TargetProfit { get; init; }
    public double? OutcomeTail { get; init; }
    public double? RequiredBankrollWithinLimit { get; init; }
    public double? RequiredBankroll { get; init; }
    // Historical requirement names this in hands. The modeled unit is an opportunity round.
    public long? RequiredHands { get; init; }
    public double? DI { get; init; }
    public double? ComparativeScore { get; init; }
    public double? N0 { get; init; }
    public double? CertaintyEquivalent { get; init; }
    public double? CertaintyEquivalentRatio { get; init; }
    public double Rounds { get; init; }
    public string? UnavailableReason { get; init; }
    public string Assumptions => Calculators.Assumptions;
}

public static class Calculators
{
    public const int Version = 1;
    public const string Assumptions = "Money per opportunity round. Independent stationary returns under a fixed ramp, including skipped rounds. Stopping probabilities use a continuous diffusion with ruin at zero and goal at starting bankroll plus profit. No minimum-stake or overshoot model. Terminal outcomes use an unstopped normal approximation. The certainty equivalent deducts variance divided by twice the risk tolerance, which defaults to the bankroll. An empty inverse result means no finite solution was found in the model's numerical range.";
    private const long MaximumExactRounds = 9_007_199_254_740_991;

    public static CalculatorResult Evaluate(PriceResult price, double bankroll, double hours, double goal,
        double targetRisk = .135, CalculatorOptions? options = null)
    {
        if (price.UnavailableReason is { } reason)
            return new() { UnavailableReason = reason };
        var pace = price.Hands == 0 ? 0 : price.HandsPerHour * (price.Opportunities / (double)price.Hands);
        return Evaluate(new ReturnModel(price.Mean, price.Variance, pace), bankroll, hours, goal, targetRisk, options);
    }

    public static CalculatorResult Evaluate(ReturnModel model, double bankroll, double hours, double goal,
        double targetRisk = .135, CalculatorOptions? options = null)
    {
        options ??= new();
        Validate(model, bankroll, goal);
        Probability(targetRisk);
        Probability(options.Coverage);
        Probability(options.SuccessProbability);
        Probability(options.OutcomeProbability);
        if (!double.IsFinite(hours) || hours < 0 || !double.IsFinite(hours * model.RoundsPerHour))
            throw new ArgumentOutOfRangeException(nameof(hours));
        if (!double.IsFinite(options.RiskToleranceFraction) || options.RiskToleranceFraction <= 0 ||
            !Enum.IsDefined(options.OutcomeDirection))
            throw new ArgumentOutOfRangeException(nameof(options));
        var rounds = hours * model.RoundsPerHour;
        var (ruin, success) = Stop(model.Mean, model.Variance, bankroll, goal, rounds);
        var (ruinEventually, successEventually) = Stop(model.Mean, model.Variance, bankroll, goal, double.PositiveInfinity);
        var mean = model.Mean;
        var variance = model.Variance;
        var di = variance > 0 ? 1_000 * (mean / Math.Sqrt(variance)) : (double?)null;
        var ce = bankroll > 0 ? mean - (variance / bankroll) / (2 * options.RiskToleranceFraction) : (double?)null;
        var midpoint = mean * rounds;
        var deviation = Math.Sqrt(variance) * Math.Sqrt(rounds);
        return new()
        {
            Rounds = rounds,
            Ruin = UnlimitedRuin(mean, variance, bankroll),
            RuinBeforeLimit = OneBoundary(mean, variance, bankroll, rounds),
            RuinBeforeGoalAndLimit = ruin,
            RuinBeforeGoal = ruinEventually,
            GoalBeforeRuinAndLimit = success,
            GoalBeforeRuin = successEventually,
            Unresolved = Math.Clamp(1 - ruin - success, 0, 1),
            OutcomeInterval = TerminalInterval(model, rounds, options.Coverage),
            TargetProfit = midpoint + (options.OutcomeDirection == OutcomeDirection.AtLeast ? -1 : 1)
                * Quantile(options.OutcomeProbability) * deviation,
            OutcomeTail = Tail(model, rounds, options.ObservedProfit ?? goal, options.OutcomeDirection),
            RequiredBankrollWithinLimit = FindBankroll(model, goal, options.SuccessProbability, rounds,
                BankrollTarget.SuccessProbability),
            RequiredBankroll = FindBankroll(model, goal, targetRisk, double.PositiveInfinity, BankrollTarget.RuinCeiling),
            RequiredHands = FindRounds(model, options.ObservedProfit ?? goal, options.OutcomeProbability,
                options.OutcomeDirection),
            DI = di,
            ComparativeScore = di * di,
            N0 = mean > 0 ? Math.Pow(Math.Sqrt(variance) / mean, 2) : null,
            CertaintyEquivalent = ce,
            CertaintyEquivalentRatio = mean != 0 ? ce / mean : null
        };
    }

    /// <summary>Central outcome interval for an unstopped normal approximation.</summary>
    public static OutcomeInterval TerminalInterval(ReturnModel model, double rounds, double coverage = .95)
    {
        Validate(model, 0, 0);
        if (!double.IsFinite(rounds) || rounds < 0) throw new ArgumentOutOfRangeException(nameof(rounds));
        return IntervalAt(model, rounds, IntervalMultiplier(coverage));
    }

    internal static double IntervalMultiplier(double coverage)
    {
        Probability(coverage);
        return -Quantile((1 - coverage) / 2);
    }

    internal static OutcomeInterval IntervalAt(ReturnModel model, double rounds, double multiplier)
    {
        var midpoint = model.Mean * rounds;
        var halfWidth = multiplier * (Math.Sqrt(model.Variance) * Math.Sqrt(rounds));
        return new(midpoint - halfWidth, midpoint + halfWidth);
    }

    public static double UnlimitedRuin(double mean, double variance, double bankroll)
    {
        Validate(new(mean, variance, 0), bankroll, 0);
        if (bankroll == 0 || mean < 0) return 1;
        if (variance == 0) return 0;
        return mean == 0 ? 1 : Math.Exp(-2 * (mean / variance) * bankroll);
    }

    public static (double Ruin, double Success) GoalProbabilities(ReturnModel model, double bankroll, double goal,
        double rounds = double.PositiveInfinity)
    {
        Validate(model, bankroll, goal);
        if (double.IsNaN(rounds) || rounds < 0) throw new ArgumentOutOfRangeException(nameof(rounds));
        return Stop(model.Mean, model.Variance, bankroll, goal, rounds);
    }

    public static double Tail(ReturnModel model, double rounds, double profit, OutcomeDirection direction)
    {
        Validate(model, 0, 0);
        if (!double.IsFinite(rounds) || rounds < 0 || !double.IsFinite(profit) || !Enum.IsDefined(direction))
            throw new ArgumentOutOfRangeException(nameof(rounds));
        var sign = direction == OutcomeDirection.AtLeast ? 1 : -1;
        var margin = sign * (model.Mean * rounds - profit);
        var sd = Math.Sqrt(model.Variance) * Math.Sqrt(rounds);
        return sd == 0 ? (margin >= 0 ? 1 : 0) : Normal(margin / sd);
    }

    public static double? FindBankroll(ReturnModel model, double goal, double probability, double rounds,
        BankrollTarget target)
    {
        Validate(model, 0, goal);
        Probability(probability);
        if (double.IsNaN(rounds) || rounds < 0) throw new ArgumentOutOfRangeException(nameof(rounds));
        if (!Enum.IsDefined(target)) throw new ArgumentOutOfRangeException(nameof(target));
        if (goal == 0) return double.Epsilon;
        if (rounds == 0) return target == BankrollTarget.SuccessProbability ? null : double.Epsilon;
        if (target == BankrollTarget.SuccessProbability &&
            (model.Variance == 0 ? OneBoundary(-model.Mean, 0, goal, rounds) < probability
                : OneBoundary(-model.Mean, model.Variance, goal, rounds) <= probability)) return null;
        if (target == BankrollTarget.RuinCeiling && double.IsPositiveInfinity(rounds) && model.Mean < 0 &&
            (model.Variance == 0 || -double.ExpM1(2 * (model.Mean / model.Variance) * goal) >= probability)) return null;

        bool Meets(double bankroll)
        {
            var value = Stop(model.Mean, model.Variance, bankroll, goal, rounds);
            return target == BankrollTarget.SuccessProbability ? value.Success >= probability : value.Ruin <= probability;
        }

        // With deterministic returns, some targets hold at every positive bankroll.
        if (model.Variance == 0 && Meets(double.Epsilon)) return double.Epsilon;
        double lo = 0, hi = Math.Max(goal, Math.Sqrt(model.Variance));
        while (!Meets(hi))
        {
            lo = hi;
            hi *= 2;
            if (!double.IsFinite(hi + goal)) return null;
        }
        for (var i = 0; i < 64 && hi > lo; i++)
        {
            var mid = lo + (hi - lo) / 2;
            if (Meets(mid)) hi = mid;
            else lo = mid;
        }
        return hi;
    }

    public static long? FindRounds(ReturnModel model, double profit, double probability, OutcomeDirection direction)
    {
        Validate(model, 0, 0);
        Probability(probability);
        if (!double.IsFinite(profit)) throw new ArgumentOutOfRangeException(nameof(profit));
        if (!Enum.IsDefined(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        var sign = direction == OutcomeDirection.AtLeast ? 1 : -1;
        var goal = profit * sign;
        var drift = model.Mean * sign;
        if (goal <= 0) return 0;
        if (model.Variance == 0)
        {
            var required = Math.Ceiling(goal / drift);
            return drift > 0 && required <= MaximumExactRounds ? (long)required : null;
        }
        if (drift == 0 && probability >= .5) return null;

        bool Meets(long n) => Tail(model, n, profit, direction) >= probability;
        long hi;
        if (drift < 0)
        {
            // The favorable tail peaks at a finite horizon for drift away from the goal.
            var peak = goal / -drift;
            hi = (long)Math.Clamp(Math.Floor(peak), 1, MaximumExactRounds);
            if (!Meets(hi))
            {
                if (hi == MaximumExactRounds || !Meets(hi + 1)) return null;
                hi++;
            }
        }
        else
        {
            hi = 1;
            while (!Meets(hi))
            {
                if (hi == MaximumExactRounds) return null;
                hi = Math.Min(hi * 2, MaximumExactRounds);
            }
        }
        long lo = 0;
        while (hi - lo > 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (Meets(mid)) hi = mid;
            else lo = mid;
        }
        return hi;
    }

    private static (double Ruin, double Success) Stop(double mean, double variance, double bankroll, double goal,
        double rounds)
    {
        if (bankroll == 0) return (1, 0);
        if (goal == 0) return (0, 1);
        if (rounds == 0) return (0, 0);
        if (variance == 0)
            return (mean < 0 && rounds >= bankroll / -mean ? 1 : 0, mean > 0 && rounds >= goal / mean ? 1 : 0);

        var ruin = AtLower(mean, variance, bankroll, goal, rounds);
        var success = AtLower(-mean, variance, goal, bankroll, rounds);
        return (ruin, ruin + success > 1 ? 1 - ruin : success);
    }

    private static double AtLower(double mean, double variance, double distance, double opposite, double rounds)
    {
        var width = distance + opposite;
        var position = distance / width;
        var drift = mean / variance;
        var a = 2 * Math.Abs(drift) * distance;
        var b = 2 * Math.Abs(drift) * opposite;
        // Use the directly evaluated tail for either drift sign to avoid cancellation near a boundary.
        var eventual = a + b == 0 ? opposite / width : (drift > 0 ? Math.Exp(-a) : 1)
            * -double.ExpM1(-b) / -double.ExpM1(-(a + b));
        if (double.IsPositiveInfinity(rounds)) return eventual;

        var scaledSd = (Math.Sqrt(variance) / width) * Math.Sqrt(rounds);
        var time = scaledSd * scaledSd;
        if (time < .15)
        {
            // Images for the absorbed transition density, integrated as first-passage flux.
            var sum = OneBoundary(mean, variance, distance, rounds);
            for (var k = 1; k <= 8; k++)
            {
                var left = 2 * k * width - distance;
                var right = 2 * k * width + distance;
                sum += Image(right) - Image(left);
            }
            return Math.Clamp(sum, 0, eventual);

            double Image(double image)
            {
                var sd = Math.Sqrt(variance) * Math.Sqrt(rounds);
                var shift = mean * rounds;
                return Math.Exp(drift * (image - distance) + LogNormal((-image - shift) / sd))
                    + Math.Exp(-drift * (image + distance) + LogNormal((-image + shift) / sd));
            }
        }

        // Subtract the remaining first-passage flux using the eigenfunctions on the interval.
        var u = drift * width;
        var driftDecay = -.5 * (u * scaledSd) * (u * scaledSd) - drift * distance;
        if (u == 0) driftDecay = 0;
        var remaining = 0.0;
        for (var n = 1; n <= 16; n++)
        {
            var wave = Math.PI * n;
            remaining += 2 * wave * Math.Sin(wave * position) / (u * u + wave * wave)
                * Math.Exp(driftDecay - .5 * wave * wave * time);
        }
        return Math.Clamp(eventual - remaining, 0, eventual);
    }

    private static double OneBoundary(double mean, double variance, double distance, double rounds)
    {
        if (distance == 0) return 1;
        if (rounds == 0) return 0;
        if (double.IsPositiveInfinity(rounds)) return UnlimitedRuin(mean, variance, distance);
        if (variance == 0) return mean < 0 && rounds >= distance / -mean ? 1 : 0;
        var sd = Math.Sqrt(variance) * Math.Sqrt(rounds);
        var shift = mean * rounds;
        var reflected = -2 * (mean / variance) * distance + LogNormal((-distance + shift) / sd);
        return Math.Clamp(Normal((-distance - shift) / sd) + Math.Exp(reflected), 0, 1);
    }

    private static double Normal(double z) => z > 0 ? -double.ExpM1(LogNormal(-z)) : Math.Exp(LogNormal(z));

    private static double LogNormal(double z)
    {
        if (z > 0) return double.LogP1(-Math.Exp(LogNormal(-z)));
        var x = -z;
        if (x > 38_000_000) return double.NegativeInfinity;
        var exponential = -.5 * x * x;
        if (x >= 7.07106781186547)
        {
            var fraction = x + 1 / (x + 2 / (x + 3 / (x + 4 / (x + .65))));
            return exponential - Math.Log(fraction) - .9189385332046727;
        }
        var numerator = ((((((.0352624965998911 * x + .700383064443688) * x + 6.37396220353165) * x
            + 33.912866078383) * x + 112.079291497871) * x + 221.213596169931) * x + 220.206867912376);
        var denominator = (((((((.0883883476483184 * x + 1.75566716318264) * x + 16.064177579207) * x
            + 86.7807322029461) * x + 296.564248779674) * x + 637.333633378831) * x + 793.826512519948) * x
            + 440.413735824752);
        return exponential + Math.Log(numerator / denominator);
    }

    private static double Quantile(double probability)
    {
        if (probability > .5) return -Quantile(1 - probability);
        double lo = -40, hi = 0;
        var logProbability = Math.Log(probability);
        for (var i = 0; i < 60; i++)
        {
            var mid = (lo + hi) / 2;
            if (LogNormal(mid) < logProbability) lo = mid;
            else hi = mid;
        }
        return (lo + hi) / 2;
    }

    private static void Probability(double value)
    {
        if (!(value > 0 && value < 1)) throw new ArgumentOutOfRangeException(nameof(value), "Use a probability between zero and one.");
    }

    private static void Validate(ReturnModel model, double bankroll, double goal)
    {
        if (!double.IsFinite(model.Mean) || !double.IsFinite(model.Variance) || model.Variance < 0 ||
            !double.IsFinite(model.RoundsPerHour) || model.RoundsPerHour < 0)
            throw new ArgumentOutOfRangeException(nameof(model));
        if (!double.IsFinite(bankroll) || bankroll < 0) throw new ArgumentOutOfRangeException(nameof(bankroll));
        if (!double.IsFinite(bankroll + goal) || goal < 0) throw new ArgumentOutOfRangeException(nameof(goal));
    }
}
