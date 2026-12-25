using System.Numerics;

namespace Blackjack.Application;

public static partial class Pricing
{
    /// <summary>Validated depth-independent pricing data for one archived player.</summary>
    public sealed class CompactSample
    {
        private const int JointEntryLimit = 262_144;
        private readonly RunHeader header;
        private readonly PlayerSchema player;
        private readonly Group[] groups;
        private readonly JointReturn[] singleSpotJoint;
        private readonly bool jointOmitted;

        private CompactSample(RunHeader header, PlayerSchema player, Group[] groups, JointReturn[] singleSpotJoint,
            bool jointOmitted)
        {
            this.header = header;
            this.player = player;
            this.groups = groups;
            this.singleSpotJoint = singleSpotJoint;
            this.jointOmitted = jointOmitted;
        }

        public Guid RunId => header.RunId;
        public Guid PlayerId => player.PlayerId;

        /// <summary>Streams and validates the selected player's complete archive data.</summary>
        public static Task<CompactSample> LoadAsync(RunRepository repository, Guid runId, Guid playerId,
            CancellationToken cancellationToken = default) =>
            repository.VisitAsync(runId, playerId, null, (summary, batches) =>
                Load(summary, batches, playerId, cancellationToken), cancellationToken);

        private static CompactSample Load(RunSummary summary, IEnumerable<StoredPlayer> batches,
            Guid playerId, CancellationToken token)
        {
            var player = summary.Run.Players.Single(p => p.PlayerId == playerId);
            int columns = (player.Coverage.Flags & CollectionFlags.Higher) != 0 ? 14 : 5;
            var groups = new List<Group>();
            var rows = new Dictionary<Bucket, Row>();
            var joint = new Dictionary<JointKey, ulong>();
            var singleSpotSigns = new Dictionary<Bucket, OutcomeSigns>();
            BigInteger shoes = 0;
            ulong? group = null;
            int jointEntries = 0;
            bool omit = false;
            void FinishGroup()
            {
                if (group is ulong id)
                    groups.Add(new(id, shoes, rows.Values.ToArray(),
                        player.TwoSpots ? CopyJoint(joint) : [],
                        singleSpotSigns.ToArray()));
                shoes = 0;
                rows.Clear();
                if (player.TwoSpots)
                    joint.Clear();
                singleSpotSigns.Clear();
            }

            // The reader checks schemas, counters, batch totals and histogram reconciliation
            // before yielding each batch. Exhaust it before publishing the summary.
            foreach (var batch in batches)
            {
                token.ThrowIfCancellationRequested();
                var identity = summary.Replay[checked((int)batch.Batch)].Identity;
                if (group != identity.Group)
                    FinishGroup();
                group = identity.Group;
                shoes += identity.Shoes;
                for (int i = 0; i < batch.Data.Rows.Length; i++)
                {
                    if ((i & 1023) == 0)
                        token.ThrowIfCancellationRequested();
                    var source = batch.Data.Rows[i];
                    var key = source.Key with { Depth = 0 };
                    if (!rows.TryGetValue(key, out var row))
                        rows.Add(key, row = new(key, Played(key) ? columns : 0));
                    row.Add(batch, i, source);
                }

                foreach (var observation in batch.Data.Histogram)
                {
                    token.ThrowIfCancellationRequested();
                    var bucket = observation.Key with { Depth = 0 };
                    if (!player.TwoSpots)
                    {
                        var signs = singleSpotSigns.GetValueOrDefault(bucket) ?? new(0, 0, 0);
                        singleSpotSigns[bucket] = observation.X switch
                        {
                            < 0 => signs with { Negative = checked(signs.Negative + observation.Frequency) },
                            > 0 => signs with { Positive = checked(signs.Positive + observation.Frequency) },
                            _ => signs with { Zero = checked(signs.Zero + observation.Frequency) }
                        };
                    }
                    if (omit)
                        continue;
                    var key = new JointKey(bucket, observation.X, observation.Y);
                    if (!joint.TryGetValue(key, out ulong count) && ++jointEntries > JointEntryLimit)
                    {
                        omit = true;
                        joint.Clear();
                        for (int i = 0; i < groups.Count; i++)
                            groups[i] = groups[i] with { Joint = [] };
                        continue;
                    }
                    joint[key] = checked(count + observation.Frequency);
                }
            }
            FinishGroup();
            token.ThrowIfCancellationRequested();
            return new(summary.Run, player, groups.ToArray(), player.TwoSpots ? [] : CopyJoint(joint), omit);
        }

        private static JointReturn[] CopyJoint(Dictionary<JointKey, ulong> joint) =>
            joint.Select(pair => new JointReturn(pair.Key.Bucket, pair.Key.X, pair.Key.Y, pair.Value)).ToArray();

        /// <summary>Prices a ramp without depth bands. The sample can be reused concurrently.</summary>
        public PriceResult Evaluate(BetRamp ramp, double handsPerHour = 100,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!double.IsFinite(handsPerHour) || handsPerHour < 0)
                throw new ArgumentOutOfRangeException(nameof(handsPerHour));
            var template = new PriceResult
            {
                RunId = RunId, PlayerId = PlayerId, SampleId = header.SampleId, HandsPerHour = handsPerHour
            };
            if (ramp.Depth is { Length: > 0 })
                return template with { UnavailableReason = "Depth-dependent wagers require pricing from the saved archive." };
            var (prepared, issue) = Prepare(player, ramp);
            if (issue != null)
                return template with { UnavailableReason = issue };
            var plan = prepared!;
            var coverage = player.Coverage;
            bool higher = (coverage.Flags & CollectionFlags.Higher) != 0;
            var optional = new OptionalStats(coverage.Flags, ArchiveHistogramEntries);
            if (jointOmitted)
                optional.OmitHistogram("Joint returns exceed the compact pricing limit. Price from the saved archive.");
            var priced = new List<(PricedGroup Group, ulong HistogramPositive)>(groups.Length);

