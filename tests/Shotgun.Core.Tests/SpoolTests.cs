using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Shotgun.Core.Output.Spool;

namespace Shotgun.Core.Tests;

/// <summary>
/// The spool state machine (V1.md 1.5) with an in-memory spool, a gated in-memory target and a fake clock:
/// success, collisions, the timeout, the 30 s / 2 min / 10 min / 10 min backoff, retry now, startup retry, crash
/// recovery, corrupt sidecars.
/// </summary>
public sealed class SpoolTests : IDisposable
{
    private const string SpoolDir = @"C:\fake\local\spool";
    private const string Target = @"\\nas\shots";
    private const string Fallback = @"C:\fake\pictures\Shotgun";
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeFileSystem _spool = new();
    private readonly FakeFileSystem _targetStore = new();
    private readonly GatedFileSystem _target;
    private readonly FakeTimeProvider _time = new(T0);
    private readonly List<SpoolEvent> _events = [];
    private Spooler? _spooler;

    public SpoolTests() => _target = new GatedFileSystem(_targetStore);

    public void Dispose()
    {
        _spooler?.Dispose();
        _target.Dispose();
    }

    /// <summary>Starts and waits for startup recovery (before it, nothing is pending yet).</summary>
    private async Task<Spooler> StartRecovered()
    {
        var s = Start();
        await Within(s.Recovered.ContinueWith(_ => true, TaskScheduler.Default), "recovery");
        return s;
    }

    private Spooler Start()
    {
        _spooler = new Spooler(SpoolDir, _spool, _target, _time);
        _spooler.Changed += e =>
        {
            lock (_events) _events.Add(e);
        };
        _spooler.Start(() => Fallback);
        return _spooler;
    }

    private static byte[] Png(int seed) => Encoding.UTF8.GetBytes($"\x89PNG fake image {seed}");

    private static async Task WaitFor(Func<bool> condition, string what, int ms = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("timed out waiting for " + what);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private static async Task<T> Within<T>(Task<T> task, string what, int ms = 5000)
    {
        if (await Task.WhenAny(task, Task.Delay(ms, TestContext.Current.CancellationToken)) != task) throw new TimeoutException("timed out waiting for " + what);
        return await task;
    }

    private List<string> SpoolFiles => _spool.FilesIn(SpoolDir).Select(f => Path.GetFileName(f)).ToList();

    private SpoolItemInfo Single() => Assert.Single(_spooler!.Snapshot());

    private int Attempts(string id) => _spooler!.Snapshot().FirstOrDefault(i => i.Id == id)?.Attempts ?? -1;

    // ------------------------------------------------------------------ the happy path

    [Fact]
    public async Task Image_is_spooled_then_moved_and_the_spool_is_cleaned_up()
    {
        var s = Start();
        var ticket = await s.EnqueueAsync(Png(1), Target, "2026-11-10_09-00-00", ".png", TestContext.Current.CancellationToken);
        Assert.StartsWith("2026-11-10_09-00-00~", ticket.Item.Id, StringComparison.Ordinal);
        var r = await Within(ticket.FirstAttempt, "first attempt");

        Assert.Equal(SpoolOutcome.Delivered, r.Outcome);
        Assert.Equal(Path.Combine(Target, "2026-11-10_09-00-00.png"), r.FinalPath);
        Assert.Equal(Png(1), _targetStore.Bytes(r.FinalPath!));
        Assert.Empty(SpoolFiles);
        Assert.Equal(0, s.PendingCount);
        await WaitFor(() => _events.Any(e => e.Kind == SpoolEventKind.Delivered), "delivered event");
        lock (_events)
        {
            Assert.Equal([SpoolEventKind.Spooled, SpoolEventKind.Delivered], _events.Select(e => e.Kind));
            Assert.False(_events[1].IsRetry);
        }
    }

    [Fact]
    public async Task Spool_write_is_image_then_sidecar_and_the_target_sees_only_complete_files()
    {
        var s = Start();
        var ticket = await s.EnqueueAsync(Png(2), Target, "shot", ".png", TestContext.Current.CancellationToken);
        await Within(ticket.FirstAttempt, "first attempt");

        // Spool: each file through temp + rename, the image before its sidecar; deleted image first, then the sidecar.
        var spoolOps = _spool.Operations;
        int imgMove = spoolOps.FindIndex(o => o.StartsWith("move ", StringComparison.Ordinal) && o.EndsWith(".png", StringComparison.Ordinal));
        int sideMove = spoolOps.FindIndex(o => o.StartsWith("move ", StringComparison.Ordinal) && o.EndsWith(".json", StringComparison.Ordinal));
        int imgDel = spoolOps.FindIndex(o => o.StartsWith("delete ", StringComparison.Ordinal) && o.EndsWith(".png", StringComparison.Ordinal));
        int sideDel = spoolOps.FindLastIndex(o => o.StartsWith("delete ", StringComparison.Ordinal) && o.EndsWith(".json", StringComparison.Ordinal));
        Assert.True(imgMove >= 0 && sideMove > imgMove && imgDel > sideMove && sideDel > imgDel, string.Join(" | ", spoolOps));

        // Target: written under a temp name, then renamed to the final name (atomic for a reader of the share).
        var targetOps = _targetStore.Operations;
        Assert.Equal(2, targetOps.Count);
        Assert.Matches(@"^write \.shot\.[0-9a-f]{32}\.tmp$", targetOps[0]);
        Assert.Matches(@"^move \.shot\.[0-9a-f]{32}\.tmp -> shot\.png$", targetOps[1]);
    }

    [Fact]
    public async Task Collisions_get_numbered_suffixes_and_nothing_is_overwritten()
    {
        _targetStore.Put(Path.Combine(Target, "shot.png"), "existing");
        var s = Start();
        var paths = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            var t = await s.EnqueueAsync(Png(10 + i), Target, "shot", ".png", TestContext.Current.CancellationToken);
            paths.Add((await Within(t.FirstAttempt, "attempt")).FinalPath!);
        }
        Assert.Equal(["shot-1.png", "shot-2.png", "shot-3.png"], paths.Select(Path.GetFileName));
        Assert.Equal("existing", _targetStore.Text(Path.Combine(Target, "shot.png")));
        Assert.Equal(Png(12), _targetStore.Bytes(Path.Combine(Target, "shot-3.png")));
    }

