namespace Blackjack.Application;

public sealed record AnalysisInputs(Guid PlayerId, BetRamp Ramp, double HandsPerHour,
    double Bankroll, double Hours, double Goal, double TargetRisk, CalculatorOptions? Options = null)
{
    public AnalysisInputs Snapshot() => this with { Ramp = ComparePin.CopyRamp(Ramp) };

    public bool SameWagers(AnalysisInputs other) =>
        PlayerId == other.PlayerId && Ramp.Signal == other.Ramp.Signal && Ramp.Rounding == other.Ramp.Rounding &&
        Ramp.X.SequenceEqual(other.Ramp.X) && Ramp.Y.SequenceEqual(other.Ramp.Y) &&
        Ramp.Depth.Length == other.Ramp.Depth.Length && Ramp.Depth.Zip(other.Ramp.Depth).All(pair =>
            pair.First.MinimumDepth == pair.Second.MinimumDepth && pair.First.X.SequenceEqual(pair.Second.X) &&
            pair.First.Y.SequenceEqual(pair.Second.Y));
}

/// <summary>One consistent price and calculator snapshot. Optimization remains an explicit request.</summary>
public sealed record SavedRunAnalysis(PriceResult Price, CalculatorResult Calculators)
{
    public static Task<SavedRunAnalysis> EvaluateAsync(SavedRun run, AnalysisInputs inputs,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Wager arrays belong to the editor and can change before the worker starts.
        var ramp = ComparePin.CopyRamp(inputs.Ramp);
        return Task.Run(() => Complete(Pricing.Evaluate(run, inputs.PlayerId, ramp, inputs.HandsPerHour,
            cancellationToken), inputs, cancellationToken), cancellationToken);
    }

    /// <summary>Opens and prices the selected player without materializing the archive payload.</summary>
    public static async Task<SavedRunAnalysis> EvaluateAsync(RunRepository repository, Guid runId,
        AnalysisInputs inputs, CancellationToken cancellationToken = default)
    {
        var price = await Pricing.EvaluateAsync(repository, runId, inputs.PlayerId, inputs.Ramp,
            inputs.HandsPerHour, cancellationToken).ConfigureAwait(false);
        return Complete(price, inputs, cancellationToken);
    }

    public static Task<SavedRunAnalysis> EvaluateAsync(Pricing.CompactSample sample, AnalysisInputs inputs,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sample.PlayerId != inputs.PlayerId)
            throw new ArgumentException("The compact sample belongs to another player.", nameof(inputs));
        var ramp = ComparePin.CopyRamp(inputs.Ramp);
        return Task.Run(() => Complete(sample.Evaluate(ramp, inputs.HandsPerHour, cancellationToken),
            inputs, cancellationToken), cancellationToken);
    }

    /// <summary>Changes only pace and calculator settings. No wagers or observations are read.</summary>
    public Task<SavedRunAnalysis> RecalculateAsync(double handsPerHour, double bankroll, double hours,
        double goal, double targetRisk, CalculatorOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => Complete(Pricing.WithPace(Price, handsPerHour), bankroll, hours, goal, targetRisk,
            options, cancellationToken), cancellationToken);

    private static SavedRunAnalysis Complete(PriceResult price, AnalysisInputs inputs, CancellationToken token) =>
        Complete(price, inputs.Bankroll, inputs.Hours, inputs.Goal, inputs.TargetRisk, inputs.Options, token);

    private static SavedRunAnalysis Complete(PriceResult price, double bankroll, double hours, double goal,
        double targetRisk, CalculatorOptions? options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = Application.Calculators.Evaluate(price, bankroll, hours, goal, targetRisk, options);
        token.ThrowIfCancellationRequested();
        return new(price, result);
    }
}
