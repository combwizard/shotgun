using System.Diagnostics;

namespace Shotgun.App;

/// <summary>QPC-backed timing (Stopwatch uses QueryPerformanceCounter on Windows).</summary>
internal static class Timing
{
    public static long MainTimestamp { get; private set; }

    /// <summary>Process creation (kernel time) to Main() entry, in ms.</summary>
    public static double PreMainMs { get; private set; }

    public static void MarkMain()
    {
        MainTimestamp = Stopwatch.GetTimestamp();
        var nowUtc = DateTime.UtcNow;
        try
        {
            using var p = Process.GetCurrentProcess();
            PreMainMs = (nowUtc - p.StartTime.ToUniversalTime()).TotalMilliseconds;
        }
        catch (InvalidOperationException)
        {
            PreMainMs = double.NaN;
        }
    }

    public static long Now => Stopwatch.GetTimestamp();

    public static double SinceMainMs => Ms(MainTimestamp, Stopwatch.GetTimestamp());

    /// <summary>ms from process creation to the given timestamp.</summary>
    public static double SinceProcessStartMs(long ts) => PreMainMs + Ms(MainTimestamp, ts);

    public static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
}
