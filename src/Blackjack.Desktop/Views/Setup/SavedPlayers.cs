using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    /// <summary>The tray of saved players, beside the table.</summary>
    sealed class SavedPlayers : Border
    {
        sealed record Item(Control Root, TextBlock Name, TextBlock First, TextBlock Second, Button Menu);

        readonly SetupView view;
        readonly StackPanel items = new() { Spacing = 6 };
        readonly Dictionary<Guid, Item> saved = [];
        SetupLibrary? shown;

        public Button DefaultMenu { get; }
        public Button Menu(Guid id) => saved.TryGetValue(id, out var item) ? item.Menu : DefaultMenu;

        public SavedPlayers(SetupView view)
        {
            this.view = view;
            Width = TrayWidth;
            HorizontalAlignment = HorizontalAlignment.Left;
            BorderBrush = Line;
            BorderThickness = new(0, 0, 1, 0);
            Background = Brushes.White;
            var heading = Heading("Saved players");
            heading.FontSize = 13;
            heading.Margin = new(2, 0);
            var hint = Small("Drag to a seat, or use ⋯");
            hint.Margin = new(2, 0);
            var standard = Entry(null);
            DefaultMenu = standard.Menu;
            standard.Name.Text = "Default player";
            standard.First.Text = "Hi-Lo · Basic strategy";
            standard.Second.IsVisible = false;
            AutomationProperties.SetName(DefaultMenu, "Add default player");
            Child = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Margin = new(9, 9, 9, 14), Spacing = 6, Children = { heading, hint, standard.Root, items }
                }
            };
        }

        Item Entry(Guid? id)
        {
            static TextBlock Line(double size, IBrush brush) => new()
            {
                FontSize = size, Foreground = brush, TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            var name = Line(12.5, view.Foreground!);
            name.FontWeight = FontWeight.Bold;
            var first = Line(11, Muted);
            var second = Line(11, Muted);
            var menu = ActionButton("⋯", style: "more");
            menu.Classes.Add("quiet");
            menu.VerticalAlignment = VerticalAlignment.Top;
            menu.Margin = new(0, 3, 2, 0);
            menu.Click += (_, _) => view.TrayMenu(menu, id);
            var grid = new Grid { ColumnDefinitions = new("*,Auto") };
            Add(grid, new StackPanel { Margin = new(8, 6, 2, 6), Children = { name, first, second } });
            Add(grid, menu, 1);
            var root = new Grid { Tag = new DragSource(null, id), Classes = { "trayitem" } };
            var box = new Border { Child = grid, Classes = { "trayitem" } };
            root.Children.Add(box);
            if (id == null)
            {
                box.Classes.Add("default");
                // A border cannot be dashed, so a rectangle draws this one.
                root.Children.Add(new Rectangle
                {
                    Stroke = Brush.Parse("#c3d5ca"), StrokeThickness = 1, StrokeDashArray = [4, 3], RadiusX = 9, RadiusY = 9,
                    IsHitTestVisible = false, Margin = new(.5)
                });
            }
            return new(root, name, first, second, menu);
        }

        public void Show()
        {
            var library = view.model.Library;
            if (library == shown) return;
            shown = library;
            foreach (var id in saved.Keys.Where(id => library.Player(id) == null).ToArray()) saved.Remove(id);
            foreach (var player in library.Players)
            {
                if (!saved.TryGetValue(player.Id, out var item)) saved[player.Id] = item = Entry(player.Id);
                var settings = player.Settings;
                item.Name.Text = player.Name;
                item.First.Text = settings.CountId is Guid count ? library.Count(count)?.Name ?? "Missing count" : "No count";
                item.Second.Text = library.Strategy(settings.StrategyId)?.Name ?? "Missing strategy";
                ToolTip.SetTip(item.Root, $"{player.Name} — {item.First.Text} · {item.Second.Text}");
                AutomationProperties.SetName(item.Menu, $"Actions for saved player {player.Name}");
            }
            var order = library.Players.Select(player => saved[player.Id].Root).ToArray();
            if (items.Children.SequenceEqual(order)) return;
            items.Children.Clear();
            items.Children.AddRange(order);
        }
    }
}
