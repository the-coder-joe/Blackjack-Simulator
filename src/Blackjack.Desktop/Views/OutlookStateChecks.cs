using Blackjack.Application;

namespace Blackjack.Desktop.Views;

// Invoked by the Outlook walkthrough with the single-spot result, both in full and as Outlook loads it.
internal static class OutlookStateChecks
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Outlook state check failed. " + description);
    }

    public static async Task VerifyAsync(SavedRun run, OutlookSample opened, AnalysisInputs inputs)
    {
        var vm = new OutlookViewModel();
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
        await ReversedReplies(run, inputs, baseline);
    }

    static async Task ReversedReplies(SavedRun run, AnalysisInputs inputs, SavedRunAnalysis baseline)
    {
        // A recording evaluator deliberately ignores cancellation. Resolve its tasks in any order.
        var calls = new List<(AnalysisInputs Inputs, TaskCompletionSource<SavedRunAnalysis> Reply)>();
        var vm = new OutlookViewModel();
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
        var sample = new OutlookSample(fixture, Record);
        Task<SavedRunAnalysis> Evaluate(AnalysisInputs draft) => vm.EvaluateAsync(sample, draft, [], new bool[41], default);
        async Task Reject(Task pending)
        {
            try { await pending; }
            catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("Outlook returned a superseded reply.");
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
