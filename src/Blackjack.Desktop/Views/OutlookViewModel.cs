using Blackjack.Application;

namespace Blackjack.Desktop.Views;

// There is one spot and one all-depth band in this editor. Never assign combined profit to X.
internal sealed record OutlookCell(int Count, decimal Wager, bool Locked, double? Contribution)
{
    public int? MinimumCount => Count == -20 ? null : Count;
    public int? MaximumCount => Count == 20 ? null : Count;
    public int MinimumDepth => 0;
    public int Spot => 1;
}

internal sealed record OutlookDisplay
{
    readonly RunHeader header;
    readonly AnalysisInputs inputs;

    public int Revision { get; }
    public RunHeader Header => header with { Players = header.Players.ToArray() };
    public IReadOnlyList<Guid> Additional { get; }
    public Guid PlayerId => inputs.PlayerId;
    public double Bankroll => inputs.Bankroll;
    public AnalysisInputs Inputs => inputs.Snapshot();
    public PriceResult Price { get; }
    public CalculatorResult Calculators { get; }
    public string? RampIssue { get; }
    public IReadOnlyList<OutlookCell> Cells { get; }
    public int Horizon { get; private init; }
    public ProjectionSeries? Projection { get; private init; }

    public OutlookDisplay(int revision, RunHeader source, AnalysisInputs frozen, Guid[] additional,
        bool[] locks, SavedRunAnalysis analysis, int horizon, OutlookDisplay? prior)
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
        Additional = Array.AsReadOnly(additional);
        Price = analysis.Price;
        Calculators = analysis.Calculators;
        Horizon = horizon;
        Projection = prior?.Horizon == horizon && ReferenceEquals(prior.Price, Price)
            ? prior.Projection : Project(horizon);

        var player = header.Players.Single(p => p.PlayerId == PlayerId);
        RampIssue = player.TwoSpots ? "Editing wagers for two spots is not available in Outlook yet." :
            inputs.Ramp.Depth.Length != 0 ? "Editing wagers by depth is not available in Outlook yet." :
            Price.Hands == 0 ? "No original hands were recorded for this player." :
            !config.Players[player.Coverage.Player].Counting || player.Coverage.Signal == CountKey.None
                ? "Wager editing for a player without count data is not available in Outlook yet." :
            Price.Counts.Count != 41 || Price.Counts.Any(c => c.Count == null || c.HandFrequency == null)
                ? "This sample cannot separate every count, so the wager ramp is unavailable." : null;
        var cells = new OutlookCell[41];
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
        Price.HourlyUnavailableReason ?? "The projection exceeds the supported range. Try fewer hours.";

    public OutlookDisplay WithHorizon(int hours) => this with { Horizon = hours, Projection = Project(hours) };
}

/// <summary>One opened result. A new instance means the next price cannot reuse the last one.</summary>
internal sealed class OutlookSample(RunHeader header,
    Func<AnalysisInputs, CancellationToken, Task<SavedRunAnalysis>> evaluate)
{
    public OutlookSample(RunHeader header, Pricing.CompactSample sample)
        : this(header, (inputs, token) => SavedRunAnalysis.EvaluateAsync(sample, inputs, token)) { }

    public RunHeader Header => header;
    public Task<SavedRunAnalysis> EvaluateAsync(AnalysisInputs inputs, CancellationToken token) => evaluate(inputs, token);
}

/// <summary>
/// Dispatcher-owned state. No repository or simulation service is needed to edit an opened sample.
/// The host validates the applied game and forwards the same accepted price to the detailed tools.
/// </summary>
internal sealed class OutlookViewModel
{
    public const int BankrollKey = 41, PaceKey = 42;
    readonly Dictionary<int, string> drafts = [];
    WeakReference<OutlookSample>? accepted;

    public event Action? Changed;
    public int Revision { get; private set; }
    public int EvaluationCount { get; private set; }
    public int PricingCount { get; private set; }
    public int Horizon { get; private set; } = 100;
    public OutlookDisplay? Display { get; private set; }
    public bool Ready { get; private set; }
    public string Status { get; private set; } = "Open a saved result to begin.";

    public bool HasDrafts => drafts.Count > 0;
    public string? GetDraft(int key) => drafts.GetValueOrDefault(key);
    public void ClearDraft(int key) => drafts.Remove(key);
    public void ClearDrafts() => drafts.Clear();

    public void StageDraft(int key, string text)
    {
        drafts[key] = text;
        Invalidate("Editing…");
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

    public async Task<SavedRunAnalysis> EvaluateAsync(OutlookSample sample, AnalysisInputs inputs,
        IReadOnlyList<Guid> additional, IReadOnlyList<bool> locks, CancellationToken token,
        Func<Task>? replyGate = null)
    {
        var frozen = inputs.Snapshot();
        var members = additional.ToArray();
        var locked = locks.ToArray();
        int request = ++Revision;
        if (Status != "Updating…")
        {
            Ready = false;
            Status = "Updating…";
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
                throw new InvalidOperationException("The analysis does not match the selected sample and player.");

            Display = new(request, sample.Header, frozen, members, locked, result, Horizon, Display);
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
