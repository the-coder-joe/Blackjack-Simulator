using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    Control BuildPlayers()
    {
        var page = new StackPanel();
        var card = Card(page, "Seated players");
        card.Children.Add(PlayerList());
        card.Children.Add(Small("Seat editing comes next. Bets are set later in Outlook."));
        return page;
    }

    StackPanel PlayerList()
    {
        var list = new StackPanel { Spacing = 3 };
        GameSetup? last = null;
        SetupLibrary? library = null;
        refresh.Add(() =>
        {
            var setup = model.Setup;
            if (last?.Players == setup.Players && last.Seats == setup.Seats && last.FocalPlayerId == setup.FocalPlayerId &&
                library == model.Library) return;
            last = setup;
            library = model.Library;
            list.Children.Clear();
            foreach (var group in setup.Seats.OrderBy(s => s.Position).GroupBy(s => s.PlayerId))
            {
                var player = setup.Players.Find(p => p.Id == group.Key);
                var settings = player == null ? null : library.Settings(player);
                var count = settings?.CountId is Guid id ? library.Count(id)?.Name : "No count";
                var strategy = settings == null ? null : library.Strategy(settings.StrategyId)?.Name;
                var row = new Grid { ColumnDefinitions = new("Auto,*,*"), ColumnSpacing = 4 };
                Add(row, Small($"Seat {string.Join(" + ", group.Select(s => s.Position))} ·"));
                var name = Small(player?.Name ?? "Unknown");
                name.FontWeight = FontWeight.Bold;
                name.Foreground = Foreground;
                Add(row, name, 1);
                var detail = Small($"{count ?? "Missing count"} · {strategy ?? "Missing strategy"}{(group.Key == setup.FocalPlayerId ? " · analyzed" : "")}");
                detail.TextAlignment = TextAlignment.Right;
                Add(row, detail, 2);
                list.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0,0,0,1), Padding = new Thickness(0,3) });
            }
            if (list.Children.Count == 0) list.Children.Add(Small("No players"));
        });
        return list;
    }
}
