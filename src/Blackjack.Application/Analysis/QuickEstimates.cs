namespace Blackjack.Application;

/// <summary>
/// Back-counting plays from EnterAt upward and stops at LeaveAt or below (by default one count
/// below EnterAt). TwoSpots plays two equal spots every round. Counts are the wager ramp's buckets.
/// SpotCovariance is the covariance of two spots' returns in squared units, used only by TwoSpots.
/// </summary>
public sealed record QuickEstimateRequest(int? EnterAt = null, int? LeaveAt = null, bool TwoSpots = false,
    int? SecondSpotAt = null, double SpotCovariance = .5);

/// <summary>An approximation from another run. It is a separate type so that it cannot be saved or pinned as a result.</summary>
public sealed record QuickEstimate(string Label, Guid SourceRunId, Guid SourcePlayerId, IReadOnlyList<string> Assumptions)
{
    public string? UnavailableReason { get; init; }
    /// <summary>Per opportunity, counting rounds that are only watched.</summary>
    public double? Mean { get; init; }
    public double? Variance { get; init; }
    public double? Edge { get; init; }
    public double? PlayedFraction { get; init; }
    public double OpportunitiesPerHour { get; init; }
    public double? Hourly => Mean * OpportunitiesPerHour;
    public double? ComparativeScore => Variance > 0 ? 1e6 * Mean * Mean / Variance : null;
    /// <summary>The game to simulate for a real answer, when the source can be converted to one.</summary>
    public SimulationConfig? DirectSimulation { get; init; }
}

public static class QuickEstimates
{
    private const int Tail = 20; // BetRamp's outer cells hold every count beyond them.

    public static QuickEstimate Evaluate(SavedRun run, Guid playerId, BetRamp ramp, QuickEstimateRequest request,
        double opportunitiesPerHour = 100) =>
        Evaluate(run.Summary.Run, Pricing.Evaluate(run, playerId, ramp), request, opportunitiesPerHour);

    /// <summary>Uses a price already computed from the given run.</summary>
    public static QuickEstimate Evaluate(RunHeader run, PriceResult price, QuickEstimateRequest request,
        double opportunitiesPerHour = 100)
    {
        if (price.RunId != run.RunId) throw new ArgumentException("The price belongs to another run.", nameof(price));
        if (!double.IsFinite(opportunitiesPerHour) || opportunitiesPerHour < 0)
            throw new ArgumentOutOfRangeException(nameof(opportunitiesPerHour));
        var schema = run.Players.SingleOrDefault(p => p.PlayerId == price.PlayerId);
        var source = schema == null ? null : run.Config.Players[schema.Coverage.Player];
        var result = new QuickEstimate(request.TwoSpots ? "Estimate: two spots every round" : "Estimate: back-counting",
            run.RunId, price.PlayerId, Assumptions(request))
        {
            OpportunitiesPerHour = opportunitiesPerHour,
            DirectSimulation = source == null ? null : Direct(run.Config, schema!.Coverage.Player, source, request)
        };
        if (Refusal(schema, source, price, request) is { } reason) return result with { UnavailableReason = reason };

        double absent = request.TwoSpots ? 0 : AbsentRounds(run.Config, schema!.Coverage.Player);
        double profit = 0, squares = 0, stake = 0, played = 0, total = 0;
        foreach (var cell in price.Counts)
        {
            var part = cell.Metrics;
            if (part.Opportunities == 0) continue;
            if (part.UnavailableReason != null || (cell.Count == null && !request.TwoSpots))
                return result with { UnavailableReason = part.UnavailableReason ?? "Some rounds have no single count." };
            double n = part.Opportunities, second = n * (part.Variance + part.Mean * part.Mean);
            if (request.TwoSpots)
            {
                double bet = part.InitialStake / n;
                profit += 2 * part.Profit;
                squares += 2 * second + 2 * n * (request.SpotCovariance * bet * bet + part.Mean * part.Mean);
                stake += 2 * part.InitialStake;
                played += n;
                total += n;
                continue;
            }
            double share = Share(cell.Count!.Value, request.EnterAt!.Value, request.LeaveAt ?? request.EnterAt.Value - 1);
            profit += share * part.Profit;
            squares += share * second;
            stake += share * part.InitialStake;
            played += share * n;
            total += share * n + (1 - share) * n * absent;
        }
        double mean = profit / total, variance = squares / total - mean * mean;
        if (!double.IsFinite(mean) || !double.IsFinite(variance) || variance < 0)
            return result with { UnavailableReason = "The estimate is outside the supported numeric range." };
        return result with
        {
            Mean = mean, Variance = variance, Edge = stake > 0 ? profit / stake : null, PlayedFraction = played / total
        };
    }

