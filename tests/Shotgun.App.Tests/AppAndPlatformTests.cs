using Shotgun.App;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.Core.Capture;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.IO;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Profiles;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;

namespace Shotgun.App.Tests;

public sealed class CommandLineTests
{
    [Theory]
    [InlineData("--runs", "99999999999")]   // int.Parse: OverflowException before
    [InlineData("--exit-after", "1e400")]   // infinity: TimeSpan.FromSeconds threw at startup before
    [InlineData("--exit-after", "-5")]
    [InlineData("--idle-seconds", "NaN")]
    public void Out_of_range_numbers_are_usage_errors(string flag, string value)
    {
        var ex = Assert.Throws<FormatException>(() => AppOptions.Parse([flag, value, "--profile-dir", @"C:\t"]));
        Assert.Contains(flag == "--runs" ? "out of range" : flag, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_numbers_still_parse()
    {
        var o = AppOptions.Parse(["--selftest", "--profile-dir", @"C:\t", "--exit-after", "90", "--runs", "3"]);
        Assert.Equal(90, o.ExitAfterSeconds);
        Assert.Equal(3, o.Runs);
        Assert.True(AppOptions.Parse(["--selftest-faults", "--profile-dir", @"C:\t"]).IsAutomated);
        Assert.True(AppOptions.Parse(["--selftest-session-end", "overlay", "--profile-dir", @"C:\t"]).IsAutomated);
        Assert.Throws<FormatException>(() => AppOptions.Parse(["--selftest-session-end", "other", "--profile-dir", @"C:\t"]));
    }
}

public sealed class BuildStampTests
{
    [Fact]
    public void Every_build_carries_the_time_it_was_made() =>
        Assert.Matches(@"^Build \d{4}-\d{2}-\d{2} \d{2}:\d{2}$", Shell.AppInfo.Build);
}

public sealed class ExplorerRevealTests
{
    [Fact]
    public void The_select_command_line_cannot_carry_a_comma_but_the_shell_item_can()
    {
        // Explorer splits its command line at commas (its switches are comma-separated: "/select,<path>"), so this
        // single argument means "select C:\Shots\a" and then a stray "b.png": the reveal breaks for such a path.
        string arg = ShellLauncher.RevealArgument(@"C:\Shots\a,b.png");
        Assert.Equal(2, arg.Split(',').Length - 1);
        // The shell API takes the path as one item ID list: every character, comma included, survives.
        var dir = Path.Combine(Path.GetTempPath(), "shotgun-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "shot, 2026-11-10 (1).png");
            File.WriteAllBytes(file, [1]);
            Assert.Equal(file, ShellLauncher.ShellRoundTrip(file), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

public sealed class SnapAndCaptureTests
{
    [Fact]
    public void Fully_transparent_layered_windows_are_no_snap_targets()
    {
        const uint lwaAlpha = 0x2, lwaColorKey = 0x1;
        Assert.True(WindowSnapEnumerator.IsFullyTransparent(true, lwaAlpha, 0));
        Assert.False(WindowSnapEnumerator.IsFullyTransparent(true, lwaAlpha, 1));    // barely visible still counts
        Assert.False(WindowSnapEnumerator.IsFullyTransparent(true, lwaColorKey, 0)); // colour key, no alpha
        Assert.False(WindowSnapEnumerator.IsFullyTransparent(false, lwaAlpha, 0));   // per-pixel alpha: no attributes
    }

    [Fact]
    public async Task An_invalidation_during_a_query_is_not_lost()
    {
        var monitors = new[] { new MonitorInfo(@"\\.\DISPLAY1", new PxRect(0, 0, 100, 100), new PxRect(0, 0, 100, 90), 96, true) };
        var sdr = new DisplayOutput(@"\\.\DISPLAY1", new PxRect(0, 0, 100, 100), SurfaceRotation.Identity, 0, false, 8, 300, 80, 0, 0);
        var hdr = sdr with { IsHdr = true };
        using var inQuery = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0;
        try
        {
            DisplayOutputCache.ResetForTests();
            DisplayOutputCache.Query = () =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    inQuery.Set();
                    release.Wait(TestContext.Current.CancellationToken);
                    return [sdr]; // what the outputs were when this query read them
                }
                return [hdr];
            };
            var first = Task.Run(() => DisplayOutputCache.Get(monitors), TestContext.Current.CancellationToken);
            Assert.True(inQuery.Wait(5000, TestContext.Current.CancellationToken));
            DisplayOutputCache.Invalidate("test: HDR switched on while the query ran");
            release.Set();
            Assert.False((await first)[0].IsHdr);
            // The stale result was not cached: the next capture queries again and sees HDR.
            Assert.True(DisplayOutputCache.Get(monitors)[0].IsHdr);
            Assert.Equal(2, calls);
            Assert.True(DisplayOutputCache.Get(monitors)[0].IsHdr); // and now that is cached
            Assert.Equal(2, calls);
        }
        finally
        {
            DisplayOutputCache.ResetForTests();
        }
    }
}

public sealed class EditorPlacementTests
{
    [Fact]
    public void The_editor_fits_and_centres_in_the_work_area_not_the_monitor()
    {
        // A 1920 x 1080 monitor with a 48 px taskbar at the bottom: work area 1920 x 1032.
        var work = new PxRect(0, 0, 1920, 1032);
        var small = EditorPlacement.FitInWorkArea(new PxSize(800, 500), work);
        Assert.Equal(new PxRect(560, 266, 800, 500), small);       // 1:1, centred in the work area (monitor centre would be y 290)
        var big = EditorPlacement.FitInWorkArea(new PxSize(1920, 1080), work);
        Assert.True(big.Height <= work.Height * 0.8 + 1 && big.Bottom <= work.Bottom, $"{big} leaves the work area's 80 %");
        Assert.Equal(work.Y + (work.Height - big.Height) / 2, big.Y);
        // A taskbar on the left: the work area starts at x 62.
        var left = EditorPlacement.FitInWorkArea(new PxSize(800, 500), new PxRect(62, 0, 1858, 1080));
        Assert.Equal(62 + (1858 - 800) / 2, left.X);
    }
}

public sealed class FolderCounterTests
{
    [Fact]
    public async Task A_save_that_never_reached_the_spool_gives_its_counter_back()
    {
        var root = Path.Combine(Path.GetTempPath(), "shotgun-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            // The spool folder's place is taken by a file: the spool cannot be written.
            var blocker = Path.Combine(root, "spool");
            File.WriteAllBytes(blocker, [0]);
            using var spool = new Spooler(Path.Combine(blocker, "inner"), PhysicalFileSystem.Instance, PhysicalFileSystem.Instance, TimeProvider.System);
            var settings = new AppSettings { Output = new OutputSettings { FileNamePattern = "shot-{counter}", NextCounter = 7 } };
            var folder = new FolderDestination(() => settings, ProfilePaths.Isolated(root), spool,
                () => { int n = settings.Output.NextCounter; settings = settings with { Output = settings.Output with { NextCounter = n + 1 } }; return n; },
                n => { if (settings.Output.NextCounter == n + 1) settings = settings with { Output = settings.Output with { NextCounter = n } }; });
            using var px = PixelBuffer.Allocate(new PxSize(2, 2));
            var image = new EncodedImage(new byte[] { 1, 2, 3 }, px, ".png");
            var mon = new MonitorInfo(@"\\.\DISPLAY1", new PxRect(0, 0, 100, 100), new PxRect(0, 0, 100, 90), 96, true);
            var result = await folder.DeliverAsync(image, new CaptureContext(DateTimeOffset.Now, new PxRect(0, 0, 2, 2), mon, 1, "test"), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal(7, settings.Output.NextCounter); // the next save that works is still number 7
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class SettingsPlacementTests
{
    [Fact]
    public void Settings_fits_a_small_work_area_and_keeps_its_size_on_a_big_one()
    {
        const double w = Shell.MainWindow.DefaultWidth, h = Shell.MainWindow.DefaultHeight, minW = Shell.MainWindow.MinimumWidth, minH = Shell.MainWindow.MinimumHeight;
        // 1366 x 768 at 125 % with a 40 px taskbar: 1093 x 582 DIP of work area, 16 DIP kept free on each side.
        var small = AppHost.SettingsPlacement.Fit(new PxRect(0, 0, 1366, 728), 1.25, w, h, minW, minH);
        Assert.Equal((1366 / 1.25 - 32, 728 / 1.25 - 32), (small.Width, small.Height));
        Assert.True(small.X >= 0 && small.X + small.Width * 1.25 <= 1366 && small.Y >= 0 && small.Y + small.Height * 1.25 <= 728);
        var big = AppHost.SettingsPlacement.Fit(new PxRect(1920, 0, 2560, 1400), 1.0, w, h, minW, minH);
        Assert.Equal((w, h), (big.Width, big.Height));
        Assert.Equal(1920 + (2560 - (int)w) / 2, big.X);
    }

    [Fact]
    public void A_work_area_below_the_minimum_size_still_gets_the_whole_window()
    {
        // 1024 x 600 at 150 %: 683 x 400 DIP, less than the 760 x 520 minimum. The window shrinks to fit rather than
        // run off the screen (the host lowers its minimum to match).
        var tiny = AppHost.SettingsPlacement.Fit(new PxRect(0, 0, 1024, 600), 1.5, 1100, 760, 760, 520);
        Assert.True(tiny.Width < 760 && tiny.Height < 520);
        Assert.True(tiny.X >= 0 && tiny.X + tiny.Width * 1.5 <= 1024 + 1 && tiny.Y >= 0 && tiny.Y + tiny.Height * 1.5 <= 600 + 1);
    }
}
