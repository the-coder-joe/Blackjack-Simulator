using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughQueue()
    {
        if (!GameSetupHost.IsVisible) ClickSetup(this, "Game setup");
        ClickSetup(this, "Run");
        setup.SetText(SetupInput.Workers, "1");
        foreach (var target in new[] { new SimulationTarget(SimulationTargetKind.MinimumDealerRounds, 100_000_000),
            new SimulationTarget(SimulationTargetKind.Shoes, 2) })
        {
            setup.Update(s => s with { Target = target });
            ClickSetup(this, "Add to queue");
            await setup.QueueEditFinished;
        }
        CheckSetup(setup.Queue.Count == 2, "Two scenarios queued");
        var waiting = setup.Queue[1].Id;
        ClickSetup(this, "Run queue");
        await WaitForOutlook(() => setup.Run.Progress?.Shoes > 0);
        await CapturePage("queue");
        ClickSetup(this, "Cancel and discard");
        await setup.RunFinished.WaitAsync(TimeSpan.FromSeconds(60));
        CheckSetup(setup.Run.Phase == SetupRunPhase.Discarded && setup.Queue.Single().Id == waiting,
            "Stopping discards the current scenario and leaves the next queued");
    }
}
