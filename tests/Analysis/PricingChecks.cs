using Blackjack.Application;

internal static class PricingChecks
{
    private static readonly Guid Player = Guid.NewGuid();

    public static void Run()
    {
        var coverage = new Coverage(Flags: CollectionFlags.Distribution | CollectionFlags.Signs |
            CollectionFlags.Actions | CollectionFlags.Higher, DepthWidth: 2);
        var a = Ramp(50, 50);
        var b = Ramp(50, 50);
        b.X[23] = 75;
        var run = Sample(coverage);
        var baseline = Pricing.Evaluate(run, Player, a);
        var repriced = Pricing.Evaluate(run, Player, b);
        double[][] before = [[50, -50, 0], [0, 0], [25]];
        double[][] after = [[75, -75, 0], [25, 0], [37.5]];
        Replay(baseline, before.SelectMany(g => g).ToArray());
        Replay(repriced, after.SelectMany(g => g).ToArray());
        Check(repriced.Opportunities == 6 && repriced.DealerRounds == 5 && repriced.Played == 4 &&
            repriced.Hands == 5 && repriced.SplitHands == 1, "activity denominators");
        Near(repriced.Edge, 62.5 / 350, "initial bet advantage");
        Near(repriced.AverageBet, 70, "average original stake");
        Near(repriced.Hourly, 1250, "original hands pace");
        Near(repriced.HourlySd, repriced.Sd * Math.Sqrt(120), "independent hourly SD");
        CheckStatistics(run, b, repriced, after);
        CheckPaceChanges(run, b).GetAwaiter().GetResult();
        Near(repriced.Higher!.ThirdRawMoment, after.SelectMany(g => g).Average(x => x * x * x),
            "mixed third moments");
        Near(repriced.Higher.FourthRawMoment, after.SelectMany(g => g).Average(x => x * x * x * x),
            "mixed fourth moments");
        Check(repriced.Signs == new OutcomeSigns(1, 0, 3), "unequal spots with distribution");
        Check(baseline.Signs == new OutcomeSigns(1, 1, 2), "offsetting two-spot return");
        Check(repriced.Histogram!.Select(x => (x.Dollars, x.Frequency))
            .SequenceEqual(new[] { (-75d, 1UL), (25d, 1UL), (37.5, 1UL), (75d, 1UL) }), "joint histogram");
        Check(repriced.Actions == new ActionTotals(0, 4, 0, 1, 0, 0), "execution actions");
        Check(repriced.Counts.Single(r => r.Count == 3).Metrics.Opportunities == 4 &&
            repriced.Counts.Single(r => r.Count == null).Metrics.Opportunities == 1 &&
            repriced.Counts.Single(r => r.Count == 4).Metrics.UnavailableReason != null,
            "explicit empty and unavailable count buckets");

        var paired = Pricing.Compare(run, Player, a, run, Player, b);
        var leftReplicates = Omissions(before);
        var rightReplicates = Omissions(after);
        Near(repriced.StandardError!.Value, Jackknife(rightReplicates), "single grouped jackknife");
        Near(paired.MeanDifference, 37.5 / 6, "paired point estimate");
        Near(paired.StandardError!.Value,
            Jackknife(rightReplicates.Zip(leftReplicates, (r, l) => r - l).ToArray()), "paired jackknife");
        Check(paired.Relationship == SampleRelationship.Shared, "shared shoe lineage");
        Check(Pricing.Compare(run, Player, b, run, Player, b).StandardError == 0, "exact paired cancellation");
        var independent = WithLineage(run, batch => batch with { Stream = batch.Stream + 100 });
        var independentResult = Pricing.Compare(run, Player, b, independent, Player, b);
        Check(independentResult.Relationship == SampleRelationship.Independent, "independent streams");
        Near(independentResult.StandardError!.Value, Math.Sqrt(2) * repriced.StandardError.Value,
            "independent comparison");
        var overlap = WithLineage(run, batch => batch.Batch == 0 ? batch : batch with { Stream = batch.Stream + 100 });
        var overlapResult = Pricing.Compare(run, Player, b, overlap, Player, b);
        Check(overlapResult.Relationship == SampleRelationship.PartialOverlap && overlapResult.StandardError == null,
            "partial overlap keeps point estimates");
        var differentSeed = WithLineage(run, batch => batch with { Seed = batch.Seed + 1 });
        Check(Pricing.Compare(run, Player, b, differentSeed, Player, b).StandardError == null,
            "different seed does not establish independence on reused streams");
        var unequal = WithLineage(run, batch => batch with { Shoes = batch.Batch + 1 });
        var unequalResult = Pricing.Evaluate(unequal, Player, b);
        Check(unequalResult.EdgeStandardError == null && unequalResult.HourlyStandardError == null &&
            unequalResult.PositiveFractionStandardError == null && unequalResult.ComparativeScoreStandardError == null,
            "Unequal shoe groups must not produce unsupported errors");
        Check(unequalResult.StandardError == null && unequalResult.UncertaintyUnavailableReason != null &&
            unequalResult.Profit == repriced.Profit, "unequal group uncertainty");

        var coarse = Sample(coverage with { HistogramCountWidth = 2 });
        var coarseResult = Pricing.Evaluate(coarse, Player, b);
        Check(coarseResult.PositiveFractionStandardError == null && coarseResult.HourlyStandardError != null,
            "Unavailable signs must not suppress independent metrics");
        Near(Pricing.Evaluate(coarse, Player, a).PositiveFractionStandardError!.Value,
            Jackknife([.5, 2d/3, 1d/3]), "fallback equal-stake sign counters");
        Check(coarseResult.Histogram == null && coarseResult.Signs == null &&
            coarseResult.HistogramUnavailableReason != null && coarseResult.SignsUnavailableReason != null,
            "coarse optional coverage with unequal two-spot wagers");
        Near(coarseResult.Variance, repriced.Variance, "coarse optional coverage retains standard moments");
        Check(Pricing.Evaluate(coarse, Player, a).Signs == baseline.Signs,
            "equal wager sign counters are usable");
        var distributionOnly = Pricing.Evaluate(Sample(coverage with { Flags = CollectionFlags.Distribution }),
            Player, b);
        Near(distributionOnly.Higher!.FourthRawMoment, repriced.Higher.FourthRawMoment,
            "derive higher moments from distribution");
        var tails = Sample(coverage with { Maximum = 3 });
        Check(Pricing.Evaluate(tails, Player, b).UnavailableReason != null, "wager changes in a clamped tail");
        var flatTail = Pricing.Evaluate(tails, Player, a);
        Near(flatTail.Profit, baseline.Profit, "flat wager prices the clamped tail");
        Check(flatTail.Counts.Single(r => r.Count == 3).Metrics.UnavailableReason != null,
            "clamped tails do not imply an empty or separately measurable count");
        var deep = b with { Depth = [new(4, a.X, a.Y)] };
        var deepPrice = Pricing.Evaluate(run, Player, deep);
        Near(deepPrice.Profit, 25, "exact depth repricing");
        Check(Pricing.Evaluate(run, Player, deep with { Depth = [new(3, a.X, a.Y)] }).UnavailableReason != null,
            "depth cut inside a stored bin");
        var halfCounts = Sample(coverage with { Signal = CountKey.Raw, Steps = 2 }, count: 7);
        Near(Pricing.Evaluate(halfCounts, Player, b).Profit, repriced.Profit, "half-count coverage rolls to floor");
        CheckHalfCountWagers();
        CheckQuickEstimates();
        var nearest = Sample(coverage with { Signal = CountKey.Raw, Steps = 2, Rounding = CountRounding.NearestUp },
            count: 7);
        Check(Pricing.Evaluate(nearest, Player, b).UnavailableReason != null, "raw nearest bin crosses floor cell");
        Check(Pricing.Evaluate(run with { Data = run.Data[..^1] }, Player, b).UnavailableReason != null,
            "partial archive content stays unavailable");
        Check(double.IsNaN(Pricing.Evaluate(run, Player, Ramp(0, 0)).Edge), "zero initial wager has undefined edge");

        CheckWideCancellation();
        CheckLegacy();
        CheckHandLedger();
        CheckArchiveGroups(run, b).GetAwaiter().GetResult();
        CheckCompactSamples().GetAwaiter().GetResult();
        Console.WriteLine("Exact repricing, coverage, optional metrics and grouped comparisons passed.");
    }

