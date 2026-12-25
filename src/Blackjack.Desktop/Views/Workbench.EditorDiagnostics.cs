using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    void ShowPlayersPage()
    {
        if (!GameSetupHost.IsVisible) ClickSetup(this, "Game setup");
        ClickSetup(this, "Players");
    }

    async Task WalkthroughStrategy()
    {
        var strategy = new BasicStrategy(Guid.NewGuid(), "My strategy");
        var player = new TablePlayer(Guid.NewGuid(), "Player 1", Overrides: new(strategy.Id, SetupLibrary.HiLoId))
            { Record = CollectionFlags.Standard };
        setup.Update((s, _) => (s with { Players = [player], Seats = [new(1, player.Id)], FocalPlayerId = player.Id },
            new SetupLibrary().Save(strategy)));
        ShowPlayersPage();
        setupView.EditStrategy(player.Id);
        var editor = (StrategyEditor)setupView.OpenedEditor!;
        var square = new StrategySquare(HandKind.Hard, 16, 10);
        editor.ChartView.Select(square);
        ClickSetup(this, "Play: Stand");
        CheckSetup(editor.HasChanges, "Strategy cell changed");
        ClickSetup(this, "Undo");
        CheckSetup(!editor.HasChanges, "Undo restored the strategy");
        ClickSetup(this, "Play: Stand");
        await CapturePage("strategy");
        ClickSetup(this, "Save (used by 1 player)");
        var settings = setup.Library.Settings(setup.Setup.Players.Single())!;
        var saved = setup.Library.Strategy(settings.StrategyId)!;
        CheckSetup(setupView.OpenedEditor == null && StrategyChart.BuiltIn(6, false, true).With(saved, false)[square][0]
            == PlayAction.Stand, "Saved strategy applies to the player");
    }
}
