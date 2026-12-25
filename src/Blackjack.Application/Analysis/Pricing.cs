using System.Numerics;

namespace Blackjack.Application;

public sealed record DepthWagers(int MinimumDepth, decimal[] X, decimal[] Y);

/// <summary>Wagers in dollars for counts -20 through 20, including the outer tails.</summary>
public sealed record BetRamp(decimal[] X, decimal[] Y)
{
    public CountKey Signal { get; init; } = CountKey.Rounded;
    public CountRounding Rounding { get; init; } = CountRounding.Floor;
    public DepthWagers[] Depth { get; init; } = [];
}

public sealed record CountPrice(int? Count, PriceResult Metrics)
{
    public double? HandFrequency { get; init; }
}
public sealed record HigherPrice(double ThirdRawMoment, double FourthRawMoment);
public sealed record OutcomeSigns(ulong Negative, ulong Zero, ulong Positive)
{
    public ulong Played => checked(Negative + Zero + Positive);
    public double? PositiveFraction => Played == 0 ? null : (double)Positive / Played;
}
public sealed record ReturnFrequency(BigInteger Numerator, BigInteger Denominator, ulong Frequency)
{
    public double Dollars => Pricing.Ratio(Numerator, Denominator);
}
public sealed record ActionTotals(ulong Hit, ulong Stand, ulong Double, ulong Split,
    ulong Surrender, ulong Insurance);

public sealed record PriceResult
{
    public string? UnavailableReason { get; init; }
    public string? UncertaintyUnavailableReason { get; init; }
    public string? HigherUnavailableReason { get; init; }
    public string? SignsUnavailableReason { get; init; }
    public string? HistogramUnavailableReason { get; init; }
    public string? ActionsUnavailableReason { get; init; }
    public string? EdgeUnavailableReason { get; init; }
    public string? HourlyUnavailableReason { get; init; }
    public double Profit { get; init; } = double.NaN;
    public double Mean { get; init; } = double.NaN;
    public double Variance { get; init; } = double.NaN;
    public double Sd { get; init; } = double.NaN;
    public double Edge { get; init; } = double.NaN;
    public double Hourly { get; init; } = double.NaN;
    public double HourlySd { get; init; } = double.NaN;
    public double AverageBet { get; init; } = double.NaN;
    public double InitialStake { get; init; } = double.NaN;
    public double HandsPerHour { get; init; }
    public double? StandardError { get; init; }
    public double? HandSd { get; init; }
    public double? EdgeStandardError { get; init; }
    public double? HourlyStandardError { get; init; }
    internal double? ProfitPerHandStandardError { get; init; }
    public double? PositiveFractionStandardError { get; init; }
    public double? ComparativeScoreStandardError { get; init; }
    internal bool PositiveScoreReplicates { get; init; }
    public ulong Opportunities { get; init; }
    public ulong DealerRounds { get; init; }
    public ulong Played { get; init; }
    public ulong Hands { get; init; }
    public ulong SplitHands { get; init; }
    public HigherPrice? Higher { get; init; }
    public OutcomeSigns? Signs { get; init; }
    public IReadOnlyList<ReturnFrequency>? Histogram { get; init; }
    public ActionTotals? Actions { get; init; }
    public IReadOnlyList<CountPrice> Counts { get; init; } = [];
    public string? Precision { get; init; }
    public Guid RunId { get; init; }
    public Guid SampleId { get; init; }
    public Guid PlayerId { get; init; }
    public int Version => Pricing.Version;
}

public enum SampleRelationship { Unresolved, Shared, Independent, PartialOverlap }
public sealed record PriceComparison(PriceResult Left, PriceResult Right, double MeanDifference,
    double? StandardError, SampleRelationship Relationship, string? UncertaintyUnavailableReason);

internal sealed record MomentFit(ulong Opportunities, MomentCell[] Cells, string? UnavailableReason);
internal readonly record struct MomentCell(double X, double Y, double XX, double XY, double YY,
    bool ActiveX, bool ActiveY, bool Observed);

public static partial class Pricing
{
    public const int Version = 1;
    private const int Cells = 41;
    private const int Center = 20;
    private const int Unmapped = Cells;
    private const int PlanCacheEntries = 8192;
    // Returning a histogram allocates one result per distinct priced return.
    private const int ArchiveHistogramEntries = 262_144;
    private const string MissingGroups = "At least two independent statistical groups are required.";
    private const string UnequalGroups = "The statistical groups have unequal shoe counts.";
    private const string UndefinedReplicate = "A leave-one-group-out estimate has no observations.";
    private const string UnknownLineage = "The sample lineage does not establish a supported comparison.";
    private const string MissingData = "The selected player data is incomplete for the saved sample.";
    private static readonly BigInteger BinaryScale = BigInteger.One << 1074;

    public static string? CoverageIssue(PlayerSchema player, BetRamp ramp)
    {
        return Prepare(player, ramp).Issue;
    }

    /// <summary>
    /// Mean and population variance include watched and idle opportunities. Hourly spread uses the
    /// independent-opportunity model with opportunities/hour inferred from original hands/hour.
    /// </summary>
    public static PriceResult Evaluate(SavedRun run, Guid playerId, BetRamp ramp, double handsPerHour = 100,
        CancellationToken cancellationToken = default)
        => EvaluateSample(run, playerId, ramp, handsPerHour, cancellationToken).Result;

    /// <summary>Reprices the selected player through bounded, offline archive reads.</summary>
    public static Task<PriceResult> EvaluateAsync(RunRepository repository, Guid runId, Guid playerId,
        BetRamp ramp, double handsPerHour = 100, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var frozen = ComparePin.CopyRamp(ramp);
        return repository.VisitAsync(runId, playerId, null, (summary, data) =>
            EvaluateSample(summary, playerId, frozen, handsPerHour,
                _ => (data.Select(batch => new PricingBatch(summary.Replay[checked((int)batch.Batch)], batch)), null),
                cancellationToken, histogramLimit: ArchiveHistogramEntries).Result, cancellationToken);
    }