    private static void CheckQuickEstimates()
    {
        var coverage = new Coverage(Flags: CollectionFlags.Signs);
        // One round at each count, with returns -1, 1, -1, 1 and 2 units.
        var rows = new[] { (-1, -1L), (0, 1L), (1, -1L), (2, 1L), (3, 2L) }
            .Select(r => Played(new(1, r.Item1, 0), coverage, 0, [(r.Item2, 0)])).ToArray();
        var run = Make(coverage, 1, false, ([rows], [[]]));
        QuickEstimate Estimate(QuickEstimateRequest request, SavedRun? source = null) =>
            QuickEstimates.Evaluate(source ?? run, Player, Ramp(10, 0), request);

        // Enter at +2, leave at +1: only +2 and +3 are played, for +10 and +20. The three watched
        // rounds use two hands of cards instead of three, so they stand for 4.5 opportunities.
        var strict = Estimate(new(EnterAt: 2));
        Near(strict.Mean!.Value, 30 / 6.5, "back-count mean");
        Near(strict.Variance!.Value, 500 / 6.5 - Math.Pow(30 / 6.5, 2), "back-count variance");
        Near(strict.PlayedFraction!.Value, 2 / 6.5, "back-count played share");
        Near(strict.Edge!.Value, 30d / 20, "back-count edge");
        Near(strict.Hourly!.Value, 3000 / 6.5, "back-count win rate per 100 opportunities");
        Near(strict.ComparativeScore!.Value, 1e6 * 900 / (500 * 6.5 - 900), "back-count score");
        // Leaving at -1 instead plays a third of the zeros and two thirds of the ones. Three
        // rounds are played and two are watched, for six opportunities.
        var looser = Estimate(new(EnterAt: 2, LeaveAt: -1));
        Near(looser.Mean!.Value, (30 + 10d / 3 - 20d / 3) / 6, "exit point changes the mean");
        Near(looser.PlayedFraction!.Value, .5, "exit point changes the played share");
        Check(looser.ComparativeScore != strict.ComparativeScore, "exit point changes the score");
        Check(looser.Label.Contains("Estimate") && looser.Assumptions.Count > 0 && looser.SourceRunId == run.Summary.Run.RunId,
            "estimate names its source and assumptions");

        // Flat $10 on two spots: total profit doubles. Each round has second moment 2q + 2(50 + m^2),
        // where q = m^2 because every count holds one round.
        var pair = Estimate(new(TwoSpots: true));
        Near(pair.Mean!.Value, 8, "two-spot mean");
        Near(pair.Variance!.Value, (4 * 800d + 5 * 100) / 5 - 64, "two-spot variance includes the shared dealer");

        foreach (var request in new QuickEstimateRequest[] { new(EnterAt: 2, TwoSpots: true), new(TwoSpots: true, SecondSpotAt: 3),
            new(SecondSpotAt: 3), new(), new(LeaveAt: 0), new(EnterAt: 2, LeaveAt: 2), new(EnterAt: 21),
            new(EnterAt: 2, LeaveAt: -21), new(TwoSpots: true, SpotCovariance: double.NaN) })
        {
            var refused = Estimate(request);
            Check(refused.UnavailableReason != null && refused.Mean == null, $"refuses {request}");
        }
        var both = Estimate(new(EnterAt: 2, TwoSpots: true));
        Check(both.UnavailableReason!.Contains("direct simulation") && both.DirectSimulation is { } direct &&
            direct.Players[0] is { InitiallyPlaying: false, EnterAt: 2, LeaveAt: 1, SecondAt: int.MinValue } &&
            direct.Seats.Contains(new Seat(0, 2)) && direct.Players.Count == 2, "refusal offers a matching direct simulation");
        var wonging = run with { Summary = run.Summary with { Run = run.Summary.Run with { Config = run.Summary.Run.Config with
            { Players = [new(LeaveAt: -1)] } } } };
        Check(Estimate(new(EnterAt: 2), wonging).UnavailableReason != null, "source must already play every round");
    }

