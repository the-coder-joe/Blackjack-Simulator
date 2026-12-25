using Blackjack.Application;

internal static class CalculatorChecks
{
    public static void Run()
    {
        var fair = new ReturnModel(0, 1, 100);
        var equal = Calculators.GoalProbabilities(fair, 10, 10);
        Near(equal.Ruin, .5);
        Near(equal.Success, .5);
        var finite = Calculators.GoalProbabilities(fair, 1, 1, 1);
        // For standard Brownian motion started at the center of (-1, 1), survival at t=1 is
        // (4/pi) exp(-pi²/8) to five decimals, with the next term restoring the final digits.
        Near(finite.Ruin, .314611285100, 1e-10);
        Near(finite.Success, finite.Ruin);
        Near(Calculators.GoalProbabilities(fair, 1, 1, .599999999).Ruin,
            Calculators.GoalProbabilities(fair, 1, 1, .600000001).Ruin, 1e-8);

        var favorable = new ReturnModel(1, 10_000, 100);
        var stats = Calculators.Evaluate(favorable, 10_000, 100, 10_000, options: new(OutcomeProbability: .8));
        Near(stats.Ruin, Math.Exp(-2));
        Near(stats.DI, 10);
        Near(stats.ComparativeScore, 100);
        Near(stats.N0, 10_000);
        Near(stats.CertaintyEquivalent, .5);
        Near(stats.CertaintyEquivalentRatio, .5);
        Near(stats.Rounds, 10_000);
        Near(Calculators.Tail(favorable, stats.Rounds, stats.TargetProfit!.Value, OutcomeDirection.AtLeast), .8);
        Near(Calculators.GoalProbabilities(favorable, stats.RequiredBankroll!.Value, 10_000).Ruin, .135);
        Near(Calculators.GoalProbabilities(favorable, stats.RequiredBankrollWithinLimit!.Value, 10_000,
            stats.Rounds).Success, .5);
        var finiteRuinBankroll = Calculators.FindBankroll(favorable, 10_000, .05, stats.Rounds, BankrollTarget.RuinCeiling);
        Near(Calculators.GoalProbabilities(favorable, finiteRuinBankroll!.Value, 10_000, stats.Rounds).Ruin, .05);
        Near(stats.RuinBeforeGoalAndLimit!.Value + stats.GoalBeforeRuinAndLimit!.Value + stats.Unresolved!.Value, 1);
        Near(stats.RuinBeforeGoal!.Value + stats.GoalBeforeRuin!.Value, 1);
        Near(Calculators.Tail(fair, 25, 5, OutcomeDirection.AtLeast), .158655253931);
        Near(Calculators.Tail(fair, 25, -5, OutcomeDirection.AtMost), .158655253931);
        var rounds = stats.RequiredHands!.Value;
        Check(Calculators.Tail(favorable, rounds, 10_000, OutcomeDirection.AtLeast) >= .8 &&
              Calculators.Tail(favorable, rounds - 1, 10_000, OutcomeDirection.AtLeast) < .8,
            "Required rounds did not return the first whole round reaching the target.");
        Check(Calculators.FindRounds(fair, 5, .5, OutcomeDirection.AtLeast) == null &&
              Calculators.FindRounds(new(-1, 1, 100), 5, .1, OutcomeDirection.AtLeast) == null,
            "An unreachable outcome returned a hand count.");
        Check(Calculators.FindRounds(new(-1, 1, 100), 1, .02, OutcomeDirection.AtLeast) == 1,
            "Negative drift should allow a reachable short-horizon tail.");
        Near(Calculators.GoalProbabilities(new(0, 0, 100), 1, 1).Success, 0);
        Near(Calculators.UnlimitedRuin(0, 0, 1), 0);
        Near(Calculators.GoalProbabilities(new(-2, 0, 100), 10, 10, 5).Ruin, 1);

        var wider = Calculators.Evaluate(favorable, 10_000, 100, 10_000, options: new(Coverage: .99));
        Check(wider.OutcomeInterval!.Value.Lower < stats.OutcomeInterval!.Value.Lower &&
              wider.OutcomeInterval.Value.Upper > stats.OutcomeInterval.Value.Upper,
            "Increasing interval coverage did not widen both tails.");
        var far = Calculators.Evaluate(favorable, 10_000, 100, 1e7);
        var late = Calculators.Evaluate(favorable, 10_000, 1e5, 1e7);
        Near(far.RuinBeforeGoalAndLimit, far.RuinBeforeLimit!.Value);
        Near(late.RuinBeforeLimit, late.Ruin!.Value);
        Check(Calculators.UnlimitedRuin(1, 10_000, 20_000) < stats.Ruin, "Ruin did not decrease with bankroll.");

        var priced = new PriceResult { Mean = .2, Variance = 2, Opportunities = 200, Hands = 125, HandsPerHour = 100 };
        Near(Calculators.Evaluate(priced, 1_000, 2, 200).Rounds, 320);
        Check(Calculators.Evaluate(priced with { UnavailableReason = "Missing" }, 1_000, 2, 200).UnavailableReason == "Missing",
            "Price coverage loss did not reach the calculators.");
        CheckOptimization();
        CheckDepthOptimization();
        CheckRareCounts();
    }

