using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    Control BuildRun()
    {
        var page = Page("Run", "How much to simulate.");
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        var left = new StackPanel { Spacing = 12 }; var right = new StackPanel { Spacing = 12 };
        columns.Children.Add(left); Grid.SetColumn(right, 1); columns.Children.Add(right); page.Children.Add(columns);
        var amount = Card(left, "Amount");
        Row(amount, "Amount", Choice("Amount", new[] { ("10 million rounds", 10_000_000UL), ("100 million rounds", 100_000_000UL), ("1 billion rounds", 1_000_000_000UL), ("Custom", 0UL) }, () => !customAmount && model.Setup.Target.Kind == SimulationTargetKind.MinimumDealerRounds && (model.Setup.Target.Count is 10_000_000 or 100_000_000 or 1_000_000_000) ? model.Setup.Target.Count : 0UL, v => { customAmount = v == 0; if (!customAmount) { model.ClearText(SetupInput.Amount); model.Update(s => s with { Target = new(SimulationTargetKind.MinimumDealerRounds, v) }); } Changed(SetupChange.Setup); }, SetupField.Target));
        var customRow = Typed(amount, "Custom amount", SetupInput.Amount, SetupField.Target);
        var unitRow = Row(amount, "Unit", Choice("Unit", new[] { ("rounds", SimulationTargetKind.MinimumDealerRounds), ("shoes", SimulationTargetKind.Shoes) }, () => model.Setup.Target.Kind, v => model.Update(s => s with { Target = s.Target with { Kind = v } })));
        refresh.Add(() => customRow.IsVisible = unitRow.IsVisible = customAmount || model.Setup.Target.Kind != SimulationTargetKind.MinimumDealerRounds || model.Setup.Target.Count is not (10_000_000 or 100_000_000 or 1_000_000_000));
        var advanced = new StackPanel { Spacing = 8, Margin = new Thickness(14) };
        runAdvanced = new Expander { Header = "Advanced", Content = advanced };
        left.Children.Add(new Border { Child = runAdvanced, BorderBrush = Brush.Parse("#D5E4DB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) });
        Typed(advanced, "Seed", SetupInput.Seed); Typed(advanced, "Workers", SetupInput.Workers);
        advanced.Children.Add(Toggle("Run at low priority", () => model.LowPriority, v => model.LowPriority = v));
        var actions = Card(right, "Simulation"); actions.Children.Add(status); actions.Children.Add(progress);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal }; actions.Children.Add(buttons);
        var run = new Button { Content = "Run" }; run.Classes.Add("primary"); run.Click += (_, _) => Start(); buttons.Children.Add(run);
        stop.Click += (_, _) => model.StopAndSave(); discard.Click += (_, _) => model.CancelAndDiscard(); buttons.Children.Add(stop); buttons.Children.Add(discard);
        openSaved.Click += (_, _) => { if (model.Run.RunId is Guid id) OpenResultRequested?.Invoke(id, model.Run.PlayerIndex); };
        openMatch.Click += (_, _) => { if (model.Match is { } match) OpenResultRequested?.Invoke(match.RunId, match.PlayerIndex); };
        buttons.Children.Add(openSaved); buttons.Children.Add(openMatch);
        actions.Children.Add(new TextBlock { Text = "You can keep editing. This run uses the inputs it started with. Bets are set later in Outlook.", TextWrapping = TextWrapping.Wrap });
        var details = Card(right, "What will run"); var description = new TextBlock { TextWrapping = TextWrapping.Wrap }; details.Children.Add(description);
        refresh.Add(() => description.Text = summary.Text);
        return page;
    }}
