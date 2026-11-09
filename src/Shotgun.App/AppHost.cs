using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Capture;
using Shotgun.App.Editor;
using Shotgun.App.Harness;
using Shotgun.App.Output;
using Shotgun.App.Overlay;
using Shotgun.App.Settings;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.IO;
using Shotgun.Core.Output;
using Shotgun.Core.Pipeline;
using Shotgun.Core.Profiles;
using Shotgun.Core.Settings;
using Shotgun.Core.Time;
using Shotgun.Platform.Windows;
using Shotgun.Platform.Windows.Capture;
using Shotgun.Rendering;
using Shotgun.Tools;

namespace Shotgun.App;

/// <summary>
/// The composition root (V1.md 2.2): the one place that names concrete features. It builds the pipeline from
/// the three seams (capture source, editor tools, output destinations), owns the tray, the hotkey and the windows,
/// and dispatches the harness modes. Everything here runs on the UI thread.
/// </summary>
internal sealed class AppHost : IDisposable
{
    public const int CaptureHotkeyId = 0x5301;
    public const int EscapeHotkeyId = 0x5302;
    public const int ProbeHotkeyId = 0x5303;
    public const int ProbeHotkeyId2 = 0x5304;

    private readonly App _app;
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly SingleInstance _instance;
    private HotkeyWindow? _hotkeys;
    private TrayIcon? _tray;
    private SettingsWindow? _settingsWindow;
    private bool _quitting;

    public AppHost(App app, IClassicDesktopStyleApplicationLifetime lifetime, StartupContext startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        _app = app;
        _lifetime = lifetime;
        _instance = startup.Instance;
        Options = startup.Options;
        Profile = startup.Profile;
        SettingsStore = new SettingsStore(Profile.SettingsFile, PhysicalFileSystem.Instance, SystemClock.Instance);
    }

    public AppOptions Options { get; }

    public ProfilePaths Profile { get; }

    public SettingsStore SettingsStore { get; }

    public AppSettings Settings { get; private set; } = new();

    public IReadOnlyList<MonitorInfo> CurrentMonitors { get; private set; } = [];

    public long TrayRegisteredTimestamp { get; private set; }

    /// <summary>Result of registering the capture hotkey; null when not attempted (automated runs).</summary>
    public HotkeyRegistration? HotkeyStatus { get; private set; }

    public HotkeyWindow Hotkeys => _hotkeys ?? throw new InvalidOperationException("not started");

    public nint MessageHwnd => _hotkeys?.Handle ?? 0;

    public Color Accent { get; private set; } = Color.FromRgb(0, 120, 212);

    public OverlayManager Overlays { get; } = new();

    public RegionCaptureSource CaptureSource { get; private set; } = null!;

    public EditorHost Editor { get; private set; } = null!;

    public FolderDestination Folder { get; private set; } = null!;

    public CapturePipeline Pipeline { get; private set; } = null!;

    public ICaptureBackend CaptureBackend { get; private set; } = null!;

    /// <summary>The one renderer (screen and export) and the encoder, shared by the pipeline and the harness.</summary>
    public SkiaImageRenderer Renderer { get; private set; } = null!;

    public PngEncoder Encoder { get; private set; } = null!;