    private static void CheckOptimization()
    {
        var run = Fixture();
        var player = run.Summary.Run.Players.Single().PlayerId;
        var settings = new OptimizationSettings(10, 2, 5)
        {
            MaximumExposure = 35, MaximumIncrease = 10, Frozen = [new(1, 2, 15)]
        };
        var result = Optimization.Optimize(run, player, settings);
        Check(result.ExhaustiveChipSearch && result.MeetsTarget == true && result.Ramp is not null &&
              result.Ramp.X[20] == 10 && result.Ramp.X[21] == 20 && result.Ramp.Y[21] == 15,
            "The constrained chip optimum violated the fixture's exact ramp.");
        Near(result.Price!.Profit, 40);
        Near(result.Ruin, Calculators.UnlimitedRuin(result.Price.Mean, result.Price.Variance, settings.Bankroll));
        Check(result.BenchmarkRamp is not null && result.StandardizedScore > 0, "DI benchmark was absent.");
        var benchmarkRatio = result.BenchmarkPrice!.Mean / result.BenchmarkPrice.Sd;
        // Scale the benchmark stakes to a 13.5% modeled ruin probability
        // on $10,000, then compute expected dollars per 100 opportunities.
        double scale = -20_000 * result.BenchmarkPrice.Mean /
            (result.BenchmarkPrice.Variance * Math.Log(.135));
        Near(result.StandardizedScore!.Value, 100 * scale * result.BenchmarkPrice.Mean);
        for (var x0 = 10; x0 <= 20; x0++)
        for (var x1 = 10; x1 <= 20; x1++)
        for (var y1 = 10; y1 <= 20 && x1 + y1 <= 35; y1++)
        {
            var sum = -x0 + x1 + 2 * y1;
            var squares = 5 * x0 * x0 + 5 * x1 * x1 + 2 * x1 * y1 + 6 * y1 * y1;
            var ratio = sum / Math.Sqrt(8.0 * squares - sum * sum);
            Check(benchmarkRatio + 1e-10 >= ratio, "Continuous DI regressed against the independently enumerated grid.");
        }

        var failed = Optimization.Optimize(run, player, settings with { MaximumExposure = 20 });
        Check(failed.Ramp == null && failed.BenchmarkRamp != null && failed.Issues.Count > 0,
            "The freeze failure discarded the unaffected benchmark or returned a chip ramp.");
        foreach (var method in new[] { ChipMethod.Nearest, ChipMethod.RoundDown, ChipMethod.RoundUp })
        {
            var rounded = Optimization.Optimize(run, player, settings with { Method = method });
            Check(rounded.Ramp?.X[21] == 20 && rounded.Ramp.Y[21] == 15, "A simple chip method ignored the freeze.");
        }
        var tight = Optimization.Optimize(run, player, settings with { Bankroll = 1 });
        Check(tight.ExhaustiveChipSearch && tight.MeetsTarget == false && tight.Issues.Count > 0,
            "An infeasible ruin target was not surfaced.");
        var bounded = Optimization.Optimize(run, player, new(10, 100, 1, Bankroll: 1e8)
        {
            MaximumExposure = 300, MaximumIncrease = 10
        });
        Check(!bounded.ExhaustiveChipSearch && bounded.Ramp?.X[20] == 10 && bounded.Ramp.X[21] == 10 &&
              bounded.Ramp.Y[21] == 290, "The bounded search missed the fixture's profitable transfer between spots.");
    }

