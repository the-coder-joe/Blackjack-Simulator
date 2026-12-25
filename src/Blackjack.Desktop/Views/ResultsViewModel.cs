using System.Collections.Immutable;
using Blackjack.Application;

namespace Blackjack.Desktop.Views;

// There is one spot and one all-depth band in this editor. Never assign combined profit to X.
internal sealed record ResultsCell(int Count, decimal Wager, bool Locked, double? Contribution)
{
    public int? MinimumCount => Count == -20 ? null : Count;
    public int? MaximumCount => Count == 20 ? null : Count;
    public int MinimumDepth => 0;
    public int Spot => 1;
}

internal sealed record ResultsDisplay
{
    readonly RunHeader header;
    readonly AnalysisInputs inputs;
    readonly ImmutableList<string>? playerNames;

    public int Revision { get; }
    public RunHeader Header => header with { Players = header.Players.ToArray() };
    public IReadOnlyList<Guid> Additional { get; }
    public Guid PlayerId => inputs.PlayerId;
    public double Bankroll => inputs.Bankroll;
    public AnalysisInputs Inputs => inputs.Snapshot();
    public PriceResult Price { get; }
    public CalculatorResult Calculators { get; }
    public TableBetLimits BetLimits { get; }
    public string? RampIssue { get; }
    public IReadOnlyList<ResultsCell> Cells { get; }
    public int Horizon { get; private init; }
    public ProjectionSeries? Projection { get; private init; }

    public ResultsDisplay(int revision, RunHeader source, AnalysisInputs frozen, Guid[] additional,
        bool[] locks, SavedRunAnalysis analysis, int horizon, ResultsDisplay? prior, TableBetLimits betLimits,
        ImmutableList<string>? playerNames)
    {
        Revision = revision;
        var config = source.Config;
        header = source with
        {
            Players = source.Players.ToArray(),
            Config = config with
            {
                Players = Array.AsReadOnly(config.Players.ToArray()),
                Seats = Array.AsReadOnly(config.Seats.ToArray()),
                Coverage = Array.AsReadOnly(config.Coverage.ToArray())
            }
        };
        inputs = frozen;
        this.playerNames = playerNames;
        Additional = Array.AsReadOnly(additional);
        Price = analysis.Price;
        Calculators = analysis.Calculators;
        BetLimits = betLimits;
        Horizon = horizon;
        Projection = prior?.Horizon == horizon && ReferenceEquals(prior.Price, Price)
            ? prior.Projection : Project(horizon);

        var player = header.Players.Single(p => p.PlayerId == PlayerId);
        RampIssue = player.TwoSpots ? "You can't edit bets for a player with two spots yet." :
            inputs.Ramp.Depth.Length != 0 ? "You can't edit bets by shoe depth yet." :
            Price.Hands == 0 ? "No hands were recorded for this player." :
            !config.Players[player.Coverage.Player].Counting || player.Coverage.Signal == CountKey.None
                ? "You can't edit bets for a player without a count yet." :
            Price.Counts.Count != 41 || Price.Counts.Any(c => c.Count == null || c.HandFrequency == null)
                ? "This result doesn't have enough count detail to edit bets." : null;
        var cells = new ResultsCell[41];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new(i - 20, inputs.Ramp.X[i], locks[i], null);
        if (RampIssue == null)
        {
            // The denominator is every original hand in the sample, including the other counts.
            foreach (var bucket in Price.Counts)
            {
                int index = bucket.Count!.Value + 20;
                double amount = bucket.Metrics.Profit * Price.HandsPerHour / Price.Hands;
                if (double.IsFinite(amount)) cells[index] = cells[index] with { Contribution = amount };
            }
        }
        Cells = Array.AsReadOnly(cells);
    }