    /// <summary>Compares mean profit per opportunity, right minus left.</summary>
    public static PriceComparison Compare(SavedRun leftRun, Guid leftPlayer, BetRamp leftRamp,
        SavedRun rightRun, Guid rightPlayer, BetRamp rightRamp, double handsPerHour = 100)
    {
        var left = EvaluateSample(leftRun, leftPlayer, leftRamp, handsPerHour, retainGroups: true);
        var right = EvaluateSample(rightRun, rightPlayer, rightRamp, handsPerHour, retainGroups: true);
        if (!double.IsFinite(left.Result.Mean) || !double.IsFinite(right.Result.Mean))
            return new(left.Result, right.Result, double.NaN, null, SampleRelationship.Unresolved,
                "Both samples must have an available mean.");

        var pooled = Difference(left, left.Total, right, right.Total);
        double difference = Ratio(pooled.Numerator, pooled.Denominator);
        var relationship = Relationship(leftRun.Summary, rightRun.Summary, out var pairedGroups);
        double? error = null;
        string? reason = left.GroupIssue ?? right.GroupIssue;
        if (pairedGroups != null && reason == null)
        {
            if (pairedGroups.Any(pair => left.Groups[pair.Key].Opportunities == left.Total.Opportunities ||
                right.Groups[pair.Value].Opportunities == right.Total.Opportunities))
                reason = UndefinedReplicate;
            else
                error = Jackknife(pairedGroups.Select(pair =>
                {
                    var d = Difference(left, left.Total - left.Groups[pair.Key],
                        right, right.Total - right.Groups[pair.Value]);
                    return Ratio(d.Numerator * pooled.Denominator - pooled.Numerator * d.Denominator,
                        d.Denominator * pooled.Denominator);
                }));
        }
        else if (relationship == SampleRelationship.Independent)
        {
            if (left.Result.StandardError is double a && right.Result.StandardError is double b)
                error = double.Hypot(a, b);
            else
                reason = left.Result.UncertaintyUnavailableReason ?? right.Result.UncertaintyUnavailableReason;
        }
        else if (relationship == SampleRelationship.PartialOverlap)
            reason = "The selected samples share only part of their recorded shoe ranges.";
        else if (relationship == SampleRelationship.Unresolved)
            reason = UnknownLineage;
        return new(left.Result, right.Result, difference, error, relationship, reason);
    }

    internal static MomentFit GetMoments(SavedRun run, Guid playerId, BetRamp ramp)
    {
        var player = run.Summary.Run.Players.SingleOrDefault(p => p.PlayerId == playerId);
        if (player == null)
            return new(0, [], "The selected player was not collected.");
        var (plan, issue) = Prepare(player, ramp);
        if (issue != null)
            return new(0, [], issue);
        var data = PlayerData(run, player, out issue);
        if (issue != null)
            return new(0, [], issue);
        var boundaries = new[] { 0 }.Concat(ramp.Depth.Select(d => d.MinimumDepth)).ToArray();
        if (boundaries.Any(d => d % player.Coverage.DepthWidth != 0))
            return new(0, [], "A requested depth boundary falls inside a saved depth bucket.");
        var basis = new Basis(run.Summary.Run.Scale, player.Precision);
        var moments = new BigInteger[Cells * boundaries.Length, 5];
        var activeX = new bool[Cells * boundaries.Length];
        var activeY = new bool[Cells * boundaries.Length];
        var observed = new bool[Cells * boundaries.Length];
        ulong opportunities = 0;
        foreach (var batch in data)
        for (int i = 0; i < batch.Data.Rows.Length; i++)
        {
            var row = batch.Data.Rows[i];
            opportunities = checked(opportunities + row.Rounds);
            int cell = plan!.CountCell(row.Key.Count);
            if (!Played(row.Key))
            {
                if (cell != Unmapped)
                    observed[cell + Cells * Array.FindLastIndex(boundaries, boundary => boundary <= row.Key.Depth)] = true;
                continue;
            }
            if (cell == Unmapped && player.Coverage.Signal == CountKey.None)
                cell = Center;
            if (cell == Unmapped)
                return new(0, [], "Stored count buckets do not identify individual wager cells.");
            var depth = Array.FindLastIndex(boundaries, boundary => boundary <= row.Key.Depth);
            cell += depth * Cells;
            activeX[cell] = observed[cell] = true;
            activeY[cell] |= row.Key.Activity == 2;
            for (int column = 0; column < 5; column++)
                moments[cell, column] += Moment(batch, i, column);
        }

        var cells = new MomentCell[Cells * boundaries.Length];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new(Ratio(moments[i, 0], basis.First), Ratio(moments[i, 1], basis.First),
                Ratio(moments[i, 2], basis.Second), Ratio(moments[i, 4], basis.Second),
                Ratio(moments[i, 3], basis.Second), activeX[i], activeY[i], observed[i]);
        return new(opportunities, cells, null);
    }

    private static Evaluation EvaluateSample(SavedRun run, Guid playerId, BetRamp ramp, double pace,
        CancellationToken cancellationToken = default, bool retainGroups = false) =>
        EvaluateSample(run.Summary, playerId, ramp, pace, player =>
        {
            var data = PlayerData(run, player, out var issue);
            return (run.Summary.Replay.OrderBy(b => b.Identity.Batch)
                .Zip(data, (header, batch) => new PricingBatch(header, batch))
                .OrderBy(batch => batch.Header.Identity.Group), issue);
        }, cancellationToken, retainGroups, validLineage: HasDistinctStreams(run.Summary, cancellationToken));

