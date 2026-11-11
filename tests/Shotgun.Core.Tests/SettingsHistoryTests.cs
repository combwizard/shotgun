using Microsoft.Extensions.Time.Testing;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.Core.Tests;

/// <summary>SettingsHistory (docs/SETTINGS.md 4.4), with a fake clock and in-memory value sources.</summary>
public sealed class SettingsHistoryTests
{
    private static readonly SettingKey Timeout = new("output.folderTimeoutSeconds");
    private static readonly SettingKey Pattern = new("output.fileNamePattern");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A value that lives in memory; commits can be refused or held pending.</summary>
    private sealed class FakeSource<T>(T initial) : IValueSource<T>
    {
        public T Current { get; set; } = initial;

        public string? Refuse { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public List<(T Value, ChangeOrigin Origin)> Commits { get; } = [];

        public event Action? Changed;

        /// <summary>The user changes the value in the row; returns (before, after) for Record.</summary>
        public (T Before, T After) UserSets(T value)
        {
            var before = Current;
            Current = value;
            Changed?.Invoke();
            return (before, value);
        }

        public async ValueTask<CommitResult> CommitAsync(T value, ChangeOrigin origin)
        {
            if (Hold is { } hold) await hold.Task;
            if (Refuse != null) return CommitResult.Refused(Refuse);
            Commits.Add((value, origin));
            Current = value;
            Changed?.Invoke();
            return CommitResult.Ok;
        }
    }

    private static void Set<T>(SettingsHistory h, FakeSource<T> source, SettingKey key, T value, object? group = null)
    {
        var (before, after) = source.UserSets(value);
        h.Record(key, key.Path, source, before, after, group);
    }

    [Fact]
    public async Task Undo_and_redo_commit_through_the_source()
    {
        var time = new FakeTimeProvider();
        var h = new SettingsHistory(time);
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 20);
        Assert.True(h.CanUndo);
        Assert.False(h.CanRedo);
        Assert.Equal(Timeout.Path, h.UndoLabel);

        var undo = await h.UndoAsync();
        Assert.True(undo.Applied);
        Assert.Equal(Timeout, undo.Key);
        Assert.Equal(10, src.Current);
        Assert.Equal((10, ChangeOrigin.Undo), src.Commits[^1]);
        Assert.False(h.CanUndo);
        Assert.True(h.CanRedo);

        var redo = await h.RedoAsync();
        Assert.True(redo.Applied);
        Assert.Equal(20, src.Current);
        Assert.True(h.CanUndo);
        Assert.False(h.CanRedo);
        Assert.Equal(HistoryResult.Nothing, await h.RedoAsync());
    }

    [Fact]
    public async Task The_same_key_within_a_second_is_one_entry_and_after_it_a_new_one()
    {
        var time = new FakeTimeProvider();
        var h = new SettingsHistory(time);
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 11);
        time.Advance(TimeSpan.FromMilliseconds(600));
        Set(h, src, Timeout, 12);
        time.Advance(TimeSpan.FromMilliseconds(600)); // 1.2 s after the first, 0.6 s after the last: still one
        Set(h, src, Timeout, 13);
        Assert.Equal(1, h.UndoCount);
        time.Advance(TimeSpan.FromMilliseconds(1001));
        Set(h, src, Timeout, 14);
        Assert.Equal(2, h.UndoCount);

