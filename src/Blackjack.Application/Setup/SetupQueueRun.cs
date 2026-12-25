namespace Blackjack.Application;

public sealed record SetupQueueUpdate(SetupQueueEntry Entry, int Position, SetupRunUpdate Run);

public sealed class SetupQueueRun
{
    private readonly object gate = new();
    private SetupRun? current;
    private bool stopping;

    public SetupQueueRun(RunRepository repository, IReadOnlyList<SetupQueueEntry> queue, SimulationRunOptions options,
        Func<SetupQueueUpdate, Task> update)
    {
        var entries = queue.ToArray();
        Completion = Task.Run(async () =>
        {
            for (int index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                SetupRun run;
                lock (gate)
                {
                    if (stopping) break;
                    current = run = SetupRun.Start(repository, entry, options, entries);
                }

                int position = index + 1;
                try
                {
                    await update(new(entry, position, new(null))).ConfigureAwait(false);
                    await foreach (var change in run.ReadUpdatesAsync().ConfigureAwait(false))
                        await update(new(entry, position, change)).ConfigureAwait(false);
                }
                catch
                {
                    run.CancelAndDiscard();
                    throw;
                }
                finally
                {
                    await run.Completion.ConfigureAwait(false);
                    lock (gate) current = null;
                }
            }
        });
    }

    public Task Completion { get; }

    public void Stop(SimulationStopMode mode)
    {
        lock (gate)
        {
            if (stopping) return;
            stopping = true;
            if (mode == SimulationStopMode.StopAndSave) current?.StopAndSave();
            else current?.CancelAndDiscard();
        }
    }
}
