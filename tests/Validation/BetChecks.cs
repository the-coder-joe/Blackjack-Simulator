using Blackjack.Application;

/// <summary>Checks the bet optimizer and risk formulas with separately written searches and simulated bankrolls.</summary>
internal static class BetChecks
{
    private const int Cells = 41, Center = 20;

    private static void Require(bool condition, string message)
    {
        if (condition) return;
        Console.WriteLine($"FAIL {message}");
        Environment.ExitCode = 1;
    }

    // ---- Small problems, compared with every legal ramp ----

    private sealed record Slot(int Band, int Count, int Spot, double E, double Square, double Cross);

    public static void Small(int problems)
    {
        var random = new Random(21);
        int proven = 0, bounded = 0, exact = 0, impossible = 0, risky = 0, skipped = 0, missed = 0, limited = 0;
        var gaps = new List<double>();
        for (int problem = 0; proven + bounded + impossible < problems; problem++)
        {
            bool bands = random.Next(3) == 0;
            int counts = bands ? 2 : random.Next(3, 6), first = random.Next(-2, 1);
            int twoSpotsFrom = random.Next(3) == 0 ? 99 : first + random.Next(1, counts);
            var rows = new List<ResultRow>();
            var slots = new List<Slot>();
            ulong opportunities = 0;
            for (int band = 0; band < (bands ? 2 : 1); band++)
            for (int count = first; count < first + counts; count++)
            {
                bool two = count >= twoSpotsFrom;
                int rounds = random.Next(40, 200);
                double tilt = .06 * count + .1 * random.NextDouble();
                long x = 0, y = 0, xx = 0, yy = 0, xy = 0;
                for (int i = 0; i < rounds; i++)
                {
                    int shared = random.Next(-1, 2);
                    int a = shared + random.Next(-1, 2) + (random.NextDouble() < tilt ? 1 : 0);
                    int b = two ? shared + random.Next(-1, 2) + (random.NextDouble() < tilt ? 1 : 0) : 0;
                    x += a; y += b; xx += a * a; yy += b * b; xy += a * b;
                }
                rows.Add(new(new(two ? 2 : 1, count, band * 100), (ulong)rounds, (ulong)(two ? 2 * rounds : rounds), 0,
                    [x, y, xx, yy, xy], null));
                slots.Add(new(band, count, 0, x, xx, 0));
                if (two) slots.Add(new(band, count, 1, y, yy, xy));
                opportunities += (ulong)rounds;
            }
            var run = Fabricate(rows, opportunities);
            decimal chip = random.Next(2) == 0 ? 5 : 10;
            var settings = new OptimizationSettings(10, random.Next(2, 9), chip, Math.Exp(3 + 7 * random.NextDouble()),
                random.Next(2) == 0 ? .135 : .05)
            {
                MaximumExposure = random.Next(2) == 0 ? null : 10 * random.Next(3, 14),
                MaximumIncrease = random.Next(3) == 0 ? 10 * random.Next(1, 4) : null,
                Nondecreasing = random.Next(4) != 0,
                KellyFraction = random.Next(2) == 0 ? 1 : .5,
                Objective = random.Next(4) == 0 ? RampObjective.DesirabilityIndex : RampObjective.ExpectedProfit,
                DepthBoundaries = bands ? [100] : []
            };
            if (random.Next(3) == 0)
            {
                var locked = slots[random.Next(slots.Count)];
                settings = settings with { Frozen = [new(locked.Count, locked.Spot + 1, 10 * random.Next(1, 5)) { MinimumDepth = locked.Band * 100 }] };
            }
            // The best ramp without shape rules or locks checks the benchmark.
            var best = Every(slots, settings, opportunities, true, out bool complete);
            var free = Every(slots, settings, opportunities, false, out bool freeComplete);
            if (!complete || !freeComplete) { skipped++; continue; }

            var result = Optimization.Optimize(run, run.Summary.Run.Players.Single().PlayerId, settings);
            string name = $"problem {problem}";
            if (best is not { } target)
            {
                impossible++;
                Require(result.Ramp == null && result.Issues.Count > 0, $"{name}: a ramp was returned where none is legal.");
                continue;
            }
            Require(result.Ramp != null, $"{name}: no ramp was returned. {string.Join(' ', result.Issues)}");
            if (result.Ramp == null) continue;
            var chosen = Score(slots, slot => (double)Wager(result.Ramp, slot), opportunities, settings);
            Require(Legal(slots, result.Ramp, settings), $"{name}: the chosen ramp breaks a limit.");
            Require(Close(chosen.Mean, result.Price!.Mean) && Close(chosen.Variance, result.Price.Variance), $"{name}: price differs.");
            Require(result.MeetsTarget == chosen.Safe, $"{name}: risk verdict differs.");
            if (result.StandardizedScore is { } score && free!.Value.Ratio > 0)
                Require(score * (1 + 1e-6) + 1e-9 >= -2e6 * free.Value.Ratio * free.Value.Ratio / Math.Log(.135),
                    $"{name}: a legal ramp beats the benchmark.");
            if (!target.Safe) risky++;
            if (result.ExhaustiveChipSearch)
            {
                proven++;
                Require(chosen.Safe == target.Safe && Close(chosen.Value, target.Value), $"{name}: the proven answer is not best.");
            }
            else
            {
                bounded++;
                if (chosen.Safe != target.Safe) { missed++; Console.WriteLine($"  {name}: missed a ramp that meets the risk limit"); continue; }
                if (!target.Safe) continue;
                double gap = (target.Value - chosen.Value) / target.Value;
                if (result.MaximumShortfall is { } shortfall)
                {
                    limited++;
                    Require(gap <= shortfall + 1e-9, $"{name}: the reported shortfall limit is too small.");
                }
                Require(gap > -1e-9, $"{name}: the independent search was beaten.");
                if (gap <= 1e-9) exact++;
                gaps.Add(Math.Max(0, gap));
            }
        }
        gaps.Sort();
        Console.WriteLine($"\nSmall problems: {proven} proven, {bounded} bounded, {impossible} with no legal ramp, " +
            $"{risky} over the risk limit at every ramp, {skipped} too large to list");
        Console.WriteLine($"Bounded answers: {exact} best possible, {gaps.Count - exact} short, {missed} missed a safe ramp, {limited} with a shortfall limit, " +
            $"95th percentile shortfall {100 * gaps[(int)(.95 * gaps.Count)]:F3}%, worst {100 * gaps[^1]:F3}%");
        Require(missed == 0 && gaps[^1] < .05, "A bounded answer was more than 5% short.");
    }

