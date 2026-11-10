using Avalonia.Threading;

namespace Shotgun.App.Harness;

/// <summary>
/// Measures how long the UI thread is blocked (V1.md 3.5: never more than 50 ms during output). A background thread
/// posts a highest-priority job to the dispatcher, waits until it has run, then posts the next one about 1 ms later;
/// the post-to-run latency of a job is how long the UI thread was busy with something else. The maximum over a window
/// is the longest block (to within the 1 ms poll period). Each run of the job can also sample something on the UI
/// thread (the harness checks the toast never becomes the foreground window).
/// </summary>
internal sealed class UiHeartbeat : IDisposable
{
    private readonly Thread _thread;
    private readonly Action? _onTick;
    private readonly object _lock = new();
    private readonly AutoResetEvent _done = new(false);
    private volatile bool _stop;
    private double _max;
    private string _maxAt = "";
    private long _ticks;
    private double _periodSum;
    private string _phase = "start";

    public UiHeartbeat(Action? onTick = null)
    {
        _onTick = onTick;
        _thread = new Thread(Loop) { IsBackground = true, Name = "ui-heartbeat", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Longest wait for the UI thread since the last <see cref="Reset"/> (ms).</summary>
    public double MaxGapMs
    {
        get
        {
            lock (_lock) return _max;
        }
    }

    /// <summary>The phase label that was current when the longest wait happened.</summary>
    public string MaxGapPhase
    {
        get
        {
            lock (_lock) return _maxAt;
        }
    }

    public long Ticks => Interlocked.Read(ref _ticks);

    /// <summary>Mean time between two heartbeats (ms): the resolution of the measurement.</summary>
    public double MeanPeriodMs
    {
        get
        {
            lock (_lock) return _ticks == 0 ? 0 : _periodSum / _ticks;
        }
    }

    /// <summary>A label for what the harness is doing (reported with the maximum).</summary>
    public string Phase
    {
        set
        {
            lock (_lock) _phase = value;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _max = 0;
            _maxAt = "";
            _ticks = 0;
            _periodSum = 0;
        }
    }

    private void Loop()
    {
        long last = Timing.Now;
        while (!_stop)
        {
            long t0 = Timing.Now;
            Dispatcher.UIThread.Post(() =>
            {
                double latency = Timing.Ms(t0, Timing.Now);
                lock (_lock)
                {
                    if (latency > _max)
                    {
                        _max = latency;
                        _maxAt = _phase;
                    }
                }
                try
                {
                    _onTick?.Invoke();
                }
                finally
                {
                    try
                    {
                        _done.Set();
                    }
                    catch (ObjectDisposedException)
                    {
                        // a last job running after Dispose
                    }
                }
            }, DispatcherPriority.Send);
            // A UI thread blocked for more than 5 s is a failure either way; the latency recorded when it runs says by how much.
            _done.WaitOne(5000);
            long now = Timing.Now;
            lock (_lock)
            {
                _ticks++;
                _periodSum += Timing.Ms(last, now);
            }
            last = now;
            // About 1 ms between posts (Thread.Sleep(1) would be ~15.6 ms at the default timer resolution).
            while (!_stop && Timing.Ms(now, Timing.Now) < 1.0) Thread.Yield();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(6000);
        _done.Dispose();
    }
}
