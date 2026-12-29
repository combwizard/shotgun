using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Capture;
using Shotgun.App.Editor;
using Shotgun.App.Harness;
using Shotgun.App.Output;
using Shotgun.App.Overlay;
using Shotgun.App.Settings;
using Shotgun.App.Shell;
using Shotgun.App.Theme;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.IO;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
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
/// the three seams (capture source, editor tools, output destinations), owns the tray, the hotkey, the spool, the
/// toasts and the windows, applies settings changes live, and dispatches the harness modes. Everything here runs on
/// the UI thread, except the spool's worker and settings writes, whose results are marshalled back.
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
    private readonly List<ToastContent> _startupToasts = [];
    private HotkeyWindow? _hotkeys;
    private DisplayChangeWatcher? _displayWatcher;
    private TrayIcon? _tray;
    private NativeMenuItem? _openSpoolItem;
    private NativeMenuItem? _settingsItem;
    private MainWindow? _mainWindow;
    private AppServices? _appServices;
    private bool _quitting;
    private bool _sessionEnding;
    private Task _teardown = Task.CompletedTask;
    private bool _warm;
    private CaptureHotkey? _captureHotkey;
    private readonly List<string> _warmupFailures = [];
    private int _uiUnhandled, _unobserved;
    private long _lastCrashToast;
    private DispatcherTimer? _layoutTimer;
    private string _layoutWhy = "";

    public AppHost(App app, IClassicDesktopStyleApplicationLifetime lifetime, StartupContext startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        _app = app;
        _lifetime = lifetime;
        _instance = startup.Instance;
        Options = startup.Options;
        Profile = startup.Profile;
        SettingsService = new SettingsService(new SettingsStore(Profile.SettingsFile, PhysicalFileSystem.Instance, SystemClock.Instance));
        // Launch at sign-in: the real HKCU Run key only for the real profile. Any isolated profile (every automated
        // run, and manual runs with --profile-dir) keeps the value in a file inside the profile (CLAUDE.md rule 5).
        StartupRegistration = Profile.IsIsolated
            ? new ProfileStartupRegistration(Path.Combine(Path.GetDirectoryName(Profile.LogsDirectory)!, "startup-run-value.txt"), PhysicalFileSystem.Instance)
            : new RunKeyStartupRegistration(allowWrites: true);
    }

    public AppOptions Options { get; }

    public ProfilePaths Profile { get; }

    /// <summary>The settings: current value, updates, gates, saving (docs/SETTINGS.md 3.2).</summary>
    public SettingsService SettingsService { get; }

    public SettingsStore SettingsStore => SettingsService.Store;

    public AppSettings Settings => SettingsService.Current;

    public IReadOnlyList<MonitorInfo> CurrentMonitors { get; private set; } = [];

    public long TrayRegisteredTimestamp { get; private set; }

    /// <summary>Result of registering the capture hotkey; null when not attempted (automated runs).</summary>
    public HotkeyRegistration? HotkeyStatus => Presented.HotkeyStatus ?? _captureHotkey?.Status;

    /// <summary>--docs-shots only: the synthetic state the pictures present (empty in every other run).</summary>
    public PresentedState Presented { get; } = new();

    /// <summary>The capture hotkey's registration, behind the <see cref="HotkeyGate"/> (docs/SETTINGS.md 3.3).</summary>
    public CaptureHotkey CaptureHotkey => _captureHotkey ?? throw new InvalidOperationException("not started");

    public HotkeyWindow Hotkeys => _hotkeys ?? throw new InvalidOperationException("not started");

    public nint MessageHwnd => _hotkeys?.Handle ?? 0;

    /// <summary>
    /// The accent of the overlay frame, the editor's selection chrome and the <c>"accent"</c> annotation colour: one
    /// fixed colour, the dark theme's accent, whatever the app theme and the Windows accent (docs/SETTINGS.md 5.1).
    /// Window chrome uses the per-theme <c>Accent</c> token instead.
    /// </summary>
    public static Color Accent => App.Theme.FixedAccent;

    /// <summary>Windows has animations turned off (SPI_GETCLIENTAREAANIMATION, re-read on WM_SETTINGCHANGE), or the
    /// harness said so (<see cref="ReducedMotionOverride"/>): decorative motion is off (docs/SETTINGS.md 5.3).</summary>
    public bool ReducedMotion => ReducedMotionOverride ?? _systemReducedMotion;

    /// <summary>Harness only: overrides what Windows says, in-app (the system setting is never touched).</summary>
    public bool? ReducedMotionOverride { get; set; }

    private bool _systemReducedMotion;

    public OverlayManager Overlays { get; } = new();

    public RegionCaptureSource CaptureSource { get; private set; } = null!;

    public EditorHost Editor { get; private set; } = null!;

    /// <summary>The editor on the frozen screen (annotate "On the screen", V1.md 1.4.1); shares the editor window's toolbar.</summary>
    public OnScreenEditor OnScreen { get; private set; } = null!;

    public FolderDestination Folder { get; private set; } = null!;

    public ClipboardDestination Clipboard { get; private set; } = null!;

    /// <summary>The thread that owns the clipboard (its own window and message loop; V1.md 2.5).</summary>
    public ClipboardThread ClipboardThread { get; private set; } = null!;

    public CapturePipeline Pipeline { get; private set; } = null!;

    public ICaptureBackend CaptureBackend { get; private set; } = null!;

    /// <summary>The one renderer (screen and export) and the encoder, shared by the pipeline and the harness.</summary>
    public SkiaImageRenderer Renderer { get; private set; } = null!;

    public IImageEncoder Encoder { get; private set; } = null!;

    /// <summary>Spool and move for the folder destination (V1.md 1.5).</summary>
    public Spooler Spool { get; private set; } = null!;

    /// <summary>The switchable fake target (test runs: --fake-target, --selftest-output, --selftest-settings); null otherwise.</summary>
    public FakeTargetFileSystem? FakeTarget { get; private set; }

    public IStartupRegistration StartupRegistration { get; }

    public ToastHost Toasts { get; } = new();

    /// <summary>The main window's screens, registered as factories in <see cref="Compose"/> (docs/SETTINGS.md 2.3, 7).</summary>
    public ScreenRegistry Screens { get; } = new();

    /// <summary>What needs action, pushed by the services that own the state (docs/SETTINGS.md 2.5).</summary>
    public AttentionHub Attention { get; } = new();

    public string TrayToolTip => _tray?.ToolTipText ?? "";

    public bool TrayOpenSpoolVisible => _openSpoolItem?.IsVisible == true;

    /// <summary>The tray menu's Settings item (harness: clicked through the menu's own click path).</summary>
    public NativeMenuItem TraySettingsItem => _settingsItem ?? throw new InvalidOperationException("not started");

    public event Action? HotkeyStatusChanged;

    public event Action<SpoolEvent>? SpoolChanged;

    /// <summary>Warm-up steps that failed at startup (logged; the app runs without them).</summary>
    public IReadOnlyList<string> WarmupFailures => _warmupFailures;

    /// <summary>Exceptions that reached the UI dispatcher / went unobserved on a task (logged, the app keeps running).</summary>
    public (int UiThread, int UnobservedTasks) UnhandledCounts => (Volatile.Read(ref _uiUnhandled), Volatile.Read(ref _unobserved));

    /// <summary>--selftest-faults: what is injected (null in every other run).</summary>
    public FaultPlan? Faults { get; private set; }

    public FaultyCaptureBackend? FaultyCapture { get; private set; }

    public FaultyEncoder? FaultyEncoder { get; private set; }

    /// <summary>How often the monitor layout was re-read after a change, and the overlays re-warmed (harness).</summary>
    public int LayoutRefreshes { get; private set; }

    public int OverlayRewarms { get; private set; }

    /// <summary>The hidden top-level window that receives display and setting broadcasts (harness: our own window).</summary>
    public nint DisplayWatcherHwnd => _displayWatcher?.Handle ?? 0;

    public void Start()
    {
        Log.Info($"Avalonia up at +{Timing.SinceMainMs:F1} ms since Main");
        InstallCrashHandlers();
        _lifetime.ShutdownRequested += OnSessionEnding;
        if (Options.SelfTestFaults) Faults = new FaultPlan();
        ApplyForcedTheme();
        ApplyAccentOption();
        RefreshReducedMotion("start-up");
        Toasts.ReducedMotion = () => ReducedMotion;
        LoadSettings();
        // Queued before the warm-up (whose overlay step fails on purpose in this mode): it must still be shown after it.
        if (Faults != null) ShowStartupToast(new ToastContent(ToastKind.Info, "Fault test: startup toast", null, null, null, [], TimeSpan.FromSeconds(2), IsOutput: false));
        CurrentMonitors = Monitors.Enumerate();
        foreach (var m in CurrentMonitors) Log.Info("monitor " + m);

        CreateTray();

        _hotkeys = new HotkeyWindow();
        _hotkeys.HotkeyPressed += OnHotkey;
        // Automated runs never take the user's shortcut: only the self-tests' probe chords are ever registered there.
        _captureHotkey = new CaptureHotkey(new WindowHotkeyRegistrar(_hotkeys, CaptureHotkeyId), Options.IsAutomated ? CaptureHotkey.IsHarnessProbe : _ => true);
        _captureHotkey.StatusChanged += OnCaptureHotkeyStatusChanged;
        _displayWatcher = new DisplayChangeWatcher();
        _displayWatcher.DisplayChanged += OnDisplayChanged;
        _displayWatcher.EnvironmentChanged += OnDisplayEnvironmentChanged;
        if (Options.IsAutomated)
        {
            // Automated runs must not grab the user's global hotkey (a real press would disturb the test, and the
            // user's own Shotgun may own it). The self-tests exercise the checked registration on probe chords.
            Log.Info($"automated run: global hotkey {Settings.Capture.Hotkey} not registered");
        }
        else
        {
            RegisterCaptureHotkey();
        }

        Compose();
        // Pending images from an earlier run are retried now, on the spool's worker (V1.md 1.5).
        Spool.Start(() => Folder.TargetFolder);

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
            if (_quitting) return;
            Log.Info("second launch: opening Settings");
            ShowSettings();
        });

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await WarmUpThenRunAsync();
            }
            catch (Exception ex)
            {
                Log.Error("startup sequence failed after the tray was up; Shotgun keeps running", ex);
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// The startup warm-up (each step on its own: a failing step is logged and skipped, it never stops the app or the
    /// toasts that wait for the warm-up), then the startup toasts, then the harness mode if any.
    /// </summary>
    private async Task WarmUpThenRunAsync()
    {
        var primary = MonitorLayout.Primary(CurrentMonitors);
        LogMemory("before warm-up");
        await WarmStepAsync("capture", () => Task.Run(() => CaptureBackend.Warmup(primary)));
        await WarmStepAsync("overlays", () => Overlays.WarmupAsync(CurrentMonitors));
        await WarmStepAsync("editor", () => Editor.WarmupAsync(primary));
        await WarmStepAsync("toast", () => Toasts.PrewarmAsync());
        _warm = true;
        foreach (var t in _startupToasts)
        {
            try
            {
                Toasts.Show(t);
            }
            catch (Exception ex)
            {
                Log.Warn($"startup toast '{t.Title}' could not be shown", ex);
            }
        }
        _startupToasts.Clear();
        await Task.Delay(250); // let the warm-up windows finish hiding before any measured work
        LogMemory("warm-up done");

        if (Options.IdleMeasureSeconds is { } idle) _ = IdleMeasure.RunAsync(this, idle);
        else if (Options.SelfTest) _ = SelfTest.RunAsync(this);
        else if (Options.SelfTestDpi) _ = DpiSelfTest.RunAsync(this);
        else if (Options.SelfTestWysiwyg) _ = WysiwygSelfTest.RunAsync(this);
        else if (Options.SelfTestOnScreen) _ = OnScreenSelfTest.RunAsync(this);
        else if (Options.SelfTestOutput) _ = OutputSelfTest.RunAsync(this);
        else if (Options.SelfTestSettings) _ = SettingsSelfTest.RunAsync(this);
        else if (Options.MeasureSettings) _ = SettingsMeasure.RunAsync(this);
        else if (Options.SelfTestTheme) _ = ThemeSelfTest.RunAsync(this);
        else if (Options.SelfTestCapture) _ = CaptureSelfTest.RunAsync(this);
        else if (Options.SelfTestSpoolRecovery) _ = SpoolRecoveryCheck.RunAsync(this);
        else if (Options.SelfTestFaults) _ = FaultSelfTest.RunAsync(this);
        else if (Options.SelfTestQuitFlush) QuitFlushCheck.Run(this);
        else if (Options.SelfTestSessionEnd is { } state) _ = SessionEndCheck.RunAsync(this, state);
        else if (Options.SelfTestSettingsStartup) _ = SettingsStartupCheck.RunAsync(this);
        else if (Options.BenchEditorOut != null) _ = EditorBench.RunAsync(this);
        else if (Options.DocsShotsDir != null) _ = DocsShots.RunAsync(this);
        else
        {
            if (Options.OpenSettings) ShowSettings(Options.OpenSettingsLink);
            if (Options.Capture) _ = StartCaptureAsync("--capture", automated: false);
        }
    }

    private async Task WarmStepAsync(string name, Func<Task> step)
    {
        try
        {
            if (Faults?.FailWarmupStep == name) throw FaultPlan.Fault($"warm-up step '{name}'");
            await step();
            LogMemory($"after {name} warm-up");
        }
        catch (Exception ex)
        {
            _warmupFailures.Add(name);
            Log.Warn($"warm-up step '{name}' failed; Shotgun continues without it (the first use pays the cost instead)", ex);
        }
    }

    /// <summary>
    /// Last-resort handlers: an exception nobody caught is logged (message and stack, never window titles or clipboard
    /// contents: no exception of ours carries either) and the tray app keeps running. One on the UI dispatcher (marked
    /// handled, with an error toast at most every 10 s), one for unobserved task exceptions (marked observed), and one
    /// for the process (cannot be stopped; it is logged before the process ends).
    /// </summary>
    private void InstallCrashHandlers()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Interlocked.Increment(ref _uiUnhandled);
            Log.Error("unhandled exception on the UI thread; Shotgun keeps running", e.Exception);
            e.Handled = true;
            if (Timing.Ms(_lastCrashToast, Timing.Now) > 10_000 || _lastCrashToast == 0)
            {
                _lastCrashToast = Timing.Now;
                ShowErrorToast("Something went wrong", e.Exception.Message);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Interlocked.Increment(ref _unobserved);
            Log.Error("unobserved task exception", e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error($"unhandled exception (process terminating: {e.IsTerminating})", e.ExceptionObject as Exception);
    }

    /// <summary>An error toast that can never throw itself (it runs from error handlers).</summary>
    public void ShowErrorToast(string title, string? detail)
    {
        try
        {
            ShowStartupToast(new ToastContent(ToastKind.Error, title, detail, "Details are in the log (Settings, Open logs folder).", null, [],
                TimeSpan.FromSeconds(8), IsOutput: false));
        }
        catch (Exception ex)
        {
            Log.Warn($"could not show the error toast '{title}'", ex);
        }
    }

    // ------------------------------------------------------------------ composition

    private void Compose()
    {
        // V1.md 2.4: gdi = BitBlt everywhere; dxgi / auto = per output (DXGI for HDR outputs, the measured faster
        // backend for SDR outputs), falling back to GDI per output.
        // Comparison switches (environment) change how the exe captures: only automated and measurement runs honour them.
        var switches = CaptureComparisonSwitches.Read(Environment.GetEnvironmentVariable, allowed: Options.IsAutomated);
        if (switches.IsCustom) Log.Info($"capture comparison switches: {switches}");
        GdiCaptureBackend.Configure(switches);
        ICaptureBackend backend = Options.CaptureBackend == CaptureBackendRequest.Gdi
            ? new GdiCaptureBackend()
            : new DxgiCaptureBackend(Options.CaptureBackend, switches: switches);
        if (Options.SyntheticFrame) backend = new SyntheticCaptureBackend();
        if (Faults != null) backend = FaultyCapture = new FaultyCaptureBackend(backend);
        CaptureBackend = backend;
        Log.Info($"capture backend: {backend.Name} (requested {CaptureBackendSelection.ToFlag(Options.CaptureBackend)}{(Options.SyntheticFrame ? ", --synthetic-frame" : "")}" +
                 (backend is DxgiCaptureBackend d ? $"; SDR outputs prefer {d.SdrPreference}, DXGI keeps {d.Keep}, first-frame timeout {d.FirstFrameTimeoutMs} ms)" : ")"));

        var text = new TextEngine();
        var renderer = new SkiaImageRenderer(text);
        IImageEncoder encoder = new PngEncoder();
        if (Faults != null) encoder = FaultyEncoder = new FaultyEncoder(encoder);
        Renderer = renderer;
        Encoder = encoder;

        Action<bool> holdEscape = hold =>
        {
            if (hold) Hotkeys.Register(EscapeHotkeyId, new HotkeyChord(HotkeyModifiers.None, 0x1B));
            else Hotkeys.Unregister(EscapeHotkeyId);
        };
        CaptureSource = new RegionCaptureSource(backend, Overlays, () => Accent, SystemClock.Instance, holdEscape);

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

        // The folder's spool: local disk for the spool itself; the target goes through a switchable fake in test runs.
        IFileSystem targetFs = PhysicalFileSystem.Instance;
        if (Options.FakeTarget != null || Options.SelfTestOutput || Options.SelfTestSettings)
        {
            FakeTarget = new FakeTargetFileSystem(PhysicalFileSystem.Instance, Options.FakeTarget ?? FakeTargetMode.Ok);
            targetFs = FakeTarget;
            Log.Info($"save folder behind a fake target ({FakeTarget.Mode})");
        }
        Spool = new Spooler(Profile.SpoolDirectory, PhysicalFileSystem.Instance, targetFs, TimeProvider.System,
            new SpoolOptions { MoveTimeout = TimeSpan.FromSeconds(Settings.Output.FolderTimeoutSeconds) });
        Spool.Changed += e => Dispatcher.UIThread.Post(() => OnSpoolChanged(e));
        // Reactor: the move timeout applies to the next attempt of every image, including Retry now (not only to new saves).
        SettingsService.Changed += c =>
        {
            if (c.Before.Output.FolderTimeoutSeconds != c.After.Output.FolderTimeoutSeconds)
                Spool.Options = Spool.Options with { MoveTimeout = TimeSpan.FromSeconds(c.After.Output.FolderTimeoutSeconds) };
        };

        // Output destinations (seam 3), clipboard before folder.
        ClipboardThread = new ClipboardThread();
        Clipboard = new ClipboardDestination(ClipboardThread, () => Settings);
        Folder = new FolderDestination(() => Settings, Profile, Spool, TakeCounter, ReturnCounter);
        var outputs = new OutputStage([Clipboard, Folder]);

        Editor = new EditorHost(() => CurrentMonitors, renderer, encoder, tools, text, () => Accent,
            () => (Settings.Editor.DefaultColor, Settings.Editor.DefaultStroke), SaveEditorStyle, Options.IsAutomated,
            () => EditorOutputs.From(Settings.Output));
        Editor.CommandFailed += (command, ex) => ShowErrorToast(command == EditorCommand.Copy ? "Could not copy" : "Could not save", ex.Message);
        OnScreen = new OnScreenEditor(Overlays, () => Editor.Window, tools, text, () => Accent,
            () => (Settings.Editor.DefaultColor, Settings.Editor.DefaultStroke), SaveEditorStyle,
            () => EditorOutputs.From(Settings.Output), holdEscape);
        Pipeline = new CapturePipeline(CaptureSource, renderer, encoder, outputs, Editor);
        Pipeline.SessionStarted += s => s.Delivered += (selection, report) => OnDelivered(s, selection, report);

        // Gates (docs/SETTINGS.md 3.3): launch at sign-in and the capture hotkey are written outside the app, so they are
        // vetoed before a commit. Every writer of either (the main window's rows, undo, redo, the harness) goes through them.
        SettingsService.AddGate(new StartupGate(StartupRegistration, () => Environment.ProcessPath));
        SettingsService.AddGate(new HotkeyGate(CaptureHotkey, OnUiThread));
        // After a hotkey change is committed, listeners that read the settings see the new chord (the gate already
        // reported the registration itself).
        SettingsService.Changed += c =>
        {
            if (c.Before.Capture.Hotkey != c.After.Capture.Hotkey) OnCaptureHotkeyStatusChanged();
        };

        // The main window's screens (docs/SETTINGS.md 2.3): factories only, nothing is built before the window opens.
        // Rail order: Capture, Output, Editor, General, and Status at the bottom (AppScreens).
        AppScreens.RegisterAll(Screens, Attention);

        // Reactor: the save folder's attention follows Save to a folder, Copy also saves and the folder while the window is
        // open (none while both are off); with the window closed nothing checks, and the next open checks again.
        SettingsService.Changed += c =>
        {
            if (c.Before.Output.FolderInUse() == c.After.Output.FolderInUse() && c.Before.Output.SaveFolder == c.After.Output.SaveFolder) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!Settings.Output.FolderInUse()) Attention.Set(FolderAttentionKey, Shell.Attention.None);
                else if (_mainWindow != null) _ = CheckSaveFolderAttentionAsync();
            });
        };
    }

    /// <summary>Remembers the editor's colour and stroke size across sessions (V1.md 1.4).</summary>
    private void SaveEditorStyle(string color, StrokeSize stroke) =>
        UpdateSettings(s => s with { Editor = s.Editor with { DefaultColor = color, DefaultStroke = stroke } }, $"editor style {color} {stroke}", ChangeOrigin.Editor);

    /// <summary>The next <c>{counter}</c> value; advances and persists it.</summary>
    private int TakeCounter()
    {
        int n = Settings.Output.NextCounter;
        UpdateSettings(s => s with { Output = s.Output with { NextCounter = n + 1 } }, $"file name counter {n + 1}", ChangeOrigin.Pipeline);
        return n;
    }

    /// <summary>A taken <c>{counter}</c> value whose image never reached the spool: the counter goes back to it, unless a later save moved it on.</summary>
    private void ReturnCounter(int n) =>
        UpdateSettings(s => s.Output.NextCounter == n + 1 ? s with { Output = s.Output with { NextCounter = n } } : s, $"file name counter back to {n} (the image was not saved)", ChangeOrigin.Pipeline);

    /// <summary>Memory diagnostics: commit (private bytes), resident private memory, and the GC's share of commit.</summary>
    public static void LogMemory(string when)
    {
        var (pb, pws) = ProcessMemory.Query();
        var gc = GC.GetGCMemoryInfo();
        Log.Info($"memory {when}: private bytes {pb / 1048576.0:F1} MB, private working set {pws / 1048576.0:F1} MB, GC committed {gc.TotalCommittedBytes / 1048576.0:F1} MB, GC heap {gc.HeapSizeBytes / 1048576.0:F1} MB");
    }

    // ------------------------------------------------------------------ settings: load, change, persist

    /// <summary>The title of the toast shown when settings.json is from a newer version or cannot be read.</summary>
    public const string SettingsNotSavedToast = "Settings will not be saved";

    /// <summary>The title of the toast shown when settings.json was readable but could not be written.</summary>
    public const string SettingsSaveFailedToast = "Settings could not be saved";

    /// <summary>The title of the toast shown when a corrupt settings.json was renamed.</summary>
    public const string SettingsResetToast = "Settings were reset";

    /// <summary>At most one "could not be saved" toast in this time: a save that keeps failing must not nag.</summary>
    private static readonly TimeSpan SaveFailedToastInterval = TimeSpan.FromMinutes(10);

    private long _lastSaveFailedToast;
    private bool _saveFailing;

    /// <summary>What the start-up load of settings.json found (harness).</summary>
    public SettingsLoadResult? SettingsLoad { get; private set; }

    /// <summary>The settings file's save state changed: a write failed, or worked again (UI thread).</summary>
    public event Action? SettingsSaveStatusChanged;

    private void LoadSettings()
    {
        // Raised on the save worker: the toast, the Status screen's attention and its card follow on the UI thread.
        SettingsService.SaveStatusChanged += () => Dispatcher.UIThread.Post(OnSettingsSaveStatusChanged);
        var result = SettingsLoad = SettingsService.Load();
        Log.Info($"settings: {result.Status} from {SettingsStore.Path}" + (result.Status == SettingsLoadStatus.Loaded && result.FileVersion != AppSettings.CurrentVersion ? $" (file version {result.UnreadableVersion ?? result.FileVersion.ToString(CultureInfo.InvariantCulture)})" : ""));
        if (result.Status == SettingsLoadStatus.Corrupt)
        {
            ShowStartupToast(new ToastContent(ToastKind.Warning, SettingsResetToast,
                $"settings.json could not be read and was renamed to {Path.GetFileName(result.QuarantinedPath ?? "settings.json.bad")}.",
                "Shotgun is using the defaults.", null, [], TimeSpan.FromSeconds(8), IsOutput: false));
        }
        else if (result.IsFromNewerVersion)
        {
            ShowStartupToast(new ToastContent(ToastKind.Warning, SettingsNotSavedToast,
                result.UnreadableVersion != null ? "This Shotgun cannot read the version in settings.json." : "settings.json is from a newer version of Shotgun.",
                "Shotgun uses what it understands and leaves the file as it is. Changes you make now last until you quit.", null, [], TimeSpan.FromSeconds(8), IsOutput: false));
        }
        else if (result.Status == SettingsLoadStatus.Unreadable)
        {
            ShowStartupToast(new ToastContent(ToastKind.Warning, SettingsNotSavedToast,
                "settings.json could not be read: another program has it open, or access is denied.",
                "Shotgun is using the defaults and leaves the file as it is. Changes you make now last until you quit.", null, [], TimeSpan.FromSeconds(8), IsOutput: false));
        }
        UpdateSettingsAttention();
        if (Options.ForceTheme == null) SetThemeVariant(Settings.General.Theme);
        // Reactor: the theme applies at once (in-app only, no system setting). As before, a theme picked in Settings
        // applies even under --force-theme; only the theme loaded at start-up yields to it.
        SettingsService.Changed += c =>
        {
            if (c.Before.General.Theme != c.After.General.Theme) SetThemeVariant(c.After.General.Theme);
        };
    }

    /// <summary>
    /// A write of settings.json failed or worked again. The Status screen shows it (attention and its Settings card)
    /// for as long as it lasts; a toast says so when saving starts to fail, at most once every
    /// <see cref="SaveFailedToastInterval"/>, never for every failed save.
    /// </summary>
    private void OnSettingsSaveStatusChanged()
    {
        UpdateSettingsAttention();
        SafeInvoke.Each(SettingsSaveStatusChanged, "settings: SettingsSaveStatusChanged");
        var error = SettingsService.LastSaveError;
        bool failing = error != null;
        bool started = failing && !_saveFailing;
        _saveFailing = failing;
        if (!started || _quitting) return;
        if (_lastSaveFailedToast != 0 && Timing.Ms(_lastSaveFailedToast, Timing.Now) < SaveFailedToastInterval.TotalMilliseconds) return;
        _lastSaveFailedToast = Timing.Now;
        ShowStartupToast(new ToastContent(ToastKind.Error, SettingsSaveFailedToast, error,
            "Changes still apply until you quit. The Status screen shows when saving works again.", null,
            [new ToastAction("Open Status", () => ShowSettings(StatusScreen.Id))], TimeSpan.FromSeconds(8), IsOutput: false));
    }

    /// <summary>The Status screen's attention for the settings file: red while writes fail, amber while saving is off
    /// for the session (a newer or unreadable file).</summary>
    private void UpdateSettingsAttention()
    {
        var s = SettingsService;
        Attention.Set(StatusScreen.SettingsAttentionKey,
            s.LastSaveError is { } e ? Shell.Attention.Error("Settings could not be saved: " + e)
            : s.SavingDisabledReason is { } r ? Shell.Attention.Warning("Settings are not saved this session: " + r)
            : Shell.Attention.None);
    }

    /// <summary>Applies a change now and persists it: atomic write (temp + rename), coalesced, on a worker.</summary>
    public void UpdateSettings(Func<AppSettings, AppSettings> change, string what) => UpdateSettings(change, what, ChangeOrigin.Ui);

    /// <inheritdoc cref="SettingsService.Update"/>
    public void UpdateSettings(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin) => SettingsService.Update(change, what, origin);

    /// <summary>--selftest-faults: settings writes take this long (to prove Quit waits for the last one).</summary>
    public TimeSpan InjectedSettingsWriteDelay
    {
        get => SettingsService.InjectedWriteDelay;
        set => SettingsService.InjectedWriteDelay = value;
    }

    /// <summary>Completes when every settings write queued so far has finished (tests).</summary>
    public Task SettingsSaved => SettingsService.Saved;

    private void ApplyForcedTheme()
    {
        if (Options.ForceTheme is not { } ft) return;
        _app.RequestedThemeVariant = ft == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        Log.Info($"--force-theme {ft}: RequestedThemeVariant = {_app.RequestedThemeVariant}");
    }

    /// <summary>--accent NAME (automated runs only): another accent candidate, in-app, for sample runs.</summary>
    private void ApplyAccentOption()
    {
        if (Options.Accent is not { } name) return;
        var candidate = AccentCandidates.Find(name) ?? throw new InvalidOperationException($"unknown accent '{name}'");
        App.Theme.Apply(candidate);
        Log.Info($"--accent {candidate}: applied in-app");
    }

    private void RefreshReducedMotion(string why)
    {
        bool reduced = !SystemAnimations.ClientAreaAnimationEnabled();
        if (reduced == _systemReducedMotion && why != "start-up") return;
        _systemReducedMotion = reduced;
        Log.Info($"Windows animations {(reduced ? "off: reduced motion" : "on")} ({why})");
    }

    private void SetThemeVariant(ThemePreference p) => _app.RequestedThemeVariant = p switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default, // follows the system live
    };

    public ThemeVariant RequestedTheme => _app.RequestedThemeVariant ?? ThemeVariant.Default;

    // ------------------------------------------------------------------ tray / hotkey

    private void CreateTray()
    {
        var menu = new NativeMenu();
        var capture = new NativeMenuItem("Capture region");
        capture.Click += (_, _) => _ = StartCaptureAsync("tray", automated: false);
        var openFolder = new NativeMenuItem("Open save folder");
        openFolder.Click += (_, _) => OpenSaveFolder();
        _openSpoolItem = new NativeMenuItem("Open spool folder") { IsVisible = false, ToolTip = "Images that are waiting to be moved to the save folder" };
        _openSpoolItem.Click += (_, _) => OpenSpoolFolder();
        var settings = _settingsItem = new NativeMenuItem("Settings");
        settings.Click += (_, _) =>
        {
            if (!_quitting) ShowSettings(); // Quit may still be waiting for the last settings write
        };
        var quit = new NativeMenuItem("Quit");
        quit.Click += (_, _) => Quit(Program.ExitOk);
        menu.Items.Add(capture);
        menu.Items.Add(openFolder);
        menu.Items.Add(_openSpoolItem);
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
        TrayIcon.SetIcons(_app, [_tray]);
        TrayRegisteredTimestamp = Timing.Now;
        Log.Info($"tray icon registered: {Timing.SinceProcessStartMs(TrayRegisteredTimestamp):F1} ms after process start");
    }

    /// <summary>Tooltip: the hotkey (or "hotkey unavailable"), the number of images waiting in the spool, and the build.</summary>
    private void UpdateTray()
    {
        if (_tray == null) return;
        int pending = Spool?.PendingCount ?? 0;
        var hk = HotkeyStatus;
        var head = hk == null ? "Shotgun" : hk.Success ? $"Shotgun ({hk.Chord})" : "Shotgun (hotkey unavailable)";
        var waiting = pending == 0 ? "" : $"\n{pending} image{(pending == 1 ? "" : "s")} waiting to be saved";
        _tray.ToolTipText = $"{head}{waiting}\n{AppInfo.Build}";
        if (_openSpoolItem != null) _openSpoolItem.IsVisible = pending > 0;
        // Attention (docs/SETTINGS.md 2.5): a shortcut that could not be registered is broken; images waiting in the
        // spool after a failed move need attention.
        Attention.Set("capture", hk is { Success: false } ? Shell.Attention.Error($"{hk.Chord} could not be registered") : Shell.Attention.None);
        Attention.Set("output#spool", pending > 0 ? Shell.Attention.Warning($"{pending} image{(pending == 1 ? " is" : "s are")} waiting to be moved to the save folder") : Shell.Attention.None);
    }

    private void RegisterCaptureHotkey()
    {
        var reg = CaptureHotkey.Register(Settings.Capture.Hotkey);
        if (reg.Success)
        {
            Log.Info($"RegisterHotKey: {reg.Describe()}");
            return;
        }
        Log.Warn($"RegisterHotKey FAILED: {reg.Describe()} (error {reg.Win32Error})");
        ShowShortcutUnavailable(reg);
    }

    /// <summary>
    /// The "Shortcut unavailable" toast for a registration that failed (V1.md 1.2): queued until the warm-up is done.
    /// Its Open Settings action opens Settings at the shortcut row (<see cref="CaptureSettingsPage.ShortcutLink"/>).
    /// Also the harness's entry point (an automated run never registers the real shortcut).
    /// </summary>
    public void ShowShortcutUnavailable(HotkeyRegistration registration) =>
        ShowStartupToast(CaptureSettingsPage.ShortcutUnavailableToast(registration, link => ShowSettings(link)));

    /// <summary>Releases the capture hotkey (harness clean-up after it registered probe chords).</summary>
    public void UnregisterCaptureHotkey() => CaptureHotkey.Release();

    /// <summary>The tray, the attention hub and the windows hear of the registration (the gate, a pause, a retry).</summary>
    private void OnCaptureHotkeyStatusChanged()
    {
        UpdateTray();
        HotkeyStatusChanged?.Invoke();
    }

    /// <summary>The hotkey window belongs to the UI thread: a gate resumed on a worker registers through it there.</summary>
    private static ValueTask<CommitResult> OnUiThread(Func<CommitResult> apply) =>
        Dispatcher.UIThread.CheckAccess() ? new ValueTask<CommitResult>(apply()) : new ValueTask<CommitResult>(Dispatcher.UIThread.InvokeAsync(apply).GetTask());

    /// <summary>The capture id of the app's hotkey window.</summary>
    private sealed class WindowHotkeyRegistrar(HotkeyWindow window, int id) : IHotkeyRegistrar
    {
        public HotkeyRegistration Register(HotkeyChord chord) => window.Register(id, chord);

        public void Unregister() => window.Unregister(id);
    }

    private void OnHotkey(int id)
    {
        if (id == CaptureHotkeyId) _ = StartCaptureAsync("hotkey", automated: false);
        else if (id == EscapeHotkeyId)
        {
            // The on-screen editor treats Esc like its own key (it asks first when there are annotations).
            if (OnScreen.IsOpen) OnScreen.HandleKey(Avalonia.Input.Key.Escape, Avalonia.Input.KeyModifiers.None);
            else Overlays.Active?.Cancel();
        }
    }

    // ------------------------------------------------------------------ capture

    /// <summary>
    /// Runs the pipeline once (hotkey, tray menu). Ignored while the overlay is up. With the editor open:
    /// without edits it is closed and the capture starts; with annotations or a crop the capture does not start, the
    /// editor comes forward and asks inline ("Discard your edits?"), and a second trigger (or the Discard button)
    /// discards and starts the capture (V1.md 1.4). With "open editor after capture" off the selection goes straight to
    /// the outputs. A failure is logged and shown as an error toast; it never escapes to the caller.
    /// </summary>
    public async Task<PipelineResult> StartCaptureAsync(string trigger, bool automated)
    {
        long t0 = Timing.Now;
        try
        {
            if (_quitting) return new PipelineResult(PipelineStatus.Busy, null);
            // Annotating on the screen: the same rule as the editor window (V1.md 1.4, 1.4.1).
            if (OnScreen.IsOpen && !OnScreen.AskBeforeNewCapture(() => _ = StartCaptureAsync(trigger, automated)))
            {
                Log.Info($"capture ({trigger}): the on-screen editor has annotations; asking before discarding them");
                return new PipelineResult(PipelineStatus.Busy, null);
            }
            if (Overlays.IsActive) return new PipelineResult(PipelineStatus.Busy, null);
            if (Editor.Open is { } open && !open.AskBeforeNewCapture(() => _ = StartCaptureAsync(trigger, automated)))
            {
                Log.Info($"capture ({trigger}): the editor has edits; asking before discarding them");
                return new PipelineResult(PipelineStatus.Busy, null);
            }
            if (Pipeline.IsRunning && Pipeline.Current is { } current)
            {
                Pipeline.CancelCurrent();
                try
                {
                    await current;
                }
                catch (Exception ex)
                {
                    Log.Warn("the previous capture ended with an error", ex); // already reported by its own run
                }
            }
            var mode = Settings.Capture.Annotate;
            IEditorHost? editor = mode switch
            {
                AnnotateMode.OnScreen => OnScreen,
                AnnotateMode.Off => null,
                _ => Editor,
            };
            var request = new CaptureRequest(trigger, t0, automated) { RegionInEditor = mode == AnnotateMode.OnScreen };
            var result = await Pipeline.RunAsync(request, editor);
            MemoryTrim.Schedule();
            return result;
        }
        catch (Exception ex)
        {
            Log.Error($"capture ({trigger}) failed", ex);
            ShowErrorToast("Capture failed", ex.GetBaseException().Message);
            MemoryTrim.Schedule();
            return new PipelineResult(PipelineStatus.Failed, null);
        }
    }

    // ------------------------------------------------------------------ output feedback: toasts and tray

    /// <summary>Raised with the delivery report and the toast it produced (harness).</summary>
    public event Action<OutputReport, ToastContent>? DeliveryToastShown;

    /// <summary>
    /// The last step of the output pipeline (V1.md 1.5): after Done (or a capture without the editor) a toast shows
    /// the thumbnail, the status and the path. Copy / Save from inside the editor show the editor's own note.
    /// </summary>
    private void OnDelivered(EditorSession session, OutputSelection selection, OutputReport report)
    {
        // The pipeline's final delivery (Done, no editor, or the on-screen editor's Copy / Save, which close it); not
        // the editor window's Copy / Save while it stays open (it shows its own note).
        if (!ReferenceEquals(selection, session.FinalOutputs)) return;
        Bitmap? thumb = null;
        try
        {
            long t0 = Timing.Now;
            double scale = MonitorLayout.Primary(CurrentMonitors).Scale;
            thumb = Thumbnail.Create(session.Render(), (int)Math.Round(96 * scale), (int)Math.Round(64 * scale));
            Log.Info($"toast thumbnail {thumb.PixelSize.Width}x{thumb.PixelSize.Height} in {Timing.Ms(t0, Timing.Now):F2} ms");
        }
        catch (Exception ex)
        {
            Log.Warn("toast thumbnail failed", ex);
        }
        _ = ShowDeliveryToastGuardedAsync(report, thumb);
    }

    /// <summary>The toast must never fault unobserved, and a thumbnail that no toast took is disposed here.</summary>
    private async Task ShowDeliveryToastGuardedAsync(OutputReport report, Bitmap? thumb)
    {
        try
        {
            await ShowDeliveryToastAsync(report, thumb);
        }
        catch (Exception ex)
        {
            Log.Error("the output toast failed", ex);
            if (thumb != null && !Toasts.Holds(thumb)) thumb.Dispose();
        }
    }

    private async Task ShowDeliveryToastAsync(OutputReport report, Bitmap? thumb)
    {
        var clip = report.For(OutputIds.Clipboard);
        var folder = report.For(OutputIds.Folder);
        string? clipNote = clip switch
        {
            null => null,
            { Success: true } => "Also copied to the clipboard",
            _ => "Could not copy to the clipboard: " + clip.Error,
        };
        ToastContent Make(ToastKind kind, string title, string? body, string? detail, string? reveal, IReadOnlyList<ToastAction>? actions = null, TimeSpan? duration = null) =>
            new(kind, title, body, detail, reveal, actions ?? [], duration ?? ToastContent.DefaultDuration, IsOutput: true) { Thumbnail = thumb };

        ToastContent toast;
        if (folder == null)
        {
            if (clip == null)
            {
                thumb?.Dispose();
                return; // nothing is enabled
            }
            toast = clip.Success ? Make(ToastKind.Success, "Copied to the clipboard", "Paste it anywhere", null, null)
                : Make(ToastKind.Error, "Could not copy to the clipboard", clip.Error, null, null);
        }
        else
        {
            var final = folder;
            if (folder.Completion is { } completion)
            {
                if (!completion.IsCompleted && await Task.WhenAny(completion, Task.Delay(400)) != completion)
                {
                    // A slow share: say what is happening; the toast is updated in place when the move ends.
                    var interim = Make(ToastKind.Progress, "Saving...", Folder.TargetFolder, clipNote, null, duration: null);
                    Toasts.Show(interim);
                    DeliveryToastShown?.Invoke(report, interim);
                }
                final = await completion;
            }
            if (final.Success)
            {
                toast = Make(ToastKind.Success, "Saved", final.Location, clipNote, final.Location);
            }
            else if (final.IsDeferred)
            {
                var target = Spool.Snapshot().FirstOrDefault(i => string.Equals(i.ImagePath, final.Location, StringComparison.OrdinalIgnoreCase))?.TargetFolder ?? Folder.TargetFolder;
                toast = Make(ToastKind.Pending, "Saved locally, will retry", "Could not reach " + target,
                    (final.Error ?? "The folder cannot be reached") + ". Shotgun keeps trying." + (clipNote != null ? " " + clipNote + "." : ""),
                    final.Location, [new ToastAction("Open spool folder", () => OpenSpoolFolder(final.Location))]);
            }
            else
            {
                toast = Make(ToastKind.Error, "Could not save", final.Error, clipNote, null);
            }
        }
        Toasts.Show(toast);
        DeliveryToastShown?.Invoke(report, toast);
    }

    private int _retryToastCount;
    private string? _retryToastPath;
    private DispatcherTimer? _retryToastTimer;

    private void OnSpoolChanged(SpoolEvent e)
    {
        UpdateTray();
        SpoolChanged?.Invoke(e);
        if (e.Kind == SpoolEventKind.Delivered && e.IsRetry && e.FinalPath != null)
        {
            // Retries (scheduled, startup, "retry now", a late finish) are batched into one toast.
            _retryToastCount++;
            _retryToastPath = e.FinalPath;
            _retryToastTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Normal, (_, _) => ShowRetryToast());
            _retryToastTimer.Stop();
            _retryToastTimer.Start();
        }
    }

    private void ShowRetryToast()
    {
        _retryToastTimer?.Stop();
        int n = _retryToastCount;
        var path = _retryToastPath;
        _retryToastCount = 0;
        _retryToastPath = null;
        if (n == 0 || path == null) return;
        int left = Spool.PendingCount;
        Toasts.Show(new ToastContent(ToastKind.Success, n == 1 ? "Saved a waiting image" : $"Saved {n} waiting images", path,
            left > 0 ? $"{left} still waiting" : null, path, [], ToastContent.DefaultDuration, IsOutput: true));
    }

    private void ShowStartupToast(ToastContent t)
    {
        if (_warm) Toasts.Show(t);
        else _startupToasts.Add(t);
    }

    // ------------------------------------------------------------------ what the Output page and Status screen read (through AppServices)

    public string SaveFolder => Folder.TargetFolder;

    public string DefaultSaveFolder => Profile.DefaultSaveFolder;

    public SanitizedName PreviewFileName(string pattern) => Folder.PreviewName(pattern, Presented.Now ?? DateTimeOffset.Now, 1);

    public IReadOnlyList<SpoolItemInfo> PendingItems => Spool.Snapshot();

    public Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync() => Spool.RetryNowAsync();

    /// <summary>
    /// Is the folder there? On a worker, at most 5 s (it may be a share; never the UI thread). A missing folder on a
    /// reachable drive or share is created at the first save.
    /// </summary>
    public async Task<FolderStatus> CheckFolderAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return FolderStatus.Invalid;
        var check = Presented.FolderCheck is { } presented ? Task.FromResult(presented(folder)) : Task.Run(() =>
        {
            if (Directory.Exists(folder)) return FolderStatus.Reachable;
            var root = Path.GetPathRoot(folder);
            return !string.IsNullOrEmpty(root) && Directory.Exists(root) ? FolderStatus.WillBeCreated : FolderStatus.Unreachable;
        });
        FolderStatus status;
        try
        {
            status = await check.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            status = FolderStatus.Unreachable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            status = FolderStatus.Unreachable;
        }
        // The current save folder's reachability is attention for Output (docs/SETTINGS.md 2.5), but not while nothing
        // saves there on its own (Save to a folder and Copy also saves both off): nothing waits for it then.
        if (string.Equals(folder, SaveFolder, StringComparison.OrdinalIgnoreCase))
        {
            Attention.Set(FolderAttentionKey, Settings.Output.FolderInUse() && status == FolderStatus.Unreachable
                ? Shell.Attention.Warning(FolderReachability.UnreachableReason) : Shell.Attention.None);
        }
        return status;
    }

    /// <summary>The hub's key for the save folder's reachability.</summary>
    public const string FolderAttentionKey = "output#folder";

    /// <summary>The save folder's attention, checked again (bounded, on a worker); none while the folder is not in use.</summary>
    private async Task CheckSaveFolderAttentionAsync()
    {
        if (!Settings.Output.FolderInUse())
        {
            Attention.Set(FolderAttentionKey, Shell.Attention.None);
            return;
        }
        await CheckFolderAsync(SaveFolder); // pushes FolderAttentionKey
    }

    /// <summary>Launch at sign-in's attention from the registration (read on a worker; the hub is set on the UI thread).</summary>
    private async Task CheckStartupAttentionAsync()
    {
        try
        {
            var state = await Task.Run(() => StartupRegistration.Query(AppServices.ExePath));
            ReportStartupState(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("settings: could not read the launch-at-sign-in state for its attention", ex);
        }
    }

    /// <summary>A state read from the registration (by the row's source, or when the window opens): one Windows will not
    /// use (another copy, turned off in Task Manager) needs attention on General.</summary>
    public void ReportStartupState(StartupState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ReportStartupState(state));
            return;
        }
        Attention.Set(GeneralSettingsPage.StartupAttentionKey, GeneralSettingsPage.StartupAttention(state));
    }

    /// <summary>
    /// What lives outside the window and shows on its rail, checked once when the window opens (never before, never on
    /// the UI thread, bounded): the save folder's reachability and launch at sign-in. While the window is open the
    /// existing mechanisms keep them current (the folder row and the Status screen, the reactor above, the row's
    /// registration reads).
    /// </summary>
    private Task CheckWindowAttentionAsync() => Task.WhenAll(CheckSaveFolderAttentionAsync(), CheckStartupAttentionAsync());

    /// <summary>Completes when the checks started by the last opening of the window have finished (harness).</summary>
    public Task WindowOpenChecks { get; private set; } = Task.CompletedTask;

    // ------------------------------------------------------------------ windows and folders

    /// <summary>
    /// Settings: the main window (docs/SETTINGS.md 2), from every way of opening it (the tray's Settings, a second
    /// launch, a toast's Open Settings, <c>--open-settings</c>, the harness). Built only now, when it is asked for:
    /// created hidden, shown after its first frame, placed by <see cref="SettingsPlacement.Fit"/> on the monitor under
    /// the pointer (or <c>--on-monitor</c>), at the size it had when it was last closed. <paramref name="link"/> is a
    /// deep link (<c>screen</c> or <c>screen#key</c>, <see cref="SettingsLink"/>); without one the last screen opens.
    /// While the window is open it is brought forward instead (restored if minimised) and follows the link.
    /// </summary>
    public MainWindow ShowSettings(string? link = null, bool activate = true, MonitorInfo? onMonitor = null)
    {
        long requested = Timing.Now;
        if (_mainWindow != null)
        {
            if (link != null) _mainWindow.OpenLink(link);
            if (activate && !Options.IsAutomated) _mainWindow.BringForward();
            Log.Info($"settings: the open window brought forward{(link != null ? $" at '{link}'" : "")}");
            SettingsShown?.Invoke(_mainWindow);
            return _mainWindow;
        }
        onMonitor ??= ResolveMonitorOption();
        _appServices ??= new AppServices(this);
        var store = new MainWindowStateStore(Profile.StateFile, PhysicalFileSystem.Instance);
        var state = store.Load();
        // Harness processes never activate windows; topmost keeps their window above the user's foreground window.
        var w = new MainWindow(Screens, SettingsService, _appServices, state)
        {
            ShowActivated = activate && !Options.IsAutomated,
            Topmost = Options.IsAutomated,
            OpenRequestedAt = requested,
        };
        var m = onMonitor ?? (Options.IsAutomated ? null : MonitorLayout.FromPoint(CurrentMonitors, NativeCursor.GetPosition())) ?? MonitorLayout.Primary(CurrentMonitors);
        var place = SettingsPlacement.Fit(m.WorkArea, m.Scale, w.Width, w.Height, MainWindow.MinimumWidth, MainWindow.MinimumHeight);
        w.Width = place.Width;
        w.Height = place.Height;
        w.MinWidth = Math.Min(MainWindow.MinimumWidth, place.Width);
        w.MinHeight = Math.Min(MainWindow.MinimumHeight, place.Height);
        w.Position = new PixelPoint(place.X, place.Y);
        w.CloakUntilFirstFrame();
        w.Closing += (_, _) => store.Save(w.CurrentState);
        w.Closed += (_, _) =>
        {
            if (ReferenceEquals(_mainWindow, w)) _mainWindow = null;
            // Its screens, views and history are garbage now: give the memory back, as after a capture.
            MemoryTrim.Schedule();
        };
        _mainWindow = w;
        BeforeMainWindowShown?.Invoke(w);
        if (activate && !Options.IsAutomated)
        {
            // A window opened for a person (a second launch, a toast) may stay behind the foreground window (Windows'
            // foreground lock): once it is on screen it asks for the foreground, and flashes its taskbar button if refused.
            w.FirstFramePresented += () =>
            {
                if (Dwm.Foreground() != w.Hwnd) w.ComeToFront();
            };
        }
        w.Show();
        // Before the first frame: the opening screen (and a deep link's scroll position) is what that frame shows.
        w.OpenLink(link, state.LastScreen);
        Log.Info($"settings: opened{(link != null ? $" at '{link}'" : "")}");
        // What lives outside the window and shows on its rail: checked now that it is open (docs/SETTINGS.md 2.5).
        WindowOpenChecks = CheckWindowAttentionAsync();
        SettingsShown?.Invoke(w);
        return w;
    }

    /// <summary>Harness: called with a new main window before it is shown (the first-frame fallback check).</summary>
    public Action<MainWindow>? BeforeMainWindowShown { get; set; }

    /// <summary>Raised on every <see cref="ShowSettings"/>, with the window opened or brought forward (harness).</summary>
    public event Action<MainWindow>? SettingsShown;

    /// <summary>The open Settings window (the main window), or null.</summary>
    public MainWindow? OpenMainWindow => _mainWindow;

    public void CloseSettings() => _mainWindow?.Close();

    /// <summary>Where Settings goes on a work area (pure, unit-tested).</summary>
    internal static class SettingsPlacement
    {
        /// <summary>Space kept free around the window inside the work area (DIP): its shadow and a little air.</summary>
        public const double Margin = 16;

        /// <returns>Size in DIPs and the top-left in physical pixels.</returns>
        public static (double Width, double Height, int X, int Y) Fit(PxRect workArea, double scale, double width, double height, double minWidth, double minHeight)
        {
            double availW = workArea.Width / scale - 2 * Margin, availH = workArea.Height / scale - 2 * Margin;
            double w = Math.Max(Math.Min(minWidth, availW), Math.Min(width, availW));
            double h = Math.Max(Math.Min(minHeight, availH), Math.Min(height, availH));
            int pw = (int)Math.Round(w * scale), ph = (int)Math.Round(h * scale);
            return (w, h, workArea.X + (workArea.Width - pw) / 2, workArea.Y + Math.Max(0, (workArea.Height - ph) / 2));
        }
    }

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
    public void OpenSaveFolder() => OpenInExplorer(Folder.TargetFolder, null);

    /// <summary>Opens the spool folder (local), optionally with one spooled image selected.</summary>
    public void OpenSpoolFolder() => OpenSpoolFolder(null);

    public void OpenSpoolFolder(string? select) => OpenInExplorer(Profile.SpoolDirectory, select);

    public void OpenLogsFolder() => OpenInExplorer(Profile.LogsDirectory, null);

    /// <summary>The licence texts are inside the exe: written to a local file, then opened with the app for text files.</summary>
    public void OpenLicences()
    {
        var file = Profile.LicencesFile;
        _ = Task.Run(() =>
        {
            try
            {
                Licences.WriteTo(PhysicalFileSystem.Instance, file);
                ShellLauncher.OpenFile(file);
            }
            catch (Exception ex)
            {
                Log.Warn($"could not open {file}", ex);
            }
        });
    }

    private static void OpenInExplorer(string folder, string? select)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (select != null && File.Exists(select)) ShellLauncher.RevealFile(select);
                else ShellLauncher.OpenFolder(folder);
            }
            catch (Exception ex)
            {
                Log.Warn($"could not open {folder}", ex);
            }
        });
    }

    /// <summary>How long Quit waits for a settings write still in progress (a change made just before Quit).</summary>
    public static readonly TimeSpan SettingsFlushOnQuit = TimeSpan.FromSeconds(2);

    public void Quit(int exitCode)
    {
        if (_quitting) return;
        Program.ExitCode = exitCode;
        BeginTeardown($"quit requested (exit code {exitCode})");
        _ = FinishQuitAsync(exitCode);
    }

    /// <summary>
    /// Windows is shutting down, restarting or signing out, or an installer asks the app to close: Avalonia raises this
    /// inside WM_QUERYENDSESSION, then closes every window, and one that cancels its close makes the answer "no", which
    /// holds up the shutdown. Our re-used windows (overlays, editor, toolbar) cancel every ordinary close, so they are
    /// closed for real here, as by Quit; edits in an open editor are discarded. The process may be ended as soon as the
    /// answer is given, so the last settings write is waited for here (the dispatcher keeps running), at most
    /// <see cref="SettingsFlushOnQuit"/>: well within the 5 s Windows allows. Avalonia then ends the main loop.
    /// </summary>
    private void OnSessionEnding(object? sender, ShutdownRequestedEventArgs e)
    {
        _sessionEnding = true;
        try
        {
            if (!_quitting) BeginTeardown("Windows asks to end the session");
            if (_teardown.IsCompleted) return;
            var frame = new DispatcherFrame();
            _ = _teardown.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }
        catch (Exception ex)
        {
            Log.Error("error while the session ends", ex); // never a reason to hold up the shutdown
        }
    }

    /// <summary>Closes every window for real, then flushes the settings and disposes (<see cref="_teardown"/>).</summary>
    private void BeginTeardown(string why)
    {
        _quitting = true;
        Log.Info($"{why}; {Spool?.PendingCount ?? 0} images left in the spool");
        try
        {
            Overlays.Active?.Cancel();
            Pipeline?.CancelCurrent();
            Editor?.CloseForReal();
            _mainWindow?.Close();
            Toasts.CloseForReal();
            Overlays.CloseAll();
        }
        catch (Exception ex)
        {
            Log.Error("error during quit", ex);
        }
        _teardown = FlushAndDisposeAsync();
    }

    /// <summary>
    /// Settings changes are written on a worker, and a gated change (the shortcut, launch at sign-in) may still be
    /// waiting for its gate, whose answer comes back on this thread: a change made just before Quit (the last colour
    /// picked, a counter taken by the last save, a toggle whose Run key write is under way) would be lost with the
    /// process. The UI thread waits for both without blocking, at most <see cref="SettingsFlushOnQuit"/> in all, then
    /// the app ends. With nothing pending this all happens at once, inside <see cref="Quit"/>.
    /// </summary>
    private async Task FlushAndDisposeAsync()
    {
        try
        {
            await SettingsService.FlushAsync(SettingsFlushOnQuit);
        }
        catch (Exception ex)
        {
            Log.Error("settings: flush on quit failed", ex);
        }
        try
        {
            Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("error during quit", ex);
        }
    }

    private async Task FinishQuitAsync(int exitCode)
    {
        await _teardown;
        if (_sessionEnding) return; // Windows asked while Quit was waiting: Avalonia ends the main loop itself
        if (_lifetime is ClassicDesktopStyleApplicationLifetime cd) cd.Shutdown(exitCode);
        else _lifetime.TryShutdown(exitCode);
    }

    /// <summary>
    /// WM_DISPLAYCHANGE (layout, resolution, rotation, HDR on or off): the HDR detection is re-run on the next capture
    /// and every DXGI duplication is recreated (they are lost anyway). Not done per capture: the cached description
    /// costs nothing on the hotkey path. The monitor layout is re-read too (see <see cref="OnDisplayEnvironmentChanged"/>).
    /// </summary>
    private void OnDisplayChanged()
    {
        DisplayOutputCache.Invalidate("WM_DISPLAYCHANGE");
        if (CaptureBackend is DxgiCaptureBackend dxgi)
        {
            // Off the UI thread: releasing duplications can wait for a capture in progress.
            _ = Task.Run(dxgi.OnDisplayChanged);
        }
        OnDisplayEnvironmentChanged("WM_DISPLAYCHANGE");
    }

    /// <summary>
    /// A display change, a setting change (the work area moves with the taskbar; scale changes are broadcast as one) or
    /// a DPI change: the monitor list is re-read 500 ms after the last of a burst (debounced, off the hotkey path), and
    /// when it changed the overlays are rebuilt and warmed again for the new layout, so the next capture is not the one
    /// paying for new windows. While a capture is choosing a region it waits until that ends.
    /// </summary>
    private void OnDisplayEnvironmentChanged(string why)
    {
        if (why.StartsWith("WM_SETTINGCHANGE", StringComparison.Ordinal)) RefreshReducedMotion(why);
        _layoutWhy = why;
        _layoutTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => RefreshMonitorLayout());
        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    private void RefreshMonitorLayout()
    {
        _layoutTimer?.Stop();
        if (_quitting) return;
        if (Overlays.IsActive || (Pipeline.IsRunning && Pipeline.ActiveSession == null))
        {
            _layoutTimer?.Start(); // a capture is in progress: try again after it
            return;
        }
        try
        {
            var fresh = Monitors.Enumerate();
            if (fresh.SequenceEqual(CurrentMonitors)) return;
            LayoutRefreshes++;
            Log.Info($"monitor layout changed ({_layoutWhy}): {fresh.Count} monitors");
            foreach (var m in fresh) Log.Info("monitor " + m);
            CurrentMonitors = fresh;
            Overlays.Prewarm(fresh);
            _ = RewarmOverlaysAsync(fresh);
        }
        catch (Exception ex)
        {
            Log.Warn("could not re-read the monitor layout", ex);
        }
    }

    private async Task RewarmOverlaysAsync(IReadOnlyList<MonitorInfo> monitors)
    {
        try
        {
            if (Overlays.IsActive) return;
            await Overlays.WarmupAsync(monitors);
            OverlayRewarms++;
        }
        catch (Exception ex)
        {
            Log.Warn("overlay warm-up after a layout change failed", ex);
        }
    }

    /// <summary>Harness: forget the monitor list, as if it had been read before a layout change.</summary>
    public void ForgetMonitorLayoutForTest() => CurrentMonitors = [];

    /// <summary>Releases the global hotkeys, the message windows, the tray icon, the spool worker and the capture devices.</summary>
    public void Dispose()
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
        _displayWatcher?.Dispose();
        _displayWatcher = null;
        (CaptureBackend as IDisposable)?.Dispose();
        Spool?.Dispose();
        FakeTarget?.Dispose();
        ClipboardThread?.Dispose();
        SettingsService.Dispose();
        if (_tray != null)
        {
            _tray.IsVisible = false;
            _tray.Dispose();
            _tray = null;
        }
    }
}