    private readonly record struct Outcome(bool Safe, double Value, double Mean, double Variance)
    {
        public double Ratio => Variance > 0 ? Mean / Math.Sqrt(Variance) : 0;
    }

    private static Outcome Judge(double mean, double square, OptimizationSettings settings, bool ratio)
    {
        double variance = Math.Max(0, square - mean * mean);
        bool safe = mean > 0 && Math.Exp(-2 * mean * settings.Bankroll * settings.KellyFraction / variance)
            <= settings.TargetRisk * (1 + 1e-12);
        double value = !safe ? mean > 0 ? -variance / mean : double.NegativeInfinity
            : ratio ? mean / Math.Sqrt(variance) : mean;
        return new(safe, value, mean, variance);
    }

    private static Outcome Score(List<Slot> slots, Func<Slot, double> wager, ulong opportunities, OptimizationSettings settings)
    {
        double mean = 0, square = 0;
        foreach (var slot in slots)
        {
            double value = wager(slot);
            mean += slot.E * value;
            square += slot.Square * value * value;
            if (slot.Spot == 1)
                square += 2 * slot.Cross * value * wager(slots.Single(s => s.Band == slot.Band && s.Count == slot.Count && s.Spot == 0));
        }
        return Judge(mean / opportunities, square / opportunities, settings, settings.Objective == RampObjective.DesirabilityIndex);
    }

    private static decimal Wager(BetRamp ramp, Slot slot)
    {
        var (x, y) = slot.Band == 0 ? (ramp.X, ramp.Y) : (ramp.Depth[slot.Band - 1].X, ramp.Depth[slot.Band - 1].Y);
        return (slot.Spot == 0 ? x : y)[slot.Count + Center];
    }