    // A round without this player uses fewer cards, so more of them fit in the same part of the shoe.
    // Count the dealer as one hand. Someone else must be playing for the shoe to continue.
    private static double AbsentRounds(SimulationConfig config, int index)
    {
        double others = 1 + Math.Max(1, config.Seats.Count(seat => seat.Player != index &&
            (seat.Slot == 1 || config.Players[seat.Player].SecondAt == int.MinValue)));
        return (others + 1) / others;
    }

    // Between the two thresholds the player is present only if the entry count was reached more
    // recently than the exit count. For a driftless walk that chance rises linearly between them.
    private static double Share(int count, int enter, int leave) =>
        count >= enter ? 1 : count <= leave ? 0 : (double)(count - leave) / (enter - leave);

    private static string? Refusal(PlayerSchema? schema, PlayerConfig? source, PriceResult price, QuickEstimateRequest request)
    {
        if (price.UnavailableReason != null) return price.UnavailableReason;
        if (request.SecondSpotAt != null)
            return "Switching to a second spot during a shoe cannot be estimated. Run a direct simulation.";
        if (request.TwoSpots && (request.EnterAt != null || request.LeaveAt != null))
            return "Back-counting and two-spot estimates cannot be combined. Run a direct simulation.";
        if (!request.TwoSpots && request.EnterAt == null) return "Choose an entry count or two spots.";
        if (source is not { InitiallyPlaying: true, LeaveAt: int.MinValue, SecondAt: null, Participation: null } ||
            price.Played != price.Opportunities || price.Hands != price.Played)
            return "Estimates need a run where this player plays one spot every round. Run a direct simulation.";
        if (request.TwoSpots)
            return double.IsFinite(request.SpotCovariance) ? null : "The spot covariance must be a finite number.";
        if (schema!.Coverage.Signal == CountKey.None) return "The saved run has no counts for this player.";
        int enter = request.EnterAt!.Value;
        if (enter is <= -Tail or > Tail || request.LeaveAt < -Tail)
            return $"Entry must be from {1 - Tail} to {Tail} and exit at least {-Tail}.";
        return request.LeaveAt >= enter ? "The exit count must be below the entry count." : null;
    }

    private static string[] Assumptions(QuickEstimateRequest request) => request.TwoSpots
        ? ["Each spot earns what one spot earned at the same count, with the same wager on both.",
            FormattableString.Invariant($"The two spots' results have covariance {request.SpotCovariance} squared units."),
            "Using more cards per round does not change how often each count occurs."]
        : ["Cards come out at the same counts as in the source run. Every hand, including the dealer's, uses the same number of cards.",
            "Between the exit and entry counts, the share of rounds played rises evenly. Each shoe starts out of play, so this overstates time in play, more so when the two counts are far apart.",
            "Thresholds use the wager ramp's count buckets."];

    private static SimulationConfig? Direct(SimulationConfig config, int index, PlayerConfig source, QuickEstimateRequest request)
    {
        // Text policies cannot be merged with threshold fields without changing their meaning.
        if (source.Participation != null) return null;
        var player = source;
        var players = config.Players.ToList();
        var seats = config.Seats.ToList();
        if (request.EnterAt is int enter)
        {
            player = player with { InitiallyPlaying = false, EnterAt = enter,
                LeaveAt = request.LeaveAt ?? Math.Max(enter, int.MinValue + 1) - 1 };
            if (players.Count == 1)
            {
                // Someone must keep the table going while this player watches.
                players.Add(new(Counting: false));
                seats.Add(new(1, 1));
            }
        }
        if (request.TwoSpots || request.SecondSpotAt != null)
        {
            player = player with { SecondAt = request.SecondSpotAt ?? int.MinValue };
            if (!seats.Contains(new Seat(index, 2))) seats.Add(new(index, 2));
        }
        players[index] = player;
        return config with { Players = players.AsReadOnly(), Seats = seats.AsReadOnly() };
    }
}
