using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupView
{
    readonly Button addQueue = ActionButton("Add to queue", style: "queue-action");
    readonly Button runQueue = ActionButton("Run queue", style: "queue-action");
    readonly StackPanel queueRows = new() { Spacing = 3 };
    ImmutableList<SetupQueueEntry>? shownQueue;
    Guid? shownScenario;
    bool queueWasEditable;

    Button BuildAddToQueue()
    {
        starts.Add(addQueue);
        addQueue.Click += async (_, _) =>
        {
            if (openEditor is { HasChanges: true }) return;
            if (!model.CanRun) { ShowProblems(); return; }
            var setup = model.Setup;
            var label = $"{RulesLabel(setup.Game)} · {Count((ulong)setup.Players.Count, "player")} · {AmountLabel(setup.Target)}";
            try
            {
                if (await model.AddToQueueAsync(label)) Toast("Added to queue with the current settings.");
            }
            catch (Exception error) { Toast($"Could not add to queue. {error.GetBaseException().Message}"); }
        };
        return addQueue;
    }

    void BuildQueue(Panel parent)
    {
        var card = Card(parent, "Queue");
        AutomationProperties.SetName((Border)card.Parent!, "Queue");
        card.Children.Add(queueRows);
        runQueue.HorizontalAlignment = HorizontalAlignment.Left;
        runQueue.Click += (_, _) =>
        {
            if (model.CanRunQueue) model.StartQueue();
            else if (model.InputError(SetupInput.Workers) != null) ShowProblems();
        };
        card.Children.Add(runQueue);
    }

    void UpdateQueue()
    {
        var queue = model.Queue;
        var current = model.IsQueueRunning ? model.CurrentScenario?.Id : null;
        bool editable = model.CanEditQueue;
        if (queue == shownQueue && current == shownScenario && editable == queueWasEditable) return;
        (shownQueue, shownScenario, queueWasEditable) = (queue, current, editable);
        queueRows.Children.Clear();
        if (queue.IsEmpty) queueRows.Children.Add(Small("Empty. Add to queue keeps a copy of the current setup."));
        runQueue.IsVisible = !queue.IsEmpty && !model.IsQueueRunning;
        runQueue.IsEnabled = editable;
        for (int index = 0; index < queue.Count; index++)
        {
            var entry = queue[index];
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            bool running = entry.Id == current;
            label.Children.Add(Small($"{index + 1}. {entry.Name}{(running ? " · Running" : "")}"));
            if (!running && entry.LastError is { } error)
            {
                var message = Small($"Failed. {error}");
                message.Foreground = Loss;
                AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
                label.Children.Add(message);
            }
            Add(row, label);
            var remove = ActionButton("Remove", $"Remove queued scenario {index + 1}", "quiet");
            remove.Classes.Add("queue-action");
            remove.IsEnabled = editable;
            remove.Opacity = editable ? 1 : .65;
            remove.VerticalAlignment = VerticalAlignment.Center;
            remove.Click += async (_, _) =>
            {
                if (await model.RemoveQueuedAsync(entry.Id)) addQueue.Focus(NavigationMethod.Tab);
            };
            Add(row, remove, 1);
            queueRows.Children.Add(new Border
            {
                Child = row, BorderBrush = Line, BorderThickness = new(0, 0, 0, 1), Padding = new(0, 3)
            });
        }
    }

    static string RulesLabel(SimulationConfig game)
        => $"{Count((ulong)game.Decks, "deck")} · {(game.HitSoft17 ? "H17" : "S17")} · {game.NaturalNumerator}:{game.NaturalDenominator}";

    static string AmountLabel(SimulationTarget target)
    {
        var unit = target.Kind == SimulationTargetKind.Shoes ? "shoe" : "round";
        return target.Count switch
        {
            10_000_000 => $"10 million {unit}s", 100_000_000 => $"100 million {unit}s",
            1_000_000_000 => $"1 billion {unit}s", _ => Count(target.Count, unit)
        };
    }
}