    // ------------------------------------------------------------------ timeout

    [Fact]
    public async Task A_hung_target_times_out_after_the_timeout_and_the_image_stays_in_the_spool()
    {
        var s = Start();
        await Within(s.Recovered.ContinueWith(_ => true, TaskScheduler.Default), "recovery");
        _target.Close(thenThrow: new IOException("The network path was not found."));
        var ticket = await s.EnqueueAsync(Png(3), Target, "hung", ".png", TestContext.Current.CancellationToken);
        Assert.True(await _target.Blocked.WaitAsync(5000, TestContext.Current.CancellationToken), "the attempt never reached the target");
        await Task.Delay(100, TestContext.Current.CancellationToken); // let the worker start its timeout timer

        _time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(ticket.FirstAttempt.IsCompleted, "reported before the 10 s timeout");
        _time.Advance(TimeSpan.FromSeconds(0.2));
        var r = await Within(ticket.FirstAttempt, "timeout");

        Assert.Equal(SpoolOutcome.Pending, r.Outcome);
        Assert.Contains("did not respond within 10 s", r.Error, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(r.SpoolPath), SpoolFiles);
        var item = Single();
        Assert.Equal(SpoolItemState.MovingTimedOut, item.State);
        Assert.Equal(1, item.Failures);
        var sidecar = JsonSerializer.Deserialize(_spool.Bytes(Path.ChangeExtension(r.SpoolPath, ".json")), SpoolJsonContext.Default.SpoolSidecar)!;
        Assert.Equal(Target, sidecar.TargetFolder);
        Assert.Equal(1, sidecar.Attempts);

        // The hung call finally fails: the item waits for its first backoff step (30 s).
        _target.Open(new IOException("The network path was not found."));
        await WaitFor(() => Single().State == SpoolItemState.WaitingRetry, "waiting retry");
        Assert.Equal(_time.GetUtcNow() + TimeSpan.FromSeconds(30), Single().NextAttemptUtc);
    }

    [Fact]
    public async Task A_timed_out_attempt_that_finishes_later_delivers_the_image_once()
    {
        var s = Start();
        _target.Close();
        var ticket = await s.EnqueueAsync(Png(4), Target, "late", ".png", TestContext.Current.CancellationToken);
        Assert.True(await _target.Blocked.WaitAsync(5000, TestContext.Current.CancellationToken));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromSeconds(10.1));
        Assert.Equal(SpoolOutcome.Pending, (await Within(ticket.FirstAttempt, "timeout")).Outcome);

        // A second image for the same folder is not sent into the hanging share: reported pending at once.
        int callsBefore = _target.Calls;
        var second = await s.EnqueueAsync(Png(5), Target, "second", ".png", TestContext.Current.CancellationToken);
        var r2 = await Within(second.FirstAttempt, "blocked item");
        Assert.Equal(SpoolOutcome.Pending, r2.Outcome);
        Assert.Contains("has not answered", r2.Error, StringComparison.Ordinal);
        Assert.Equal(callsBefore, _target.Calls);