    private static bool Legal(List<Slot> slots, BetRamp ramp, OptimizationSettings settings) => slots.All(slot =>
    {
        decimal value = Wager(ramp, slot);
        var before = slots.LastOrDefault(s => s.Band == slot.Band && s.Spot == slot.Spot && s.Count < slot.Count);
        var other = slots.SingleOrDefault(s => s.Band == slot.Band && s.Count == slot.Count && s.Spot != slot.Spot);
        return value % settings.Chip == 0 && value >= settings.BaseUnit && value <= settings.BaseUnit * settings.Spread &&
            value + (other == null ? 0 : Wager(ramp, other)) <= (settings.MaximumExposure ?? decimal.MaxValue) &&
            (before == null || ((!settings.Nondecreasing || value >= Wager(ramp, before)) &&
                (settings.MaximumIncrease is not { } step || value - Wager(ramp, before) <= step))) &&
            settings.Frozen.All(f => f.Count != slot.Count || f.Spot != slot.Spot + 1 || f.MinimumDepth != slot.Band * 100 || f.Amount == value);
    });

    /// <summary>Tries every legal chip ramp. Without shape it drops the shape rules and locks and ranks by mean over SD.</summary>
    private static Outcome? Every(List<Slot> slots, OptimizationSettings settings, ulong opportunities, bool shape, out bool complete)
    {
        const long limit = 3_000_000;
        long tried = 0;
        var wagers = new double[slots.Count];
        var before = slots.Select(s => slots.FindLastIndex(b => b.Band == s.Band && b.Spot == s.Spot && b.Count < s.Count)).ToArray();
        Outcome? best = null;
        double chip = (double)settings.Chip, low = (double)settings.BaseUnit, high = low * (double)settings.Spread;
        double cap = (double?)settings.MaximumExposure ?? double.PositiveInfinity;
        double step = shape ? (double?)settings.MaximumIncrease ?? double.PositiveInfinity : double.PositiveInfinity;
        Visit(0, 0, 0);
        complete = tried <= limit;
        return best;

        void Visit(int index, double mean, double square)
        {
            if (tried > limit) return;
            if (index == slots.Count)
            {
                tried++;
                var next = Judge(mean / opportunities, square / opportunities, settings, settings.Objective == RampObjective.DesirabilityIndex);
                if (!shape)
                {
                    if (best is not { } old || next.Ratio > old.Ratio) best = next;
                }
                else if (best is not { } old || (next.Safe, next.Value).CompareTo((old.Safe, old.Value)) > 0) best = next;
                return;
            }
            var slot = slots[index];
            var locked = shape ? settings.Frozen.FirstOrDefault(f => f.Count == slot.Count && f.Spot == slot.Spot + 1 && f.MinimumDepth == slot.Band * 100) : null;
            for (double value = low; value <= high; value += chip)
            {
                if (value > cap || (slot.Spot == 1 && value + wagers[index - 1] > cap)) break;
                if (locked != null && value != (double)locked.Amount) continue;
                if (before[index] is >= 0 and var b && shape)
                {
                    if (settings.Nondecreasing && value < wagers[b]) continue;
                    if (value - wagers[b] > step) break;
                }
                wagers[index] = value;
                Visit(index + 1, mean + slot.E * value, square + slot.Square * value * value +
                    (slot.Spot == 1 ? 2 * slot.Cross * value * wagers[index - 1] : 0));
            }
        }
    }

    private static SavedRun Fabricate(List<ResultRow> rows, ulong opportunities)
    {
        var config = new SimulationConfig { Players = [new(SecondAt: 1)], Seats = [new(0, 1), new(0, 2)] };
        var scenario = new SimulationScenario("bets", config, 15, 0, new(SimulationTargetKind.Shoes, 1));
        var completed = new SimulationRunResult(scenario.Id, SimulationStatus.Completed, scenario.Target, 1, opportunities, 1,
            new(new(1, 1), 1, 1, false), null);
        return SavedRun.FromCompleted(scenario, completed,
            [new(new(15, 0, 0, 0, 1), opportunities, 1, [new(config.Coverage[0], 0, [.. rows], [])])], Guid.NewGuid());
    }

    private static bool Close(double a, double b) => a.Equals(b) || Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    // ---- Realistic games ----

    private static SimulationConfig Game(bool two) => new()
    {
        LateUpcards = 0x7fe, MaxShoes = 4096, Players = [new(SecondAt: two ? 2 : null, InsuranceThreshold: 3)],
        Seats = two ? [new(0, 1), new(0, 2)] : [new(0, 1)], Coverage = [new(DepthWidth: 52)]
    };

