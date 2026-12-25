using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Blackjack.Desktop.Views;

public partial class MainWindow
{
    // Fixed storage keeps measurement allocations out of the animation callback.
    private readonly double[] _samples = new double[4096], _sorted = new double[4096];
    private long _sampleCount, _previous, _startBytes, _sweepStart;
    private int _spikes, _collections, _sizeChanges;
    private double _worst;
    private Size _original;
    private bool _frozen;

    private void BeginSampling()
    {
        _frozen = false;
        _sampleCount = _previous = 0;
        _spikes = _sizeChanges = 0;
        _worst = 0;
        _collections = GC.CollectionCount(0);
        _startBytes = GC.GetTotalAllocatedBytes();
    }

    private void ResetMetrics(object? sender, RoutedEventArgs e)
    {
        BeginSampling();
        _editMs = 0;
        UpdateMetrics();
    }

    private void Frame(TimeSpan unused)
    {
        if (_closed) return;
        var now = Stopwatch.GetTimestamp();
        if (!_frozen && WindowState != WindowState.Minimized)
        {
            if (_previous != 0)
            {
                var gap = Stopwatch.GetElapsedTime(_previous, now).TotalMilliseconds;
                _samples[_sampleCount++ % _samples.Length] = gap;
                _worst = Math.Max(_worst, gap);
                if (gap > 33) _spikes++;
            }
            _previous = now;
        }
        else _previous = 0;

        if (_sweepStart != 0)
        {
            double seconds = Stopwatch.GetElapsedTime(_sweepStart, now).TotalSeconds;
            if (seconds >= 10 || WindowState != WindowState.Normal)
                EndSweep();
            else
            {
                Width = _original.Width - Math.Round((_original.Width - MinWidth) * Wave(seconds * 0.5));
                Height = _original.Height - Math.Round((_original.Height - MinHeight) * Wave(seconds * 0.7));
            }
        }
        RequestAnimationFrame(Frame);
    }

    private static double Wave(double cycles) => (1 - Math.Cos(Math.Tau * cycles)) / 2;

    private void ToggleSweep(object? sender, RoutedEventArgs e)
    {
        if (_sweepStart != 0) { EndSweep(); return; }
        if (WindowState != WindowState.Normal || (ClientSize.Width <= MinWidth && ClientSize.Height <= MinHeight))
        {
            Hint.Text = "Restore the window and enlarge it before running the resize test.";
            return;
        }
        _original = ClientSize;
        SweepButton.Content = "Stop test";
        BeginSampling();
        SizeChanged += RecordResize;
        _sweepStart = Stopwatch.GetTimestamp();
    }

    private void RecordResize(object? sender, SizeChangedEventArgs e) => _sizeChanges++;

    private void EndSweep()
    {
        SizeChanged -= RecordResize;
        _sweepStart = 0;
        _frozen = true;
        Width = _original.Width;
        Height = _original.Height;
        SweepButton.Content = "Resize test · 10 s";
        UpdateMetrics();
    }

    private void Refresh(object? sender, EventArgs e)
    {
        if (_load.Workers > 0)
        {
            var now = Stopwatch.GetTimestamp();
            long iterations = _load.Iterations;
            double rate = (iterations - _lastIterations) / Stopwatch.GetElapsedTime(_rateStart, now).TotalSeconds;
            Rate.Text = $"{rate / 1e6:N0} M draws/s";
            _lastIterations = iterations;
            _rateStart = now;
        }
        if (!_frozen) UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        int n = (int)Math.Min(_sampleCount, _samples.Length);
        Array.Copy(_samples, _sorted, n);
        Array.Sort(_sorted, 0, n);
        double P(double p) => n == 0 ? 0 : _sorted[(int)Math.Ceiling(n * p) - 1];
        string mode = _frozen ? "Test held" : _sweepStart == 0 ? "Live" : "Resizing";
        Timing.Text = $"{mode}  ·  UI gaps (ms)     p95  {P(.95):F1}     p99  {P(.99):F1}     Max  {_worst:F1}     >33 ms  {_spikes}";
        var mb = (GC.GetTotalAllocatedBytes() - _startBytes) / 1e6;
        string edit = _editMs > 0 ? $"{_editMs:F2} ms" : "—";
        Detail.Text = $"{_sampleCount:N0} samples   ·   {mb:F1} MB allocated   ·   Gen 0 GC  {GC.CollectionCount(0) - _collections}   ·   Last edit  {edit}";
    }
}