            var histogramPrices = new Dictionary<Bucket, (BigInteger X, BigInteger Y)>();
            bool TryHistogramPrice(Bucket key, out (BigInteger X, BigInteger Y) price)
            {
                if (histogramPrices.TryGetValue(key, out price))
                    return true;
                if (!plan.TryPrices(key, coverage.HistogramCountWidth, coverage.HistogramDepthFactor, out price))
                {
                    optional.OmitHistogram("The wager changes inside a saved joint-return band.");
                    return false;
                }
                histogramPrices.Add(key, price);
                return true;
            }

            bool singleSpotCompatible = !player.TwoSpots &&
                (coverage.Flags & CollectionFlags.Distribution) != 0;
            ulong negative = 0, zero = 0, positiveSigns = 0;
            foreach (var observation in singleSpotJoint)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryHistogramPrice(observation.Key, out var price))
                {
                    singleSpotCompatible = false;
                    break;
                }
                optional.AddReturn(price.X * observation.X, observation.Frequency);
            }

            IEnumerable<PricedGroup> Price()
            {
                foreach (var group in groups)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Totals total = default;
                    var counts = new Totals[Cells + 1];
                    ulong positive = 0, histogramPositive = 0;
                    foreach (var row in group.Rows)
                    {
                        bool played = Played(row.Key);
                        var (x, y) = played ? plan.Prices(row.Key, 1, 1) : default;
                        var part = PriceMoments(row.Counts, higher, x, y, null, null, row.Moments);
                        total += part;
                        counts[plan.CountCell(row.Key.Count)] += part;
                        if (played)
                        {
                            optional.AddCounters(row.Key.Activity, row.Counts.Played, row.Extras, x, y);
                            if (!x.IsZero || !y.IsZero)
                                positive = checked(positive + (row.Extras?.Positive ?? 0));
                        }
                    }
                    if (singleSpotCompatible)
                        foreach (var (key, signs) in group.SingleSpotSigns)
                        {
                            if (!TryHistogramPrice(key, out var price))
                            {
                                singleSpotCompatible = false;
                                break;
                            }
                            if (price.X.IsZero)
                                zero = checked(zero + signs.Played);
                            else
                            {
                                negative = checked(negative + signs.Negative);
                                zero = checked(zero + signs.Zero);
                                histogramPositive = checked(histogramPositive + signs.Positive);
                            }
                        }
                    positiveSigns = checked(positiveSigns + histogramPositive);

                    if (optional.Histogram != null)
                        foreach (var observation in group.Joint)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!TryHistogramPrice(observation.Key, out var price))
                                break;
                            BigInteger value = price.X * observation.X + price.Y * observation.Y;
                            optional.AddReturn(value, observation.Frequency);
                            if (value.Sign > 0)
                                histogramPositive = checked(histogramPositive + observation.Frequency);
                        }
                    var result = new PricedGroup(group.Id, group.Shoes, total, counts, positive);
                    priced.Add((result, histogramPositive));
                    yield return result;
                }
                if (singleSpotCompatible && jointOmitted)
                    optional.UseHistogramSigns(new(negative, zero, positiveSigns));
            }

            return Finish(header, player, plan, template, new(header.Scale, player.Precision), higher,
                optional, true, false, Price, fromHistogram => priced.Select(entry => fromHistogram == true || singleSpotCompatible
                    ? entry.Group with { Positive = entry.HistogramPositive } : entry.Group),
                cancellationToken).Result;
        }

        private sealed record Group(ulong Id, BigInteger Shoes, Row[] Rows, JointReturn[] Joint,
            KeyValuePair<Bucket, OutcomeSigns>[] SingleSpotSigns);
        private readonly record struct JointKey(Bucket Bucket, long X, long Y);

        private sealed class Row(Bucket key, int columns)
        {
            public Bucket Key { get; } = key;
            public BigInteger[] Moments { get; } = new BigInteger[columns];
            public Totals Counts { get; private set; }
            public Counters? Extras { get; private set; }

            public void Add(StoredPlayer batch, int index, ResultRow row)
            {
                Counts += new Totals(row.Rounds, Key.Activity == 4 ? 0 : row.Rounds,
                    Played(Key) ? row.Rounds : 0, row.OriginalHands, row.SplitHands);
                for (int i = 0; i < Moments.Length; i++)
                    Moments[i] += Moment(batch, index, i);
                if (row.Extras is Counters b)
                {
                    var a = Extras.GetValueOrDefault();
                    Extras = new(checked(a.Negative + b.Negative), checked(a.Zero + b.Zero),
                        checked(a.Positive + b.Positive), checked(a.Hit + b.Hit),
                        checked(a.Stand + b.Stand), checked(a.Double + b.Double),
                        checked(a.Split + b.Split), checked(a.Surrender + b.Surrender),
                        checked(a.Insurance + b.Insurance));
                }
            }
        }
    }
}