    private static async Task<SavedRun> Sample(SimulationConfig config, ulong seed, ulong stream, ulong rounds)
    {
        var scenario = new SimulationScenario("bets", config, seed, stream, new(SimulationTargetKind.MinimumDealerRounds, rounds));
        var batches = new List<BatchResult>();
        ulong shoes = Math.Clamp(rounds / 45 / 30, 16, config.MaxShoes);
        var result = (await new SimulationRunner().RunAsync([scenario], new(null, shoes), (_, batch) => batches.Add(batch))).Single();
        if (result.Status != SimulationStatus.Completed) throw new InvalidOperationException(result.Error?.ToString());
        return SavedRun.FromCompleted(scenario, result, batches, Guid.NewGuid());
    }

    private static Guid Player(SavedRun run) => run.Summary.Run.Players.Single().PlayerId;

    /// <summary>Full-size problems against an upper limit on what any legal ramp can earn.</summary>
    public static async Task Large(ulong rounds, ulong seed)
    {
        Console.WriteLine("\nFull-size problems: hourly win, most any ramp could win, shortfall at most");
        foreach (bool two in new[] { false, true })
        {
            var run = await Sample(Game(two), seed, 11UL << 50, rounds);
            foreach (var (bankroll, chip, spread, bands) in new (double, decimal, decimal, int[])[] {
                (5_000, 5, 12, []), (10_000, 5, 12, []), (10_000, 5, 20, []), (10_000, 25, 40, []), (30_000, 5, 30, []), (10_000, 5, 12, [104, 156]) })
            {
                var settings = new OptimizationSettings(chip == 25 ? 25 : 10, spread, chip, bankroll) { DepthBoundaries = bands };
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var result = Optimization.Optimize(run, Player(run), settings);
                watch.Stop();
                var (limit, better) = Ceiling(run, settings);
                double hourly = result.Price!.Hourly, pace = hourly / result.Price.Mean;
                double gap = (limit - result.Price.Mean) / limit;
                Console.WriteLine($"{(two ? "two spots" : "one spot "),-10} bankroll {bankroll,6} chip {chip,2} spread {spread,2} bands {bands.Length + 1}: " +
                    $"{hourly,8:F3} {(limit > 0 ? $"{limit * pace,8:F3} {100 * gap,7:F3}%  separate search {better * pace,8:F3}" : "no ramp meets the risk limit")}  ruin {100 * result.Ruin!.Value,5:F2}% " +
                    $"meets={result.MeetsTarget} reported shortfall limit {100 * result.MaximumShortfall:F3}%, {watch.ElapsedMilliseconds} ms");
                if (result.MeetsTarget == true) Require(gap < .02, "The optimizer is more than 2% short of the limit.");
                else Require(double.IsNaN(better), "The optimizer missed a ramp that meets the risk limit.");
            }
        }
    }