    ProjectionSeries? Project(int hours)
    {
        // A finite pace can still overflow at a longer horizon. Keep the other metrics available.
        try { return Projections.Create(Price, hours); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public string ProjectionStatus => Projection != null ? "" :
        Price.HourlyUnavailableReason ?? "These figures are too large to project. Try fewer hours.";

    public ResultsDisplay WithHorizon(int hours) => this with { Horizon = hours, Projection = Project(hours) };

    public string PlayerName(int index) =>
        playerNames != null && index >= 0 && index < playerNames.Count && !string.IsNullOrWhiteSpace(playerNames[index])
            ? playerNames[index] : $"Player {index + 1}";
}

/// <summary>One opened result. A new instance means the next price cannot reuse the last one.</summary>
internal sealed class ResultsSample(RunHeader header,
    Func<AnalysisInputs, CancellationToken, Task<SavedRunAnalysis>> evaluate, TableBetLimits betLimits = default,
    ImmutableList<string>? playerNames = null)
{
    public ResultsSample(RunHeader header, Pricing.CompactSample sample, TableBetLimits betLimits = default,
        ImmutableList<string>? playerNames = null)
        : this(header, (inputs, token) => SavedRunAnalysis.EvaluateAsync(sample, inputs, token), betLimits, playerNames) { }

    public RunHeader Header => header;
    public TableBetLimits BetLimits => betLimits;
    public ImmutableList<string>? PlayerNames => playerNames;
    public Task<SavedRunAnalysis> EvaluateAsync(AnalysisInputs inputs, CancellationToken token) => evaluate(inputs, token);
}

/// <summary>
/// Dispatcher-owned state. No repository or simulation service is needed to edit an opened sample.
/// The host validates the applied game and forwards the same accepted price to the detailed tools.
/// </summary>
internal sealed class ResultsViewModel
{
    public const int BankrollKey = 41, PaceKey = 42;
    readonly Dictionary<int, string> drafts = [];
    readonly Dictionary<int, string> errors = [];
    int? latestError;
    WeakReference<ResultsSample>? accepted;

    public event Action? Changed;
    public int Revision { get; private set; }
    public int EvaluationCount { get; private set; }
    public int PricingCount { get; private set; }
    public int Horizon { get; private set; } = 100;
    public ResultsDisplay? Display { get; private set; }
    public bool Ready { get; private set; }
    public string Status { get; private set; } = "Open a saved result to begin.";

    public bool HasDrafts => drafts.Count > 0;
    public string? GetDraft(int key) => drafts.GetValueOrDefault(key);
    /// <summary>Entries still to be used. A rejected one waits until it is typed in again.</summary>
    public IReadOnlyList<int> PendingKeys => drafts.Keys.Where(key => !errors.ContainsKey(key)).ToArray();
    /// <summary>Why a finished entry was not used. The figures keep the last value that was.</summary>
    public string? GetError(int key) => errors.GetValueOrDefault(key);
    /// <summary>The last rejection, until another edit takes effect.</summary>
    public string? LatestError => latestError is int key ? GetError(key) : null;
    public void Reject(int key, string message) { errors[key] = message; latestError = key; }
    public void PassError() => latestError = null;
    public void ClearDraft(int key) { drafts.Remove(key); errors.Remove(key); }
    public void ClearDrafts() { drafts.Clear(); errors.Clear(); }

    public void StageDraft(int key, string text)
    {
        drafts[key] = text;
        errors.Remove(key);
        Invalidate(Status);
    }

    public void Invalidate(string reason)
    {
        Revision++;
        Ready = false;
        Status = reason;
        Changed?.Invoke();
    }

    public void SetHorizon(int hours)
    {
        if (hours is not (10 or 50 or 100 or 500)) throw new ArgumentOutOfRangeException(nameof(hours));
        if (hours == Horizon) return;
        // Independent of the calculator deadline and any pending price.
        Display = Display?.WithHorizon(hours);
        Horizon = hours;
        if (Ready) Status = Display!.ProjectionStatus;
        Changed?.Invoke();
    }

    public async Task<SavedRunAnalysis> EvaluateAsync(ResultsSample sample, AnalysisInputs inputs,
        IReadOnlyList<Guid> additional, IReadOnlyList<bool> locks, CancellationToken token,
        Func<Task>? replyGate = null)
    {
        var frozen = inputs.Snapshot();
        var members = additional.ToArray();
        var locked = locks.ToArray();
        int request = ++Revision;
        if (Ready)
        {
            Ready = false;
            Changed?.Invoke();
        }
        try
        {
            token.ThrowIfCancellationRequested();
            SavedRunAnalysis result;
            if (Display is { } prior && accepted != null && accepted.TryGetTarget(out var last) &&
                ReferenceEquals(last, sample) && prior.Additional.SequenceEqual(members) &&
                prior.Inputs is { } previous && previous.SameWagers(frozen))
            {
                result = new(prior.Price, prior.Calculators);
                if (previous with { Ramp = frozen.Ramp } != frozen)
                {
                    EvaluationCount++;
                    result = await result.RecalculateAsync(frozen.HandsPerHour, frozen.Bankroll, frozen.Hours,
                        frozen.Goal, frozen.TargetRisk, frozen.Options, token);
                }
            }
            else
            {
                EvaluationCount++;
                PricingCount++;
                result = await sample.EvaluateAsync(frozen, token);
            }
            if (replyGate != null) await replyGate();
            token.ThrowIfCancellationRequested();
            if (request != Revision) throw new OperationCanceledException();
            var price = result.Price;
            if (price.UnavailableReason is { } issue) throw new InvalidOperationException(issue);
            if (price.RunId != sample.Header.RunId || price.SampleId != sample.Header.SampleId ||
                price.PlayerId != frozen.PlayerId || price.HandsPerHour != frozen.HandsPerHour)
                throw new InvalidOperationException("These figures belong to a different result. Open the result again.");

            Display = new(request, sample.Header, frozen, members, locked, result, Horizon, Display, sample.BetLimits,
                sample.PlayerNames);
            accepted = new(sample);
            Ready = true;
            Status = Display.ProjectionStatus;
            Changed?.Invoke();
            return result;
        }
        catch (Exception ex) when (request == Revision)
        {
            Invalidate(ex.Message);
            throw;
        }
    }
}
