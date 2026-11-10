using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.IO;

namespace Shotgun.Core.Output.Spool;

/// <summary>
/// Spool and move (V1.md 1.5, 2.5). An image is first made safe on local disk, then moved to its target folder
/// (usually a network share) by one background worker with its own queue, never by the UI thread.
///
/// <para><b>Spooling</b> (<see cref="EnqueueAsync"/>, on the thread pool, local disk only): the PNG goes to
/// <c>spool\&lt;base&gt;~&lt;id&gt;.png</c> through a temp file and an atomic rename, then the sidecar
/// <c>&lt;base&gt;~&lt;id&gt;.json</c> (also temp + rename) records the target folder and base name.</para>
///
/// <para><b>Moving</b> (the worker loop, one attempt at a time): the attempt runs on its own thread so a hung network
/// call cannot stall the loop. It copies the bytes to a temp name inside the target folder and renames that to
/// <c>base.png</c>, or <c>base-1.png</c>, <c>-2</c>... if taken, never overwriting; so a reader of the target never
/// sees a partial file, even across volumes. Then the spool image and, after it, the sidecar are deleted.</para>
///
/// <para><b>States</b>: <see cref="SpoolItemState.Queued"/> (due now) -> <see cref="SpoolItemState.Moving"/> -> delivered
/// (removed) | <see cref="SpoolItemState.WaitingRetry"/> (failed; due after 30 s, 2 min, 10 min, then every 10 min) |
/// <see cref="SpoolItemState.MovingTimedOut"/> (the attempt exceeded the timeout; it keeps running, may still succeed,
/// and blocks further attempts to the same folder until it ends). A delivery to a folder makes every item waiting for
/// that folder due at once (it is reachable again). "Retry now" and startup make every item due. An item whose spool
/// image has disappeared (deleted outside Shotgun) is dropped with its sidecar instead of being retried forever
/// (<see cref="SpoolOutcome.Lost"/>).</para>
///
/// <para><b>No duplicates, no litter</b>: once an attempt has started writing to the target, the image may be there
/// even if the attempt then fails (a share can apply a rename and still answer with an error, or the attempt times
/// out), so every later attempt first looks for an identical file already at the target. The first delivery to a
/// folder in a run, and the first after a failed attempt to it, also deletes this app's own temp files there
/// (<see cref="AtomicFile.IsUniqueTempName"/>) that are older than the move timeout: what a dead attempt left.</para>
///
/// <para><b>Recovery</b> (start of the worker): sidecar + image = retried at once; an image whose sidecar is missing or
/// corrupt is retried to the current save folder (the corrupt sidecar is renamed <c>.bad-&lt;timestamp&gt;</c>); a
/// sidecar without its image is dropped; leftover temp files are deleted. An item that had started an attempt
/// before the crash first looks for an identical file already at the target, so a crash between the target rename
/// and the spool cleanup never produces a duplicate. Recovery never touches the files of an image being spooled right
/// now: <see cref="EnqueueAsync"/> waits for recovery once the worker has started, and an image spooled before
/// <see cref="Start"/> is registered before its first file is written, so recovery skips it.</para>
///
/// Time comes from a <see cref="TimeProvider"/> (tests use a fake one). Events are raised on worker threads.
/// </summary>
public sealed class Spooler : IDisposable
{
    public const string SidecarExtension = ".json";
    private const char IdSeparator = '~';

    private readonly string _directory;
    private readonly IFileSystem _spoolFs;
    private readonly IFileSystem _targetFs;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly List<Entry> _items = [];
    private readonly HashSet<string> _hungTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _writing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cleanedTargets = new(StringComparer.OrdinalIgnoreCase);
    private Task _lastTempCleanup = Task.CompletedTask;
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _recovered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SpoolOptions _options;
    private Task? _loop;
    private bool _disposed;

    /// <param name="directory">The spool folder (local).</param>
    /// <param name="spoolFileSystem">File system of the spool folder.</param>
    /// <param name="targetFileSystem">File system used for target folders (the harness swaps in a blocking or failing one).</param>
    public Spooler(string directory, IFileSystem spoolFileSystem, IFileSystem targetFileSystem, TimeProvider time, SpoolOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _directory = directory;
        _spoolFs = spoolFileSystem ?? throw new ArgumentNullException(nameof(spoolFileSystem));
        _targetFs = targetFileSystem ?? throw new ArgumentNullException(nameof(targetFileSystem));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _options = options ?? new SpoolOptions();
    }