    private static Evaluation EvaluateSample(RunSummary summary, Guid playerId, BetRamp ramp, double pace,
        Func<PlayerSchema, (IEnumerable<PricingBatch> Batches, string? Issue)> open,
        CancellationToken cancellationToken, bool retainGroups = false, bool validLineage = true,
        int histogramLimit = int.MaxValue)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!double.IsFinite(pace) || pace < 0)
            throw new ArgumentOutOfRangeException(nameof(pace), "Original hands per hour must be finite and nonnegative.");
        var header = summary.Run;
        var template = new PriceResult
        {
            RunId = header.RunId, SampleId = header.SampleId, PlayerId = playerId, HandsPerHour = pace
        };
        Evaluation Unavailable(string reason) =>
            new(template with { UnavailableReason = reason }, default, default, [], reason);

        var player = header.Players.SingleOrDefault(p => p.PlayerId == playerId);
        if (player == null)
            return Unavailable("The selected player was not collected.");
        var (prepared, issue) = Prepare(player, ramp);
        if (issue != null)
            return Unavailable(issue);
        var plan = prepared!;
        var (data, dataIssue) = open(player);
        if (dataIssue != null)
            return Unavailable(dataIssue);
        var coverage = player.Coverage;
        var basis = new Basis(header.Scale, player.Precision);
        bool higher = (coverage.Flags & CollectionFlags.Higher) != 0;
        var optional = new OptionalStats(coverage.Flags, histogramLimit);
        return Finish(header, player, plan, template, basis, higher, optional, validLineage, retainGroups,
            () => PriceGroups(data, plan, coverage, higher, optional, null, cancellationToken),
            fromHistogram => PriceGroups(data, plan, coverage, false, null, fromHistogram, cancellationToken),
            cancellationToken);
    }

    private static Evaluation Finish(RunHeader header, PlayerSchema player, RampPlan plan, PriceResult template,
        Basis basis, bool higher, OptionalStats optional, bool validLineage, bool retainGroups,
        Func<IEnumerable<PricedGroup>> priceGroups, Func<bool?, IEnumerable<PricedGroup>> errors,
        CancellationToken cancellationToken)
    {
        var counts = new Totals[Cells + 1];
        var groupSizes = new GroupSizes();
        Totals total = default;
        foreach (var group in priceGroups())
        {
            total += group.Total;
            groupSizes.Add(group.Shoes);
            for (int cell = 0; cell < counts.Length; cell++)
                counts[cell] += group.Counts[cell];
        }

        template = template with { Precision = player.Precision };
        var issue = groupSizes.Issue(header, validLineage);
        var metrics = optional.Apply(Metrics(template, total, basis, issue), total, basis, higher, cancellationToken);
        var byCount = new PriceResult?[Cells + 1];
        if (player.Coverage.Signal != CountKey.None && plan.ComparableSignal)
            for (int i = 0; i < Cells; i++)
                byCount[i] = plan.Ambiguous[i] ? template with
                {
                    UnavailableReason = "The stored count resolution cannot isolate this bin."
                } : Metrics(template, counts[i], basis, issue);
        if (counts[Unmapped].Opportunities > 0)
            byCount[Unmapped] = Metrics(template, counts[Unmapped], basis, issue);

        var retained = new Dictionary<ulong, Totals>();
        if (issue == null)
        {
            var uncertainty = metrics.UnavailableReason == null ? new Uncertainty(metrics, total, basis) : null;
            var countErrors = new Uncertainty?[counts.Length];
            for (int i = 0; i < countErrors.Length; i++)
                if (byCount[i] is { UnavailableReason: null } price)
                    countErrors[i] = new(price, counts[i], basis);
            var signs = metrics.Signs;
            var winError = new JackknifeVariance();
            bool winDefined = signs != null && uncertainty != null;
            bool? positiveFromHistogram = winDefined ? optional.Histogram != null : null;
            foreach (var group in errors(positiveFromHistogram))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (retainGroups)
                    retained.Add(group.Id, group.Total);
                uncertainty?.Add(group.Total);
                for (int i = 0; i < countErrors.Length; i++)
                    countErrors[i]?.Add(group.Counts[i]);
                if (winDefined)
                {
                    ulong remaining = total.Played - group.Total.Played;
                    winDefined = remaining != 0;
                    if (winDefined)
                        winError.Add(Ratio((BigInteger)(signs!.Positive - group.Positive) * total.Played -
                            (BigInteger)signs.Positive * remaining, (BigInteger)remaining * total.Played));
                }
            }
            metrics = uncertainty?.Apply() ?? metrics;
            if (winDefined && metrics.StandardError.HasValue)
                metrics = metrics with { PositiveFractionStandardError = winError.Error };
            for (int i = 0; i < countErrors.Length; i++)
                byCount[i] = countErrors[i]?.Apply() ?? byCount[i];
        }

        var countResults = new List<CountPrice>(Cells + 1);
        for (int i = 0; i < byCount.Length; i++)
            if (byCount[i] is { } price)
                countResults.Add(new(i == Unmapped ? null : i - Center, price)
                {
                    HandFrequency = (i != Unmapped && plan.Ambiguous[i]) || total.Hands == 0 ? null :
                        (double)counts[i].Hands / total.Hands
                });
        cancellationToken.ThrowIfCancellationRequested();
        return new(metrics with { Counts = countResults.AsReadOnly() }, total, basis, retained, issue);
    }

    private static IEnumerable<PricedGroup> PriceGroups(IEnumerable<PricingBatch> batches, RampPlan plan,
        Coverage coverage, bool higher, OptionalStats? optional, bool? positiveFromHistogram, CancellationToken token)
    {
        ulong? id = null;
        BigInteger shoes = 0;
        ulong positive = 0;
        Totals total = default;
        var counts = new Totals[Cells + 1];
        var expectedHistogram = new Dictionary<Bucket, ulong>();
        foreach (var (header, batch) in batches)
        {
            token.ThrowIfCancellationRequested();
            ulong group = header.Identity.Group;
            if (id is ulong previous && previous != group)
            {
                if (previous > group)
                    throw new InvalidDataException("Pricing batches are not ordered by statistical group.");
                // Consumers finish the group's count cells before advancing this iterator.
                yield return new(previous, shoes, total, counts, positive);
                Array.Clear(counts);
                shoes = 0;
                positive = 0;
                total = default;
            }
            id = group;
            shoes += header.Identity.Shoes;
            bool collectHistogram = optional?.Histogram != null;
            for (int i = 0; i < batch.Data.Rows.Length; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                var row = batch.Data.Rows[i];
                bool played = Played(row.Key);
                var (x, y) = played ? plan.Prices(row.Key, 1, 1) : default;
                var part = PriceRow(batch, i, higher, x, y);
                total += part;
                counts[plan.CountCell(row.Key.Count)] += part;
                if (!played)
                    continue;
                optional?.AddCounters(row, x, y);
                if (collectHistogram)
                {
                    var band = HistogramBand(row.Key, coverage);
                    expectedHistogram[band] = checked(expectedHistogram.GetValueOrDefault(band) + row.Rounds);
                }
                if (positiveFromHistogram == false && (!x.IsZero || !y.IsZero))
                    positive = checked(positive + row.Extras!.Value.Positive);
            }
            if (collectHistogram)
            {
                optional!.AddHistogram(batch.Data.Histogram, expectedHistogram, plan, coverage, token);
                expectedHistogram.Clear();
            }
            if (positiveFromHistogram == true)
                foreach (var observation in batch.Data.Histogram)
                {
                    token.ThrowIfCancellationRequested();
                    var price = plan.Prices(observation.Key, coverage.HistogramCountWidth, coverage.HistogramDepthFactor);
                    if ((price.X * observation.X + price.Y * observation.Y).Sign > 0)
                        positive = checked(positive + observation.Frequency);
                }
        }
        if (id is ulong last)
            yield return new(last, shoes, total, counts, positive);
    }

    private readonly record struct PricingBatch(BatchHeader Header, StoredPlayer Data);
    private readonly record struct PricedGroup(ulong Id, BigInteger Shoes, Totals Total, Totals[] Counts, ulong Positive);

    private static StoredPlayer[] PlayerData(SavedRun run, PlayerSchema player, out string? issue)
    {
        issue = null;
        var data = run.Data.Where(p => p.Data.Coverage.Player == player.Coverage.Player)
            .OrderBy(p => p.Batch).ToArray();
        var batches = run.Summary.Replay.OrderBy(b => b.Identity.Batch).ToArray();
        if (batches.Length == 0 || batches.Length != data.Length ||
            batches.Select(b => b.Identity.Batch).Distinct().Count() != batches.Length)
        {
            issue = MissingData;
            return [];
        }
        if (run.Summary.Run.Scale <= 0 || player.Precision is not ("exactTicks" or "normalizedBinary64"))
        {
            issue = "The archived moment precision or scale is unsupported.";
            return [];
        }

        bool legacy = player.Precision == "normalizedBinary64";
        int columns = (player.Coverage.Flags & CollectionFlags.Higher) != 0 ? 14 : 5;
        for (int i = 0; i < data.Length; i++)
        {
            var batch = data[i];
            var rows = batch.Data.Rows;
            if (batch.Batch != batches[i].Identity.Batch || batch.Data.Coverage != player.Coverage ||
                !batches[i].Opportunities.TryGetValue(player.PlayerId, out ulong expected) ||
                (legacy ? batch.Legacy?.Length != rows.Length : batch.Legacy != null))
            {
                issue = MissingData;
                return [];
            }
            ulong opportunities = 0, dealerRounds = 0;
            for (int j = 0; j < rows.Length; j++)
            {
                var row = rows[j];
                if ((legacy ? batch.Legacy![j].Length != columns || batch.Legacy[j].Any(v => !double.IsFinite(v)) :
                    row.Moments.Length != columns) || !ValidBucket(row.Key, player) ||
                    row.OriginalHands != checked((ulong)(Played(row.Key) ? row.Key.Activity : 0) * row.Rounds))
                {
                    issue = "A saved bucket does not conform to its declared coverage.";
                    return [];
                }
                opportunities = checked(opportunities + row.Rounds);
                if (row.Key.Activity != 4)
                    dealerRounds = checked(dealerRounds + row.Rounds);
            }
            if (opportunities != expected || dealerRounds != batches[i].DealerRounds)
            {
                issue = MissingData;
                return [];
            }
        }
        return data;
    }

    private static bool Played(Bucket key) => key.Activity is 1 or 2;

    private static bool ValidBucket(Bucket key, PlayerSchema player)
    {
        if (key.Activity is 3 or 4)
            return key.Count == null && key.Depth == 0;
        var coverage = player.Coverage;
        return key.Activity >= 0 && key.Activity <= (player.TwoSpots ? 2 : 1) &&
            key.Depth >= 0 && key.Depth < player.DepthLimit && key.Depth % coverage.DepthWidth == 0 &&
            (coverage.Signal == CountKey.None ? key.Count == null :
                key.Count is int count && count >= coverage.Minimum && count <= coverage.Maximum);
    }

    private static Totals PriceRow(StoredPlayer batch, int i, bool higher, BigInteger x, BigInteger y)
    {
        var row = batch.Data.Rows[i];
        var counts = new Totals(row.Rounds, row.Key.Activity == 4 ? 0 : row.Rounds,
            Played(row.Key) ? row.Rounds : 0, row.OriginalHands, row.SplitHands);
        if (x.IsZero && y.IsZero)
            return counts;
        return PriceMoments(counts, higher, x, y, row.Moments, batch.Legacy?[i], null);
    }

    private static Totals PriceMoments(Totals counts, bool higher, BigInteger x, BigInteger y,
        Int128[]? ticks, double[]? legacy, BigInteger[]? compact)
    {
        if (x.IsZero && y.IsZero)
            return counts;
        BigInteger m(int column) => compact != null ? compact[column] :
            legacy != null ? BinaryMoment(legacy[column]) : (BigInteger)ticks![column];
        var xx = x * x;
        var yy = y * y;
        var xy = x * y;
        var handSquares = xx * m(2) + yy * m(3);
        var priced = counts with
        {
            P = x * m(0) + y * m(1),
            HandSquares = handSquares,
            Q = handSquares + 2 * xy * m(4),
            I = counts.Opportunities * (x + y)
        };
        if (!higher)
            return priced;
        var xxx = xx * x;
        var yyy = yy * y;
        return priced with
        {
            Third = xxx * m(5) + 3 * xx * y * m(6) + 3 * x * yy * m(7) + yyy * m(8),
            Fourth = xx * xx * m(9) + 4 * xxx * y * m(10) + 6 * xx * yy * m(11) +
                4 * x * yyy * m(12) + yy * yy * m(13)
        };
    }

    private static BigInteger Moment(StoredPlayer batch, int row, int column)
    {
        if (batch.Legacy == null)
            return (BigInteger)batch.Data.Rows[row].Moments[column];
        return BinaryMoment(batch.Legacy[row][column]);
    }

    private static BigInteger BinaryMoment(double moment)
    {
        // Every finite binary64 value is an integer multiple of 2^-1074.
        long bits = BitConverter.DoubleToInt64Bits(moment);
        int exponent = (int)((bits >> 52) & 0x7ff);
        long mantissa = bits & ((1L << 52) - 1);
        if (exponent != 0)
            mantissa |= 1L << 52;
        BigInteger value = (BigInteger)mantissa << Math.Max(0, exponent - 1);
        return bits < 0 ? -value : value;
    }

    private static PriceResult Metrics(PriceResult template, Totals total, Basis basis, string? groupIssue)
    {
        var result = template with
        {
            Opportunities = total.Opportunities, DealerRounds = total.DealerRounds, Played = total.Played,
            Hands = total.Hands, SplitHands = total.SplitHands, Profit = Ratio(total.P, basis.Money(1)),
            InitialStake = Ratio(total.I, 100)
        };
        if (total.Opportunities == 0)
            return result with { UnavailableReason = "There are no covered opportunities.",
                EdgeUnavailableReason = "There is no initial stake.", UncertaintyUnavailableReason = UndefinedReplicate,
                HourlyUnavailableReason = "There are no original hands to establish hourly pace." };

        BigInteger n = total.Opportunities;
        BigInteger first = basis.Money(1);
        BigInteger second = basis.Money(2);
        BigInteger pSquared = total.P * total.P;
        // P and Q use different archive denominators. Bring them to a common basis before subtraction.
        BigInteger commonFactor = first * first / second;
        BigInteger varianceNumerator = total.Q * commonFactor * n - pSquared;
        BigInteger varianceDenominator = first * first * n * n;
        double variance = Ratio(varianceNumerator, varianceDenominator);
        if (variance < 0 && basis.Legacy)
        {
            // Each archived first and second moment was rounded to binary64 before repricing.
            double tolerance = 32 * Math.ScaleB(1.0, -52) * Ratio(BigInteger.Abs(pSquared), varianceDenominator);
            if (-variance <= tolerance)
                variance = 0;
        }
        if (variance < 0)
            return result with { UnavailableReason = "The archived moments imply a negative population variance." };

        double sd = Math.Sqrt(variance);
        double mean = Ratio(total.P, n * first);
        if (!double.IsFinite(variance) || !double.IsFinite(mean) || !double.IsFinite(result.Profit))
            return result with { UnavailableReason = "The repriced result is outside the supported numeric range." };
        // One observation per original spot. Only round variance includes the shared-dealer product.
        double? handSd = null;
        if (total.Hands > 0)
        {
            var handNumerator = total.HandSquares * commonFactor * total.Hands - pSquared;
            var handVariance = Ratio(handNumerator, first * first * total.Hands * total.Hands);
            if (basis.Legacy && handVariance < 0 &&
                -handVariance <= 32 * Math.ScaleB(1.0, -52) * Ratio(pSquared, first * first * total.Hands * total.Hands))
                handVariance = 0;
            if (handVariance >= 0 && double.IsFinite(handVariance))
                handSd = Math.Sqrt(handVariance);
        }
        return AtPace(result with
        {
            Mean = mean, Variance = variance, Sd = sd,
            Edge = total.I == 0 ? double.NaN : Ratio(total.P, basis.First * total.I),
            EdgeUnavailableReason = total.I == 0 ? "There is no initial stake." : null,
            AverageBet = total.Hands == 0 ? double.NaN : Ratio(total.I, (BigInteger)total.Hands * 100),
            UncertaintyUnavailableReason = groupIssue, HandSd = handSd
        }, template.HandsPerHour);
    }

    // Use the original moments and grouped estimate even after repeated changes of pace.
    internal static PriceResult WithPace(PriceResult price, double pace)
    {
        if (!double.IsFinite(pace) || pace < 0)
            throw new ArgumentOutOfRangeException(nameof(pace));
        if (pace == price.HandsPerHour) return price;
        return AtPace(price, pace) with
        {
            Counts = Array.AsReadOnly(price.Counts.Select(c => c with { Metrics = AtPace(c.Metrics, pace) }).ToArray())
        };
    }

    private static PriceResult AtPace(PriceResult price, double pace)
    {
        if (price.UnavailableReason != null) return price with { HandsPerHour = pace };
        double rate = pace * ((double)price.Opportunities / price.Hands);
        double hourly = price.Mean * rate, hourlySd = price.Sd * Math.Sqrt(rate);
        string? issue = price.Hands == 0 ? "There are no original hands to establish hourly pace." :
            !double.IsFinite(hourly) || !double.IsFinite(hourlySd) ?
            "The hourly result is outside the supported numeric range." : null;
        double error = (price.ProfitPerHandStandardError ?? double.NaN) * pace;
        return price with
        {
            HandsPerHour = pace, HourlyUnavailableReason = issue,
            Hourly = issue == null ? hourly : double.NaN,
            HourlySd = issue == null ? hourlySd : double.NaN,
            HourlyStandardError = issue == null && double.IsFinite(error) ? error : null
        };
    }

    private sealed class Uncertainty(PriceResult price, Totals total, Basis basis)
    {
        private readonly BigInteger first = basis.Money(1);
        private readonly BigInteger unit = basis.First;
        private readonly BigInteger commonFactor = basis.Money(1) * basis.Money(1) / basis.Money(2);
        private readonly BigInteger square = total.P * total.P;
        private readonly BigInteger varianceNumerator =
            total.Q * (basis.Money(1) * basis.Money(1) / basis.Money(2)) * total.Opportunities - total.P * total.P;
        private bool meanDefined = true;
        private bool edgeDefined = total.I > 0;
        private bool hourlyDefined = price.Hands > 0;
        private bool scoreDefined = true;
        private bool positiveScores = true;
        private JackknifeVariance mean, edge, hourly, score;

        public void Add(Totals group)
        {
            if (!meanDefined)
                return;
            if (group.Opportunities == total.Opportunities)
            {
                meanDefined = false;
                return;
            }
            if (group.Opportunities == 0 && group == default)
            {
                mean.Add(0);
                edge.Add(0);
                hourly.Add(0);
                score.Add(0);
                positiveScores &= total.P > 0;
                return;
            }

            var remaining = total - group;
            // Center each replicate at the pooled estimate with exact rationals.
            mean.Add(Ratio(remaining.P * total.Opportunities - total.P * remaining.Opportunities,
                first * remaining.Opportunities * total.Opportunities));
            edgeDefined &= remaining.I > 0;
            if (edgeDefined)
                edge.Add(Ratio(remaining.P * total.I - total.P * remaining.I, unit * remaining.I * total.I));
            hourlyDefined &= remaining.Hands > 0;
            if (hourlyDefined)
                hourly.Add(Ratio(remaining.P * total.Hands - total.P * remaining.Hands,
                    first * remaining.Hands * total.Hands));

            if (scoreDefined && varianceNumerator > 0)
            {
                // c-SCORE = 10^6 P² / (N Q - P²) on a common money scale.
                var omittedSquare = remaining.P * remaining.P;
                var denominator = remaining.Q * commonFactor * remaining.Opportunities - omittedSquare;
                scoreDefined = denominator > 0;
                if (scoreDefined)
                {
                    var difference = Ratio(1_000_000 * (omittedSquare * varianceNumerator - square * denominator),
                        denominator * varianceNumerator);
                    scoreDefined = double.IsFinite(difference);
                    if (scoreDefined)
                        score.Add(difference);
                }
                positiveScores &= remaining.P > 0;
            }
        }

        public PriceResult Apply()
        {
            if (!meanDefined)
                return price with { UncertaintyUnavailableReason = UndefinedReplicate };
            var perHandError = hourlyDefined ? hourly.Error : (double?)null;
            var hourlyError = price.HandsPerHour * (perHandError ?? double.NaN);
            bool hasScore = scoreDefined && varianceNumerator > 0;
            return price with
            {
                StandardError = mean.Error, EdgeStandardError = edgeDefined ? edge.Error : null,
                ProfitPerHandStandardError = perHandError,
                HourlyStandardError = price.HourlyUnavailableReason == null && double.IsFinite(hourlyError) ? hourlyError : null,
                ComparativeScoreStandardError = hasScore ? score.Error : null,
                PositiveScoreReplicates = hasScore && positiveScores
            };
        }
    }

    internal static double Ratio(BigInteger numerator, BigInteger denominator)
    {
        if (numerator.IsZero)
            return 0;
        var magnitude = BigInteger.Abs(numerator);
        int trimNumerator = Math.Max(0, checked((int)magnitude.GetBitLength()) - 60);
        int trimDenominator = Math.Max(0, checked((int)denominator.GetBitLength()) - 60);
        return numerator.Sign * Math.ScaleB((double)(magnitude >> trimNumerator) /
            (double)(denominator >> trimDenominator), trimNumerator - trimDenominator);
    }

    private static (BigInteger Numerator, BigInteger Denominator) Difference(Evaluation left, Totals a,
        Evaluation right, Totals b)
    {
        BigInteger da = left.Basis.Money(1) * a.Opportunities;
        BigInteger db = right.Basis.Money(1) * b.Opportunities;
        return (b.P * da - a.P * db, da * db);
    }

    private static double Jackknife(IEnumerable<double> replicates)
    {
        var variance = new JackknifeVariance();
        foreach (double value in replicates)
            variance.Add(value);
        return variance.Error;
    }

    private struct JackknifeVariance
    {
        private long count;
        private double mean, norm;

        public void Add(double value)
        {
            count++;
            var delta = value - mean;
            mean += delta / count;
            // Online centered sum of squares, stored as a norm to avoid squaring large values.
            norm = double.Hypot(norm, delta * Math.Sqrt((count - 1.0) / count));
        }

        public readonly double Error => norm * Math.Sqrt((count - 1.0) / count);
    }

    private struct GroupSizes
    {
        private BigInteger first, total;
        private int count;
        private bool unequal;

        public void Add(BigInteger shoes)
        {
            if (count == 0)
                first = shoes;
            unequal |= shoes != first;
            total += shoes;
            count++;
        }

        public readonly string? Issue(RunHeader header, bool validLineage)
        {
            if (header.SampleId == Guid.Empty || !validLineage || total != header.Shoes)
                return UnknownLineage;
            return count < 2 ? MissingGroups : unequal ? UnequalGroups : null;
        }
    }

    private static bool HasDistinctStreams(RunSummary summary, CancellationToken token)
    {
        var streams = new HashSet<ulong>();
        foreach (var batch in summary.Replay)
        {
            token.ThrowIfCancellationRequested();
            if (batch.Identity.Shoes == 0 || batch.Identity.Stream >= 1UL << 63 || !streams.Add(batch.Identity.Stream))
                return false;
        }
        return true;
    }

    private static SampleRelationship Relationship(RunSummary left, RunSummary right,
        out Dictionary<ulong, ulong>? pairedGroups)
    {
        pairedGroups = null;
        var a = left.Run;
        var b = right.Run;
        var l = left.Replay.Select(batch => batch.Identity).ToArray();
        var r = right.Replay.Select(batch => batch.Identity).ToArray();
        if (a.SampleId == Guid.Empty || b.SampleId == Guid.Empty || l.Length == 0 || r.Length == 0 ||
            a.GeneratorVersion != b.GeneratorVersion ||
            l.Select(batch => batch.Stream).Distinct().Count() != l.Length ||
            r.Select(batch => batch.Stream).Distinct().Count() != r.Length)
            return SampleRelationship.Unresolved;

        var streams = r.ToDictionary(batch => batch.Stream);
        var sameStreams = l.Where(batch => streams.ContainsKey(batch.Stream)).ToArray();
        if (sameStreams.Length == 0)
            return a.SampleId == b.SampleId || a.RunId == b.RunId ?
                SampleRelationship.Unresolved : SampleRelationship.Independent;
        var shared = sameStreams.Where(batch => streams[batch.Stream].Seed == batch.Seed).ToArray();
        if (shared.Length == 0)
            return SampleRelationship.Unresolved;
        if (shared.Length != l.Length || shared.Length != r.Length ||
            shared.Any(batch => streams[batch.Stream].Shoes != batch.Shoes))
            return SampleRelationship.PartialOverlap;
        if (a.SampleId != b.SampleId || !SameDeal(a, b))
            return SampleRelationship.Unresolved;

        var pairs = shared.Select(batch => (Left: batch.Group, Right: streams[batch.Stream].Group))
            .Distinct().ToArray();
        if (pairs.Select(pair => pair.Left).Distinct().Count() != pairs.Length ||
            pairs.Select(pair => pair.Right).Distinct().Count() != pairs.Length)
            return SampleRelationship.Unresolved;
        pairedGroups = pairs.ToDictionary(pair => pair.Left, pair => pair.Right);
        return SampleRelationship.Shared;
    }

    private static bool SameDeal(RunHeader a, RunHeader b)
    {
        if (a.SpecVersion != b.SpecVersion || a.EngineVersion != b.EngineVersion ||
            a.RulesVersion != b.RulesVersion || a.GeneratorVersion != b.GeneratorVersion ||
            a.ShuffleVersion != b.ShuffleVersion || a.TemplateVersion != b.TemplateVersion ||
            a.CountVersion != b.CountVersion || a.StrategyVersion != b.StrategyVersion)
            return false;
        // The current archive lacks a shared execution horizon for related cuts. Identical batch
        // starts alone cannot establish identical later shoes after divergent plays or stops.
        var x = a.Config;
        var y = b.Config;
        return x.Players.SequenceEqual(y.Players) && x.Seats.SequenceEqual(y.Seats) &&
            (x with { Players = y.Players, Seats = y.Seats, Coverage = y.Coverage,
                MaxShoes = y.MaxShoes, BudgetBytes = y.BudgetBytes }) == y;
    }

    private static (RampPlan? Plan, string? Issue) Prepare(PlayerSchema player, BetRamp ramp)
    {
        var c = player.Coverage;
        if (!Enum.IsDefined(ramp.Signal) || !Enum.IsDefined(ramp.Rounding) || ramp.Depth == null)
            return (null, "The ramp count convention or depth settings are invalid.");
        if (player.DepthLimit <= 0 || c.DepthWidth <= 0 || c.Steps <= 0 || c.Minimum > c.Maximum ||
            c.HistogramCountWidth <= 0 || c.HistogramDepthFactor <= 0 ||
            !Enum.IsDefined(c.Signal) || !Enum.IsDefined(c.Rounding))
            return (null, "The archived count or depth coverage is invalid.");

        var layers = new List<WagerLayer>();
        if (!TryLayer(new(0, ramp.X, ramp.Y), out var basic))
            return (null, "Each spot needs 41 nonnegative wagers in whole cents.");
        layers.Add(basic!);
        foreach (var layer in ramp.Depth)
        {
            if (layer.MinimumDepth <= layers[^1].MinimumDepth || layer.MinimumDepth >= player.DepthLimit)
                return (null, "Depth boundaries must increase and fall within the saved shoe coverage.");
            if (!TryLayer(layer, out var priced))
                return (null, "Each spot needs 41 nonnegative wagers in whole cents.");
            layers.Add(priced!);
        }

        var plan = new RampPlan(player, ramp.Signal, ramp.Rounding, layers.ToArray());
        // Every archive bin that can straddle a whole-count wager boundary is near that
        // boundary's quantized key. The outer archive bins can also hide whole-count changes.
        var countKeys = new HashSet<int?>();
        if (c.Signal == CountKey.None)
            countKeys.Add(null);
        else
        {
            countKeys.Add(c.Minimum);
            countKeys.Add(c.Maximum);
            for (int k = -Center; plan.ComparableSignal && k <= Center; ++k)
            {
                var target = Bounds(k, k, 1, ramp.Rounding);
                foreach (var edge in new[] { target.Low, target.High })
                {
                    long candidate = Quantize(edge!.Value * c.Steps, c.Rounding);
                    for (int offset = -1; offset <= 1; ++offset)
                        countKeys.Add((int)Math.Clamp(candidate + offset, c.Minimum, c.Maximum));
                }
            }
        }

        var depths = layers.Select(l => l.MinimumDepth / c.DepthWidth * c.DepthWidth).Distinct();
        foreach (var depth in depths)
        foreach (var count in countKeys)
            if (!plan.TryPrices(new(player.TwoSpots ? 2 : 1, count, depth), 1, 1, out _))
                return (null, "The wager changes inside a saved count or depth bucket.");
        if (plan.ComparableSignal)
            foreach (var count in countKeys)
                plan.MarkAmbiguous(count);
        return (plan, null);
    }

    private static bool TryLayer(DepthWagers layer, out WagerLayer? result)
    {
        result = null;
        if (layer.X?.Length != Cells || layer.Y?.Length != Cells)
            return false;
        var x = new BigInteger[Cells];
        var y = new BigInteger[Cells];
        for (int i = 0; i < Cells; i++)
            if (!TryCents(layer.X[i], out x[i]) || !TryCents(layer.Y[i], out y[i]))
                return false;
        result = new(layer.MinimumDepth, x, y);
        return true;
    }

    private static bool TryCents(decimal amount, out BigInteger cents)
    {
        decimal integer = decimal.Truncate(amount);
        decimal fraction = (amount - integer) * 100;
        cents = (BigInteger)integer * 100 + (BigInteger)fraction;
        return amount >= 0 && fraction == decimal.Truncate(fraction);
    }

    private sealed record WagerLayer(int MinimumDepth, BigInteger[] X, BigInteger[] Y);

    private sealed class RampPlan(PlayerSchema player, CountKey signal, CountRounding rounding, WagerLayer[] layers)
    {
        private readonly Dictionary<(int? Count, int Width), (int First, int Last)> ranges = [];
        private readonly Dictionary<(Bucket Key, int CountWidth, int DepthFactor), (BigInteger X, BigInteger Y)> pricesByBucket = [];
        public bool[] Ambiguous { get; } = new bool[Cells];
        public bool ComparableSignal => signal != CountKey.None &&
            (player.Coverage.Signal == signal ||
             (player.Coverage.Signal is CountKey.Raw or CountKey.Rounded && signal is CountKey.Raw or CountKey.Rounded));

        public int CountCell(int? count)
        {
            var (first, last) = CountRange(count, 1);
            return first == last ? first : Unmapped;
        }

        public void MarkAmbiguous(int? count)
        {
            var (first, last) = CountRange(count, 1);
            if (first == last)
                return;
            for (int i = first; i <= last; i++)
                Ambiguous[i] = true;
        }

        private (int First, int Last) CountRange(int? key, int width)
        {
            if (!ComparableSignal || key is not int count)
                return (0, Cells - 1);
            if (ranges.TryGetValue((key, width), out var result))
                return result;
            var c = player.Coverage;
            long end = Math.Min(c.Maximum, (long)count + width - 1);
            var archive = Bounds(count, end, c.Steps, c.Rounding);
            if (count == c.Minimum)
                archive = archive with { Low = null };
            if (end == c.Maximum)
                archive = archive with { High = null };
            int first = Cells, last = -1;
            for (int i = 0; i < Cells; i++)
            {
                var target = Bounds(i - Center, i - Center, 1, rounding);
                if (i == 0)
                    target = target with { Low = null };
                if (i == Cells - 1)
                    target = target with { High = null };
                if (archive.Overlaps(target))
                {
                    first = Math.Min(i, first);
                    last = i;
                }
            }
            result = (first, last);
            if (ranges.Count < PlanCacheEntries)
                ranges.Add((key, width), result);
            return result;
        }

        public (BigInteger X, BigInteger Y) Prices(Bucket key, int width, int depthFactor)
        {
            var cacheKey = (key, width, depthFactor);
            if (pricesByBucket.TryGetValue(cacheKey, out var prices))
                return prices;
            if (!TryPrices(key, width, depthFactor, out prices))
                throw new InvalidDataException("A wager changes inside a saved bucket.");
            if (pricesByBucket.Count < PlanCacheEntries)
                pricesByBucket.Add(cacheKey, prices);
            return prices;
        }

        public bool TryPrices(Bucket key, int width, int depthFactor, out (BigInteger X, BigInteger Y) prices)
        {
            int layer = layers.Length - 1;
            while (layers[layer].MinimumDepth > key.Depth)
                layer--;
            var (first, last) = CountRange(key.Count, width);
            prices = (layers[layer].X[first], key.Activity == 2 ? layers[layer].Y[first] : BigInteger.Zero);
            long highDepth = (long)key.Depth + (long)player.Coverage.DepthWidth * depthFactor;
            for (int j = layer; j < layers.Length && layers[j].MinimumDepth < highDepth; j++)
            for (int count = first; count <= last; count++)
                if (layers[j].X[count] != prices.X || (key.Activity == 2 && layers[j].Y[count] != prices.Y))
                    return false;
            return true;
        }
    }

    private readonly record struct Interval(decimal? Low, bool IncludeLow, decimal? High, bool IncludeHigh)
    {
        public bool Overlaps(Interval other) =>
            !Disjoint(High, IncludeHigh, other.Low, other.IncludeLow) &&
            !Disjoint(other.High, other.IncludeHigh, Low, IncludeLow);

        private static bool Disjoint(decimal? high, bool includeHigh, decimal? low, bool includeLow) =>
            high is decimal h && low is decimal l && (h < l || (h == l && !(includeHigh && includeLow)));
    }

    private static Interval Bounds(long first, long last, int steps, CountRounding rounding)
    {
        // The input to quantization lies in its key's inverse interval. Retain tie directions,
        // especially when a nearest-even archive bin touches a whole-count boundary.
        return rounding switch
        {
            CountRounding.Floor => new((decimal)first / steps, true, (last + 1m) / steps, false),
            CountRounding.Truncate => new((first <= 0 ? first - 1m : first) / steps, first > 0,
                (last >= 0 ? last + 1m : last) / steps, last < 0),
            CountRounding.NearestUp => new((first - 0.5m) / steps, true, (last + 0.5m) / steps, false),
            CountRounding.NearestEven => new((first - 0.5m) / steps, first % 2 == 0,
                (last + 0.5m) / steps, last % 2 == 0),
            _ => throw new ArgumentOutOfRangeException(nameof(rounding))
        };
    }

    private static long Quantize(decimal value, CountRounding rounding) => (long)(rounding switch
    {
        CountRounding.Floor => decimal.Floor(value),
        CountRounding.Truncate => decimal.Truncate(value),
        CountRounding.NearestUp => decimal.Floor(value + 0.5m),
        CountRounding.NearestEven => decimal.Round(value),
        _ => throw new ArgumentOutOfRangeException(nameof(rounding))
    });

    private static Bucket HistogramBand(Bucket key, Coverage coverage)
    {
        int? count = key.Count is int c ?
            (int)(coverage.Minimum + ((long)c - coverage.Minimum) / coverage.HistogramCountWidth *
                coverage.HistogramCountWidth) : null;
        long depthWidth = (long)coverage.DepthWidth * coverage.HistogramDepthFactor;
        return new(key.Activity, count, (int)(key.Depth / depthWidth * depthWidth));
    }

    private sealed class OptionalStats(CollectionFlags flags, int histogramLimit)
    {
        public SortedDictionary<BigInteger, ulong>? Histogram { get; private set; } =
            (flags & CollectionFlags.Distribution) != 0 ? [] : null;
        private string? histogramIssue = (flags & CollectionFlags.Distribution) == 0 ?
            "Joint returns were not collected." : null;
        private string? signsIssue;
        private string? actionsIssue = (flags & CollectionFlags.Actions) == 0 ?
            "Action counters were not collected." : null;
        private OutcomeSigns signs = new(0, 0, 0);
        private ActionTotals actions = new(0, 0, 0, 0, 0, 0);

        public void AddCounters(ResultRow row, BigInteger x, BigInteger y)
        {
            AddCounters(row.Key.Activity, row.Rounds, row.Extras, x, y);
        }

        public void AddCounters(int activity, ulong rounds, Counters? extras, BigInteger x, BigInteger y)
        {
            if (signsIssue == null)
            {
                if (x.IsZero && y.IsZero)
                    signs = signs with { Zero = checked(signs.Zero + rounds) };
                else if ((flags & CollectionFlags.Signs) == 0 || extras == null)
                    signsIssue = "Winning, losing and zero-return frequencies need joint returns or equal-unit sign counters.";
                else if (activity == 2 && x != y)
                    signsIssue = "Equal-unit sign counters cannot price unequal wagers on two spots.";
                else
                {
                    var e = extras.Value;
                    if (checked(e.Negative + e.Zero + e.Positive) != rounds)
                        signsIssue = "Sign counts do not cover the saved played rounds.";
                    else
                        signs = new(checked(signs.Negative + e.Negative), checked(signs.Zero + e.Zero),
                            checked(signs.Positive + e.Positive));
                }
            }
            if (actionsIssue != null)
                return;
            if (extras is not Counters action)
                actionsIssue = "Action counts do not cover the saved played rounds.";
            else
                actions = new(checked(actions.Hit + action.Hit), checked(actions.Stand + action.Stand),
                    checked(actions.Double + action.Double), checked(actions.Split + action.Split),
                    checked(actions.Surrender + action.Surrender), checked(actions.Insurance + action.Insurance));
        }

        public void AddHistogram(JointReturn[] observations, Dictionary<Bucket, ulong> remaining,
            RampPlan plan, Coverage coverage, CancellationToken token)
        {
            foreach (var row in observations)
            {
                token.ThrowIfCancellationRequested();
                ulong expected = remaining.GetValueOrDefault(row.Key);
                if (row.Frequency == 0 || row.Frequency > expected || (row.Key.Activity == 1 && row.Y != 0))
                {
                    histogramIssue = "Joint-return frequencies do not match the saved played rounds.";
                    break;
                }
                if (!plan.TryPrices(row.Key, coverage.HistogramCountWidth, coverage.HistogramDepthFactor,
                    out var price))
                {
                    histogramIssue = "The wager changes inside a saved joint-return band.";
                    break;
                }
                remaining[row.Key] = expected - row.Frequency;
                AddReturn(price.X * row.X + price.Y * row.Y, row.Frequency);
            }
            if (histogramIssue == null && remaining.Values.Any(n => n != 0))
                histogramIssue = "Joint-return frequencies do not cover the saved played rounds.";
            if (histogramIssue != null)
                Histogram = null;
        }

        public void UseHistogramSigns(OutcomeSigns value)
        {
            signs = value;
            signsIssue = null;
        }

        public void OmitHistogram(string reason)
        {
            histogramIssue = reason;
            Histogram = null;
        }

        public void AddReturn(BigInteger value, ulong count)
        {
            var histogram = Histogram!;
            if (!histogram.TryGetValue(value, out ulong frequency) && histogram.Count == histogramLimit)
                throw new InvalidOperationException($"The priced histogram exceeds {histogramLimit:N0} distinct returns.");
            histogram[value] = checked(frequency + count);
        }

        public PriceResult Apply(PriceResult result, Totals total, Basis basis, bool storedHigher,
            CancellationToken token)
        {
            HigherPrice? higher = null;
            ReturnFrequency[]? returns = null;
            if (Histogram != null)
            {
                ulong negative = 0, zero = 0, positive = 0;
                BigInteger third = 0, fourth = 0;
                var scale = basis.HistogramScale;
                returns = new ReturnFrequency[Histogram.Count];
                int index = 0;
                foreach (var (value, frequency) in Histogram)
                {
                    token.ThrowIfCancellationRequested();
                    returns[index++] = new(value, scale, frequency);
                    if (value.Sign < 0)
                        negative = checked(negative + frequency);
                    else if (value.Sign == 0)
                        zero = checked(zero + frequency);
                    else
                        positive = checked(positive + frequency);
                    if (!storedHigher)
                    {
                        var square = value * value;
                        third += square * value * frequency;
                        fourth += square * square * frequency;
                    }
                }
                signs = new(negative, zero, positive);
                signsIssue = null;
                if (!storedHigher && total.Opportunities != 0)
                    higher = new(Ratio(third, BigInteger.Pow(scale, 3) * total.Opportunities),
                        Ratio(fourth, BigInteger.Pow(scale, 4) * total.Opportunities));
            }
            if (storedHigher && total.Opportunities != 0)
                higher = new(Ratio(total.Third, basis.Money(3) * total.Opportunities),
                    Ratio(total.Fourth, basis.Money(4) * total.Opportunities));
            return result with
            {
                Higher = higher,
                HigherUnavailableReason = higher != null ? null : total.Opportunities == 0 ?
                    "There are no covered opportunities." : "Higher moments or a compatible joint histogram are required.",
                Signs = signsIssue == null ? signs : null, SignsUnavailableReason = signsIssue,
                Histogram = returns == null ? null : Array.AsReadOnly(returns),
                HistogramUnavailableReason = histogramIssue,
                Actions = actionsIssue == null ? actions : null, ActionsUnavailableReason = actionsIssue
            };
        }
    }

    private readonly record struct Totals(ulong Opportunities, ulong DealerRounds, ulong Played,
        ulong Hands, ulong SplitHands, BigInteger P = default, BigInteger Q = default,
        BigInteger I = default, BigInteger Third = default, BigInteger Fourth = default,
        BigInteger HandSquares = default)
    {
        public static Totals operator +(Totals a, Totals b)
            => new(checked(a.Opportunities + b.Opportunities), checked(a.DealerRounds + b.DealerRounds),
                checked(a.Played + b.Played), checked(a.Hands + b.Hands), checked(a.SplitHands + b.SplitHands),
                a.P + b.P, a.Q + b.Q, a.I + b.I, a.Third + b.Third, a.Fourth + b.Fourth,
                a.HandSquares + b.HandSquares);

        public static Totals operator -(Totals a, Totals b)
            => new(checked(a.Opportunities - b.Opportunities), checked(a.DealerRounds - b.DealerRounds),
                checked(a.Played - b.Played), checked(a.Hands - b.Hands), checked(a.SplitHands - b.SplitHands),
                a.P - b.P, a.Q - b.Q, a.I - b.I, a.Third - b.Third, a.Fourth - b.Fourth,
                a.HandSquares - b.HandSquares);
    }

    private readonly record struct Basis(long Scale, string Precision)
    {
        public bool Legacy => Precision == "normalizedBinary64";
        public BigInteger First => Legacy ? BinaryScale : Scale;
        public BigInteger Second => Legacy ? BinaryScale : (BigInteger)Scale * Scale;
        public BigInteger Money(int order) => Legacy ? BinaryScale * BigInteger.Pow(100, order) :
            BigInteger.Pow((BigInteger)100 * Scale, order);
        public BigInteger HistogramScale => (BigInteger)Scale * 100;
    }

    private sealed record Evaluation(PriceResult Result, Totals Total, Basis Basis,
        Dictionary<ulong, Totals> Groups, string? GroupIssue);
}
