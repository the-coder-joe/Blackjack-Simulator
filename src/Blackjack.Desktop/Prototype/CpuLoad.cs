namespace Blackjack.Desktop;

internal sealed class CpuLoad : IDisposable
{
    private readonly Lock _gate = new();
    private Run? _run;
    private long _lastIterations;
    private bool _disposed;

    public long Iterations
    {
        get
        {
            lock (_gate)
                return _run?.Iterations ?? _lastIterations;
        }
    }

    public int Workers
    {
        get
        {
            lock (_gate)
                return _run?.Workers ?? 0;
        }
    }

    public void Start(int workers)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopCore();

            // Each run owns its counter so an old worker can finish without affecting a restart.
            var run = new Run(Math.Clamp(workers, 1, Environment.ProcessorCount));
            _run = run;
            try
            {
                for (int i = 0; i < run.Workers; i++)
                {
                    new Thread(run.Work)
                    {
                        Name = $"Prototype CPU worker {i + 1}",
                        IsBackground = true,
                        Priority = ThreadPriority.BelowNormal
                    }.Start();
                }
            }
            catch
            {
                StopCore();
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
            StopCore();
    }

    private void StopCore()
    {
        if (_run is null)
            return;

        _run.Stopping = true;
        _lastIterations = _run.Iterations;
        _run = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopCore();
        }
    }

    private sealed class Run(int workers)
    {
        private long _iterations;
        public volatile bool Stopping;
        public int Workers { get; } = workers;
        public long Iterations => Interlocked.Read(ref _iterations);

        public void Work()
        {
            // Count synthetic random draws in batches to limit contention on the shared counter.
            const int batchSize = 16_384;
            var random = new Random();
            while (!Stopping)
            {
                for (int i = 0; i < batchSize; i++)
                    random.Next();

                Interlocked.Add(ref _iterations, batchSize);
            }
        }
    }
}