    public string Directory => _directory;

    public SpoolOptions Options
    {
        get => Volatile.Read(ref _options);
        set => Volatile.Write(ref _options, value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>Raised on a worker thread after every change (never under the queue's lock).</summary>
    public event Action<SpoolEvent>? Changed;

    /// <summary>Completes once startup recovery has run (it runs first on the worker).</summary>
    public Task Recovered => _recovered.Task;

    /// <summary>Tests: the worker is idle, waiting for a signal and (if not null) a timer for this due time.</summary>
    internal event Action<DateTimeOffset?>? Parked;

    /// <summary>Tests: the most recent clean-up of leftover temp files in a target folder.</summary>
    internal Task LastTempCleanup
    {
        get
        {
            lock (_lock) return _lastTempCleanup;
        }
    }

    public int PendingCount
    {
        get
        {
            lock (_lock) return _items.Count;
        }
    }

    /// <summary>Every item still in the spool, oldest first.</summary>
    public IReadOnlyList<SpoolItemInfo> Snapshot()
    {
        lock (_lock) return _items.OrderBy(e => e.Sidecar.CreatedUtc).Select(e => e.Info()).ToList();
    }

    /// <summary>Starts the worker: recovery first (pending items are retried at once), then the move loop.</summary>
    /// <param name="recoveryFolder">Save folder for images whose sidecar is missing or corrupt (read on the worker).</param>
    public void Start(Func<string> recoveryFolder)
    {
        ArgumentNullException.ThrowIfNull(recoveryFolder);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loop != null) throw new InvalidOperationException("already started");
        Volatile.Write(ref _loop, Task.Run(() => LoopAsync(recoveryFolder)));
    }

    // ------------------------------------------------------------------ public operations

    /// <summary>
    /// Writes the image into the spool (thread pool, local disk) and queues its move. Completes when the image is
    /// safe on local disk; <see cref="SpoolTicket.FirstAttempt"/> completes when the first move has a result.
    /// Throws if the spool itself cannot be written.
    /// </summary>
    public async Task<SpoolTicket> EnqueueAsync(ReadOnlyMemory<byte> data, string targetFolder, string baseName, string extension, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(targetFolder);
        ArgumentException.ThrowIfNullOrEmpty(baseName);
        ArgumentException.ThrowIfNullOrEmpty(extension);
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Recovery reads the whole spool and would take an image written meanwhile for an orphan (or recover it a second
        // time). It runs once, on local disk, before anything else on the worker, so this wait is short.
        if (Volatile.Read(ref _loop) != null) await _recovered.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        var entry = await Task.Run(() => WriteToSpool(data, targetFolder, baseName, extension), cancellationToken).ConfigureAwait(false);
        SpoolItemInfo info;
        int count;
        lock (_lock)
        {
            _writing.Remove(entry.Id);
            _items.Add(entry);
            info = entry.Info();
            count = _items.Count;
        }
        Log.Info($"spool: queued {Path.GetFileName(entry.ImagePath)} ({data.Length} bytes) for {targetFolder}");
        Raise(new SpoolEvent(SpoolEventKind.Spooled, info, null, null, false, count));
        _signal.Release();
        return new SpoolTicket(info, entry.FirstAttempt.Task);
    }

    /// <summary>
    /// Makes every pending item due now. Completes when each has had an attempt (or could not have one because an
    /// earlier attempt to its folder is still hanging), with one result per item.
    /// </summary>
    public async Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync()
    {
        var waits = new List<Task<SpoolAttemptResult>>();
        var immediate = new List<(TaskCompletionSource<SpoolAttemptResult> Tcs, SpoolAttemptResult Result)>();
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            foreach (var e in _items)
            {
                var tcs = new TaskCompletionSource<SpoolAttemptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                waits.Add(tcs.Task);
                if (e.State == SpoolItemState.MovingTimedOut)
                {
                    immediate.Add((tcs, e.Pending("an earlier attempt to this folder has not finished yet")));
                    continue;
                }
                e.Waiters.Add(tcs);
                if (e.State is SpoolItemState.Queued or SpoolItemState.WaitingRetry) e.DueUtc = now;
            }
        }
        foreach (var (tcs, r) in immediate) tcs.TrySetResult(r);
        Log.Info($"spool: retry now ({waits.Count} pending)");
        _signal.Release();
        return await Task.WhenAll(waits).ConfigureAwait(false);
    }

    /// <summary>Removes an item and deletes its spool files (harness clean-up). False if it is not pending.</summary>
    public bool Remove(string itemId)
    {
        Entry? e;
        int count;
        lock (_lock)
        {
            e = _items.FirstOrDefault(x => x.Id == itemId);
            if (e == null) return false;
            _items.Remove(e);
            count = _items.Count;
        }
        AtomicFile.TryDelete(_spoolFs, e.ImagePath);
        AtomicFile.TryDelete(_spoolFs, e.SidecarPath);
        var r = e.Pending("removed from the spool");
        List<TaskCompletionSource<SpoolAttemptResult>> waiters;
        lock (_lock) waiters = e.TakeWaiters();
        e.FirstAttempt.TrySetResult(r);
        foreach (var w in waiters) w.TrySetResult(r);
        Log.Info($"spool: removed {e.Id}");
        Raise(new SpoolEvent(SpoolEventKind.Removed, e.Info(), null, null, false, count));
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        // The loop and any hung attempt are left to finish on their own: never block the caller (it is the UI thread on quit).
    }

    // ------------------------------------------------------------------ the worker loop

    private async Task LoopAsync(Func<string> recoveryFolder)
    {
        try
        {
            RecoverAtStartup(recoveryFolder);
        }
        catch (Exception ex)
        {
            Log.Error("spool: recovery failed", ex);
        }
        finally
        {
            _recovered.TrySetResult();
        }

        while (!_stop.IsCancellationRequested)
        {
            Entry? next = null;
            DateTimeOffset? wake = null;
            List<(Entry Entry, SpoolAttemptResult Result, List<TaskCompletionSource<SpoolAttemptResult>> Waiters)>? blocked = null;
            lock (_lock)
            {
                var now = _time.GetUtcNow();
                foreach (var e in _items)
                {
                    if (e.State is not (SpoolItemState.Queued or SpoolItemState.WaitingRetry)) continue;
                    if (_hungTargets.Contains(e.Sidecar.TargetFolder))
                    {
                        // Its folder has an attempt hanging: report it as waiting rather than starting another one.
                        if (!e.FirstAttempt.Task.IsCompleted || e.Waiters.Count > 0)
                            (blocked ??= []).Add((e, e.Pending("the folder has not answered an earlier save yet"), e.TakeWaiters()));
                        continue;
                    }
                    if (e.DueUtc <= now)
                    {
                        if (next == null || e.DueUtc < next.DueUtc) next = e;
                    }
                    else if (wake == null || e.DueUtc < wake)
                    {
                        wake = e.DueUtc;
                    }
                }
                if (next != null) next.State = SpoolItemState.Moving;
            }
            if (blocked != null)
            {
                foreach (var (e, r, waiters) in blocked)
                {
                    e.FirstAttempt.TrySetResult(r);
                    foreach (var w in waiters) w.TrySetResult(r);
                }
            }
            if (next != null)
            {
                try
                {
                    await AttemptAsync(next).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Error($"spool: unexpected error handling {next.Id}", ex);
                    Fail(next, ex.Message);
                }
                continue;
            }
            await WaitForWorkAsync(wake).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for a signal (new item, retry now, a finished attempt) or until <paramref name="wake"/>.</summary>
    private async Task WaitForWorkAsync(DateTimeOffset? wake)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            var signal = _signal.WaitAsync(cts.Token);
            if (wake is { } at)
            {
                // The delay is taken from the clock at the moment the timer is created (not when the due time was
                // found), so time that passed in between is not waited for twice.
                var delay = at - _time.GetUtcNow();
                if (delay > TimeSpan.Zero)
                {
                    var timer = Task.Delay(delay, _time, cts.Token);
                    if (!signal.IsCompleted) RaiseParked(at);
                    await Task.WhenAny(signal, timer).ConfigureAwait(false);
                }
            }
            else
            {
                if (!signal.IsCompleted) RaiseParked(null);
                await signal.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
        finally
        {
            cts.Cancel();
        }
    }

    private async Task AttemptAsync(Entry e)
    {
        SpoolSidecar sc;
        bool mayHaveLanded;
        lock (_lock)
        {
            e.Sidecar = e.Sidecar with { Attempts = e.Sidecar.Attempts + 1, NextAttemptUtc = null };
            sc = e.Sidecar;
            mayHaveLanded = e.MayHaveLanded;
        }
        // Persisted before the attempt: after a crash, recovery knows the image may already be at the target.
        TryWriteSidecar(e.SidecarPath, sc);
        var timeout = Options.MoveTimeout;
        long t0 = Stopwatch.GetTimestamp();
        var attempt = Task.Factory.StartNew(() => MoveToTarget(e, sc, mayHaveLanded), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var final = await attempt.WaitAsync(timeout, _time).ConfigureAwait(false);
            Log.Info($"spool: moved {e.Id} to {final} in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0} ms (attempt {sc.Attempts})");
            Complete(e, final, late: false);
        }
        catch (TimeoutException)
        {
            TimedOut(e, attempt, timeout);
        }
        catch (SpoolImageMissingException ex)
        {
            Drop(e, ex);
        }
        catch (Exception ex)
        {
            Log.Warn($"spool: attempt {sc.Attempts} for {e.Id} to {sc.TargetFolder} failed after {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0} ms: {ex.GetType().Name}: {ex.Message}");
            Fail(e, ex.Message);
        }
    }

    /// <summary>Runs on the attempt's own thread. Returns the final path at the target.</summary>
    private string MoveToTarget(Entry e, SpoolSidecar sc, bool mayHaveLanded)
    {
        byte[] bytes;
        try
        {
            bytes = _spoolFs.ReadAllBytes(e.ImagePath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // The local copy is gone (deleted by hand, or by a disk cleaner): no retry can ever succeed. A missing
            // target folder or share is an ordinary, retryable failure; it can only come from _targetFs below.
            throw new SpoolImageMissingException(e.ImagePath, ex);
        }
        var folder = sc.TargetFolder;
        _targetFs.CreateDirectory(folder);
        if (mayHaveLanded && FindIdentical(folder, sc.BaseName, sc.Extension, bytes) is { } existing)
        {
            Log.Info($"spool: {Path.GetFileName(e.ImagePath)} is already at {existing} (an earlier attempt finished); not copying again");
            return existing;
        }
        // From here on the image can reach the target even if this attempt then reports a failure (a share that applies
        // the rename but answers with an error), so the next attempt looks for it first. After a crash, the Attempts
        // count persisted before every attempt tells recovery the same.
        lock (_lock) e.MayHaveLanded = true;
        var tmp = AtomicFile.UniqueTempPath(folder, sc.BaseName);
        try
        {
            _targetFs.WriteAllBytes(tmp, bytes);
        }
        catch
        {
            AtomicFile.TryDelete(_targetFs, tmp);
            throw;
        }
        return AtomicFile.MoveUnique(_targetFs, tmp, folder, sc.BaseName, sc.Extension);
    }

    private string? FindIdentical(string folder, string baseName, string extension, byte[] bytes)
    {
        for (int i = 0; i < 1000; i++)
        {
            var candidate = Path.Combine(folder, AtomicFile.CandidateName(baseName, extension, i));
            if (!_targetFs.FileExists(candidate)) return null;
            if (_targetFs.GetLength(candidate) == bytes.Length && _targetFs.ReadAllBytes(candidate).AsSpan().SequenceEqual(bytes)) return candidate;
        }
        return null;
    }

    // ------------------------------------------------------------------ outcomes

    private void Complete(Entry e, string finalPath, bool late)
    {
        StartTempCleanup(e.Sidecar.TargetFolder);
        // Image first, then the sidecar: a crash in between leaves a sidecar alone, which recovery drops. If the image
        // cannot be deleted, the sidecar stays too, and recovery finds the identical file at the target.
        bool imageGone = TryDeleteSpoolFile(e.ImagePath);
        if (imageGone) TryDeleteSpoolFile(e.SidecarPath);
        SpoolItemInfo info;
        int count;
        bool isRetry;
        List<TaskCompletionSource<SpoolAttemptResult>> waiters;
        lock (_lock)
        {
            if (!_items.Remove(e)) return; // removed meanwhile
            var now = _time.GetUtcNow();
            foreach (var other in _items)
            {
                if (other.State == SpoolItemState.WaitingRetry && string.Equals(other.Sidecar.TargetFolder, e.Sidecar.TargetFolder, StringComparison.OrdinalIgnoreCase))
                    other.DueUtc = now; // the folder is reachable again
            }
            info = e.Info();
            count = _items.Count;
            isRetry = late || e.FromRecovery || e.Sidecar.Attempts > 1;
            waiters = e.TakeWaiters();
        }
        var result = new SpoolAttemptResult(e.Id, SpoolOutcome.Delivered, e.ImagePath, e.Sidecar.TargetFolder, finalPath, null, late);
        e.FirstAttempt.TrySetResult(result);
        foreach (var w in waiters) w.TrySetResult(result);
        if (late) Log.Info($"spool: {e.Id} reached {finalPath} after its attempt had timed out");
        Raise(new SpoolEvent(SpoolEventKind.Delivered, info, finalPath, null, isRetry, count));
        _signal.Release();
    }

    private void Fail(Entry e, string error)
    {
        SpoolSidecar sc;
        SpoolItemInfo info;
        int count;
        TimeSpan delay;
        List<TaskCompletionSource<SpoolAttemptResult>> waiters;
        lock (_lock)
        {
            if (!_items.Contains(e)) return;
            _cleanedTargets.Remove(e.Sidecar.TargetFolder); // the attempt may have left a temp file there
            var now = _time.GetUtcNow();
            int failures = e.Sidecar.Failures + 1;
            delay = Options.DelayAfterFailure(failures);
            e.Sidecar = e.Sidecar with { Failures = failures, LastError = error, NextAttemptUtc = now + delay };
            e.State = SpoolItemState.WaitingRetry;
            e.DueUtc = now + delay;
            sc = e.Sidecar;
            info = e.Info();
            count = _items.Count;
            waiters = e.TakeWaiters();
        }
        TryWriteSidecar(e.SidecarPath, sc);
        Log.Info($"spool: {e.Id} stays in the spool (failure {sc.Failures}); next attempt in {Describe(delay)}");
        var r = e.Pending(error);
        e.FirstAttempt.TrySetResult(r);
        foreach (var w in waiters) w.TrySetResult(r);
        Raise(new SpoolEvent(SpoolEventKind.AttemptFailed, info, null, error, false, count));
    }

    private void TimedOut(Entry e, Task<string> attempt, TimeSpan timeout)
    {
        string error = $"The folder did not respond within {Describe(timeout)}";
        SpoolSidecar sc;
        SpoolItemInfo info;
        int count;
        List<TaskCompletionSource<SpoolAttemptResult>> waiters;
        lock (_lock)
        {
            e.State = SpoolItemState.MovingTimedOut;
            e.MayHaveLanded = true;
            e.Sidecar = e.Sidecar with { Failures = e.Sidecar.Failures + 1, LastError = error, NextAttemptUtc = null };
            _hungTargets.Add(e.Sidecar.TargetFolder);
            _cleanedTargets.Remove(e.Sidecar.TargetFolder);
            sc = e.Sidecar;
            info = e.Info();
            count = _items.Count;
            waiters = e.TakeWaiters();
        }
        TryWriteSidecar(e.SidecarPath, sc);
        Log.Warn($"spool: attempt {sc.Attempts} for {e.Id} to {sc.TargetFolder} timed out after {Describe(timeout)}; the image stays in the spool and the attempt keeps running");
        var r = e.Pending(error);
        e.FirstAttempt.TrySetResult(r);
        foreach (var w in waiters) w.TrySetResult(r);
        Raise(new SpoolEvent(SpoolEventKind.TimedOut, info, null, error, false, count));
        _ = attempt.ContinueWith(t => HungAttemptEnded(e, t), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void HungAttemptEnded(Entry e, Task<string> attempt)
    {
        lock (_lock) _hungTargets.Remove(e.Sidecar.TargetFolder);
        if (attempt.IsCompletedSuccessfully)
        {
            Complete(e, attempt.Result, late: true);
            return;
        }
        if (attempt.Exception?.InnerException is SpoolImageMissingException missing)
        {
            Drop(e, missing);
            _signal.Release();
            return;
        }
        string error = attempt.Exception?.GetBaseException().Message ?? "cancelled";
        Log.Warn($"spool: the timed-out attempt for {e.Id} ended with an error: {error}");
        SpoolSidecar? sc = null;
        SpoolItemInfo? info = null;
        int count = 0;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_items.Contains(e))
            {
                var delay = Options.DelayAfterFailure(e.Sidecar.Failures);
                e.Sidecar = e.Sidecar with { LastError = error, NextAttemptUtc = now + delay };
                e.State = SpoolItemState.WaitingRetry;
                e.DueUtc = now + delay;
                sc = e.Sidecar;
                info = e.Info();
            }
            // Items that were held back by the hung attempt: the folder is evidently unreachable, so back off.
            foreach (var other in _items)
            {
                if (other != e && other.State is SpoolItemState.Queued or SpoolItemState.WaitingRetry
                    && string.Equals(other.Sidecar.TargetFolder, e.Sidecar.TargetFolder, StringComparison.OrdinalIgnoreCase))
                {
                    var due = now + Options.DelayAfterFailure(Math.Max(1, other.Sidecar.Failures));
                    if (other.DueUtc < due) other.DueUtc = due;
                }
            }
            count = _items.Count;
        }
        if (sc != null) TryWriteSidecar(e.SidecarPath, sc);
        if (info != null) Raise(new SpoolEvent(SpoolEventKind.AttemptFailed, info, null, error, false, count));
        _signal.Release();
    }

    /// <summary>The spool image is gone: drops the item and its sidecar (nothing can ever be delivered).</summary>
    private void Drop(Entry e, SpoolImageMissingException reason)
    {
        const string error = "The image in the spool is gone (it was deleted outside Shotgun), so there is nothing left to save";
        SpoolItemInfo info;
        int count;
        List<TaskCompletionSource<SpoolAttemptResult>> waiters;
        lock (_lock)
        {
            if (!_items.Remove(e)) return; // removed meanwhile
            info = e.Info();
            count = _items.Count;
            waiters = e.TakeWaiters();
        }
        TryDeleteSpoolFile(e.SidecarPath);
        Log.Warn($"spool: {e.Id} dropped: its spool image {Path.GetFileName(reason.ImagePath)} no longer exists ({reason.InnerException?.GetType().Name})");
        var r = new SpoolAttemptResult(e.Id, SpoolOutcome.Lost, e.ImagePath, e.Sidecar.TargetFolder, null, error, false);
        e.FirstAttempt.TrySetResult(r);
        foreach (var w in waiters) w.TrySetResult(r);
        Raise(new SpoolEvent(SpoolEventKind.Dropped, info, null, error, false, count));
    }

    /// <summary>
    /// After a delivery to <paramref name="folder"/>: deletes our own temp files there that a dead attempt left (a hung
    /// share, a crash). Once per run and again after each failed attempt to that folder, so a share is not listed on
    /// every save; only names <see cref="AtomicFile.UniqueTempPath"/> produces, and only files older than the move
    /// timeout (an attempt still writing one is younger). On its own thread: the folder may be a slow share.
    /// </summary>
    private void StartTempCleanup(string folder)
    {
        lock (_lock)
        {
            if (!_cleanedTargets.Add(folder)) return;
        }
        var cutoff = _time.GetUtcNow() - Options.MoveTimeout;
        var task = Task.Factory.StartNew(() => DeleteStaleTemps(folder, cutoff), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        lock (_lock) _lastTempCleanup = task;
    }

    private void DeleteStaleTemps(string folder, DateTimeOffset cutoff)
    {
        int deleted = 0;
        try
        {
            foreach (var f in _targetFs.EnumerateFiles(folder, ".*.tmp").ToList())
            {
                if (!AtomicFile.IsUniqueTempName(Path.GetFileName(f))) continue;
                try
                {
                    if (_targetFs.GetLastWriteTimeUtc(f) >= cutoff) continue;
                    _targetFs.Delete(f);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"spool: could not delete the leftover temp file {Path.GetFileName(f)} in {folder}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            // Best effort: a share that fails here fails the next move too, and that is reported there.
            Log.Warn($"spool: could not look for leftover temp files in {folder}: {ex.GetType().Name}: {ex.Message}");
        }
        if (deleted > 0) Log.Info($"spool: deleted {deleted} leftover temp file{(deleted == 1 ? "" : "s")} of earlier attempts in {folder}");
    }

    // ------------------------------------------------------------------ spool files

    private Entry WriteToSpool(ReadOnlyMemory<byte> data, string targetFolder, string baseName, string extension)
    {
        var id = baseName + IdSeparator + Guid.NewGuid().ToString("N")[..8];
        // Registered before its first file exists, so a recovery that is running leaves every file of this id alone.
        lock (_lock) _writing.Add(id);
        try
        {
            _spoolFs.CreateDirectory(_directory);
            var image = Path.Combine(_directory, id + extension);
            AtomicFile.Write(_spoolFs, image, data.Span);
            var sc = new SpoolSidecar { TargetFolder = targetFolder, BaseName = baseName, Extension = extension, CreatedUtc = _time.GetUtcNow() };
            var sidecar = Path.Combine(_directory, id + SidecarExtension);
            TryWriteSidecar(sidecar, sc);
            return new Entry(id, image, sidecar, sc) { DueUtc = _time.GetUtcNow() };
        }
        catch
        {
            lock (_lock) _writing.Remove(id);
            throw;
        }
    }

    /// <summary>The id is being spooled right now or is already queued: recovery must not touch its files.</summary>
    private bool IsTracked(string id)
    {
        lock (_lock) return _writing.Contains(id) || _items.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private void RecoverAtStartup(Func<string> recoveryFolder)
    {
        var files = _spoolFs.EnumerateFiles(_directory, "*").ToList();
        if (files.Count == 0) return;
        var now = _time.GetUtcNow();
        var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sidecars = new List<string>();
        int tempDeleted = 0, dropped = 0, quarantined = 0;
        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            if (name.StartsWith('.') && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                if (AtomicFile.TempFileFor(name) is { } of && IsTracked(Path.GetFileNameWithoutExtension(of))) continue; // being written now
                AtomicFile.TryDelete(_spoolFs, f); // an interrupted spool write
                tempDeleted++;
                continue;
            }
            if (IsTracked(Path.GetFileNameWithoutExtension(name))) continue; // being spooled now, or already queued
            var ext = Path.GetExtension(name);
            if (ext.Equals(SidecarExtension, StringComparison.OrdinalIgnoreCase)) sidecars.Add(f);
            else if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase)) images[Path.GetFileNameWithoutExtension(name)] = f;
        }

        var recovered = new List<Entry>();
        foreach (var sidecar in sidecars)
        {
            var stem = Path.GetFileNameWithoutExtension(sidecar);
            var sc = TryReadSidecar(sidecar, out var reason);
            if (sc == null)
            {
                var bad = sidecar + ".bad-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                try
                {
                    _spoolFs.Move(sidecar, bad, overwrite: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AtomicFile.TryDelete(_spoolFs, sidecar);
                }
                quarantined++;
                Log.Warn($"spool: corrupt sidecar {Path.GetFileName(sidecar)} ({reason}); renamed to {Path.GetFileName(bad)}");
                continue; // its image (if any) is recovered below as an orphan
            }
            if (!images.Remove(stem, out var image))
            {
                AtomicFile.TryDelete(_spoolFs, sidecar);
                dropped++;
                Log.Info($"spool: sidecar {Path.GetFileName(sidecar)} has no image (already delivered); dropped");
                continue;
            }
            recovered.Add(new Entry(stem, image, sidecar, sc) { DueUtc = now, MayHaveLanded = sc.Attempts > 0, FromRecovery = true });
        }

        string? fallback = null;
        foreach (var (stem, image) in images)
        {
            fallback ??= recoveryFolder();
            int sep = stem.LastIndexOf(IdSeparator);
            var baseName = FileNameSanitizer.Sanitize(sep > 0 ? stem[..sep] : stem).Name;
            if (baseName.Length == 0) baseName = "Shotgun";
            var sc = new SpoolSidecar
            {
                TargetFolder = fallback,
                BaseName = baseName,
                Extension = Path.GetExtension(image),
                CreatedUtc = now,
                Recovered = true,
                LastError = "the sidecar was missing or corrupt, so the current save folder is used",
            };
            var sidecar = Path.Combine(_directory, stem + SidecarExtension);
            TryWriteSidecar(sidecar, sc);
            recovered.Add(new Entry(stem, image, sidecar, sc) { DueUtc = now, MayHaveLanded = true, FromRecovery = true });
            Log.Warn($"spool: {Path.GetFileName(image)} had no valid sidecar; it goes to the current save folder {fallback}");
        }

        int count;
        lock (_lock)
        {
            _items.AddRange(recovered.OrderBy(e => e.Sidecar.CreatedUtc)
                .Where(e => !_writing.Contains(e.Id) && !_items.Any(x => string.Equals(x.Id, e.Id, StringComparison.OrdinalIgnoreCase))));
            count = _items.Count;
        }
        Log.Info($"spool: startup recovery: {recovered.Count} pending (retried now), {dropped} stale sidecars dropped, {quarantined} corrupt sidecars quarantined, {tempDeleted} temp files deleted");
        if (recovered.Count > 0 || quarantined > 0) Raise(new SpoolEvent(SpoolEventKind.Recovered, null, null, null, false, count));
    }

    private SpoolSidecar? TryReadSidecar(string path, out string reason)
    {
        try
        {
            var sc = JsonSerializer.Deserialize(_spoolFs.ReadAllBytes(path), SpoolJsonContext.File.SpoolSidecar);
            if (sc == null)
            {
                reason = "null";
                return null;
            }
            if (string.IsNullOrWhiteSpace(sc.TargetFolder) || string.IsNullOrWhiteSpace(sc.BaseName) || string.IsNullOrWhiteSpace(sc.Extension))
            {
                reason = "target folder, base name or extension missing";
                return null;
            }
            if (sc.BaseName.IndexOfAny(['\\', '/', ':']) >= 0 || sc.Extension.IndexOfAny(['\\', '/', ':']) >= 0)
            {
                reason = "base name or extension contains a path separator";
                return null;
            }
            reason = "";
            return sc;
        }
        catch (JsonException ex)
        {
            reason = ex.Message;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = ex.Message;
            return null;
        }
    }

    private void TryWriteSidecar(string path, SpoolSidecar sc)
    {
        try
        {
            AtomicFile.Write(_spoolFs, path, JsonSerializer.SerializeToUtf8Bytes(sc, SpoolJsonContext.File.SpoolSidecar));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"spool: could not write sidecar {Path.GetFileName(path)}", ex);
        }
    }

    private bool TryDeleteSpoolFile(string path)
    {
        try
        {
            _spoolFs.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"spool: could not delete {Path.GetFileName(path)}", ex);
            return false;
        }
    }

    private void RaiseParked(DateTimeOffset? wake)
    {
        try
        {
            Parked?.Invoke(wake);
        }
        catch (Exception ex)
        {
            Log.Error("spool: parked handler threw", ex);
        }
    }

    private void Raise(SpoolEvent e)
    {
        try
        {
            Changed?.Invoke(e);
        }
        catch (Exception ex)
        {
            Log.Error("spool: event handler threw", ex);
        }
    }

    internal static string Describe(TimeSpan t) =>
        t.TotalMinutes >= 1 && t.Seconds == 0 ? $"{t.TotalMinutes:0} min"
        : t.TotalSeconds >= 1 ? $"{t.TotalSeconds:0.#} s"
        : $"{t.TotalMilliseconds:0} ms";

    /// <summary>One spooled image. Mutable state is guarded by the queue's lock.</summary>
    private sealed class Entry(string id, string imagePath, string sidecarPath, SpoolSidecar sidecar)
    {
        public string Id { get; } = id;

        public string ImagePath { get; } = imagePath;

        public string SidecarPath { get; } = sidecarPath;

        public SpoolSidecar Sidecar { get; set; } = sidecar;

        public SpoolItemState State { get; set; } = SpoolItemState.Queued;

        public DateTimeOffset DueUtc { get; set; }

        /// <summary>An attempt may already have put the image at the target (recovery, or an attempt that timed out).</summary>
        public bool MayHaveLanded { get; set; }

        public bool FromRecovery { get; init; }

        public TaskCompletionSource<SpoolAttemptResult> FirstAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<TaskCompletionSource<SpoolAttemptResult>> Waiters { get; } = [];

        public List<TaskCompletionSource<SpoolAttemptResult>> TakeWaiters()
        {
            var w = Waiters.ToList();
            Waiters.Clear();
            return w;
        }

        public SpoolAttemptResult Pending(string error) => new(Id, SpoolOutcome.Pending, ImagePath, Sidecar.TargetFolder, null, error, false);

        public SpoolItemInfo Info() => new(Id, ImagePath, Sidecar.TargetFolder, Sidecar.BaseName + Sidecar.Extension, State,
            Sidecar.Attempts, Sidecar.Failures, State == SpoolItemState.WaitingRetry ? DueUtc : null, Sidecar.LastError, Sidecar.CreatedUtc, Sidecar.Recovered);
    }
}

/// <summary>An item's spool image could not be read because it no longer exists (never a target-side error).</summary>
internal sealed class SpoolImageMissingException(string imagePath, Exception inner) : IOException($"spool image missing: {imagePath}", inner)
{
    public string ImagePath { get; } = imagePath;
}