        _target.Open(); // the slow share answers after all
        await WaitFor(() => s.PendingCount == 0, "both delivered");
        Assert.Equal(Png(4), _targetStore.Bytes(Path.Combine(Target, "late.png")));
        Assert.Equal(Png(5), _targetStore.Bytes(Path.Combine(Target, "second.png")));
        Assert.Equal(2, _targetStore.FilesIn(Target).Count);
        lock (_events) Assert.Contains(_events, e => e.Kind == SpoolEventKind.Delivered && e.IsRetry && e.Item!.Id == ticket.Item.Id);
    }

    // ------------------------------------------------------------------ backoff and retries

    [Fact]
    public async Task Failures_back_off_30_s_2_min_10_min_then_every_10_min()
    {
        _target.Fail(new IOException("The network path was not found."));
        var s = Start();
        var ticket = await s.EnqueueAsync(Png(6), Target, "backoff", ".png", TestContext.Current.CancellationToken);
        var first = await Within(ticket.FirstAttempt, "first attempt");
        Assert.Equal(SpoolOutcome.Pending, first.Outcome);
        Assert.Equal("The network path was not found.", first.Error);
        var id = ticket.Item.Id;
        await WaitFor(() => Attempts(id) == 1 && Single().State == SpoolItemState.WaitingRetry, "after attempt 1");

        TimeSpan[] gaps = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10)];
        for (int n = 0; n < gaps.Length; n++)
        {
            var due = Single().NextAttemptUtc!.Value;
            Assert.Equal(gaps[n], due - _time.GetUtcNow());
            await Task.Delay(50, TestContext.Current.CancellationToken); // let the worker arm its timer before time moves
            _time.Advance(gaps[n] - TimeSpan.FromSeconds(1));
            await Task.Delay(60, TestContext.Current.CancellationToken);
            Assert.Equal(n + 1, Attempts(id)); // not yet
            _time.Advance(TimeSpan.FromSeconds(1));
            await WaitFor(() => Attempts(id) == n + 2 && Single().State == SpoolItemState.WaitingRetry, $"attempt {n + 2}");
            Assert.Equal(n + 2, Single().Failures);
        }
    }

    [Fact]
    public async Task Retry_now_delivers_once_the_target_is_reachable()
    {
        _target.Fail(new UnauthorizedAccessException("Access to the path is denied."));
        var s = Start();
        var t1 = await s.EnqueueAsync(Png(7), Target, "a", ".png", TestContext.Current.CancellationToken);
        var t2 = await s.EnqueueAsync(Png(8), Target, "b", ".png", TestContext.Current.CancellationToken);
        Assert.Equal(SpoolOutcome.Pending, (await Within(t1.FirstAttempt, "a")).Outcome);
        Assert.Equal(SpoolOutcome.Pending, (await Within(t2.FirstAttempt, "b")).Outcome);
        Assert.Equal(2, s.PendingCount);

        _target.Open(); // reachable again; no time passes
        var results = await Within(s.RetryNowAsync(), "retry now");
        Assert.All(results, r => Assert.Equal(SpoolOutcome.Delivered, r.Outcome));
        Assert.Equal(0, s.PendingCount);
        Assert.Empty(SpoolFiles);
        lock (_events) Assert.Equal(2, _events.Count(e => e.Kind == SpoolEventKind.Delivered && e.IsRetry));
    }

    [Fact]
    public async Task A_delivery_makes_every_item_waiting_for_that_folder_due()
    {
        _target.Fail(new IOException("unreachable"));
        var s = Start();
        var a = await s.EnqueueAsync(Png(20), Target, "a", ".png", TestContext.Current.CancellationToken);
        await Within(a.FirstAttempt, "a");
        _time.Advance(TimeSpan.FromSeconds(20));
        var b = await s.EnqueueAsync(Png(21), Target, "b", ".png", TestContext.Current.CancellationToken);
        await Within(b.FirstAttempt, "b"); // b is due 30 s after t = 20 s, a after t = 30 s
        _target.Open();
        _time.Advance(TimeSpan.FromSeconds(10)); // a's retry succeeds; b goes right away instead of at t = 50 s
        await WaitFor(() => s.PendingCount == 0, "both delivered");
    }

    // ------------------------------------------------------------------ startup and crash recovery

    private void PutSpooled(string id, byte[] png, string? sidecarJson)
    {
        _spool.Put(Path.Combine(SpoolDir, id + ".png"), png);
        if (sidecarJson != null) _spool.Put(Path.Combine(SpoolDir, id + ".json"), sidecarJson);
    }

    private static string Sidecar(string target, string baseName, int attempts = 0) => JsonSerializer.Serialize(
        new SpoolSidecar { TargetFolder = target, BaseName = baseName, Extension = ".png", CreatedUtc = T0, Attempts = attempts },
        SpoolJsonContext.Default.SpoolSidecar);

    [Fact]
    public async Task Pending_items_are_retried_at_startup()
    {
        PutSpooled("shot~0001", Png(30), Sidecar(Target, "shot"));
        var s = await StartRecovered();
        await WaitFor(() => _targetStore.FileExists(Path.Combine(Target, "shot.png")), "startup delivery");
        await WaitFor(() => s.PendingCount == 0 && SpoolFiles.Count == 0, "spool empty");
        lock (_events)
        {
            Assert.Contains(_events, e => e.Kind == SpoolEventKind.Recovered && e.PendingCount == 1);
            Assert.Contains(_events, e => e.Kind == SpoolEventKind.Delivered && e.IsRetry);
        }
    }

    [Fact]
    public async Task Crash_after_the_target_rename_does_not_duplicate_the_image()
    {
        // The previous run renamed the image into the target but died before cleaning the spool.
        _targetStore.Put(Path.Combine(Target, "shot.png"), Png(31));
        PutSpooled("shot~0002", Png(31), Sidecar(Target, "shot", attempts: 1));
        var s = await StartRecovered();
        await WaitFor(() => s.PendingCount == 0 && SpoolFiles.Count == 0, "recovered");
        Assert.Equal(["shot.png"], _targetStore.FilesIn(Target).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Crash_between_spool_and_move_is_recovered_from_the_sidecar()
    {
        // Spooled (image + sidecar), never attempted: a different image already has the name, so it gets -1.
        _targetStore.Put(Path.Combine(Target, "shot.png"), "someone else's");
        PutSpooled("shot~0003", Png(32), Sidecar(Target, "shot"));
        var s = await StartRecovered();
        await WaitFor(() => s.PendingCount == 0, "recovered");
        Assert.Equal(Png(32), _targetStore.Bytes(Path.Combine(Target, "shot-1.png")));
        Assert.Equal("someone else's", _targetStore.Text(Path.Combine(Target, "shot.png")));
    }

    [Fact]
    public async Task A_corrupt_sidecar_is_quarantined_and_its_image_goes_to_the_current_folder()
    {
        PutSpooled("2026-11-10_08-59-59~0004", Png(33), "{ this is not json");
        var s = await StartRecovered();
        await WaitFor(() => s.PendingCount == 0, "recovered");
        Assert.Equal(Png(33), _targetStore.Bytes(Path.Combine(Fallback, "2026-11-10_08-59-59.png")));
        var left = SpoolFiles;
        Assert.Single(left);
        Assert.StartsWith("2026-11-10_08-59-59~0004.json.bad-", left[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"targetFolder\": \"\", \"baseName\": \"x\"}")]
    [InlineData("{\"targetFolder\": \"C:\\\\t\", \"baseName\": \"..\\\\..\\\\evil\"}")]
    [InlineData("null")]
    public async Task Invalid_sidecars_are_treated_as_corrupt(string json)
    {
        PutSpooled("x~0005", Png(34), json);
        var s = await StartRecovered();
        await WaitFor(() => s.PendingCount == 0, "recovered");
        Assert.True(_targetStore.FileExists(Path.Combine(Fallback, "x.png")));
        Assert.DoesNotContain(_targetStore.Files, f => f.Contains("evil", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Orphans_stale_sidecars_and_temp_files_are_cleaned_up_at_startup()
    {
        PutSpooled("orphan~0006", Png(35), null);                              // image, no sidecar (crash before the sidecar)
        _spool.Put(Path.Combine(SpoolDir, "gone~0007.json"), Sidecar(Target, "gone")); // sidecar, no image (crash after delivery)
        _spool.Put(Path.Combine(SpoolDir, ".half.abc.tmp"), "partial");      // an interrupted spool write
        var s = await StartRecovered();
        await WaitFor(() => s.PendingCount == 0 && SpoolFiles.Count == 0, "clean spool");
        Assert.True(_targetStore.FileExists(Path.Combine(Fallback, "orphan.png")));
        Assert.False(_targetStore.FileExists(Path.Combine(Target, "gone.png")));
    }

    [Fact]
    public void Backoff_policy_repeats_the_last_step()
    {
        var o = new SpoolOptions();
        Assert.Equal(TimeSpan.Zero, o.DelayAfterFailure(0));
        Assert.Equal(TimeSpan.FromSeconds(30), o.DelayAfterFailure(1));
        Assert.Equal(TimeSpan.FromMinutes(2), o.DelayAfterFailure(2));
        Assert.Equal(TimeSpan.FromMinutes(10), o.DelayAfterFailure(3));
        Assert.Equal(TimeSpan.FromMinutes(10), o.DelayAfterFailure(50));
        Assert.Equal(TimeSpan.FromSeconds(10), o.MoveTimeout);
    }
}
