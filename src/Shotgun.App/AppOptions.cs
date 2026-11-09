using System.Globalization;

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

    /// <summary>--open-settings: open Settings at startup.</summary>
    public bool OpenSettings { get; private set; }

    /// <summary>--on-monitor DISPLAYn|index: monitor for --open-settings.</summary>
    public string? OnMonitor { get; private set; }

    /// <summary>--capture-backend gdi|auto (dxgi arrives with HDR support).</summary>
    public string CaptureBackend { get; private set; } = "auto";

    /// <summary>--debug-log-titles: allow window titles in the log (off by default).</summary>
    public bool DebugLogTitles { get; private set; }

    /// <summary>--shots-dir DIR: --selftest-dpi also writes dpi_*.png evidence there (real desktop: keep local).</summary>
    public string? ShotsDir { get; private set; }

    // ---- internal, used by the --measure parent for its children
    public string? ChildResult { get; private set; }

    public double? IdleMeasureSeconds { get; private set; }

    public double PostWaitSeconds { get; private set; }

    public string? MeasureNote { get; private set; }

    /// <summary>Any mode driven by the in-process harness: no focus stealing, no global hotkey, no cursor movement.</summary>
    public bool IsAutomated => SelfTest || SelfTestDpi || SelfTestWysiwyg || BenchEditorOut != null || MeasureOut != null || IdleMeasureSeconds != null || ChildResult != null;

    public string Role =>
        MeasureOut != null ? "measure" :
        IdleMeasureSeconds != null ? "idle" :
        SelfTest ? (ChildResult != null ? "child" : "selftest") :
        SelfTestDpi ? "dpi-test" :
        SelfTestWysiwyg ? "wysiwyg-test" :
        BenchEditorOut != null ? "bench-editor" : "app";

    public static AppOptions Parse(IReadOnlyList<string> args)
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
                case "--open-settings": o.OpenSettings = true; break;
                case "--on-monitor": o.OnMonitor = Next(); break;
                case "--capture-backend":
                    o.CaptureBackend = Next().ToUpperInvariant() switch
                    {
                        "GDI" => "gdi",
                        "AUTO" => "auto",
                        "DXGI" => throw new FormatException("--capture-backend dxgi is not implemented yet (HDR phase); use gdi or auto"),
                        var v => throw new FormatException($"--capture-backend expects gdi|auto, got '{v}'"),
                    };
                    break;
                case "--debug-log-titles": o.DebugLogTitles = true; break;
                case "--shots-dir": o.ShotsDir = Next(); break;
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
        return o;
    }
}
