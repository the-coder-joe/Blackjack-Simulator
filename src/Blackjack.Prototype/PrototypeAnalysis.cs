using Blackjack.Contracts;

namespace Blackjack.Prototype;

/// <summary>
/// Synthetic data for UI prototyping. Assumes 100 independent rounds per hour
/// including sit-outs, with a conditional standard deviation of 1.15 bets.
/// </summary>
public sealed class PrototypeAnalysis : IPrototypeAnalysis
{
    private const int MaxCount = 20;
    private const int BinCount = 2 * MaxCount + 1;
    private const int RoundsPerHour = 100;

    public Task<PrototypeResult> EvaluateAsync(int[] bets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(bets);
        if (bets.Length != BinCount)
            throw new ArgumentException($"Expected {BinCount} bets.", nameof(bets));

        // Capture the current ramp before the UI can edit it again.
        var snapshot = (int[])bets.Clone();
        return Task.Run(() => Evaluate(snapshot, ct), ct);
    }

    private static PrototypeResult Evaluate(int[] bets, CancellationToken ct)
    {
        var frequencies = new double[BinCount];
        var edges = new double[BinCount];
        var contributions = new double[BinCount];

        // A symmetric exponential distribution concentrates rounds near zero.
        for (int i = 0; i < BinCount; i++)
            frequencies[i] = Math.Exp(-Math.Abs(i - MaxCount) / 2.0);

        double totalWeight = frequencies.Sum();
        double averageBet = 0;
        double secondMoment = 0;
        for (int i = 0; i < BinCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            ArgumentOutOfRangeException.ThrowIfNegative(bets[i], nameof(bets));
            frequencies[i] /= totalWeight;
            int count = i - MaxCount;
            edges[i] = -0.005 + 0.005 * count;
            double mean = bets[i] * edges[i];
            double sd = bets[i] * 1.15;
            contributions[i] = RoundsPerHour * frequencies[i] * mean;
            averageBet += frequencies[i] * bets[i];
            // E[X² | count] includes the squared mean as well as the variance.
            secondMoment += frequencies[i] * (sd * sd + mean * mean);
        }

        double winPerHour = contributions.Sum();
        double meanPerRound = winPerHour / RoundsPerHour;
        double variance = secondMoment - meanPerRound * meanPerRound;
        return new PrototypeResult(
            winPerHour,
            Math.Sqrt(RoundsPerHour * variance),
            averageBet,
            averageBet == 0 ? 0 : meanPerRound / averageBet,
            frequencies, edges, contributions);
    }
}
