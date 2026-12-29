using System.Globalization;
using Shotgun.Core.Capture;

namespace Shotgun.App;

/// <summary>
/// Command-line flags. The harness flags are permanent (V1.md 3); every interaction a test needs is reachable
/// through them so tests never inject OS input. Unknown flags are an error, so a mangled command line
/// fails fast instead of leaving an app sitting in the tray.
/// </summary>
internal sealed class AppOptions
{
    /// <summary>--profile-dir DIR: settings, logs, spool and saved images all under DIR. Mandatory for automated runs.</summary>
    public string? ProfileDir { get; private set; }

    /// <summary>--exit-after N: hard exit after N seconds.</summary>
    public double? ExitAfterSeconds { get; private set; }

    /// <summary>--capture: start a capture as if the hotkey was pressed (after the startup warm-up).</summary>
    public bool Capture { get; private set; }

    /// <summary>--selftest: the unattended phase-1 flow; exit 0 on success.</summary>
    public bool SelfTest { get; private set; }

    /// <summary>--selftest-dpi: the seven mixed-DPI checks; exit 0 if all pass.</summary>
    public bool SelfTestDpi { get; private set; }

    /// <summary>--selftest-wysiwyg: editor on screen vs exported PNG, every annotation type, on the 100 % and the high-DPI monitor.</summary>
    public bool SelfTestWysiwyg { get; private set; }

    /// <summary>--selftest-onscreen: annotating on the frozen screen (V1.md 1.4.1) through the app's own handlers; overlay vs export.</summary>
    public bool SelfTestOnScreen { get; private set; }

    /// <summary>--selftest-output: the output pipeline checks of V1.md 3.5 (local target, unreachable target, retry, collisions, sanitizing, toast).</summary>
    public bool SelfTestOutput { get; private set; }

    /// <summary>--selftest-settings: the main window (docs/SETTINGS.md 9) driven through its own handlers, and every way
    /// of opening it.</summary>
    public bool SelfTestSettings { get; private set; }

    /// <summary>--measure-settings: child of --measure; opens and closes the main window and reports its timing and memory.</summary>
    public bool MeasureSettings { get; private set; }

    /// <summary>--selftest-theme: the look (docs/SETTINGS.md 5): Fluent re-coloured with the Shotgun accent in both themes,
    /// toolbar and toast on the tokens, text contrast for every accent candidate; with --shots-dir the accent sample
    /// sheets (synthetic content only).</summary>
    public bool SelfTestTheme { get; private set; }

    /// <summary>--accent NAME: another accent candidate (orange, violet, pink, blue), in-app, for automated sample runs
    /// only; never written to the profile.</summary>
    public string? Accent { get; private set; }

    /// <summary>--selftest-capture: GDI vs DXGI on the same static content (our own window), per-output timing, access-lost recovery, HDR state.</summary>
    public bool SelfTestCapture { get; private set; }

    /// <summary>--selftest-spool-recovery: child of --selftest-output; checks that the spool it was given is delivered at startup.</summary>
    public bool SelfTestSpoolRecovery { get; private set; }

    /// <summary>--selftest-faults: injected failures (a warm-up step, a capture, an encode, uncaught exceptions), a capture
    /// with edits in the editor, a monitor-layout refresh, the settings flush on quit.</summary>
    public bool SelfTestFaults { get; private set; }

    /// <summary>--selftest-quit-flush: child of --selftest-faults; changes a setting with slow writes and quits at once.</summary>
    public bool SelfTestQuitFlush { get; private set; }

    /// <summary>--selftest-session-end parked|overlay|editor: child of --selftest-faults; asks its own windows whether
    /// Windows may shut down, in that state. All must agree and the app must exit.</summary>
    public string? SelfTestSessionEnd { get; private set; }

    /// <summary>--selftest-settings-startup: child of --selftest-faults; started on a settings.json the parent seeded (corrupt, newer,
    /// unreadable), it checks the start-up toast and what is saved.</summary>
    public bool SelfTestSettingsStartup { get; private set; }

    /// <summary>--real-unc: --selftest-output also tries one real, unresolvable UNC path (<c>\\shotgun-test.invalid\share</c>), once.</summary>
    public bool RealUnc { get; private set; }

    /// <summary>--fake-target ok|slow|unreachable|failing: the save folder behaves like a healthy, slow, hung or failing share (testing only).</summary>
    public Output.FakeTargetMode? FakeTarget { get; private set; }

    /// <summary>--bench-editor FILE: commit / redraw latency of the editor on a 4K synthetic capture, written as JSON.</summary>
    public string? BenchEditorOut { get; private set; }

    /// <summary>--synthetic-frame: replace the captured desktop with a deterministic test pattern (evidence images are then safe to commit).</summary>
    public bool SyntheticFrame { get; private set; }

    /// <summary>--measure FILE: runs --selftest N times in fresh processes plus one idle process, writes JSON to FILE.</summary>
    public string? MeasureOut { get; private set; }