    /// <summary>
    /// For a fixed price on variance the best nondecreasing ramp can be found exactly, count by count. Every price
    /// gives a valid upper limit, so the lowest one is kept. Returns that limit and the best safe ramp met on the way.
    /// </summary>
    private static (double Limit, double Best) Ceiling(SavedRun run, OptimizationSettings settings)
    {
        int[] starts = [0, .. settings.DepthBoundaries];
        var sum = new double[starts.Length * Cells, 5];
        double opportunities = 0;
        double scale = run.Summary.Run.Scale;
        foreach (var row in run.Data.SelectMany(d => d.Data.Rows))
        {
            opportunities += row.Rounds;
            if (row.Key.Activity is not (1 or 2)) continue;
            int cell = Array.FindLastIndex(starts, s => s <= row.Key.Depth) * Cells + Math.Clamp(row.Key.Count!.Value, -Center, Center) + Center;
            for (int i = 0; i < 5; i++) sum[cell, i] += (double)row.Moments[i] / (i < 2 ? scale : scale * scale);
        }
        double[] levels = Enumerable.Range(0, (int)((settings.Spread - 1) * settings.BaseUnit / settings.Chip) + 1)
            .Select(i => (double)(settings.BaseUnit + i * settings.Chip)).ToArray();
        int n = levels.Length;
        double budget = -2 * settings.Bankroll * settings.KellyFraction / Math.Log(settings.TargetRisk), most = 0;
        for (int c = 0; c < starts.Length * Cells; c++)
            most += Math.Max(sum[c, 0] * levels[0], sum[c, 0] * levels[^1]) + Math.Max(sum[c, 1] * levels[0], sum[c, 1] * levels[^1]);
        most /= opportunities;
        double limit = double.PositiveInfinity, best = double.NaN;
        // Variance is square minus mean squared, and mean is below `most`, so a safe ramp has square <= (budget + most) * mean.
        double lo = Math.Log(1e-9 / budget), hi = Math.Log(1e3 / budget);
        for (int i = 0; i < 70; i++)
        {
            double left = lo + (hi - lo) / 3, right = hi - (hi - lo) / 3;
            if (At(Math.Exp(left)) < At(Math.Exp(right))) hi = right; else lo = left;
        }
        return (limit, best);

        double At(double price)
        {
            double mean = 0, square = 0, total = 0;
            for (int band = 0; band < starts.Length; band++)
            {
                var value = new double[n, n];
                var choice = new List<(int X, int Y)[,]>();
                for (int c = band * Cells; c < (band + 1) * Cells; c++)
                {
                    // The best earlier choice no larger than (x, y).
                    var from = new (int, int)[n, n];
                    var next = new double[n, n];
                    var kept = new double[n, n];
                    for (int x = 0; x < n; x++)
                    for (int y = 0; y < n; y++)
                    {
                        (kept[x, y], from[x, y]) = (value[x, y], (x, y));
                        if (x > 0 && kept[x - 1, y] > kept[x, y]) (kept[x, y], from[x, y]) = (kept[x - 1, y], from[x - 1, y]);
                        if (y > 0 && kept[x, y - 1] > kept[x, y]) (kept[x, y], from[x, y]) = (kept[x, y - 1], from[x, y - 1]);
                        var (m, s) = Cell(c, x, y);
                        next[x, y] = kept[x, y] + m * (1 + price * (budget + most)) - price * s;
                    }
                    value = next;
                    choice.Add(from);
                }
                var end = (X: 0, Y: 0);
                for (int x = 0; x < n; x++)
                for (int y = 0; y < n; y++) if (value[x, y] > value[end.X, end.Y]) end = (x, y);
                total += value[end.X, end.Y];
                for (int c = Cells - 1; c >= 0; c--)
                {
                    var (m, s) = Cell(band * Cells + c, end.X, end.Y);
                    mean += m; square += s;
                    end = choice[c][end.X, end.Y];
                }
            }
            limit = Math.Min(limit, total);
            if (square - mean * mean <= budget * mean && !(best >= mean)) best = mean;
            return total;
        }

        (double, double) Cell(int c, int x, int y) => ((sum[c, 0] * levels[x] + sum[c, 1] * levels[y]) / opportunities,
            (sum[c, 2] * levels[x] * levels[x] + 2 * sum[c, 4] * levels[x] * levels[y] + sum[c, 3] * levels[y] * levels[y]) / opportunities);
    }

    /// <summary>Fits a ramp to one simulation and prices it on a different, larger one.</summary>
    public static async Task HeldOut(ulong rounds, ulong seed)
    {
        Console.WriteLine("\nRamps fitted on one simulation and priced on another. $10,000 bankroll, 13.5% risk, $10-$120.");
        Console.WriteLine("spots, rounds fitted, hourly win on its own sample, on the other sample, best fitted there, average loss, worst ruin there");
        foreach (bool two in new[] { false, true })
        {
            var settings = new OptimizationSettings(10, 12, 5);
            var judge = await Sample(Game(two), seed, 12UL << 50, rounds);
            double best = Optimization.Optimize(judge, Player(judge), settings).Price!.Hourly;
            foreach (ulong size in new[] { 1_000_000UL, 10_000_000UL, 100_000_000UL })
            {
                const int repeats = 6;
                double own = 0, other = 0, ruin = 0;
                for (ulong i = 0; i < repeats; i++)
                {
                    var run = await Sample(Game(two), seed, (13UL + i) << 50, size);
                    var fit = Optimization.Optimize(run, Player(run), settings);
                    if (fit.Ramp == null) { Require(false, string.Join(' ', fit.Issues)); continue; }
                    var price = Pricing.Evaluate(judge, Player(judge), fit.Ramp);
                    if (i == 0) Console.WriteLine($"  first fit, counts -20..20: {string.Join(' ', fit.Ramp.X.Select(v => v.ToString("0")))}");
                    own += fit.Price!.Hourly / repeats;
                    other += price.Hourly / repeats;
                    ruin = Math.Max(ruin, Calculators.UnlimitedRuin(price.Mean, price.Variance, settings.Bankroll));
                }
                Console.WriteLine($"{(two ? 2 : 1)} {size,12} {own,8:F2} {other,8:F2} {best,8:F2} {100 * (best - other) / best,7:F2}% {100 * ruin,7:F2}%");
            }
        }
    }