        await h.UndoAsync();
        Assert.Equal(13, src.Current);
        await h.UndoAsync();
        Assert.Equal(10, src.Current);
    }

    [Fact]
    public async Task A_chain_of_quick_changes_stops_extending_its_entry_after_the_maximum_span()
    {
        var time = new FakeTimeProvider();
        var h = new SettingsHistory(time);
        var src = new FakeSource<int>(0);
        // A change every 0.6 s for 7.2 s: each within a second of the last, but an entry takes changes for 5 s only.
        for (int v = 1; v <= 13; v++)
        {
            Set(h, src, Timeout, v);
            time.Advance(TimeSpan.FromMilliseconds(600));
        }
        Assert.Equal(2, h.UndoCount);
        await h.UndoAsync();
        Assert.InRange(src.Current, 8, 10); // back to where the second entry began, not to 0
        await h.UndoAsync();
        Assert.Equal(0, src.Current);
    }

    [Fact]
    public async Task A_change_recorded_during_a_pending_undo_is_kept_and_the_undone_entry_is_in_neither_list()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var timeout = new FakeSource<int>(10);
        var pattern = new FakeSource<string>("a");
        Set(h, timeout, Timeout, 11);
        timeout.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var undo = h.UndoAsync().AsTask();
        // Meanwhile a row commits (the window disables its rows while busy, but the history does not rely on it).
        Set(h, pattern, Pattern, "b");
        timeout.Hold.SetResult();
        Assert.True((await undo.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Applied);
        Assert.Equal(10, timeout.Current);
        Assert.Equal(1, h.UndoCount); // the new change only; the undone entry used to stay here as well
        Assert.Equal(Pattern.Path, h.UndoLabel);
        Assert.Equal(0, h.RedoCount); // the new change cleared redo
        Assert.True((await h.UndoAsync()).Applied);
        Assert.Equal("a", pattern.Current);
        Assert.Equal(10, timeout.Current);
    }

    [Fact]
    public async Task A_change_recorded_during_a_pending_redo_does_not_throw_and_the_redo_stays_undoable_below_it()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var timeout = new FakeSource<int>(10);
        var pattern = new FakeSource<string>("a");
        Set(h, timeout, Timeout, 11);
        await h.UndoAsync();
        timeout.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var redo = h.RedoAsync().AsTask();
        Set(h, pattern, Pattern, "b"); // clears the redo list under the pending redo: this used to make RemoveAt(-1) throw
        timeout.Hold.SetResult();
        Assert.True((await redo.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Applied);
        Assert.Equal(11, timeout.Current);
        Assert.Equal(2, h.UndoCount);
        Assert.Equal(0, h.RedoCount);
        Assert.Equal(Pattern.Path, h.UndoLabel); // the newer change is on top, the redone one below it
        await h.UndoAsync();
        await h.UndoAsync();
        Assert.Equal("a", pattern.Current);
        Assert.Equal(10, timeout.Current);
    }

    [Fact]
    public async Task A_change_recorded_during_a_pending_step_never_coalesces_into_its_entry()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 11);
        src.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var undo = h.UndoAsync().AsTask();
        h.Record(Timeout, Timeout.Path, src, 11, 12); // same key, same source, within the window
        Assert.Equal(2, h.UndoCount);
        src.Hold.SetResult();
        await undo.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(1, h.UndoCount);
    }

    [Fact]
    public async Task A_clear_during_a_pending_step_leaves_the_history_empty()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 11);
        await h.UndoAsync();
        src.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var redo = h.RedoAsync().AsTask();
        h.Clear();
        src.Hold.SetResult();
        Assert.True((await redo.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Applied);
        Assert.Equal(0, h.UndoCount);
        Assert.Equal(0, h.RedoCount);
    }

    [Fact]
    public async Task A_subscriber_that_throws_does_not_stop_the_history()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var src = new FakeSource<int>(10);
        h.Changed += () => throw new InvalidOperationException("a button's bug");
        int later = 0;
        h.Changed += () => later++;
        Set(h, src, Timeout, 11);
        var r = await h.UndoAsync();
        Assert.True(r.Applied);
        Assert.Equal(10, src.Current);
        Assert.Equal(1, h.RedoCount);
        Assert.True(later >= 3); // recorded, busy, done
    }

    [Fact]
    public void Another_key_starts_a_new_entry()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var timeout = new FakeSource<int>(10);
        var pattern = new FakeSource<string>("a");
        Set(h, timeout, Timeout, 11);
        Set(h, pattern, Pattern, "ab");
        Set(h, timeout, Timeout, 12);
        Assert.Equal(3, h.UndoCount);
    }

    [Fact]
    public async Task A_group_is_one_entry_however_long_it_lasts()
    {
        var time = new FakeTimeProvider();
        var h = new SettingsHistory(time);
        var src = new FakeSource<int>(10);
        var drag = new object();
        for (int v = 11; v <= 40; v++)
        {
            Set(h, src, Timeout, v, drag);
            time.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Equal(1, h.UndoCount);
        var typing = new object(); // a new focus stay: a new entry even within a second
        Set(h, src, Timeout, 41, typing);
        Assert.Equal(2, h.UndoCount);
        await h.UndoAsync();
        await h.UndoAsync();
        Assert.Equal(10, src.Current);
    }

    [Fact]
    public void An_entry_that_ends_where_it_started_is_removed()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 11);
        Set(h, src, Timeout, 10);
        Assert.Equal(0, h.UndoCount);
        Assert.False(h.CanUndo);
    }

    [Fact]
    public async Task A_new_change_clears_redo()
    {
        var time = new FakeTimeProvider();
        var h = new SettingsHistory(time);
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 11);
        await h.UndoAsync();
        Assert.True(h.CanRedo);
        Set(h, src, Timeout, 12);
        Assert.False(h.CanRedo);
    }

    [Fact]
    public async Task A_stale_entry_is_dropped_and_the_one_before_it_is_undone()
    {
        var time = new FakeTimeProvider();
        var h = new SettingsHistory(time);
        var timeout = new FakeSource<int>(10);
        var pattern = new FakeSource<string>("a");
        Set(h, timeout, Timeout, 11);
        Set(h, pattern, Pattern, "b");
        pattern.Current = "c"; // something else changed it (the editor, the pipeline)
        var r = await h.UndoAsync();
        Assert.True(r.Applied);
        Assert.Equal(Timeout, r.Key);
        Assert.Equal("c", pattern.Current); // not touched
        Assert.Equal(10, timeout.Current);
        Assert.Empty(pattern.Commits);
        Assert.Equal(0, h.UndoCount);
        Assert.Equal(1, h.RedoCount);

        // Redo checks the other way round: the value must still be the entry's before value.
        timeout.Current = 99;
        Assert.Equal(HistoryResult.Nothing, await h.RedoAsync());
        Assert.Equal(0, h.RedoCount);
        Assert.Equal(99, timeout.Current);
    }

    [Fact]
    public async Task A_refused_undo_leaves_the_history_where_it_was()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var src = new FakeSource<int>(10);
        Set(h, src, Timeout, 11);
        src.Refuse = "Ctrl+PrtScn is taken by another app";
        var r = await h.UndoAsync();
        Assert.False(r.Applied);
        Assert.Equal(Timeout, r.Key);
        Assert.Equal("Ctrl+PrtScn is taken by another app", r.Error);
        Assert.Equal(11, src.Current);
        Assert.Equal(1, h.UndoCount);
        Assert.Equal(0, h.RedoCount);
        src.Refuse = null;
        Assert.True((await h.UndoAsync()).Applied);
        Assert.Equal(10, src.Current);
    }

    [Fact]
    public async Task One_operation_at_a_time()
    {
        var h = new SettingsHistory(new FakeTimeProvider());
        var src = new FakeSource<int>(10);
        var other = new FakeSource<string>("a");
        Set(h, other, Pattern, "b");
        Set(h, src, Timeout, 11);
        src.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int notified = 0;
        h.Changed += () => notified++;
        var pending = h.UndoAsync().AsTask();
        Assert.True(h.IsBusy);
        Assert.False(h.CanUndo);
        Assert.False(h.CanRedo);
        Assert.Equal(HistoryResult.Busy, await h.UndoAsync());
        Assert.Equal(HistoryResult.Busy, await h.RedoAsync());
        src.Hold.SetResult();
        var r = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(r.Applied);
        Assert.False(h.IsBusy);
        Assert.True(h.CanUndo);
        Assert.Equal("b", other.Current); // the busy calls did nothing
        Assert.True(notified >= 2); // busy, then done
    }

    [Fact]
    public async Task With_the_service_undo_goes_through_the_gates()
    {
        var fs = new FakeFileSystem();
        using var service = new SettingsService(new SettingsStore(@"C:\s\settings.json", fs, new FakeClock(DateTimeOffset.UnixEpoch)));
        service.Load();
        var lens = new Lens<HotkeyChord>(s => s.Capture.Hotkey, (s, v) => s with { Capture = s.Capture with { Hotkey = v } });
        var source = new SettingValueSource<HotkeyChord>(service, new SettingKey("capture.hotkey"), lens);
        var h = new SettingsHistory(new FakeTimeProvider());
        var f9 = new HotkeyChord(HotkeyModifiers.None, 0x78);
        Assert.True((await source.CommitAsync(f9, ChangeOrigin.Ui)).Applied);
        h.Record(source.Key, "Capture shortcut", source, HotkeyChord.Default, f9);

        service.AddGate(SettingsServiceTests.FakeGate.Returning(c => c.After.Capture.Hotkey == HotkeyChord.Default ? CommitResult.Refused("Ctrl+PrtScn is taken") : CommitResult.Ok));
        var refused = await h.UndoAsync();
        Assert.False(refused.Applied);
        Assert.Equal("Ctrl+PrtScn is taken", refused.Error);
        Assert.Equal(f9, service.Current.Capture.Hotkey);
        Assert.Equal(1, h.UndoCount);
    }
}