    /// <summary>--runs N (with --measure).</summary>
    public int Runs { get; private set; } = 5;

    /// <summary>--idle-seconds N (with --measure): how long the idle child sits in the tray (default 60).</summary>
    public double IdleSeconds { get; private set; } = 60;

    /// <summary>--force-theme light|dark: in-app theme override; no system setting is touched.</summary>
    public string? ForceTheme { get; private set; }

    /// <summary>--open-settings [screen[#key]]: open Settings at startup, optionally at a deep link (docs/SETTINGS.md 2.4).</summary>
    public bool OpenSettings { get; private set; }

    /// <summary>The deep link given to --open-settings ("general", "capture#capture.hotkey"), or null for the last screen.</summary>
    public string? OpenSettingsLink { get; private set; }

    /// <summary>--on-monitor DISPLAYn|index: monitor for --open-settings.</summary>
    public string? OnMonitor { get; private set; }

    /// <summary>--capture-backend gdi|dxgi|auto (V1.md 2.4); auto is the default.</summary>
    public CaptureBackendRequest CaptureBackend { get; private set; } = CaptureBackendRequest.Auto;

    /// <summary>--capture-backend was given explicitly (--measure then passes it on to its children).</summary>
    public bool CaptureBackendGiven { get; private set; }

    /// <summary>--compare-backends a,b (with --measure): interleaved A/B, the selftest children alternate between these backends.</summary>
    public IReadOnlyList<CaptureBackendRequest>? CompareBackends { get; private set; }

    /// <summary>--debug-log-titles: allow window titles in the log (off by default).</summary>
    public bool DebugLogTitles { get; private set; }

    /// <summary>--shots-dir DIR: --selftest-dpi also writes dpi_*.png evidence there (real desktop: keep local);
    /// --selftest-theme writes its accent sample sheets there (synthetic content).</summary>
    public string? ShotsDir { get; private set; }

    /// <summary>--docs-shots DIR: the documentation pictures (Harness/DocsShots.cs), rendered from the app's own views over
    /// a generated desktop, written to DIR.</summary>
    public string? DocsShotsDir { get; private set; }

    // ---- internal, used by the --measure parent for its children
    public string? ChildResult { get; private set; }

    public double? IdleMeasureSeconds { get; private set; }

    public double PostWaitSeconds { get; private set; }

    public string? MeasureNote { get; private set; }

    /// <summary>Any mode driven by the in-process harness: no focus stealing, no global hotkey, no cursor movement.</summary>
    public bool IsAutomated => SelfTest || SelfTestDpi || SelfTestWysiwyg || SelfTestOnScreen || SelfTestOutput || SelfTestSettings || MeasureSettings || SelfTestTheme || SelfTestSpoolRecovery || SelfTestCapture
        || SelfTestFaults || SelfTestQuitFlush || SelfTestSessionEnd != null || SelfTestSettingsStartup || BenchEditorOut != null || MeasureOut != null || IdleMeasureSeconds != null || ChildResult != null
        || DocsShotsDir != null;

    public string Role =>
        MeasureOut != null ? "measure" :
        IdleMeasureSeconds != null ? "idle" :
        SelfTest ? (ChildResult != null ? "child" : "selftest") :
        SelfTestDpi ? "dpi-test" :
        SelfTestWysiwyg ? "wysiwyg-test" :
        SelfTestOnScreen ? "onscreen-test" :
        SelfTestOutput ? "output-test" :
        SelfTestSettings ? "settings-test" :
        MeasureSettings ? "settings-measure" :
        SelfTestTheme ? "theme-test" :
        SelfTestCapture ? "capture-test" :
        SelfTestSpoolRecovery ? "spool-recovery" :
        SelfTestFaults ? "faults-test" :
        SelfTestQuitFlush ? "quit-flush" :
        SelfTestSessionEnd != null ? "session-end" :
        SelfTestSettingsStartup ? "settings-startup" :
        BenchEditorOut != null ? "bench-editor" :
        DocsShotsDir != null ? "docs-shots" : "app";

