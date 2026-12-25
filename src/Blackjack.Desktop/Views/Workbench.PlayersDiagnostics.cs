using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Blackjack.Desktop.Views;

public partial class Workbench
{
    async Task WalkthroughPlayers()
    {
        ShowPlayersPage();
        ClickSetup(this, "Seat 2, empty. Add a player");
        var add = this.GetVisualDescendants().OfType<Button>().Single(b =>
            b.IsEffectivelyVisible && b.Classes.Contains("menuitem") && AutomationProperties.GetName(b) == "Default player");
        InvokeButton(add);
        var player = setup.Setup.Players.Single(p => p.Id != setup.Setup.FocalPlayerId);
        ClickSetup(this, $"Actions for seat 2, {player.Name}");
        ClickSetup(this, "Move to seat 5");
        CheckSetup(setup.Setup.Seats.Single(s => s.PlayerId == player.Id).Position == 5, "Moved the new player to seat 5");
        await CapturePage("players", compact: true);
        ClickSetup(this, $"Actions for seat 5, {player.Name}");
        ClickSetup(this, "Remove from table");
        CheckSetup(setup.Setup.Players.Count == 1 && setup.Setup.Seats.All(s => s.PlayerId != player.Id),
            "Removing a player frees the seat");
    }
}
