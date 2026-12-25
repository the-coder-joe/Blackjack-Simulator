namespace Blackjack.Contracts;

public interface IPrototypeAnalysis
{
    /// <summary>
    /// Evaluates 41 nonnegative dollar bets ordered by true count from −20 to +20.
    /// </summary>
    Task<PrototypeResult> EvaluateAsync(int[] bets, CancellationToken ct);
}

/// <summary>
/// Frequencies, edges and initial bet advantage are fractions. Contributions
/// are expected dollars per hour in input order and sum to WinPerHour.
/// AverageBet includes zero bets. An all-zero ramp reports zero advantage by convention.
/// </summary>
public sealed record PrototypeResult(
    double WinPerHour,
    double SdPerHour,
    double AverageBet,
    double Advantage,
    double[] Frequencies,
    double[] Edges,
    double[] Contributions);