    private static void CheckHalfCountWagers()
    {
        foreach (var rounding in new[] { CountRounding.Floor, CountRounding.Truncate })
        {
            var coverage = new Coverage(Flags: CollectionFlags.Signs, Signal: CountKey.Raw, Steps: 2,
                Rounding: rounding);
            var rows = new[] { Played(new(1, -3, 0), coverage, 0, [(-4, 0)]),
                Played(new(1, -1, 0), coverage, 0, [(2, 0)]),
                Played(new(1, 0, 0), coverage, 0, [(0, 0)]),
                Played(new(1, 1, 0), coverage, 0, [(-2, 0)]),
                Played(new(1, 3, 0), coverage, 0, [(2, 0)]) };
            var run = Make(coverage, 2, false, ([rows], [[]]));
            var ramp = Ramp(30, 0) with { Rounding = rounding };
            ramp.X[18] = 10; // -2
            ramp.X[19] = 20; // -1
            ramp.X[21] = 40; // +1
            var price = Pricing.Evaluate(run, Player, ramp);
            // Whole keys are (-2,-1,0,0,1) with floor or (-1,0,0,0,1)
            // with truncate. Returns in original stakes are (-2,1,0,-1,1).
            Check(price.UnavailableReason == null, price.UnavailableReason ?? "half-count pricing");
            Near(price.Profit, rounding == CountRounding.Floor ? 10 : 0, $"{rounding} half-count profit");
            Near(price.AverageBet, rounding == CountRounding.Floor ? 26 : 30, $"{rounding} half-count wager");
        }
    }

