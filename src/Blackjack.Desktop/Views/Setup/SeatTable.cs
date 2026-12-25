using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    /// <summary>The Evening table: a drawn felt with seven real buttons over it.</summary>
    sealed class SeatTable : Panel
    {
        // Seat centres as percentages of the table. Seat 1 is at the dealer's left.
        static readonly Point[] Places =
            [new(85, 19), new(83, 48), new(74.5, 77), new(50, 83), new(25.5, 77), new(17, 48), new(15, 19)];
        const double SeatWidth = 130, SeatHeight = 124, SeatGap = 8;

        readonly SetupView view;
        readonly Felt felt = new();
        readonly StackPanel dealer = new();
        readonly TextBlock rules = DealerText(11.5, "#c3dbd0");
        readonly SeatView[] seats;

        public SeatTable(SetupView view)
        {
            this.view = view;
            Children.Add(felt);
            var cards = new Canvas { Width = 43, Height = 41, HorizontalAlignment = HorizontalAlignment.Center };
            cards.Children.Add(Card(0, -5, 0, Brushes.White, new TextBlock
            {
                Text = "A", FontFamily = new("Georgia"), FontWeight = FontWeight.Bold, FontSize = 13,
                Foreground = Brush.Parse("#1b2f2a"), Margin = new(5, 4)
            }));
            var stripes = new LinearGradientBrush
            {
                StartPoint = new(0, 0, RelativeUnit.Absolute), EndPoint = new(4.24, 4.24, RelativeUnit.Absolute),
                SpreadMethod = GradientSpreadMethod.Repeat,
                GradientStops =
                [
                    new(Color.Parse("#0b7a60"), 0), new(Color.Parse("#0b7a60"), .5),
                    new(Color.Parse("#086a53"), .5), new(Color.Parse("#086a53"), 1)
                ]
            };
            cards.Children.Add(Card(15, 7, 1, stripes,
                new Border { BorderBrush = Brushes.White, BorderThickness = new(2), CornerRadius = new(4) }));
            dealer.Children.Add(cards);
            var name = DealerText(13, "#f2f7f4");
            name.Text = "Dealer";
            name.FontWeight = FontWeight.Bold;
            name.Margin = new(0, 6, 0, 0);
            dealer.Children.Add(name);
            dealer.Children.Add(rules);
            Children.Add(dealer);
            seats = Enumerable.Range(1, 7).Select(position => new SeatView(view, position)).ToArray();
            Children.AddRange(seats);
        }

        static Border Card(double left, double angle, double drop, IBrush fill, Control face)
        {
            var card = new Border
            {
                Width = 28, Height = 39, CornerRadius = new(4), Background = fill, Child = face,
                BoxShadow = BoxShadows.Parse("0 5 12 -3 #88000000"),
                RenderTransform = new TransformGroup { Children = { new RotateTransform(angle), new TranslateTransform(0, drop) } }
            };
            Canvas.SetLeft(card, left);
            return card;
        }

        static TextBlock DealerText(double size, string color) => new()
        {
            FontSize = size, Foreground = Brush.Parse(color), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
        };

        public Control View(int position) => seats[position - 1];
        public Button Button(int position) => seats[position - 1].Main;

        public void Over(int? position)
        {
            foreach (var seat in seats) seat.Main.Classes.Set("over", seat.Position == position);
        }

        public void Show(Guid? selected)
        {
            var setup = view.model.Setup;
            var library = view.model.Library;
            var game = setup.Game;
            var links = new List<(int, int)>();
            foreach (var seat in seats)
            {
                var taken = setup.Seats.Find(value => value.Position == seat.Position);
                var player = taken == null ? null : setup.Players.Find(value => value.Id == taken.PlayerId);
                if (player == null)
                {
                    seat.Show(null);
                    continue;
                }
                var settings = library.Settings(player);
                var two = setup.Seats.Any(value => value.PlayerId == player.Id && value.Slot == 2);
                var analyzed = setup.FocalPlayerId == player.Id;
                seat.Show(new(player.Name, CountName(library, settings), StrategyName(library, settings),
                    SetupEditing.IsModified(player), player.Record != null, analyzed, selected == player.Id,
                    two ? taken!.Slot : 0));
                if (taken!.Slot == 2) links.Add((view.MainSeat(player.Id), seat.Position));
            }
            rules.Text = $"{(game.HitSoft17 ? "Hits" : "Stands on")} soft 17 · {game.NaturalNumerator}:{game.NaturalDenominator} · " +
                $"{game.Decks} deck{(game.Decks == 1 ? "" : "s")}";
            felt.Show(setup.Seats.IsEmpty ? "CLICK A SEAT TO BEGIN"
                    : $"BLACKJACK PAYS {game.NaturalNumerator} TO {game.NaturalDenominator}",
                $"DEALER {(game.HitSoft17 ? "HITS" : "STANDS ON")} SOFT 17", links);
            InvalidateArrange();
        }

        static string CountName(SetupLibrary library, PlayerSettings? settings) => settings == null ? "Missing item"
            : settings.CountId is Guid id ? library.Count(id)?.Name ?? "Missing count" : "No count";

        static string StrategyName(SetupLibrary library, PlayerSettings? settings) => settings == null ? "Missing item"
            : library.Strategy(settings.StrategyId)?.Name ?? "Missing strategy";

        // Leave room for three occupied seats across the bottom while preserving the text sizes.
        static double OccupiedWidth(double width) => Math.Clamp((width - SeatGap * 4) / 3, 0, SeatWidth);

        static Point SeatCenter(Size size, int position)
        {
            var place = Places[position - 1];
            var width = OccupiedWidth(size.Width);
            var inset = Math.Min(size.Width / 2, width / 2 + SeatGap);
            var x = Math.Clamp(size.Width * place.X / 100, inset, size.Width - inset);
            if (position == 3) x = Math.Max(x, size.Width / 2 + width + SeatGap);
            if (position == 5) x = Math.Min(x, size.Width / 2 - width - SeatGap);
            var top = Math.Min(size.Height / 2, SeatHeight / 2);
            return new(Math.Clamp(x, inset, size.Width - inset),
                Math.Clamp(size.Height * place.Y / 100, top, size.Height - top));
        }

        static double CenterWidth(Size size, int leftSeat) =>
            Math.Max(0, size.Width - 2 * SeatCenter(size, leftSeat).X - OccupiedWidth(size.Width) - SeatGap);

        protected override Size MeasureOverride(Size available)
        {
            if (!double.IsFinite(available.Width)) available = new(540, available.Height);
            dealer.Measure(new(Math.Min(200, CenterWidth(available, 7)), available.Height));
            foreach (var seat in seats) seat.Measure(seat.Fit(OccupiedWidth(available.Width)));
            felt.Measure(available);
            return new(0, 0);
        }

        protected override Size ArrangeOverride(Size size)
        {
            felt.Arrange(new(size));
            var dealerWidth = Math.Min(200, CenterWidth(size, 7));
            dealer.Arrange(new((size.Width - dealerWidth) / 2, size.Height * .04, dealerWidth, dealer.DesiredSize.Height));
            foreach (var seat in seats)
            {
                var center = SeatCenter(size, seat.Position);
                var fit = seat.Fit(OccupiedWidth(size.Width));
                seat.Arrange(new(center.X - fit.Width / 2, center.Y - fit.Height / 2, fit.Width, fit.Height));
            }
            return size;
        }

        /// <summary>The felt, the gold line, the printed rules and the lines joining two spots.</summary>
        sealed class Felt : Control
        {
            static readonly IBrush Cloth = new RadialGradientBrush
            {
                Center = new(.5, .12, RelativeUnit.Relative), GradientOrigin = new(.5, .12, RelativeUnit.Relative),
                RadiusX = new(.95, RelativeUnit.Relative), RadiusY = new(.95, RelativeUnit.Relative),
                GradientStops =
                    [new(Color.Parse("#17715a"), 0), new(Color.Parse("#0c4a3b"), .55), new(Color.Parse("#072c23"), 1)]
            };
            static readonly Pen Gold = new(Brush.Parse("#8cdcc68c"), 1);
            static readonly Pen Link = new(Brush.Parse("#80f3dfa9"), 2);
            static readonly Typeface Print = new("Segoe UI Variable Display, Segoe UI", weight: FontWeight.SemiBold);
            string pays = "", soft = "";
            List<(int, int)> links = [];

            public void Show(string pays, string soft, List<(int, int)> links)
            {
                if (this.pays == pays && this.soft == soft && this.links.SequenceEqual(links)) return;
                (this.pays, this.soft, this.links) = (pays, soft, links);
                InvalidateVisual();
            }

            public override void Render(DrawingContext context)
            {
                var (width, height) = (Bounds.Width, Bounds.Height);
                Point At(double x, double y) => new(x * width / 100, y * height / 100);

                // The outline is symmetric: down the right side, round the bottom and up the left.
                StreamGeometry Outline(double side, double top, double corner, double shoulder, double curve, double bottom,
                    double low)
                {
                    var geometry = new StreamGeometry();
                    using var path = geometry.Open();
                    path.BeginFigure(At(side + 5, top), true);
                    path.LineTo(At(95 - side, top));
                    path.QuadraticBezierTo(At(100 - side, top), At(100 - side, corner));
                    path.CubicBezierTo(At(100 - side, shoulder), At(curve, bottom), At(50, low));
                    path.CubicBezierTo(At(100 - curve, bottom), At(side, shoulder), At(side, corner));
                    path.QuadraticBezierTo(At(side, top), At(side + 5, top));
                    path.EndFigure(true);
                    return geometry;
                }
                // Widen the lower curve as the outside seats move into three columns.
                var compact = Math.Min(1, (SeatWidth - OccupiedWidth(width)) / 22);
                var shoulder = compact * 22;
                var curve = compact * 12;
                context.DrawGeometry(Cloth, null, Outline(2, 2, 9, 82 + shoulder, 88 + curve, 98, 98));
                context.DrawGeometry(null, Gold, Outline(3, 3.3, 10, 81 + shoulder, 87 + curve, 96.7, 96.7));

                var scale = Math.Min(1, CenterWidth(Bounds.Size, 6) / 240);
                if (scale > 0)
                {
                    using var print = context.PushTransform(Matrix.CreateScale(scale, scale) *
                        Matrix.CreateTranslation(width / 2, height * .44));
                    Curved(context, pays, new(-130, -28), new(0, 40), new(130, -28), 15, 3, Brush.Parse("#e8d7a6"));
                    Curved(context, soft, new(-90, -38), new(0, 10), new(90, -38), 10, 2.5, Brush.Parse("#b4d0c5"));
                }

                // Lines run between the round seat numbers, which sit 40 above each seat's centre.
                var lift = new Point(0, -40);
                foreach (var (first, second) in links)
                {
                    var (a, b) = (SeatCenter(Bounds.Size, first), SeatCenter(Bounds.Size, second));
                    var geometry = new StreamGeometry();
                    using (var path = geometry.Open())
                    {
                        path.BeginFigure(a + lift, false);
                        path.QuadraticBezierTo((a + b) / 4 + new Point(width / 4, height / 4) + lift, b + lift);
                        path.EndFigure(false);
                    }
                    context.DrawGeometry(null, Link, geometry);
                }
            }

            static void Curved(DrawingContext context, string text, Point start, Point control, Point end, double size,
                double spacing, IBrush brush)
            {
                const int Steps = 64;
                var points = new Point[Steps + 1];
                var length = new double[Steps + 1];
                for (var i = 0; i <= Steps; i++)
                {
                    var t = (double)i / Steps;
                    points[i] = start * ((1 - t) * (1 - t)) + control * (2 * t * (1 - t)) + end * (t * t);
                    if (i > 0) length[i] = length[i - 1] + Point.Distance(points[i - 1], points[i]);
                }
                var letters = text.Select(letter => new FormattedText(letter.ToString(), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Print, size, brush)).ToArray();
                var at = (length[Steps] - letters.Sum(letter => letter.WidthIncludingTrailingWhitespace + spacing)) / 2;
                var step = 1;
                foreach (var letter in letters)
                {
                    var half = letter.WidthIncludingTrailingWhitespace / 2;
                    var middle = at + half;
                    while (step < Steps && length[step] < middle) step++;
                    var along = points[step] - points[step - 1];
                    var share = (middle - length[step - 1]) / (length[step] - length[step - 1]);
                    var point = points[step - 1] + along * share;
                    using (context.PushTransform(Matrix.CreateRotation(Math.Atan2(along.Y, along.X)) *
                        Matrix.CreateTranslation(point.X, point.Y)))
                        context.DrawText(letter, new(-half, -letter.Baseline));
                    at += half * 2 + spacing;
                }
            }
        }

        /// <summary>Slot is 1 or 2 for a player with two spots, and 0 otherwise.</summary>
        sealed record Occupant(string Name, string Count, string Strategy, bool Modified, bool Recorded, bool Analyzed,
            bool Selected, int Slot);

        /// <summary>One seat. Its button stays put when players come and go, so focus stays on the seat.</summary>
        sealed class SeatView : Panel
        {
            public int Position { get; }
            public Button Main { get; } = new() { Classes = { "seat" } };
            readonly Button more = ActionButton("⋯", "Seat actions", "more");
            readonly TextBlock number = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            readonly TextBlock who = Line("who"), count = Line("detail"), strategy = Line("detail");
            readonly Border modified = Chip("Modified", "mod"), recorded = Chip("Recorded", "rec"), analyzed = Chip("Results shown", "ana");
            Occupant? shown;
            bool first = true;

            public SeatView(SetupView view, int position)
            {
                Position = position;
                var chips = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new(0, 4, 0, 0), Children = { modified, recorded, analyzed }
                };
                Main.Content = new StackPanel
                {
                    Children =
                    {
                        new Border { Classes = { "token" }, Child = number, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 5) },
                        who, count, strategy, chips
                    }
                };
                Main.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                Main.HorizontalAlignment = HorizontalAlignment.Stretch;
                Main.VerticalAlignment = VerticalAlignment.Stretch;
                more.Classes.Add("onfelt");
                more.HorizontalAlignment = HorizontalAlignment.Right;
                more.VerticalAlignment = VerticalAlignment.Top;
                more.Margin = new(0, 0, 6, 0);
                Children.Add(Main);
                Children.Add(more);
                Main.Click += (_, _) =>
                {
                    if (shown == null) view.AddMenu(Main, position);
                    else view.OpenPanel(position);
                };
                more.Click += (_, _) => view.SeatMenu(more, position);
                Main.ContextRequested += (_, e) =>
                {
                    if (shown == null) view.AddMenu(Main, position);
                    else view.SeatMenu(more, position);
                    e.Handled = true;
                };
            }

            static TextBlock Line(string style) => new()
            {
                Classes = { style }, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };

            static Border Chip(string text, string style) => new() { Classes = { "chip", style }, Child = new TextBlock { Text = text } };

            public Size Fit(double occupiedWidth) => shown == null ? new(Math.Min(92, occupiedWidth), 72) : new(occupiedWidth, SeatHeight);

            protected override Size MeasureOverride(Size available)
            {
                var compact = available.Width < 120;
                more.Margin = new(0, 0, compact ? 0 : 6, 0);
                modified.Padding = recorded.Padding = analyzed.Padding = new(compact ? 4 : 7, 0);
                return base.MeasureOverride(available);
            }

            public void Show(Occupant? seat)
            {
                if (!first && seat == shown) return;
                first = false;
                shown = seat;
                var empty = seat == null;
                Tag = empty ? null : new DragSource(Position, null);
                more.IsVisible = !empty;
                Main.Classes.Set("empty", empty);
                Main.Classes.Set("analyzed", seat?.Analyzed == true);
                Main.Classes.Set("selected", seat?.Selected == true);
                number.Text = empty ? "+" : Position.ToString();
                who.Text = seat?.Name ?? $"Seat {Position}";
                count.Text = seat?.Count;
                strategy.Text = seat?.Strategy;
                count.IsVisible = strategy.IsVisible = !empty;
                modified.IsVisible = seat?.Modified == true;
                recorded.IsVisible = seat is { Recorded: true, Analyzed: false };
                analyzed.IsVisible = seat?.Analyzed == true;
                var marks = new[]
                {
                    seat?.Modified == true ? "modified" : null, seat?.Recorded == true ? "recorded" : null,
                    seat?.Analyzed == true ? "results shown" : null
                }.Where(mark => mark != null);
                AutomationProperties.SetName(Main, seat == null ? $"Seat {Position}, empty. Add a player"
                    : string.Join(", ", new[] { $"Seat {Position}: {seat.Name}", seat.Slot == 0 ? null : $"spot {seat.Slot} of 2",
                        seat.Count, seat.Strategy }.Where(part => part != null).Concat(marks)));
                AutomationProperties.SetName(more, $"Actions for seat {Position}, {seat?.Name}");
            }
        }
    }
}