    public void Start()
    {
        Log.Info($"Avalonia up at +{Timing.SinceMainMs:F1} ms since Main");
        ApplyTheme();
        LoadSettings();
        CurrentMonitors = Monitors.Enumerate();
        foreach (var m in CurrentMonitors) Log.Info("monitor " + m);

        CreateTray();

        _hotkeys = new HotkeyWindow();
        _hotkeys.HotkeyPressed += OnHotkey;
        if (Options.IsAutomated)
        {
            // Automated runs must not grab the user's global hotkey (a real press would disturb the test, and the
            // user's own Shotgun may own it). The self-test exercises the checked registration on a probe chord.
            Log.Info($"automated run: global hotkey {Settings.Capture.Hotkey} not registered");
        }
        else
        {
            RegisterCaptureHotkey();
        }

        if (_app.PlatformSettings is { } ps)
        {
            Accent = ps.GetColorValues().AccentColor1;
            ps.ColorValuesChanged += (_, v) => Accent = v.AccentColor1;
        }

        Compose();

        long t0 = Timing.Now;
        Overlays.Prewarm(CurrentMonitors);
        Editor.Prewarm();
        Log.Info($"overlay + editor windows pre-created in {Timing.Ms(t0, Timing.Now):F1} ms");

        double? exitAfter = Options.ExitAfterSeconds ?? (Options.IsAutomated ? 120 : null);
        if (exitAfter is { } secs)
        {
            DispatcherTimer.RunOnce(() =>
            {
                Log.Warn($"--exit-after {secs} s elapsed; quitting");
                Quit(Program.ExitCode == 0 && Options.IsAutomated ? Program.ExitFailure : Program.ExitCode);
            }, TimeSpan.FromSeconds(secs));
        }

        _instance.ActivationRequested += () => Dispatcher.UIThread.Post(() =>
        {
            Log.Info("second launch: opening Settings");
            ShowSettings();
        });

        Dispatcher.UIThread.Post(async () =>
        {
            var primary = MonitorLayout.Primary(CurrentMonitors);
            LogMemory("before warm-up");
            await Task.Run(() => CaptureBackend.Warmup(primary));
            LogMemory("after capture warm-up");
            await Overlays.WarmupAsync(CurrentMonitors);
            LogMemory("after overlay warm-up");
            await Editor.WarmupAsync(primary);
            LogMemory("after editor warm-up");
            await Task.Delay(250); // let the warm-up windows finish hiding before any measured work
            LogMemory("warm-up done");

            if (Options.IdleMeasureSeconds is { } idle) _ = IdleMeasure.RunAsync(this, idle);
            else if (Options.SelfTest) _ = SelfTest.RunAsync(this);
            else if (Options.SelfTestDpi) _ = DpiSelfTest.RunAsync(this);
            else if (Options.SelfTestWysiwyg) _ = WysiwygSelfTest.RunAsync(this);
            else if (Options.BenchEditorOut != null) _ = EditorBench.RunAsync(this);
            else
            {
                if (Options.OpenSettings) ShowSettings();
                if (Options.Capture) _ = StartCaptureAsync("--capture", automated: false);
            }
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ composition

    private void Compose()
    {
#pragma warning disable CA1859 // the interface is the point: the HDR phase adds a DXGI backend to this switch
        ICaptureBackend backend = Options.CaptureBackend switch
        {
            "gdi" or "auto" => new GdiCaptureBackend(), // "auto" picks per monitor once DXGI exists (HDR phase)
            var b => throw new InvalidOperationException($"unknown capture backend {b}"),
        };
#pragma warning restore CA1859
        if (Options.SyntheticFrame) backend = new SyntheticCaptureBackend();
        CaptureBackend = backend;
        Log.Info($"capture backend: {backend.Name} (requested {Options.CaptureBackend}{(Options.SyntheticFrame ? ", --synthetic-frame" : "")})");

        var text = new TextEngine();
        var renderer = new SkiaImageRenderer(text);
        var encoder = new PngEncoder();
        Renderer = renderer;
        Encoder = encoder;

        CaptureSource = new RegionCaptureSource(backend, Overlays, () => Accent, SystemClock.Instance, hold =>
        {
            if (hold) Hotkeys.Register(EscapeHotkeyId, new HotkeyChord(HotkeyModifiers.None, 0x1B));
            else Hotkeys.Unregister(EscapeHotkeyId);
        });

        // Editor tools (seam 2), in toolbar order. The first is the default for a fresh process (Rectangle is
        // preferred by the editor when present); the last one used is remembered for the next capture.
        var tools = new EditorToolRegistry();
        tools.Register(new SelectTool());
        tools.Register(new RectangleTool());
        tools.Register(new EllipseTool());
        tools.Register(new LineTool());
        tools.Register(new ArrowTool());
        tools.Register(new PenTool());
        tools.Register(new HighlighterTool());
        tools.Register(new TextTool());
        tools.Register(new StepTool());
        tools.Register(new PixelateTool());
        tools.Register(new CropTool());
        Log.Info($"editor tools registered: {tools.Tools.Count} ({string.Join(", ", tools.Tools.Select(t => $"{t.Shortcut} {t.Id}"))}); text font {text.PrimaryFamilyName}");

        // Output destinations (seam 3), clipboard before folder.
        Folder = new FolderDestination(() => Settings, Profile, PhysicalFileSystem.Instance);
        var outputs = new OutputStage([
            new ClipboardDestination(() => MessageHwnd, () => Settings),
            Folder,
        ]);

        Editor = new EditorHost(() => CurrentMonitors, renderer, encoder, tools, text, () => Accent,
            () => (Settings.Editor.DefaultColor, Settings.Editor.DefaultStroke), SaveEditorStyle, Options.IsAutomated);
        Pipeline = new CapturePipeline(CaptureSource, renderer, encoder, outputs, Editor);
    }

    /// <summary>Remembers the editor's colour and stroke size across sessions (V1.md 1.4), written off the UI thread.</summary>
    private void SaveEditorStyle(string color, StrokeSize stroke)
    {
        if (Settings.Editor.DefaultColor == color && Settings.Editor.DefaultStroke == stroke) return;
        Settings = Settings with { Editor = Settings.Editor with { DefaultColor = color, DefaultStroke = stroke } };
        var snapshot = Settings;
        var store = SettingsStore;
        lock (_settingsSaveLock)
        {
            _settingsSave = _settingsSave.ContinueWith(_ =>
            {
                try
                {
                    store.Save(snapshot);
                }
                catch (Exception ex)
                {
                    Log.Warn("settings: could not save the editor style", ex);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private readonly object _settingsSaveLock = new();
    private Task _settingsSave = Task.CompletedTask;

    /// <summary>Completes when every settings write queued so far has finished (tests).</summary>
    public Task SettingsSaved
    {
        get
        {
            lock (_settingsSaveLock) return _settingsSave;
        }
    }

    /// <summary>Memory diagnostics: commit (private bytes), resident private memory, and the GC's share of commit.</summary>
    public static void LogMemory(string when)
    {
        var (pb, pws) = ProcessMemory.Query();
        var gc = GC.GetGCMemoryInfo();
        Log.Info($"memory {when}: private bytes {pb / 1048576.0:F1} MB, private working set {pws / 1048576.0:F1} MB, GC committed {gc.TotalCommittedBytes / 1048576.0:F1} MB, GC heap {gc.HeapSizeBytes / 1048576.0:F1} MB");
    }

    // ------------------------------------------------------------------ settings / theme

    private void LoadSettings()
    {
        var result = SettingsStore.Load();
        Settings = result.Settings;
        Log.Info($"settings: {result.Status} from {SettingsStore.Path}");
        if (result.Status == SettingsLoadStatus.Corrupt)
        {
            new NotificationWindow("Settings were reset",
                $"settings.json could not be read and was renamed to {Path.GetFileName(result.QuarantinedPath ?? "settings.json.bad")}. Shotgun is using the defaults.",
                TimeSpan.FromSeconds(8)).Show();
        }
        if (Options.ForceTheme == null) ApplyThemePreference(Settings.General.Theme);
    }

    private void ApplyTheme()
    {
        if (Options.ForceTheme is not { } ft) return;
        _app.RequestedThemeVariant = ft == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        Log.Info($"--force-theme {ft}: RequestedThemeVariant = {_app.RequestedThemeVariant}");
    }

    private void ApplyThemePreference(ThemePreference p) => _app.RequestedThemeVariant = p switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default, // follows the system live
    };

    // ------------------------------------------------------------------ tray / hotkey

    private void CreateTray()
    {
        var menu = new NativeMenu();
        var capture = new NativeMenuItem("Capture region");
        capture.Click += (_, _) => _ = StartCaptureAsync("tray", automated: false);
        var openFolder = new NativeMenuItem("Open save folder");
        openFolder.Click += (_, _) => OpenSaveFolder();
        var settings = new NativeMenuItem("Settings");
        settings.Click += (_, _) => ShowSettings();
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Quit(Program.ExitOk);
        menu.Items.Add(capture);
        menu.Items.Add(openFolder);
        menu.Items.Add(settings);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);

        _tray = new TrayIcon
        {
            Icon = TrayIconRenderer.AppIcon,
            ToolTipText = "Shotgun",
            Menu = menu,
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => _ = StartCaptureAsync("tray click", automated: false);
        TrayIcon.SetIcons(_app, [_tray]);
        TrayRegisteredTimestamp = Timing.Now;
        Log.Info($"tray icon registered: {Timing.SinceProcessStartMs(TrayRegisteredTimestamp):F1} ms after process start");
    }

    private void RegisterCaptureHotkey()
    {
        var reg = Hotkeys.Register(CaptureHotkeyId, Settings.Capture.Hotkey);
        HotkeyStatus = reg;
        if (reg.Success)
        {
            Log.Info($"RegisterHotKey: {reg.Describe()}");
            if (_tray != null) _tray.ToolTipText = $"Shotgun ({reg.Chord})";
            return;
        }
        Log.Warn($"RegisterHotKey FAILED: {reg.Describe()} (error {reg.Win32Error})");
        if (_tray != null) _tray.ToolTipText = "Shotgun (hotkey unavailable)";
        new NotificationWindow("Hotkey unavailable",
            $"{reg.Describe()}, so Shotgun could not register it. Use Capture region from the tray menu, or close the other application and restart Shotgun.",
            TimeSpan.FromSeconds(8)).Show();
    }

    private void OnHotkey(int id)
    {
        if (id == CaptureHotkeyId) _ = StartCaptureAsync("hotkey", automated: false);
        else if (id == EscapeHotkeyId) Overlays.Active?.Cancel();
    }

    // ------------------------------------------------------------------ capture

    /// <summary>
    /// Runs the pipeline once. Ignored while the overlay is up; a capture requested while the editor is open
    /// closes that editor first.
    /// </summary>
    public async Task<PipelineResult> StartCaptureAsync(string trigger, bool automated)
    {
        long t0 = Timing.Now;
        if (_quitting || Overlays.IsActive) return new PipelineResult(PipelineStatus.Busy, null);
        if (Pipeline.IsRunning && Pipeline.Current is { } current)
        {
            Pipeline.CancelCurrent();
            await current;
        }
        var result = await Pipeline.RunAsync(new CaptureRequest(trigger, t0, automated), Settings.Capture.OpenEditorAfterCapture);
        MemoryTrim.Schedule();
        return result;
    }

    // ------------------------------------------------------------------ windows

    public SettingsWindow ShowSettings(bool activate = true, MonitorInfo? onMonitor = null)
    {
        onMonitor ??= ResolveMonitorOption();
        if (_settingsWindow != null)
        {
            if (activate) _settingsWindow.Activate();
            return _settingsWindow;
        }
        var hk = HotkeyStatus;
        var snapshot = new SettingsSnapshot(
            Settings.Capture.Hotkey.ToString(),
            hk == null ? "Not registered in automated runs" : hk.Success ? "Captures a region from anywhere" : hk.Describe(),
            hk is { Success: false },
            Folder.TargetFolder,
            Settings.Capture.OpenEditorAfterCapture,
            Settings.Output.CopyToClipboard,
            Settings.Output.SaveToFolder);
        // Harness processes never activate windows; topmost keeps their Settings above the user's foreground window.
        var w = new SettingsWindow(snapshot, OpenSaveFolder) { ShowActivated = activate && !Options.IsAutomated, Topmost = Options.IsAutomated };
        if (onMonitor != null)
        {
            // Centre on the requested monitor. Position is physical; Width/Height are DIPs of that monitor.
            var m = onMonitor;
            int pw = (int)Math.Round(w.Width * m.Scale), ph = (int)Math.Round(w.Height * m.Scale);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = new PixelPoint(m.Bounds.X + (m.Bounds.Width - pw) / 2, m.Bounds.Y + (m.Bounds.Height - ph) / 2);
        }
        w.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = w;
        w.Show();
        SettingsShown?.Invoke();
        return w;
    }

    /// <summary>Raised when the Settings window opens (harness).</summary>
    public event Action? SettingsShown;

    public void CloseSettings() => _settingsWindow?.Close();

    /// <summary>--on-monitor DISPLAYn | index.</summary>
    public MonitorInfo? ResolveMonitorOption()
    {
        var key = Options.OnMonitor;
        if (string.IsNullOrEmpty(key)) return null;
        var mons = Monitors.Enumerate();
        if (int.TryParse(key, out int i) && i >= 0 && i < mons.Count) return mons[i];
        return mons.FirstOrDefault(m => m.ShortName.Equals(key, StringComparison.OrdinalIgnoreCase) || m.DeviceName.EndsWith(key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Opens the save folder in Explorer, on a worker thread (it may be a network share).</summary>
    public void OpenSaveFolder()
    {
        var folder = Folder.TargetFolder;
        _ = Task.Run(() =>
        {
            try
            {
                ShellLauncher.OpenFolder(folder);
            }
            catch (Exception ex)
            {
                Log.Warn($"could not open {folder}", ex);
            }
        });
    }

    public void Quit(int exitCode)
    {
        if (_quitting) return;
        _quitting = true;
        Program.ExitCode = exitCode;
        Log.Info($"quit requested (exit code {exitCode})");
        try
        {
            Overlays.Active?.Cancel();
            Pipeline?.CancelCurrent();
            Editor?.CloseForReal();
            _settingsWindow?.Close();
            Overlays.CloseAll();
            Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("error during quit", ex);
        }
        if (_lifetime is ClassicDesktopStyleApplicationLifetime cd) cd.Shutdown(exitCode);
        else _lifetime.TryShutdown(exitCode);
    }

    /// <summary>Releases the global hotkeys, the message window and the tray icon.</summary>
    public void Dispose()
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
        if (_tray != null)
        {
            _tray.IsVisible = false;
            _tray.Dispose();
            _tray = null;
        }
    }
}
