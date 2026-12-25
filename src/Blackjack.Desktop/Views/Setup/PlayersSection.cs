using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    Control BuildPlayers()
    {
        var page = Page("Players", "Who is playing and what to record."); var card = Card(page, "Seated players");
        var players = new TextBlock { TextWrapping = TextWrapping.Wrap }; card.Children.Add(players);
        refresh.Add(() => players.Text = string.Join(Environment.NewLine, model.Setup.Seats.OrderBy(s => s.Position).Select(s => $"Seat {s.Position} · {model.Setup.Players.Find(p => p.Id == s.PlayerId)?.Name ?? "Unknown"}{(s.PlayerId == model.Setup.FocalPlayerId ? " · analyzed" : "")}")));
        card.Children.Add(new TextBlock { Text = "Seat editing comes next.", Foreground = Brushes.SlateGray }); return page;
    }
}
