namespace Blackjack.Application;

public readonly record struct ProjectionPoint(double Hours, double Expected, double Lower, double Upper);

/// <summary>Fixed-resolution outcome range, independent of display size.</summary>
public sealed record ProjectionSeries(double Hours, IReadOnlyList<ProjectionPoint> Points)
{
    public ProjectionPoint Endpoint => Points[^1];
}

public static class Projections
{
    public const int Segments = 80;
    public const double Coverage = .90;

    public static ProjectionSeries? Create(PriceResult price, double hours)
    {
        if (price.UnavailableReason != null || price.HourlyUnavailableReason != null || price.Hands == 0)
            return null;
        var pace = price.HandsPerHour * (price.Opportunities / (double)price.Hands);
        return Create(new ReturnModel(price.Mean, price.Variance, pace), hours);
    }

    public static ProjectionSeries Create(ReturnModel model, double hours)
    {
        if (!double.IsFinite(model.Mean) || !double.IsFinite(model.Variance) || model.Variance < 0 ||
            !double.IsFinite(model.RoundsPerHour) || model.RoundsPerHour < 0)
            throw new ArgumentOutOfRangeException(nameof(model));
        if (!double.IsFinite(hours) || hours < 0 || !double.IsFinite(hours * model.RoundsPerHour))
            throw new ArgumentOutOfRangeException(nameof(hours));
        var multiplier = Calculators.IntervalMultiplier(Coverage);
        var points = new ProjectionPoint[Segments + 1];
        for (var i = 0; i <= Segments; i++)
        {
            var time = hours * (i / (double)Segments);
            var rounds = time * model.RoundsPerHour;
            var interval = Calculators.IntervalAt(model, rounds, multiplier);
            var expected = model.Mean * rounds;
            if (!double.IsFinite(expected) || !double.IsFinite(interval.Lower) || !double.IsFinite(interval.Upper))
                throw new ArgumentOutOfRangeException(nameof(model), "Projection exceeds the supported numeric range.");
            points[i] = new(time, expected, interval.Lower, interval.Upper);
        }
        return new(hours, Array.AsReadOnly(points));
    }
}
