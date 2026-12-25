using Blackjack.Application;
using Blackjack.Desktop.Views.Setup;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughCount()
    {
        var count = SetupLibrary.HiLo with { Id = Guid.NewGuid(), Name = "My Hi-Lo" };
        var player = new TablePlayer(Guid.NewGuid(), "Player 1", Overrides: new(SetupLibrary.BasicId, count.Id))
            { Record = CollectionFlags.Standard };
        setup.Update((s, _) => (s with { Players = [player], Seats = [new(1, player.Id)], FocalPlayerId = player.Id },
            new SetupLibrary().Save(count)));
        ShowPlayersPage();
        setupView.EditCount(player.Id);
        var editor = (CountEditor)setupView.OpenedEditor!;
        ClickSetup(this, "Deviations tab");
        var square = new StrategySquare(HandKind.Hard, 16, 9);
        editor.ChartView.Select(square);
        ClickSetup(this, "Add at this count");
        CheckSetup(editor.Draft.Deviations.Single().Square == square, "Added a deviation");
        ClickSetup(this, "Undo");
        CheckSetup(!editor.HasChanges, "Undo restored the count");
        ClickSetup(this, "Add at this count");
        await CapturePage("deviations");
        ClickSetup(this, "Count tab");
        ClickSetup(this, "Raise tag for A");
        await CapturePage("count");
        ClickSetup(this, "Save (used by 1 player)");
        var settings = setup.Library.Settings(setup.Setup.Players.Single())!;
        var saved = setup.Library.Count(settings.CountId!.Value)!;
        CheckSetup(setupView.OpenedEditor == null && saved.Tags[0] == 0 && saved.Deviations.Single().Square == square,
            "Saved tag and deviation apply to the player");
    }
}
