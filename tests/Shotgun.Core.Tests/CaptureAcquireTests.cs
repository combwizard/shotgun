using Shotgun.Core.Capture;

namespace Shotgun.Core.Tests;

/// <summary>The duplication acquire loop (M1) against a scripted fake, and the comparison switches.</summary>
public sealed class CaptureAcquireTests
{
    private const int Ok = 0;
    private const int AccessLost = unchecked((int)0x887A0026);
    private const int Timeout = DuplicationAcquire.WaitTimeout;

    /// <summary>A duplication whose AcquireNextFrame answers from a script; each answer takes simulated time.</summary>
    private sealed class ScriptedFrames(params (int Hr, bool Image, double TakesMs)[] script) : IDuplicationFrames
    {
        private int _next;

        public double Now { get; private set; }

        public List<uint> Timeouts { get; } = [];

        public int Released { get; private set; }

        public int Acquire(uint timeoutMs, out bool hasImage)
        {
            Timeouts.Add(timeoutMs);
            var (hr, image, takes) = _next < script.Length ? script[_next++] : (Timeout, false, timeoutMs);
            // A WAIT_TIMEOUT cannot take longer than the wait it was given (a real one takes exactly that).
            Now += hr == Timeout ? Math.Min(takes, timeoutMs) : takes;
            hasImage = hr >= 0 && image;
            return hr;
        }

        public void ReleaseEmpty() => Released++;
    }

    [Fact]
    public void A_fresh_duplication_waits_through_a_first_wait_timeout_and_empty_frames()
    {
        // What a new duplication does: nothing yet (WAIT_TIMEOUT), then empty frames, then the image ~a refresh later.
        var f = new ScriptedFrames((Timeout, false, 6), (Ok, false, 1), (Ok, false, 2), (Ok, true, 5));
        var r = DuplicationAcquire.Run(f, fresh: true, budgetMs: 100, () => f.Now);
        Assert.True(r.GotImage);
        Assert.Equal((1, 2, 4), (r.Timeouts, r.EmptyFrames, r.Calls));
        Assert.Equal(2, f.Released);
        // The first WAIT_TIMEOUT no longer ends the wait (it used to fall back to GDI right there). The first call does
        // not block (it returns the initial frame); later waits are short slices, so a device shared with other outputs
        // is never held for long.
        Assert.Equal(0u, f.Timeouts[0]);
        Assert.All(f.Timeouts.Skip(1), t => Assert.InRange(t, 1u, DuplicationAcquire.MaxWaitSliceMs));
    }

    [Fact]
    public void The_waits_never_go_past_the_budget()
    {
        var f = new ScriptedFrames(); // nothing ever arrives
        var r = DuplicationAcquire.Run(f, fresh: true, budgetMs: 23, () => f.Now);
        Assert.Equal(Timeout, r.Hr);
        Assert.Equal(23, r.ElapsedMs, 6);
        Assert.Equal(23u, (uint)f.Timeouts.Sum(t => t));
        Assert.Equal(3u, f.Timeouts[^1]);          // the last slice is what was left
        Assert.Equal(r.Calls - 1, r.Timeouts - 1); // every call timed out
    }

    [Fact]
    public void A_fresh_duplication_falls_back_only_when_the_budget_is_spent()
    {
        var f = new ScriptedFrames((Ok, false, 10), (Timeout, false, 1000), (Ok, false, 1));
        var r = DuplicationAcquire.Run(f, fresh: true, budgetMs: 100, () => f.Now);
        Assert.False(r.GotImage);
        Assert.Equal(Timeout, r.Hr);
        Assert.Equal(100, r.ElapsedMs, 6);       // waited through every WAIT_TIMEOUT up to exactly the budget
        Assert.True(r.Calls > 3 && r.Timeouts == r.Calls - 2, $"{r.Calls} calls, {r.Timeouts} timeouts");
    }

    [Fact]
    public void A_kept_duplication_is_asked_once_without_waiting()
    {
        var f = new ScriptedFrames((Timeout, false, 0));
        var r = DuplicationAcquire.Run(f, fresh: false, budgetMs: 100, () => f.Now);
        Assert.Equal(Timeout, r.Hr);              // nothing new: the kept copy is current
        Assert.Equal([0u], f.Timeouts);
        var g = new ScriptedFrames((Ok, false, 0)); // only the pointer moved
        Assert.Equal(Timeout, DuplicationAcquire.Run(g, fresh: false, budgetMs: 100, () => g.Now).Hr);
        Assert.Equal(1, g.Released);
        var h = new ScriptedFrames((Ok, true, 0));
        Assert.True(DuplicationAcquire.Run(h, fresh: false, budgetMs: 100, () => h.Now).GotImage);
    }

    [Fact]
    public void Access_lost_and_other_failures_end_the_wait_at_once()
    {
        var f = new ScriptedFrames((Timeout, false, 5), (AccessLost, false, 0), (Ok, true, 0));
        var r = DuplicationAcquire.Run(f, fresh: true, budgetMs: 100, () => f.Now);
        Assert.Equal(AccessLost, r.Hr);
        Assert.Equal(2, r.Calls);
    }

    [Fact]
    public void Comparison_switches_are_ignored_unless_the_run_is_automated()
    {
        var env = new Dictionary<string, string>
        {
            [CaptureComparisonSwitches.ModeVariable] = "serial",
            [CaptureComparisonSwitches.BandsVariable] = "4",
            [CaptureComparisonSwitches.SdrBackendVariable] = "dxgi",
            [CaptureComparisonSwitches.KeepVariable] = "device",
            [CaptureComparisonSwitches.FirstFrameVariable] = "250",
        };
        string? Get(string k) => env.GetValueOrDefault(k);
        Assert.Same(CaptureComparisonSwitches.Defaults, CaptureComparisonSwitches.Read(Get, allowed: false));
        var on = CaptureComparisonSwitches.Read(Get, allowed: true);
        Assert.Equal(new CaptureComparisonSwitches("serial", 4, CaptureMethod.Dxgi, "device", 250), on);
        Assert.True(on.IsCustom);
        // Garbage falls back to the defaults, switch by switch.
        env[CaptureComparisonSwitches.ModeVariable] = "fast";
        env[CaptureComparisonSwitches.BandsVariable] = "99";
        env[CaptureComparisonSwitches.KeepVariable] = "all";
        env[CaptureComparisonSwitches.FirstFrameVariable] = "5000";
        env[CaptureComparisonSwitches.SdrBackendVariable] = "magic";
        Assert.Equal(CaptureComparisonSwitches.Defaults, CaptureComparisonSwitches.Read(Get, allowed: true));
    }
}
