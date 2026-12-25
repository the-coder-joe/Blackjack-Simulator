using Blackjack.Application;

namespace Blackjack.Desktop.Views;

// Invoked by the Results walkthrough with the single-spot result, both in full and as Results loads it.
internal static class ResultsStateChecks
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Results state check failed. " + description);
    }

    public static async Task VerifyAsync(SavedRun run, ResultsSample opened, AnalysisInputs inputs)
    {
        var vm = new ResultsViewModel();
        Task<SavedRunAnalysis> Evaluate(AnalysisInputs draft) => vm.EvaluateAsync(opened, draft, [], new bool[41], default);
        Check(!vm.Ready && vm.Display == null && vm.EvaluationCount == 0, "Startup should be empty.");
        var baseline = await Evaluate(inputs);
        var first = vm.Display!;
        Check(first.RampIssue == null && first.Cells.All(c => c.Contribution.HasValue) &&
            Math.Abs(first.Cells.Sum(c => c.Contribution!.Value) - first.Price.Hourly) < 1e-9,
            "The 41 count contributions must partition expected profit per hour.");
        var plusThree = first.Price.Counts.Single(c => c.Count == 3).Metrics;
        Check(first.Cells[23].Contribution == plusThree.Profit * inputs.HandsPerHour / first.Price.Hands,
            "+3 uses the original hands for the whole sample.");
        var losingRamp = inputs.Ramp with { X = new decimal[41], Y = (decimal[])inputs.Ramp.Y.Clone() };
        losingRamp.X[23] = inputs.Ramp.X[23];
        var losingVm = new ResultsViewModel();
        var losing = await losingVm.EvaluateAsync(opened, inputs with { Ramp = losingRamp }, [], new bool[41], default);
        var lossDisplay = losingVm.Display!;
        Check(first.Price.Hourly > 0 && first.Price.Edge > 0 && losing.Price.Hourly < 0 && losing.Price.Edge < 0 &&
            Math.Abs(lossDisplay.Cells.Sum(c => c.Contribution!.Value) - losing.Price.Hourly) < 1e-9 &&
            Math.Abs(lossDisplay.Projection!.Endpoint.Expected - losing.Price.Hourly * lossDisplay.Horizon) < 1e-8 &&
            Math.Abs(first.Projection!.Endpoint.Expected - first.Price.Hourly * first.Horizon) < 1e-8,
            "Winning and losing prices, count contributions, edge and projection must agree on the signed return.");
        var priorCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var culture = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.GetCultureInfo("en-US").Clone();
            culture.NumberFormat.CurrencyNegativePattern = 0; // Parentheses instead of a minus sign.
            System.Globalization.CultureInfo.CurrentCulture = culture;
            Check(ResultsMoney.Format(losing.Price.Hourly).StartsWith("−$") &&
                ResultsMoney.Format(losing.Price.Hourly, 0).StartsWith("−$") &&
                !ResultsMoney.Format(losing.Price.HourlySd).StartsWith("−") &&
                ResultsMoney.Format(first.Price.Hourly).StartsWith("$"),
                "Money must show an explicit minus even when the currency pattern uses parentheses.");
            var plot = new ResultsPlot { Series = lossDisplay.Projection };
            Check(Avalonia.Automation.AutomationProperties.GetName(plot)?.Contains("Expected −$") == true,
                "The projection's accessible name must explicitly identify a loss.");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = priorCulture; }
        var margins = ResultsMargins.From(first.Price);
        Check(first.Price.HourlyStandardError is > 0 && margins.Hourly > 0 &&
            Math.Abs(margins.Hourly.GetValueOrDefault() / first.Price.HourlyStandardError.Value - 1.959963984540054) < 1e-12 &&
            margins.Edge > first.Price.EdgeStandardError, "Margins of error must be 95% of the sampling error.");
        Check(ResultsMargins.From(first.Price with { Hourly = margins.Hourly.GetValueOrDefault() / 2 }).Score == null &&
            ResultsMargins.From(first.Price with { Hourly = margins.Hourly.GetValueOrDefault() * 2 }).Score != null,
            "The score margin must be hidden when the win rate could be zero.");
        Check(ResultsMargins.From(first.Price with { HourlyStandardError = null, EdgeStandardError = null,
            ComparativeScoreStandardError = null }) == default, "Missing sampling errors must not become margins.");
        var copy = first.Inputs;
        copy.Ramp.X[23] = 999;
        Check(first.Inputs.Ramp.X[23] == inputs.Ramp.X[23], "Wager arrays must be independently owned.");

        var capital = inputs with { Bankroll = inputs.Bankroll * 2 };
        var changed = await Evaluate(capital);
        Check(vm.PricingCount == 1 && ReferenceEquals(first.Price, changed.Price) &&
            ReferenceEquals(first.Projection, vm.Display!.Projection) &&
            changed.Calculators.Ruin == Calculators.UnlimitedRuin(first.Price.Mean, first.Price.Variance, capital.Bankroll),
            "Bankroll should preserve the price and series while refreshing risk.");
        vm.SetHorizon(50);
        Check(vm.EvaluationCount == 2 && vm.Display!.Projection?.Hours == 50 &&
            ReferenceEquals(changed.Calculators, vm.Display.Calculators), "Horizon must preserve the calculator deadline.");

        var faster = capital with { HandsPerHour = inputs.HandsPerHour * 1.25 };
        var scaled = await Evaluate(faster);
        var direct = await SavedRunAnalysis.EvaluateAsync(run, faster);
        Check(vm.PricingCount == 1 && scaled.Price.Hourly == direct.Price.Hourly &&
            scaled.Price.HourlySd == direct.Price.HourlySd && scaled.Price.HourlyStandardError == direct.Price.HourlyStandardError &&
            scaled.Price.Counts.SequenceEqual(direct.Price.Counts) && scaled.Calculators == direct.Calculators &&
            Math.Abs(vm.Display!.Cells.Sum(c => c.Contribution!.Value) - direct.Price.Hourly) < 1e-9,
            "Pace must match a fresh analysis, including grouped errors, without another pricing pass.");
        var accepted = vm.Display;
        try
        {
            await Evaluate(inputs with { PlayerId = Guid.NewGuid() });
            throw new InvalidDataException("Missing player coverage was accepted.");
        }
        catch (ArgumentException ex) when (ex.Message.Contains("another player")) { }
        Check(!vm.Ready && ReferenceEquals(vm.Display, accepted), "Missing coverage must keep the previous display.");

        await ReversedReplies(run, inputs, baseline);
    }

    static async Task ReversedReplies(SavedRun run, AnalysisInputs inputs, SavedRunAnalysis baseline)
    {
        // A recording evaluator deliberately ignores cancellation. Resolve its tasks in any order.
        var calls = new List<(AnalysisInputs Inputs, TaskCompletionSource<SavedRunAnalysis> Reply)>();
        var vm = new ResultsViewModel();
        Task<SavedRunAnalysis> Record(AnalysisInputs draft, CancellationToken _)
        {
            var reply = new TaskCompletionSource<SavedRunAnalysis>(TaskCreationOptions.RunContinuationsAsynchronously);
            calls.Add((draft, reply));
            return reply.Task;
        }
        var header = run.Summary.Run;
        var config = header.Config;
        var first = header.Players.Single(p => p.PlayerId == inputs.PlayerId);
        var added = first.Coverage with { Player = config.Players.Count };
        var second = first with { PlayerId = Guid.NewGuid(), Coverage = added };
        var table = config with
        {
            Players = [..config.Players, config.Players[first.Coverage.Player]],
            Seats = [..config.Seats, new(added.Player, 1)],
            Coverage = [..config.Coverage, added]
        };
        var fixture = header with { Players = [..header.Players, second], Config = table };
        var sample = new ResultsSample(fixture, Record);
        Task<SavedRunAnalysis> Evaluate(AnalysisInputs draft) => vm.EvaluateAsync(sample, draft, [], new bool[41], default);
        async Task Reject(Task pending)
        {
            try { await pending; }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("Results returned a superseded reply.");
        }

        var draft = inputs.Snapshot();
        var older = Evaluate(draft);
        draft.Ramp.X[23] = 999;
        var newer = Evaluate(inputs with { PlayerId = second.PlayerId });
        Check(calls.Count == 2 && calls[0].Inputs.Ramp.X[23] == inputs.Ramp.X[23], "Freeze before scheduling work.");
        vm.SetHorizon(10);
        calls[1].Reply.SetResult(baseline with { Price = baseline.Price with { PlayerId = second.PlayerId } });
        await newer;
        var current = vm.Display;
        calls[0].Reply.SetResult(baseline);
        await Reject(older);
        Check(vm.Ready && ReferenceEquals(vm.Display, current) && current?.PlayerId == second.PlayerId &&
            current.Projection?.Hours == 10, "A delayed reply must not roll back the player or horizon.");

        var pending = Evaluate(inputs);
        int revision = vm.Revision;
        vm.StageDraft(23, "");
        calls[2].Reply.SetResult(baseline);
        await Reject(pending);
        Check(!vm.Ready && vm.Revision > revision && vm.GetDraft(23) == "" && ReferenceEquals(vm.Display, current),
            "Clearing a field must supersede pending work without replacing accepted values.");
    }
}
