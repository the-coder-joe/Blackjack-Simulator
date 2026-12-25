using Blackjack.Application;

internal static class ProjectionChecks
{
    public static void Run()
    {
        var price = new PriceResult { Mean = .2, Variance = 2, Opportunities = 200, Hands = 125, HandsPerHour = 100 };
        var model = new ReturnModel(.2, 2, 160);
        foreach (var hours in new double[] { 10, 50, 100, 500 })
        {
            var series = Projections.Create(price, hours)!;
            var terminal = Calculators.Evaluate(price, 1_000, hours, 200, options: new(Coverage: .90)).OutcomeInterval!.Value;
            Check(series.Points.Count == Projections.Segments + 1, "Projection resolution changed.");
            Check(series.Points[0] == new ProjectionPoint(0, 0, 0, 0), "Projection must start at zero.");
            Near(series.Endpoint.Hours, hours);
            Near(series.Endpoint.Expected, model.Mean * model.RoundsPerHour * hours);
            Near(series.Endpoint.Lower, terminal.Lower);
            Near(series.Endpoint.Upper, terminal.Upper);
            for (var i = 1; i < series.Points.Count; i++)
            {
                var p = series.Points[i];
                var interval = Calculators.TerminalInterval(model, p.Hours * model.RoundsPerHour, .90);
                Near(p.Lower, interval.Lower);
                Near(p.Upper, interval.Upper);
            }
        }
        var shortEnd = Projections.Create(model, 10).Endpoint;
        var longEnd = Projections.Create(model, 40).Endpoint;
        Near(longEnd.Expected, shortEnd.Expected * 4);
        Near(longEnd.Upper - longEnd.Expected, (shortEnd.Upper - shortEnd.Expected) * 2);
        var deterministic = Projections.Create(new ReturnModel(-2, 0, 10), 5).Endpoint;
        Near(deterministic.Lower, -100);
        Near(deterministic.Upper, -100);
        Check(Projections.Create(price with { UnavailableReason = "Missing" }, 10) == null &&
            Projections.Create(price with { HourlyUnavailableReason = "Missing" }, 10) == null &&
            Projections.Create(price with { Hands = 0 }, 10) == null, "Unavailable projection was displayed.");
        try { Projections.Create(model, double.NaN); throw new Exception("Invalid horizon was accepted."); }
        catch (ArgumentOutOfRangeException) { }
    }

    private static void Near(double actual, double expected) => Check(Math.Abs(actual - expected) < 1e-8,
        $"Expected {expected}, got {actual}.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
