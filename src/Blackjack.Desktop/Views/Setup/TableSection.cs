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
        var page = new StackPanel { Spacing = 12 };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        var left = new StackPanel { Spacing = 12 }; var right = new StackPanel { Spacing = 12 };
        columns.Children.Add(left); Grid.SetColumn(right, 1); columns.Children.Add(right); page.Children.Add(columns);
        var shoe = Card(left, "Shoe");
        Row(shoe, "Decks", Choice("Decks", new[] { ("1", 1), ("2", 2), ("4", 4), ("6", 6), ("8", 8) }, () => model.Setup.Game.Decks, v => Game(g => g with { Decks = v }), SetupField.Decks));
        Row(shoe, "Shuffle", Choice("Shuffle", new[] { ("At the cut card", false), ("After a number of rounds", true) }, () => model.Setup.Game.FixedRounds != 0, v => Game(g => g with { FixedRounds = v ? 1 : 0 }), SetupField.FixedRounds));
        var cutInfo = Small();
        var cutRow = Typed(shoe, "Cards behind the cut card", SetupInput.Cut, SetupField.Cut, cutInfo);
        refresh.Add(() => { var g = model.Setup.Game; cutInfo.Text = $"{100.0 * g.Cut / (g.Decks * 52):0.#}% of the shoe · {g.Cut / 52.0:0.##} decks"; });
        var roundsRow = Typed(shoe, "Rounds per shoe", SetupInput.FixedRounds, SetupField.FixedRounds);
        refresh.Add(() => { cutRow.IsVisible = model.Setup.Game.FixedRounds == 0; roundsRow.IsVisible = model.Setup.Game.FixedRounds != 0; });
        Typed(shoe, "Burn cards", SetupInput.Burns, SetupField.Burns);
        var dealer = Card(left, "Dealer and payout");
        Row(dealer, "Soft 17", Choice("Dealer on soft 17", new[] { ("Stands", false), ("Hits", true) }, () => model.Setup.Game.HitSoft17, v => Game(g => g with { HitSoft17 = v })));
        (uint, uint) Payout()
        {
            var p = (model.Setup.Game.NaturalNumerator, model.Setup.Game.NaturalDenominator);
            return !customPayout && (p is (3, 2) or (6, 5) or (1, 1)) ? p : (0u, 0u);
        }
        refresh.Add(() => customPayout |= Payout() == (0u, 0u));
        Row(dealer, "Blackjack pays", Choice("Blackjack payout",
            new[] { ("3:2", (3u, 2u)), ("6:5", (6u, 5u)), ("1:1", (1u, 1u)), ("Custom", (0u, 0u)) }, Payout, v =>
            {
                bool custom = v == (0u, 0u);
                if (!custom)
                {
                    model.ClearText(SetupInput.PayoutNumerator);
                    model.ClearText(SetupInput.PayoutDenominator);
                    Game(g => g with { NaturalNumerator = v.Item1, NaturalDenominator = v.Item2 });
                }
                customPayout = custom; // Last, because the updates above refresh the page with the old payout.
                Changed(SetupChange.Setup);
            }, SetupField.Payout));
        var numerator = Typed(dealer, "Blackjack wins", SetupInput.PayoutNumerator, SetupField.Payout);
        var denominator = Typed(dealer, "For every", SetupInput.PayoutDenominator);
        refresh.Add(() => numerator.IsVisible = denominator.IsVisible = customPayout);
        Row(dealer, "Insurance", Menu("Insurance", 200, new[] { ("Offered", Insurance.All), ("Not offered", Insurance.Disabled), ("Only if you have blackjack", Insurance.NaturalsOnly) }, () => model.Setup.Game.Insurance, v => Game(g => g with { Insurance = v })));
        var split = Card(right, "Doubling and splitting");
        Row(split, "Double on", Choice("Doubling", new[] { ("Any two cards", false), ("Certain totals only", true) }, () => model.Setup.Game.DoubleHard != null || model.Setup.Game.DoubleSoft != null,
            v => Game(g => g with { DoubleHard = v ? 0xf00u : null, DoubleSoft = v ? 0u : null })));
        var totals = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8 };
        foreach (int total in new[] { 8, 9, 10, 11 })
        {
            uint mask = 1u << total;
            totals.Children.Add(Toggle(total.ToString(), () => ((model.Setup.Game.DoubleHard ?? 0x1ffffcu) & mask) != 0,
                v => Game(g => g with { DoubleHard = v ? (g.DoubleHard ?? 0x1ffffcu) | mask : (g.DoubleHard ?? 0x1ffffcu) & ~mask })));
        }
        totals.Children.Add(Toggle("Any soft hand", () => (model.Setup.Game.DoubleSoft ?? 0x1ffffcu) != 0,
            v => Game(g => g with { DoubleSoft = v ? 0x1ffffcu : 0u })));
        var totalsRow = Row(split, "Can double on", totals); refresh.Add(() => totalsRow.IsVisible = model.Setup.Game.DoubleHard != null || model.Setup.Game.DoubleSoft != null);
        Row(split, "After splitting", Toggle("Double allowed", () => model.Setup.Game.DoubleAfterSplit, v => Game(g => g with { DoubleAfterSplit = v })));
        Typed(split, "Split up to", SetupInput.MaxHands, SetupField.MaxHands, Small("hands"));
        Row(split, "Split aces", Toggle("Resplit allowed", () => model.Setup.Game.ResplitAces, v => Game(g => g with { ResplitAces = v })));
        var surrender = Card(right, "Surrender");
        var late = Menu("Surrender", double.NaN, new[] { ("None", 0), ("Late", 1), ("Late, against some dealer cards", 2) },
            () => model.Setup.Game.LateUpcards switch { 0 => 0, 0x7fe => 1, _ => 2 },
            v =>
            {
                if (v != 2) Game(g => g with { LateUpcards = v == 1 ? 0x7feu : 0 });
            });
        // Individual cards are chosen under Advanced, so the partial entry only describes that choice.
        var partial = new ComboBoxItem { Content = "Late, against some dealer cards" };
        late.ItemsSource = new[] { new ComboBoxItem { Content = "None" }, new ComboBoxItem { Content = "Late" }, partial };
        Row(surrender, "Surrender", late);
        var earlyNote = Small("Early surrender is on. Players use built-in choices for early surrender. You can't change them yet.");
        surrender.Children.Add(earlyNote);
        refresh.Add(() =>
        {
            partial.IsVisible = partial.IsEnabled = late.SelectedIndex == 2;
            late.Width = late.SelectedIndex == 2 ? 230 : 78;
            earlyNote.IsVisible = model.Setup.Game.EarlyUpcards != 0;
        });

        var betLimits = Card(right, "Bets");
        Typed(betLimits, "Minimum bet $", SetupInput.TableMinimum, SetupField.TableMinimum);
        Typed(betLimits, "Maximum bet $", SetupInput.TableMaximum, SetupField.TableMaximum);
        betLimits.Children.Add(Small("Per spot before splits and doubles. Leave blank for no limit."));

        tableAdvanced = Advanced(page, "Advanced table rules");
        var groups = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 26 };
        tableAdvanced.Children.Add(groups);
        var options = new StackPanel { Spacing = 5 };
        var dealing = new StackPanel { Spacing = 5 };
        Add(groups, options);
        Add(groups, dealing, 1);
        options.Children.Add(Heading("Surrender by dealer card"));
        foreach (var early in new[] { true, false })
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var label = early ? "Early" : "Late";
            line.Children.Add(new TextBlock { Text = label, Width = 42, VerticalAlignment = VerticalAlignment.Center });
            for (int card = 1; card <= 10; card++)
            {
                uint mask = 1u << card;
                var rank = card == 1 ? "A" : card.ToString();
                var check = Toggle(rank, () => ((early ? model.Setup.Game.EarlyUpcards : model.Setup.Game.LateUpcards) & mask) != 0,
                    v => Game(g => early ? g with { EarlyUpcards = v ? g.EarlyUpcards | mask : g.EarlyUpcards & ~mask }
                        : g with { LateUpcards = v ? g.LateUpcards | mask : g.LateUpcards & ~mask }));
                AutomationProperties.SetName(check, $"{label} surrender against {rank}");
                check.Content = null;
                var column = new StackPanel();
                if (early) column.Children.Add(Small(rank));
                column.Children.Add(check);
                line.Children.Add(column);
                if (early && card == 1) fields[SetupField.SurrenderUpcards] = check;
            }
            options.Children.Add(line);
        }
        options.Children.Add(Small("Players use built-in choices for early surrender. You can't change them yet."));
        var afterSplit = Toggle("Surrender after a split", () => model.Setup.Game.SurrenderAfterSplit,
            v => Game(g => g with { SurrenderAfterSplit = v }));
        var extraCard = Toggle("Surrender on more than two cards", () => model.Setup.Game.SurrenderMulti,
            v => Game(g => g with { SurrenderMulti = v }));
        options.Children.Add(afterSplit);
        options.Children.Add(extraCard);
        refresh.Add(() => fields[SetupField.SurrenderOptions] = model.Setup.Game.SurrenderAfterSplit ? afterSplit : extraCard);
        dealing.Children.Add(Heading("Splitting and dealing"));
        dealing.Children.Add(Toggle("Hit split aces", () => model.Setup.Game.HitSplitAces, v => Game(g => g with { HitSplitAces = v })));
        dealing.Children.Add(Toggle("Split unlike tens, such as K–Q", () => model.Setup.Game.EqualValuePairs, v => Game(g => g with { EqualValuePairs = v })));
        dealing.Children.Add(Toggle("Dealer has no hole card until players finish", () => model.Setup.Game.DealerSequence == DealerSequence.Delayed,
            v => Game(g => g with { DealerSequence = v ? DealerSequence.Delayed : DealerSequence.AmericanPeek, Liability = v ? g.Liability : Liability.All }),
            SetupField.DealerSequence));
        var bets = Row(dealing, "If the dealer has blackjack, you lose", Menu("Bets lost to dealer blackjack", 250, new[]
        {
            ("All bets", Liability.All), ("Original bet only", Liability.Original),
            ("Original bet, plus busted split bets", Liability.OriginalAndBustedSplitBases), ("Busted bets, plus one more bet", Liability.BustedPlusOne)
        }, () => model.Setup.Game.Liability, v => Game(g => g with { Liability = v }), SetupField.Liability));
        var warning = Small("Basic strategy here assumes the dealer checks for blackjack first, so some plays may be wrong for this rule.");
        warning.Foreground = Brush.Parse("#7a5200");
        dealing.Children.Add(warning);
        refresh.Add(() =>
        {
            warning.IsVisible = model.Setup.Game.DealerSequence == DealerSequence.Delayed;
            bets.IsVisible = warning.IsVisible || model.Problems.Any(p => p.Issue.Field == SetupField.Liability);
        });
        return page;
    }
}