    private static async Task CheckPaceChanges(SavedRun run, BetRamp ramp)
    {
        var settings = new AnalysisInputs(Player, ramp, 100, 10_000, 10, 500, .05);
        var cached = await SavedRunAnalysis.EvaluateAsync(run, settings);
        var original = cached.Price;
        // Six opportunities and five original hands. A zero pace must not erase the grouped estimate.
        foreach (double pace in new[] { 0, 62.5, 120, 100 })
        {
            cached = await cached.RecalculateAsync(pace, settings.Bankroll, settings.Hours, settings.Goal, settings.TargetRisk);
            var fresh = await SavedRunAnalysis.EvaluateAsync(run, settings with { HandsPerHour = pace });
            Check(cached.Price.Hourly == fresh.Price.Hourly && cached.Price.HourlySd == fresh.Price.HourlySd &&
                cached.Price.HourlyStandardError == fresh.Price.HourlyStandardError &&
                cached.Price.Counts.SequenceEqual(fresh.Price.Counts) && cached.Calculators == fresh.Calculators,
                "Cached pace must match full repricing, including group errors and individual count statistics.");
            Check(ReferenceEquals(original.Histogram, cached.Price.Histogram), "Reuse the priced distribution.");
        }
    }

    private static async Task CheckArchiveGroups(SavedRun original, BetRamp ramp)
    {
        ulong[] ids = [9, 3, 12, 3, 12, 9];
        var replay = ids.Select((group, i) =>
        {
            var source = original.Summary.Replay[i % original.Summary.Replay.Length];
            return source with { Identity = source.Identity with { Batch = (ulong)i, Group = group, Stream = 10UL + (ulong)i } };
        }).ToArray();
        var run = original with
        {
            Data = ids.Select((_, i) => original.Data[i % original.Data.Length] with { Batch = (ulong)i }).ToArray(),
            Summary = original.Summary with
            {
                Replay = replay,
                Run = original.Summary.Run with
                {
                    Target = new(SimulationTargetKind.Shoes, (ulong)ids.Length),
                    Shoes = (ulong)ids.Length,
                    DealerRounds = 2 * original.Summary.Run.DealerRounds
                }
            }
        };

        var directory = Path.Combine(Path.GetTempPath(), $"blackjack-archive-pricing-{Guid.NewGuid():N}");
        try
        {
            var repository = new RunRepository(directory);
            var summary = await repository.PublishAsync(run);
            var reopened = new RunRepository(directory);
            var inputs = new AnalysisInputs(Player, ramp, 100, 10_000, 1, 1_000, .135);
            var expected = await SavedRunAnalysis.EvaluateAsync(run, inputs);
            var actual = await SavedRunAnalysis.EvaluateAsync(reopened, summary.Run.RunId, inputs);
            var sample = await Pricing.CompactSample.LoadAsync(reopened, summary.Run.RunId, Player);
            var compact = await SavedRunAnalysis.EvaluateAsync(sample, inputs);
            CheckPriceEquality(expected.Price, compact.Price);
            Check(compact.Calculators == expected.Calculators, "compact calculator results match");
            Check((actual.Price with { Counts = expected.Price.Counts, Histogram = expected.Price.Histogram }) ==
                expected.Price, "streamed point estimates and uncertainty match materialized pricing");
            Check(actual.Price.Counts.SequenceEqual(expected.Price.Counts) &&
                actual.Price.Histogram!.SequenceEqual(expected.Price.Histogram!) &&
                actual.Calculators == expected.Calculators, "streamed count results, histogram and calculators match");
            Near(actual.Price.StandardError!.Value, Jackknife([100d / 7, 87.5 / 8, 62.5 / 9]),
                "archive jackknife omits each entire group across interleaved batches");
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task CheckCompactSamples()
    {
        var all = new Coverage(Flags: (CollectionFlags)15, DepthWidth: 2);
        var varied = Ramp(0.25m, 3.19m);
        varied.X[23] = 5.09m;
        var noCount = all with { Signal = CountKey.None };
        var single = Played(new(1, null, 2), noCount, 0, [(2, 0), (-1, 0)]);
        var none = Make(noCount, 2, false, ([[single]], [[new(single.Key, 2, 0, 1), new(single.Key, -1, 0, 1)]]));
        var distribution = noCount with { Flags = CollectionFlags.Distribution };
        var distributionRow = Played(single.Key, distribution, 0, [(2, 0), (-1, 0)]) with { Extras = null };
        var distributionOnly = Make(distribution, 2, false, ([[distributionRow]], [none.Data[0].Data.Histogram]));
        var running = all with { Signal = CountKey.Running, Steps = 2 };
        var raw = all with { Signal = CountKey.Raw, Steps = 2 };
        var legacyCoverage = new Coverage();
        var legacy = Make(legacyCoverage, 1, false,
            ([[new(new(1, 0, 0), 2, 2, 0, [], null)]], [[]]), "normalizedBinary64",
            [[0.1, 0, 1.25, 0, 0]]);
        long wideValue = 1L << 62;
        // Nine individually representable squares exceed Int128 when depth is collapsed.
        var wideRows = Enumerable.Range(0, 9).Select(i =>
            Played(new(1, 0, i * 2), legacyCoverage, 0, [(wideValue + (i == 8 ? 1 : 0), 0)])
                with { Extras = null }).ToArray();
        var wide = Make(legacyCoverage, 1, false, ([wideRows], [[]]));
        wide.Data[0] = wide.Data[0] with { Data = wide.Data[0].Data with { WideMask = 4 } };
        wide.Summary.Run.Players[0] = wide.Summary.Run.Players[0] with { WideMask = 4 };
        var uneven = Sample(all);
        uneven.Summary.Replay[1] = uneven.Summary.Replay[1] with
        {
            Identity = uneven.Summary.Replay[1].Identity with { Group = 0 }
        };
        SavedRun[] runs = [Sample(all), Sample(all with { HistogramCountWidth = 2 }), Sample(raw, 7),
            Sample(running, 7), Sample(raw with { Rounding = CountRounding.NearestUp }, 7),
            Sample(all with { Maximum = 3 }), none, distributionOnly, legacy, wide, uneven];

        string directory = Path.Combine(Path.GetTempPath(), $"blackjack-compact-pricing-{Guid.NewGuid():N}");
        try
        {
            var repository = new RunRepository(directory);
            foreach (var run in runs)
            {
                var summary = await repository.PublishAsync(run);
                var sample = await Pricing.CompactSample.LoadAsync(repository, summary.Run.RunId, Player);
                BetRamp[] ramps = [Ramp(0, 0), Ramp(7.02m, 7.02m), Ramp(decimal.MaxValue, 1), varied,
                    varied with { Signal = CountKey.Running }, varied with { Signal = CountKey.Raw },
                    Ramp(2.01m, 0) with { Signal = CountKey.None }];
                foreach (var ramp in ramps)
                    foreach (double pace in new[] { 0d, 100.125, double.MaxValue })
                        CheckPriceEquality(Pricing.Evaluate(run, Player, ramp, pace), sample.Evaluate(ramp, pace));

                Check(sample.Evaluate(varied with { Depth = [new(4, varied.X, varied.Y)] })
                    .UnavailableReason?.Contains("Depth-dependent", StringComparison.Ordinal) == true,
                    "compact rejects depth-dependent pricing");
                using var canceled = new CancellationTokenSource();
                await canceled.CancelAsync();
                await ExpectAsync<OperationCanceledException>(() =>
                    Pricing.CompactSample.LoadAsync(repository, summary.Run.RunId, Player, canceled.Token));
                await ExpectAsync<OperationCanceledException>(() => Task.Run(() =>
                    sample.Evaluate(varied, cancellationToken: canceled.Token)));
            }

            var incomplete = Sample(all);
            await ExpectAsync<InvalidDataException>(() =>
                repository.PublishAsync(incomplete with { Data = incomplete.Data[..^1] }));
            var id = runs[0].Summary.Run.RunId;
            var archive = (await repository.FindAsync(new RunQuery(RunId: id))).Single().ArchivePath;
            using (var stream = File.OpenWrite(archive))
                stream.SetLength(stream.Length / 2);
            await ExpectAsync<InvalidDataException>(() => Pricing.CompactSample.LoadAsync(repository, id, Player));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void CheckPriceEquality(PriceResult expected, PriceResult actual)
    {
        // Record equality covers internal fields and treats matching NaNs as equal.
        Check(actual with { Counts = expected.Counts, Histogram = expected.Histogram } == expected,
            "compact point estimates, reasons and grouped errors match");
        Check(actual.Counts.SequenceEqual(expected.Counts), "compact count cells match");
        Check(actual.Histogram == null ? expected.Histogram == null :
            expected.Histogram != null && actual.Histogram.SequenceEqual(expected.Histogram),
            "compact priced return histogram matches");
    }

    private static async Task ExpectAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void CheckStatistics(SavedRun run, BetRamp ramp, PriceResult price, double[][] groups)
    {
        // The two-spot round contributes +25 to round profit but +75 and -50 to hand dispersion.
        double[] hands = [75, -75, 75, -50, 37.5];
        Near(price.HandSd!.Value, Math.Sqrt(hands.Average(x => Math.Pow(x - hands.Average(), 2))), "hand SD");
        Near(price.HourlyStandardError!.Value, Jackknife([6250d/3, 3750d/3, 2500d/4]), "hourly SE");
        Near(price.EdgeStandardError!.Value, Jackknife([62.5/200, 37.5/225, 25d/275]), "edge SE");
        Near(price.PositiveFractionStandardError!.Value, Jackknife([1, 2d/3, 2d/3]), "played win SE");
        var scores = groups.Select((_, i) =>
        {
            var remaining = groups.Where((_, j) => j != i).SelectMany(g => g).ToArray();
            var mean = remaining.Average();
            return 1e6 * mean * mean / remaining.Average(x => Math.Pow(x - mean, 2));
        }).ToArray();
        Near(price.ComparativeScoreStandardError!.Value, Jackknife(scores), "comparative score SE");
        var cell = price.Counts.Single(c => c.Count == 3);
        Near(cell.HandFrequency!.Value, 1, "watched and idle excluded from frequency");
        Near(cell.Metrics.EdgeStandardError!.Value, price.EdgeStandardError.Value, "per-count edge SE");
        Check(price.Counts.Single(c => c.Count == 0).Metrics.EdgeStandardError == null, "watched edge SE");
        var inputs = new AnalysisInputs(Player, ramp, 400, 10000, 1, 1000, .135);
        var faster = SavedRunAnalysis.EvaluateAsync(run, inputs).GetAwaiter().GetResult();
        Near(faster.Price.HourlyStandardError!.Value, 4 * price.HourlyStandardError.Value, "rate SE scales linearly");
        Near(faster.Price.HourlySd, 2 * price.HourlySd, "hourly SD scales by square root");
        Near(faster.Calculators.Rounds, 480, "snapshot respects hand pace");
        var missing = SavedRunAnalysis.EvaluateAsync(run, inputs with { PlayerId = Guid.Empty }).GetAwaiter().GetResult();
        Check(missing.Price.UnavailableReason != null && missing.Calculators.UnavailableReason == missing.Price.UnavailableReason,
            "snapshot forwards coverage error");

        var coverage = new Coverage();
        var key = new Bucket(1, 0, 0);
        var win = Played(key, coverage, 0, [(1,0),(1,0)]);
        var mixed = Played(key, coverage, 0, [(1,0),(-1,0)]);
        var variable = Played(key, coverage, 0, [(1,0),(0,0)]);
        var sample = Make(coverage, 1, false, ([[win],[mixed]], [[],[]]));
        var sparse = Pricing.Evaluate(sample, Player, Ramp(10,10));
        Check(sparse.ComparativeScoreStandardError == null && sparse.HourlyStandardError != null,
            "zero variance omission affects only score");
        var positive = Make(coverage, 1, false, ([[win],[mixed],[variable]], [[],[],[]]));
        var fit = Optimization.Optimize(positive, Player, new(10,1,5));
        // Remaining rounds are [1,-1,1,0], [1,1,1,0], [1,1,1,-1].
        Near(fit.FixedBenchmarkScoreStandardError!.Value,
            -2e6 / Math.Log(.135) * Jackknife([1d/11,3,1d/3]), "fixed reference score SE");
        var nonpositive = Optimization.Optimize(Make(coverage, 1, false, ([[mixed],[mixed]], [[],[]])),
            Player, new(10,1,5));
        Check(nonpositive.StandardizedScore == null && nonpositive.FixedBenchmarkScoreStandardError == null,
            "nonpositive benchmark");
    }

    private static void CheckHandLedger()
    {
        var coverage = new Coverage();
        // Each tick is half an initial wager. The first four rounds use two spots.
        ResultRow[] rows = [
            Played(new(2, 0, 0), coverage, 0, [(2, 2), (-2, -2), (2, 0), (-2, 0)]),
            Played(new(1, 1, 0), coverage, 0, [(3, 0), (-2, 0)]),
            new(new(0, 0, 0), 1, 0, 0, Moments(coverage), null),
            new(new(4, null, 0), 1, 0, 0, Moments(coverage), null)
        ];
        var run = Make(coverage, 2, true, ([rows], [[]]));
        BetRamp Stakes(decimal x0, decimal y0, decimal x1)
        {
            var ramp = Ramp(0, 0);
            ramp.X[20] = x0;
            ramp.Y[20] = y0;
            ramp.X[21] = x1;
            return ramp;
        }

        // Across eight opportunities, the unit returns have E[X] = E[Y] = 0
        // and E[XY] = (1 + 1) / 8 = 1/4 for the count-zero cell.
        var x = Pricing.Evaluate(run, Player, Stakes(10, 0, 0));
        var y = Pricing.Evaluate(run, Player, Stakes(0, 5, 0));
        var both = Pricing.Evaluate(run, Player, Stakes(10, 5, 0));
        Near(x.Variance, 50, "first spot variance");
        Near(y.Variance, 6.25, "second spot variance");
        Near((both.Variance - x.Variance - y.Variance) / (2 * 10 * 5), .25,
            "two-spot covariance");

        var left = Stakes(10, 10, 20);
        var right = Stakes(10, 5, 20);
        // Direct dollar ledger, including the watched and idle rounds.
        double[] before = [20, -20, 10, -10, 30, -20, 0, 0];
        double[] after = [15, -15, 10, -10, 30, -20, 0, 0];
        var a = Pricing.Evaluate(run, Player, left);
        var b = Pricing.Evaluate(run, Player, right);
        Replay(a, before);
        Replay(b, after);
        Near(b.InitialStake, 100, "ledger initial stakes");
        Near(b.Edge, .1, "ledger edge");
        Near(Pricing.Compare(run, Player, left, run, Player, right).MeanDifference,
            after.Average() - before.Average(), "ledger paired difference");

        var stats = Calculators.Evaluate(b, 1000, 1, 100);
        double mean = 10.0 / 8;
        double variance = 1950.0 / 8 - mean * mean;
        Near(stats.DI!.Value, 1000 * mean / Math.Sqrt(variance), "ledger DI");
        Near(stats.ComparativeScore!.Value, 1_000_000 * mean * mean / variance, "ledger SCORE");
        Near(stats.Ruin!.Value, Math.Exp(-2 * mean * 1000 / variance), "ledger ruin");
    }

    private static void Replay(PriceResult result, double[] values)
    {
        Check(result.UnavailableReason == null, result.UnavailableReason ?? "replay coverage");
        Near(result.Profit, values.Sum(), "direct profit");
        Near(result.Mean, values.Average(), "direct mean");
        Near(result.Variance, values.Average(x => Math.Pow(x - values.Average(), 2)), "direct variance");
    }

    private static SavedRun Sample(Coverage coverage, int count = 3)
    {
        var a = new Bucket(1, count, 2);
        var b = new Bucket(2, count, 4);
        var c = new Bucket(1, count, 6);
        var watched = new ResultRow(new(0, 0, 0), 1, 0, 0, Moments(coverage), null);
        var idle = new ResultRow(new(4, null, 0), 1, 0, 0, Moments(coverage), null);
        var first = Played(a, coverage, 1, [(2, 0), (-2, 0)]);
        var second = Played(b, coverage, 0, [(2, -2)]);
        var third = Played(c, coverage, 0, [(1, 0)]);
        JointReturn[] histogram = (coverage.Flags & CollectionFlags.Distribution) == 0 ? [] :
            [Joint(a, 2, 0), Joint(a, -2, 0), Joint(b, 2, -2), Joint(c, 1, 0)];
        JointReturn Joint(Bucket key, long x, long y)
        {
            int band = coverage.Minimum + (key.Count!.Value - coverage.Minimum) /
                coverage.HistogramCountWidth * coverage.HistogramCountWidth;
            int depth = coverage.DepthWidth * coverage.HistogramDepthFactor;
            return new(key with { Count = band, Depth = key.Depth / depth * depth }, x, y, 1);
        }
        return Make(coverage, 2, true,
            ([[first, watched], [second, idle], [third]],
             [histogram.Take(2).ToArray(), histogram.Skip(2).Take(1).ToArray(), histogram.Skip(3).ToArray()]));
    }

    private static SavedRun Make(Coverage coverage, long scale, bool twoSpots,
        (ResultRow[][] Rows, JointReturn[][] Histogram) parts, string precision = "exactTicks",
        double[][]? legacy = null)
    {
        var config = new SimulationConfig { Seats = twoSpots ? [new(0, 1), new(0, 2)] : [new(0, 1)],
            Coverage = [coverage] };
        var player = new PlayerSchema(Player, coverage, 0, precision, 234, twoSpots);
        var replay = parts.Rows.Select((rows, i) => new BatchHeader(new(1, (ulong)i + 10, (ulong)i, (ulong)i, 1),
            rows.Where(r => r.Key.Activity != 4).Aggregate(0UL, (n, r) => n + r.Rounds),
            new() { [Player] = rows.Aggregate(0UL, (n, r) => n + r.Rounds) })).ToArray();
        var header = new RunHeader(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            config, new(SimulationTargetKind.Shoes, (ulong)parts.Rows.Length), new(new(), 1, 1, false),
            "TargetReached", (ulong)parts.Rows.Length, replay.Aggregate(0UL, (n, r) => n + r.DealerRounds),
            scale, [player]);
        return new(new(Guid.NewGuid(), header, replay), parts.Rows.Select((rows, i) =>
            new StoredPlayer((ulong)i, new(coverage, 0, rows, parts.Histogram[i]), legacy)).ToArray());
    }

    private static SavedRun WithLineage(SavedRun run, Func<BatchRequest, BatchRequest> map)
    {
        var replay = run.Summary.Replay.Select(b => b with { Identity = map(b.Identity) }).ToArray();
        return run with { Summary = run.Summary with { Replay = replay, Run = run.Summary.Run with
            { RunId = Guid.NewGuid(), SampleId = Guid.NewGuid(), Shoes = replay.Aggregate(0UL, (n, b) => n + b.Identity.Shoes) } } };
    }

    private static ResultRow Played(Bucket key, Coverage coverage, ulong splits, (long X, long Y)[] values) =>
        new(key, (ulong)values.Length, (ulong)(key.Activity * values.Length), splits, Moments(coverage, values),
            new((ulong)values.Count(p => p.X + p.Y < 0), (ulong)values.Count(p => p.X + p.Y == 0),
                (ulong)values.Count(p => p.X + p.Y > 0), 0, (ulong)values.Length, 0, splits, 0, 0));

    private static Int128[] Moments(Coverage coverage, params (long X, long Y)[] values)
    {
        (int X, int Y)[] powers = [(1, 0), (0, 1), (2, 0), (0, 2), (1, 1),
            (3, 0), (2, 1), (1, 2), (0, 3), (4, 0), (3, 1), (2, 2), (1, 3), (0, 4)];
        return powers.Take((coverage.Flags & CollectionFlags.Higher) != 0 ? 14 : 5).Select(power =>
            values.Aggregate((Int128)0, (sum, v) => sum + Power(v.X, power.X) * Power(v.Y, power.Y))).ToArray();
    }

    private static Int128 Power(long value, int degree)
    {
        Int128 power = 1;
        for (int i = 0; i < degree; i++)
            power *= value;
        return power;
    }

    private static void CheckWideCancellation()
    {
        var coverage = new Coverage();
        long x = 1L << 61;
        var row = Played(new(1, 0, 0), coverage, 0, [(x, 0), (x + 1, 0)]);
        var run = Make(coverage, 1, false, ([[row]], [[]]));
        double stake = (double)decimal.MaxValue;
        var result = Pricing.Evaluate(run, Player, Ramp(decimal.MaxValue, 0));
        Near(result.Variance, stake * stake / 4, "variance subtracts exact widened numerators");
        Check(result.StandardError == null, "one group uncertainty");
    }

    private static void CheckLegacy()
    {
        var coverage = new Coverage();
        const ulong n = (1UL << 32) + 17;
        var row = new ResultRow(new(1, 0, 0), n, n, 0, [], null);
        var run = Make(coverage, 1, false, ([[row]], [[]]), "normalizedBinary64",
            [[n * 1.2, 0, n * 1.44, 0, 0]]);
        var result = Pricing.Evaluate(run, Player, Ramp(50, 0));
        Check(result.Opportunities == n && result.Precision == "normalizedBinary64", "legacy provenance");
        Near(result.Mean, 60, "legacy normalized mean");
        Near(result.Variance, 0, "legacy rounding-sized cancellation");
        // The archived binary64 squares can retain a tiny positive variance. One spot per
        // opportunity means the hand and round estimates must agree even in that case.
        Near(result.HandSd!.Value, result.Sd, "legacy hand SD matches the one-spot ledger");
    }

    private static BetRamp Ramp(decimal x, decimal y) => new(
        Enumerable.Repeat(x, 41).ToArray(), Enumerable.Repeat(y, 41).ToArray());

    private static double[] Omissions(double[][] groups) => groups.Select((_, i) =>
        groups.Where((_, j) => i != j).SelectMany(g => g).Average()).ToArray();

    private static double Jackknife(double[] values) => Math.Sqrt((values.Length - 1.0) / values.Length *
        values.Sum(x => Math.Pow(x - values.Average(), 2)));

    private static void Near(double actual, double expected, string label) =>
        Check(Math.Abs(actual - expected) <= 1e-11 * Math.Max(1, Math.Abs(expected)),
            $"{label}: expected {expected:R}, got {actual:R}");

    private static void Check(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException(label);
    }
}
