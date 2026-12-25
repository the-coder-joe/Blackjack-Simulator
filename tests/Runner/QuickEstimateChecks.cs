using Blackjack.Application;

// Compares each estimate with a direct simulation of the same game.
internal static class QuickEstimateChecks
{
    public static async Task RunAsync()
    {
        var play = new SimulationConfig { Players = [new(), new(Counting: false)], Seats = [new(0, 1), new(1, 1)] };
        var ramp = new BetRamp(Enumerable.Range(-20, 41).Select(count => count >= 2 ? 50m : 10m).ToArray(), new decimal[41]);
        var source = await RunSample(play, 1);
        foreach (var request in new QuickEstimateRequest[] { new(EnterAt: 2), new(EnterAt: 2, LeaveAt: -1), new(TwoSpots: true) })
        {
            var estimate = QuickEstimates.Evaluate(source, source.Summary.Run.Players[0].PlayerId, ramp, request);
            if (estimate.UnavailableReason != null) throw new InvalidOperationException(estimate.UnavailableReason);
            var direct = await RunSample(estimate.DirectSimulation!, 1000000);
            var actual = Pricing.Evaluate(direct, direct.Summary.Run.Players[0].PlayerId, ramp with { Y = ramp.X });
            double played = (double)actual.Played / actual.Opportunities;
            double sd = Math.Sqrt(estimate.Variance!.Value), gap = estimate.PlayedFraction!.Value - played;
            // A wide gap between entry and exit is documented to overstate time in play.
            bool share = request.LeaveAt == null ? Math.Abs(gap) < .01 : gap is > 0 and < .1;
            if (!share || Math.Abs(sd / actual.Sd - 1) > .07 ||
                Math.Abs(estimate.Mean!.Value - actual.Mean) > 4 * actual.StandardError!.Value + .02)
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"{request}: played {estimate.PlayedFraction} vs {played}, mean {estimate.Mean} vs {actual.Mean}, SD {sd} vs {actual.Sd}"));
        }
    }

    private static async Task<SavedRun> RunSample(SimulationConfig config, ulong stream)
    {
        var scenario = new SimulationScenario("estimate", config with { MaxShoes = 500, BudgetBytes = 512UL << 20,
            Coverage = [new(DepthWidth: 312)] }, 42, stream, new(SimulationTargetKind.Shoes, 100000));
        var batches = new List<BatchResult>();
        var result = (await new SimulationRunner().RunAsync([scenario], new(Environment.ProcessorCount, 500),
            (_, batch) => { lock (batches) batches.Add(batch); })).Single();
        return SavedRun.FromCompleted(scenario, result, batches, Guid.NewGuid());
    }
}