    // An unlucky rare count must not hold every lower count at the minimum, and unseen counts still need a wager.
    private static void CheckRareCounts()
    {
        var rows = Enumerable.Range(-2, 9).Select(count => new ResultRow(new(1, count, 0), 10_000, 10_000, 0,
            [100 * count, 0, 13_000, 0, 0], null)).Append(new(new(1, 12, 0), 2, 2, 0, [-4, 0, 8, 0, 0], null)).ToArray();
        var run = Fixture(rows: rows);
        var result = Optimization.Optimize(run, run.Summary.Run.Players.Single().PlayerId, new(10, 12, 5));
        Check(result is { MeetsTarget: true, ExhaustiveChipSearch: false, MaximumShortfall: < .02 } && result.Ramp!.X[26] >= 60,
            "A rare losing count blocked the bet ramp.");
        Check(result.Ramp!.X[40] == result.Ramp.X[32] && result.Ramp.X[30] == result.Ramp.X[26] && result.Ramp.X[0] == 10 &&
            result.Ramp.Y.All(wager => wager == 0), "Unseen counts did not repeat the nearest wager.");
    }

    private static void CheckDepthOptimization()
    {
        var run = Fixture(depthFixture: true);
        var player = run.Summary.Run.Players.Single().PlayerId;
        var settings = new OptimizationSettings(10, 2, 5)
        {
            DepthBoundaries = [35], MaximumExposure = 35,
            Frozen = [new FrozenWager(0, 2, 15) { MinimumDepth = 35 }]
        };
        var result = Optimization.Optimize(run, player, settings);
        Check(result.ExhaustiveChipSearch && result.Ramp is not null && result.MeetsTarget == true &&
            result.Ramp.X[20] == 10 && result.Ramp.Depth[0].X[20] == 20 &&
            result.Ramp.Depth[0].Y[20] == 15,
            "Depth-specific optimization did not independently choose the expected wagers.");
        var repriced = Pricing.Evaluate(run, player, result.Ramp!);
        Near(repriced.Profit, 40);
        Near(result.Price!.Mean, repriced.Mean);
        Near(result.Price.Variance, repriced.Variance);
        // Joint moment includes 2*x*y*XY = 600 in the second band.
        Near(result.Price.Variance, (5.0 * 100 + 5.0 * 400 + 2.0 * 20 * 15 + 6.0 * 225) / 8 - 25);
        var invalid = Optimization.Optimize(run, player, settings with { DepthBoundaries = [35, 35] });
        Check(invalid.Ramp == null && invalid.Issues.Count > 0, "Duplicate depth boundaries were accepted.");
        var badFreeze = Optimization.Optimize(run, player, settings with
        {
            Frozen = [new FrozenWager(0, 2, 15) { MinimumDepth = 30 }]
        });
        Check(badFreeze.Ramp == null && badFreeze.BenchmarkRamp != null && badFreeze.Issues.Count > 0,
            "An invalid depth freeze should leave the benchmark available and report a conflict.");
    }

    private static SavedRun Fixture(bool depthFixture = false, ResultRow[]? rows = null)
    {
        var config = new SimulationConfig
        {
            Players = [new(SecondAt: 1)], Seats = [new(0, 1), new(0, 2)]
        };
        var scenario = new SimulationScenario("optimization", config, 15, 0, new(SimulationTargetKind.Shoes, 1));
        rows ??=
        [
            new(new(1, 0, 30), 3, 3, 0, [-1, 0, 5, 0, 0], null),
            new(new(2, depthFixture ? 0 : 1, 40), 3, 6, 0, [1, 2, 5, 6, 1], null),
            new(new(0, 0, 50), 2, 0, 0, [0, 0, 0, 0, 0], null)
        ];
        var completed = new SimulationRunResult(scenario.Id, SimulationStatus.Completed, scenario.Target, 1, (ulong)rows.Sum(row => (long)row.Rounds), 1,
            new(new(1, 1), 1, 1, false), null);
        var batch = new BatchResult(new(15, 0, 0, 0, 1), completed.DealerRounds, 1, [new(config.Coverage[0], 0, rows, [])]);
        return SavedRun.FromCompleted(scenario, completed, [batch], Guid.NewGuid());
    }

    private static void Near(double? actual, double expected, double tolerance = 1e-8) =>
        Check(actual is { } value && Math.Abs(value - expected) <= tolerance, $"Expected {expected:R}, observed {actual:R}.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
