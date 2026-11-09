using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Shotgun.Core.Diagnostics;

namespace Shotgun.Platform.Windows;

/// <summary>
/// Rolling daily log files (<c>logs\shotgun-yyyy-MM-dd.log</c>, kept 7 days, V1.md 1.7). Callers never block on
/// I/O: lines are queued and written by one background thread. Several processes (the --measure harness and its
/// children) may append to the same file.
/// </summary>
public sealed class FileLogSink : ILogSink, IDisposable
{
    private readonly BlockingCollection<(DateTime Time, string Line)> _queue = new(new ConcurrentQueue<(DateTime, string)>(), 10_000);
    private readonly Thread _writer;
    private readonly string _directory;
    private readonly string _role;
    private readonly long _start = Stopwatch.GetTimestamp();
    private StreamWriter? _stream;
    private DateOnly _streamDate;

    public FileLogSink(string directory, string role)
    {
        _directory = directory;
        _role = role;
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "log-writer", Priority = ThreadPriority.BelowNormal };
        _writer.Start();
    }

    public string Directory => _directory;

    /// <summary>Path of today's file.</summary>
    public string CurrentFile => Path.Combine(_directory, LogFiles.FileNameFor(DateOnly.FromDateTime(DateTime.Now)));

    public void Write(LogLevel level, string message, Exception? exception)
    {
        var now = DateTime.Now;
        var lvl = level switch { LogLevel.Debug => "DEBUG", LogLevel.Info => "INFO ", LogLevel.Warn => "WARN ", _ => "ERROR" };
        var sb = new StringBuilder(128);
        sb.Append(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId,6} {_role,-8}] +{Stopwatch.GetElapsedTime(_start).TotalMilliseconds,10:F1} ms {lvl} {message}");
        if (exception != null) sb.Append(" | ").Append(exception.ToString().Replace("\r\n", " | ", StringComparison.Ordinal).Replace("\n", " | ", StringComparison.Ordinal));
        // Never block the caller: if the writer is hopelessly behind, drop the line.
        _queue.TryAdd((now, sb.ToString()));
        Debug.WriteLine(sb.ToString());
    }

    private void WriteLoop()
    {
        try
        {
            System.IO.Directory.CreateDirectory(_directory);
            DeleteExpired(DateOnly.FromDateTime(DateTime.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }

        foreach (var (time, line) in _queue.GetConsumingEnumerable())
        {
            try
            {
                var date = DateOnly.FromDateTime(time);
                if (_stream == null || date != _streamDate) Roll(date);
                _stream?.WriteLine(line);
                if (_queue.Count == 0) _stream?.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                _stream = null;
            }
        }
        _stream?.Dispose();
    }

    private void Roll(DateOnly date)
    {
        _stream?.Dispose();
        var path = Path.Combine(_directory, LogFiles.FileNameFor(date));
        var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _stream = new StreamWriter(fs, new UTF8Encoding(false));
        _streamDate = date;
        DeleteExpired(date);
    }

    private void DeleteExpired(DateOnly today)
    {
        var names = System.IO.Directory.EnumerateFiles(_directory, "shotgun-*.log").Select(Path.GetFileName).OfType<string>();
        foreach (var name in LogFiles.Expired(names, today).ToList())
        {
            try
            {
                File.Delete(Path.Combine(_directory, name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another process may have it open; next roll retries.
            }
        }
    }

    /// <summary>Flushes everything queued so far and closes the file (waits up to 2 s).</summary>
    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }
}