    /// <summary>Parses the command line; every malformed value (including numbers out of range) is a <see cref="FormatException"/>.</summary>
    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        try
        {
            return ParseCore(args);
        }
        catch (OverflowException ex)
        {
            throw new FormatException($"a number on the command line is out of range: {ex.Message}", ex);
        }
    }

    private static AppOptions ParseCore(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var o = new AppOptions();
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Count ? args[++i] : throw new FormatException($"{a} needs a value");
            double Number() => double.Parse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture);
            switch (a)
            {
                case "--profile-dir": o.ProfileDir = Next(); break;
                case "--exit-after": o.ExitAfterSeconds = Number(); break;
                case "--capture": o.Capture = true; break;
                case "--selftest": o.SelfTest = true; break;
                case "--selftest-dpi": o.SelfTestDpi = true; break;
                case "--selftest-wysiwyg": o.SelfTestWysiwyg = true; break;
                case "--selftest-onscreen": o.SelfTestOnScreen = true; break;
                case "--selftest-output": o.SelfTestOutput = true; break;
                case "--selftest-settings": o.SelfTestSettings = true; break;
                case "--measure-settings": o.MeasureSettings = true; break;
                case "--selftest-theme": o.SelfTestTheme = true; break;
                case "--accent": o.Accent = Next(); break;
                case "--selftest-capture": o.SelfTestCapture = true; break;
                case "--selftest-spool-recovery": o.SelfTestSpoolRecovery = true; break;
                case "--selftest-faults": o.SelfTestFaults = true; break;
                case "--selftest-quit-flush": o.SelfTestQuitFlush = true; break;
                case "--selftest-session-end":
                    o.SelfTestSessionEnd = Next() switch
                    {
                        var v and ("parked" or "overlay" or "editor") => v,
                        var v => throw new FormatException($"--selftest-session-end expects parked|overlay|editor, got '{v}'"),
                    };
                    break;
                case "--selftest-settings-startup": o.SelfTestSettingsStartup = true; break;
                case "--real-unc": o.RealUnc = true; break;
                case "--fake-target":
                    o.FakeTarget = Next().ToUpperInvariant() switch
                    {
                        "OK" => Output.FakeTargetMode.Ok,
                        "SLOW" => Output.FakeTargetMode.Slow,
                        "UNREACHABLE" => Output.FakeTargetMode.Unreachable,
                        "FAILING" => Output.FakeTargetMode.Failing,
                        var v => throw new FormatException($"--fake-target expects ok|slow|unreachable|failing, got '{v}'"),
                    };
                    break;
                case "--bench-editor": o.BenchEditorOut = Next(); break;
                case "--synthetic-frame": o.SyntheticFrame = true; break;
                case "--measure": o.MeasureOut = Next(); break;
                case "--runs": o.Runs = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--idle-seconds": o.IdleSeconds = Number(); break;
                case "--force-theme":
                    o.ForceTheme = Next().ToUpperInvariant() switch
                    {
                        "LIGHT" => "light",
                        "DARK" => "dark",
                        var v => throw new FormatException($"--force-theme expects light or dark, got '{v}'"),
                    };
                    break;
                case "--open-settings":
                    o.OpenSettings = true;
                    // The deep link is optional: the next argument is one unless it is another flag.
                    if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) o.OpenSettingsLink = args[++i];
                    break;
                case "--on-monitor": o.OnMonitor = Next(); break;
                case "--capture-backend":
                    o.CaptureBackend = CaptureBackendSelection.Parse(Next());
                    o.CaptureBackendGiven = true;
                    break;
                case "--compare-backends":
                    o.CompareBackends = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(CaptureBackendSelection.Parse).ToList();
                    if (o.CompareBackends.Count < 2) throw new FormatException("--compare-backends needs at least two backends, e.g. gdi,dxgi");
                    break;
                case "--debug-log-titles": o.DebugLogTitles = true; break;
                case "--shots-dir": o.ShotsDir = Next(); break;
                case "--docs-shots": o.DocsShotsDir = Next(); break;
                case "--child-result": o.ChildResult = Next(); break;
                case "--idle-measure": o.IdleMeasureSeconds = Number(); break;
                case "--post-wait": o.PostWaitSeconds = Number(); break;
                case "--measure-note": o.MeasureNote = Next(); break;
                default: throw new FormatException($"unknown argument '{a}'");
            }
        }
        if (o.IsAutomated && o.ProfileDir == null)
            throw new FormatException("automated runs (--selftest*, --measure) require --profile-dir <temp dir>");
        if (o.Runs is < 1 or > 50) throw new FormatException("--runs must be 1..50");
        // Seconds become TimeSpans and timers later: out of range there would throw at startup, not here with exit 2.
        foreach (var (name, v) in new[] { ("--exit-after", o.ExitAfterSeconds), ("--idle-seconds", (double?)o.IdleSeconds), ("--idle-measure", o.IdleMeasureSeconds), ("--post-wait", (double?)o.PostWaitSeconds) })
        {
            if (v is { } s && (!double.IsFinite(s) || s < 0 || s > 86_400)) throw new FormatException($"{name} must be 0..86400 seconds, got {s}");
        }
        if (o.Accent != null)
        {
            if (!o.IsAutomated) throw new FormatException("--accent is for automated sample runs only (--selftest*)");
            if (Theme.AccentCandidates.Find(o.Accent) == null)
                throw new FormatException($"--accent expects one of {string.Join(", ", Theme.AccentCandidates.All.Select(c => c.Name))}, got '{o.Accent}'");
        }
        if (o.FakeTarget != null && o.ProfileDir == null)
            throw new FormatException("--fake-target needs --profile-dir (a fake target is for testing; it must never meet the real profile)");
        return o;
    }
}
