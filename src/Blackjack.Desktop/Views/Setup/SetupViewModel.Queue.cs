using System.Collections.Immutable;
using Blackjack.Application;

namespace Blackjack.Desktop.Views.Setup;

public sealed partial class SetupViewModel
{
    private SetupQueueRun? activeQueue;
    private bool editingQueue, queueStopping;

    public ImmutableList<SetupQueueEntry> Queue => snapshot.Queue;
    public bool CanEditQueue => !disposed && !IsRunActive && !editingQueue;
    internal bool CanRunQueue => CanEditQueue && !Queue.IsEmpty && InputError(SetupInput.Workers) == null;
    public bool IsQueueRunning => activeQueue != null;
    public bool IsStopping => Run.Phase == SetupRunPhase.Stopping || (IsQueueRunning && queueStopping);
    public int QueuePosition { get; private set; }
    public int QueueTotal { get; private set; }
    public SetupQueueEntry? CurrentScenario { get; private set; }
    public Task QueueEditFinished { get; private set; } = Task.CompletedTask;

    public Task<bool> AddToQueueAsync(string name)
    {
        if (!CanEditQueue || !CanRun) return Task.FromResult(false);
        var entry = SetupRun.AppendToQueueAsync(repository, snapshot, Setup, Library, snapshot.Seed, name);
        return EditQueueAsync(async () => (await entry).Queue);
    }

    public Task<bool> RemoveQueuedAsync(Guid id)
    {
        int index = Queue.FindIndex(entry => entry.Id == id);
        if (!CanEditQueue || index < 0) return Task.FromResult(false);
        return EditQueueAsync(() => Task.FromResult(SetupRun.RemoveFromQueue(snapshot, index).Queue));
    }

    private async Task<bool> EditQueueAsync(Func<Task<ImmutableList<SetupQueueEntry>>> edit)
    {
        editingQueue = true;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        QueueEditFinished = finished.Task;
        try
        {
            Notify(SetupChange.Run);
            // The setup might have changed while a new stream block was being reserved.
            var queue = await edit();
            snapshot = snapshot with { Queue = queue };
            ScheduleSave(immediate: true);
            await saveTail;
            return true;
        }
        finally
        {
            editingQueue = false;
            finished.SetResult();
            Notify(SetupChange.Run);
        }
    }

    public void StartQueue()
    {
        if (!CanRunQueue) return;
        QueueTotal = Queue.Count;
        QueuePosition = 0;
        CurrentScenario = null;
        queueStopping = false;
        Run = new(SetupRunPhase.Running);
        activeQueue = new(repository, Queue, RunOptions, UpdateQueueAsync);
        RunFinished = CompleteQueueAsync(activeQueue);
        Notify(SetupChange.Run);
    }

    private async Task UpdateQueueAsync(SetupQueueUpdate update)
    {
        Task? saved = null;
        await OnContextAsync(() =>
        {
            var entry = update.Entry;
            bool next = QueuePosition != update.Position;
            QueuePosition = update.Position;
            CurrentScenario = entry;
            var player = entry.Config.Coverage.FirstOrDefault()?.Player ?? 0;
            if (update.Run.Terminal is { } terminal)
            {
                SetRunOutcome(terminal, update.Run.Progress, player, entry.BetLimits, entry.PlayerNames);
                if (terminal.Status == SimulationStatus.StoppedEmpty)
                    Run = Run with { Error = "No finished shoes to save. Scenario kept in queue." };
                else
                {
                    int index = Queue.FindIndex(item => item.Id == entry.Id);
                    snapshot = Run.Phase == SetupRunPhase.Failed
                        ? snapshot with { Queue = Queue.SetItem(index, entry with { LastError = Run.Error }) }
                        : SetupRun.RemoveFromQueue(snapshot, index);
                    ScheduleSave(immediate: true);
                    saved = saveTail;
                }
            }
            else
            {
                var state = new SetupRunState(RunPhase(update.Run.Stage), update.Run.Progress, PlayerIndex: player);
                if (!next && Run == state) return;
                Run = state;
            }
            Notify(SetupChange.Run);
        }).ConfigureAwait(false);
        if (saved != null) await saved.ConfigureAwait(false);
    }

    private async Task CompleteQueueAsync(SetupQueueRun queue)
    {
        string? error = null;
        try { await queue.Completion.ConfigureAwait(false); }
        catch (Exception failure) { error = failure.GetBaseException().Message; }
        await OnContextAsync(() =>
        {
            activeQueue = null;
            if (error != null) Run = new(SetupRunPhase.Failed, Error: error);
            else if (Run.Phase is SetupRunPhase.Running or SetupRunPhase.Stopping or
                SetupRunPhase.PreparingArchive or SetupRunPhase.Saving)
                Run = new(SetupRunPhase.Discarded);
            Notify(SetupChange.Run);
        }).ConfigureAwait(false);
    }
}
