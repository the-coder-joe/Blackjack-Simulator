using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    Control BuildTable()
    {
        var page = Page("Table", "Rules for every player at this table.");
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        var left = new StackPanel { Spacing = 12 }; var right = new StackPanel { Spacing = 12 };
        columns.Children.Add(left); Grid.SetColumn(right, 1); columns.Children.Add(right); page.Children.Add(columns);
        var shoe = Card(left, "Shoe");
        Row(shoe, "Decks", Choice("Decks", new[] { ("1", 1), ("2", 2), ("4", 4), ("6", 6), ("8", 8) }, () => model.Setup.Game.Decks, v => Game(g => g with { Decks = v }), SetupField.Decks));
        Row(shoe, "Shuffle", Choice("Shuffle", new[] { ("At a cut", false), ("After fixed rounds", true) }, () => model.Setup.Game.FixedRounds != 0, v => Game(g => g with { FixedRounds = v ? 1 : 0 }), SetupField.FixedRounds));
        var cutRow = Typed(shoe, "Cards left", SetupInput.Cut, SetupField.Cut);
        var cutInfo = new TextBlock { Foreground = Brushes.SlateGray }; shoe.Children.Add(cutInfo);
        refresh.Add(() => { var g = model.Setup.Game; cutInfo.Text = $"{100.0 * g.Cut / (g.Decks * 52):0.#}% of the shoe · {g.Cut / 52.0:0.##} decks"; });
        var roundsRow = Typed(shoe, "Rounds per shoe", SetupInput.FixedRounds, SetupField.FixedRounds);
        refresh.Add(() => { cutRow.IsVisible = cutInfo.IsVisible = model.Setup.Game.FixedRounds == 0; roundsRow.IsVisible = model.Setup.Game.FixedRounds != 0; });
        Typed(shoe, "Burn cards", SetupInput.Burns, SetupField.Burns);
        var dealer = Card(left, "Dealer and payout");
        Row(dealer, "Soft 17", Choice("Dealer on soft 17", new[] { ("Stands", false), ("Hits", true) }, () => model.Setup.Game.HitSoft17, v => Game(g => g with { HitSoft17 = v })));
        Row(dealer, "Blackjack pays", Choice("Blackjack payout", new[] { ("3:2", (3u, 2u)), ("6:5", (6u, 5u)), ("1:1", (1u, 1u)), ("Custom", (0u, 0u)) }, () => { var g = model.Setup.Game; var p = (g.NaturalNumerator, g.NaturalDenominator); return !customPayout && (p is (3, 2) or (6, 5) or (1, 1)) ? p : (0u, 0u); }, v => { customPayout = v == (0u, 0u); if (!customPayout) { model.ClearText(SetupInput.PayoutNumerator); model.ClearText(SetupInput.PayoutDenominator); Game(g => g with { NaturalNumerator = v.Item1, NaturalDenominator = v.Item2 }); } Changed(SetupChange.Setup); }, SetupField.Payout));
        var numerator = Typed(dealer, "Payout amount", SetupInput.PayoutNumerator, SetupField.Payout); var denominator = Typed(dealer, "Per bet", SetupInput.PayoutDenominator);
        refresh.Add(() => { var g = model.Setup.Game; numerator.IsVisible = denominator.IsVisible = customPayout || (g.NaturalNumerator, g.NaturalDenominator) is not ((3, 2) or (6, 5) or (1, 1)); });
        Row(dealer, "Insurance", Choice("Insurance", new[] { ("Offered", Insurance.All), ("Not offered", Insurance.Disabled), ("Blackjack only", Insurance.NaturalsOnly) }, () => model.Setup.Game.Insurance, v => Game(g => g with { Insurance = v })));
        var split = Card(right, "Doubling and splitting");
        Row(split, "Double on", Choice("Doubling", new[] { ("Any two cards", false), ("Limited totals", true) }, () => model.Setup.Game.DoubleHard != null || model.Setup.Game.DoubleSoft != null,
            v => Game(g => g with { DoubleHard = v ? 0xf00u : null, DoubleSoft = v ? 0u : null })));
        var totals = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (int total in new[] { 8, 9, 10, 11 })
        {
            uint mask = 1u << total;
            totals.Children.Add(Toggle(total.ToString(), () => ((model.Setup.Game.DoubleHard ?? 0x1ffffcu) & mask) != 0,
                v => Game(g => g with { DoubleHard = v ? (g.DoubleHard ?? 0x1ffffcu) | mask : (g.DoubleHard ?? 0x1ffffcu) & ~mask })));
        }
        totals.Children.Add(Toggle("Soft hands", () => (model.Setup.Game.DoubleSoft ?? 0x1ffffcu) != 0,
            v => Game(g => g with { DoubleSoft = v ? 0x1ffffcu : 0u })));
        var totalsRow = Row(split, "Hard totals", totals); refresh.Add(() => totalsRow.IsVisible = model.Setup.Game.DoubleHard != null || model.Setup.Game.DoubleSoft != null);
        Row(split, "After splitting", Toggle("Double allowed", () => model.Setup.Game.DoubleAfterSplit, v => Game(g => g with { DoubleAfterSplit = v })));
        Typed(split, "Split up to", SetupInput.MaxHands, SetupField.MaxHands);
        Row(split, "Split aces", Toggle("Resplit allowed", () => model.Setup.Game.ResplitAces, v => Game(g => g with { ResplitAces = v })));
        var surrender = Card(right, "Surrender");
        Row(surrender, "Surrender", Choice("Surrender", new[] { ("None", false), ("Late", true) }, () => model.Setup.Game.LateUpcards != 0, v => Game(g => g with { LateUpcards = v ? 0x7feu : 0 }), SetupField.SurrenderUpcards));
        var advanced = new StackPanel { Spacing = 8, Margin = new Thickness(14) };
        tableAdvanced = new Expander { Header = "Advanced", Content = advanced, HorizontalAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(new Border { Child = tableAdvanced, BorderBrush = Brush.Parse("#D5E4DB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) });
        advanced.Children.Add(new TextBlock { Text = "Early surrender uses a fixed built-in policy. The chart cannot change it yet.", TextWrapping = TextWrapping.Wrap });
        foreach (var early in new[] { true, false })
        {
            var line = new WrapPanel { Orientation = Orientation.Horizontal }; line.Children.Add(new TextBlock { Text = early ? "Early  " : "Late  " });
            for (int card = 1; card <= 10; card++)
            {
                int bit = card; uint mask = 1u << bit;
                line.Children.Add(Toggle(card == 1 ? "A" : card.ToString(), () => ((early ? model.Setup.Game.EarlyUpcards : model.Setup.Game.LateUpcards) & mask) != 0,
                    v => Game(g => early ? g with { EarlyUpcards = v ? g.EarlyUpcards | mask : g.EarlyUpcards & ~mask } : g with { LateUpcards = v ? g.LateUpcards | mask : g.LateUpcards & ~mask })));
            }
            advanced.Children.Add(line);
        }
        advanced.Children.Add(Toggle("Surrender after a split", () => model.Setup.Game.SurrenderAfterSplit, v => Game(g => g with { SurrenderAfterSplit = v })));
        advanced.Children.Add(Toggle("Surrender on more than two cards", () => model.Setup.Game.SurrenderMulti, v => Game(g => g with { SurrenderMulti = v })));
        advanced.Children.Add(Toggle("Hit split aces", () => model.Setup.Game.HitSplitAces, v => Game(g => g with { HitSplitAces = v })));
        advanced.Children.Add(Toggle("Split unlike tens, such as K–Q", () => model.Setup.Game.EqualValuePairs, v => Game(g => g with { EqualValuePairs = v })));
        advanced.Children.Add(Toggle("Dealer takes the second card late", () => model.Setup.Game.DealerSequence == DealerSequence.Delayed, v => Game(g => g with { DealerSequence = v ? DealerSequence.Delayed : DealerSequence.AmericanPeek, Liability = v ? g.Liability : Liability.All })));
        advanced.Children.Add(new TextBlock { Text = "The built-in chart assumes the dealer checks for blackjack first.", TextWrapping = TextWrapping.Wrap });
        Row(advanced, "Lost to blackjack", Choice("Bets lost to dealer blackjack", new[] { ("All bets", Liability.All), ("Original bet only", Liability.Original), ("Original and busted split bets", Liability.OriginalAndBustedSplitBases), ("Busted bets plus one", Liability.BustedPlusOne) }, () => model.Setup.Game.Liability, v => Game(g => g with { Liability = v }), SetupField.Liability));
        return page;
    }
}