    /// <summary>
    /// Plays bankrolls through real shoes, in dealt order, and compares how often they go broke with the formulas.
    /// The formulas use the mean and variance of this same pool, so differences come from the model, not from sampling.
    /// </summary>
    public static async Task Risk(int shoes, int players, ulong seed)
    {
        // One shoe per batch and one-card depth buckets put each round in its own row.
        var config = Game(false) with { MaxShoes = 1, Coverage = [new()] };
        var scenario = new SimulationScenario("bankroll", config, seed, 30UL << 50, new(SimulationTargetKind.Shoes, (ulong)shoes));
        var net = new List<sbyte>(shoes * 48);
        var count = new List<sbyte>(shoes * 48);
        var start = new List<int>(shoes + 1);
        var done = (await new SimulationRunner().RunAsync([scenario], new(null, 1), (_, batch) =>
        {
            start.Add(net.Count);
            foreach (var row in batch.Players.Single().Rows.OrderBy(r => r.Key.Depth))
            {
                if (row.Rounds != 1) throw new InvalidOperationException("Rounds were merged.");
                net.Add(checked((sbyte)(2 * row.Moments[0] / batch.Scale)));
                count.Add((sbyte)Math.Clamp(row.Key.Count!.Value, -Center, Center));
            }
        })).Single();
        if (done.Status != SimulationStatus.Completed) throw new InvalidOperationException(done.Error?.ToString());
        start.Add(net.Count);
        var (nets, counts, starts) = (net.ToArray(), count.ToArray(), start.ToArray());
        var fitted = await Sample(Game(false), seed, 31UL << 50, 100_000_000);
        Console.WriteLine($"\nBankrolls played through {nets.Length} rounds from {shoes} shoes, {players} players per row");
        foreach (var (bankroll, spread, target) in new (double, decimal, double)[] { (1_000, 12, .135), (3_000, 12, .135), (5_000, 12, .135), (10_000, 12, .135), (10_000, 12, .05), (30_000, 12, .135) })
        {
            var fit = Optimization.Optimize(fitted, Player(fitted), new(10, spread, 5, bankroll, target));
            var wager = fit.Ramp!.X.Select(v => (double)v).ToArray();
            double sum = 0, squares = 0, shoeSquares = 0;
            for (int s = 0; s < shoes; s++)
            {
                double shoe = 0;
                for (int i = starts[s]; i < starts[s + 1]; i++)
                {
                    double won = .5 * nets[i] * wager[counts[i] + Center];
                    sum += won; squares += won * won; shoe += won;
                }
                shoeSquares += shoe * shoe;
            }
            double mean = sum / nets.Length, variance = squares / nets.Length - mean * mean;
            double perShoe = sum / shoes;
            var model = new ReturnModel(mean, variance, 100);
            Console.WriteLine($"\nbankroll {bankroll}, target {target:P1}, wagers {string.Join(' ', wager[(Center - 1)..(Center + 8)])} at -1..7: " +
                $"mean ${mean:F4}, SD ${Math.Sqrt(variance):F2} a round. Shoe-to-shoe variance is {(shoeSquares / shoes - perShoe * perShoe) / (variance * nets.Length / shoes):F4} of the model's");
            if (mean <= 0) { Console.WriteLine("no positive expectation, skipped"); continue; }
            double n0 = variance / (mean * mean);
            long horizon = (long)(Math.Max(12 * n0, 6 * bankroll / mean));
            long trip = 4000;
            double goal = bankroll;
            // Two stopping rules. Broke at zero matches the formulas. Broke when the next bet is unaffordable is stricter.
            foreach (bool strict in new[] { false, true })
            {
                long ever = 0, early = 0, doubled = 0, overshoot = 0;
                var ends = new double[players];
                object gate = new();
                Parallel.For(0, 256, part =>
                {
                    var random = new Random(HashCode.Combine(7, part));
                    long a = 0, b = 0, d = 0; double over = 0;
                    for (int p = part; p < players; p += 256)
                    {
                        double money = bankroll; long played = 0; bool reached = false, broke = false;
                        while (!broke && played < horizon)
                        {
                            int s = random.Next(shoes);
                            for (int i = starts[s]; i < starts[s + 1] && played < horizon; i++)
                            {
                                double bet = wager[counts[i] + Center];
                                if (strict && money < bet) { broke = true; break; }
                                money += .5 * nets[i] * bet;
                                played++;
                                if (!reached && money >= bankroll + goal) { reached = true; d++; }
                                if (played == trip) ends[p] = money - bankroll;
                                if (money <= 0) { broke = true; over -= money; break; }
                            }
                            if (broke && played <= trip) { b++; }
                            // From here ruin is less likely than one in a million.
                            if (!broke && Calculators.UnlimitedRuin(mean, variance, money) < 1e-6 && played > trip) break;
                        }
                        if (broke) a++;
                    }
                    lock (gate) { ever += a; early += b; doubled += d; overshoot += (long)over; }
                });
                var (_, success) = Calculators.GoalProbabilities(model, bankroll, goal);
                double shortRuin = Calculators.Evaluate(model, bankroll, trip / 100.0, goal).RuinBeforeLimit!.Value;
                double simulated = (double)ever / players, formula = Calculators.UnlimitedRuin(mean, variance, bankroll);
                double error = Math.Sqrt(simulated * (1 - simulated) / players);
                Console.WriteLine($"{(strict ? "stops when the next bet is unaffordable" : "stops at zero"),-40} broke ever {100 * simulated,6:F2}% ±{100 * error:F2} (formula {100 * formula:F2}%)  " +
                    $"in {trip} rounds {100.0 * early / players,6:F3}% ({100 * shortRuin:F3}%)  doubled first {100.0 * doubled / players,6:F2}% ({100 * success:F2}%)" +
                    (strict || ever == 0 ? "" : $"  average below zero ${(double)overshoot / ever:F0}"));
                if (!strict && bankroll >= 3_000)
                {
                    Require(Math.Abs(simulated - formula) < .02 + 4 * error, "Ruin differs from the formula by more than 2 points.");
                    Require(Math.Abs((double)doubled / players - success) < .02 + 4 * error, "Doubling first differs by more than 2 points.");
                }
            }
        }
        // Results after a trip, ignoring the bankroll.
        var flat = Optimization.Optimize(fitted, Player(fitted), new(10, 12, 5)).Ramp!.X.Select(v => (double)v).ToArray();
        double m1 = 0, m2 = 0;
        for (int i = 0; i < nets.Length; i++) { double w = .5 * nets[i] * flat[counts[i] + Center]; m1 += w; m2 += w * w; }
        m1 /= nets.Length; m2 = m2 / nets.Length - m1 * m1;
        Console.WriteLine("\nResults after a session, ignoring the bankroll: share below, inside and above the 95% range; share ahead (formula)");
        foreach (int length in new[] { 100, 400, 4000, 40000 })
        {
            var model = new ReturnModel(m1, m2, 100);
            var range = Calculators.TerminalInterval(model, length);
            int below = 0, above = 0, ahead = 0;
            Parallel.For(0, 256, part =>
            {
                var random = new Random(HashCode.Combine(9, part, length));
                for (int p = part; p < players; p += 256)
                {
                    double money = 0; int played = 0;
                    while (played < length)
                    {
                        int s = random.Next(shoes);
                        for (int i = starts[s]; i < starts[s + 1] && played < length; i++, played++)
                            money += .5 * nets[i] * flat[counts[i] + Center];
                    }
                    if (money < range.Lower) Interlocked.Increment(ref below);
                    if (money > range.Upper) Interlocked.Increment(ref above);
                    if (money > 0) Interlocked.Increment(ref ahead);
                }
            });
            Console.WriteLine($"{length,6} rounds: {100.0 * below / players,5:F2}% {100.0 * (players - below - above) / players,6:F2}% {100.0 * above / players,5:F2}%   " +
                $"{100.0 * ahead / players,6:F2}% ({100 * Calculators.Tail(model, length, 0, OutcomeDirection.AtLeast):F2}%)");
        }
    }
}
