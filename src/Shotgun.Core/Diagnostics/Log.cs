using System.Globalization;

namespace Shotgun.Core.Diagnostics;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error,
}

/// <summary>Where log lines go. The app installs a rolling file sink (Shotgun.Platform.Windows).</summary>
public interface ILogSink
{
    /// <summary>Must be thread-safe and must not block on I/O.</summary>
    void Write(LogLevel level, string message, Exception? exception);
}

/// <summary>
/// Process-wide logging facade. Rules (V1.md 1.7): never log clipboard contents; never log window
/// titles unless <c>--debug-log-titles</c> was passed, and then only through <see cref="WindowTitle"/>.
/// </summary>
public static class Log
{
    private static volatile ILogSink? s_sink;

    /// <summary>Set by <c>--debug-log-titles</c>. Off by default.</summary>
    public static bool AllowWindowTitles { get; set; }

    public static void SetSink(ILogSink? sink) => s_sink = sink;

    /// <summary>The only way a window title may reach a log line.</summary>
    public static string WindowTitle(string? title) =>
        AllowWindowTitles ? "'" + (title ?? "") + "'" : "<title hidden>";

    public static void Debug(string message) => s_sink?.Write(LogLevel.Debug, message, null);

    public static void Info(string message) => s_sink?.Write(LogLevel.Info, message, null);

    public static void Warn(string message, Exception? exception = null) => s_sink?.Write(LogLevel.Warn, message, exception);

    public static void Error(string message, Exception? exception = null) => s_sink?.Write(LogLevel.Error, message, exception);
}

/// <summary>Log file naming and the 7-day retention rule.</summary>
public static class LogFiles
{
    public const int RetentionDays = 7;
    private const string Prefix = "shotgun-";
    private const string Suffix = ".log";

    public static string FileNameFor(DateOnly date) => Prefix + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Suffix;

    /// <summary>Parses a log file name; null for files that are not ours.</summary>
    public static DateOnly? DateOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if (!fileName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || !fileName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) return null;
        var core = fileName[Prefix.Length..^Suffix.Length];
        return DateOnly.TryParseExact(core, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>Our log files older than the retention window (today counts as day 1 of 7).</summary>
    public static IEnumerable<string> Expired(IEnumerable<string> fileNames, DateOnly today, int retentionDays = RetentionDays)
    {
        ArgumentNullException.ThrowIfNull(fileNames);
        var oldestKept = today.AddDays(-(retentionDays - 1));
        foreach (var f in fileNames)
        {
            if (DateOf(f) is { } d && d < oldestKept) yield return f;
        }
    }
}
