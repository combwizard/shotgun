namespace Shotgun.Core.Time;

/// <summary>Wall-clock time, injectable so file names, quarantine names and (phase 3) spool retries are testable.</summary>
public interface IClock
{
    /// <summary>Local time with offset (file names use local time).</summary>
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();

    public DateTimeOffset Now => DateTimeOffset.Now;
}
