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
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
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
internal sealed class AppHost : IDisposable, ISettingsHost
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
    private SettingsWindow? _settingsWindow;
    private bool _quitting;
    private bool _warm;
    private bool _hotkeySuspended;

    public AppHost(App app, IClassicDesktopStyleApplicationLifetime lifetime, StartupContext startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        _app = app;
        _lifetime = lifetime;
        _instance = startup.Instance;
        Options = startup.Options;
        Profile = startup.Profile;
        SettingsStore = new SettingsStore(Profile.SettingsFile, PhysicalFileSystem.Instance, SystemClock.Instance);
        // Launch at sign-in: the real HKCU Run key only for the real profile. Any isolated profile (every automated
        // run, and manual runs with --profile-dir) keeps the value in a file inside the profile (CLAUDE.md rule 5).
        StartupRegistration = Profile.IsIsolated
            ? new ProfileStartupRegistration(Path.Combine(Path.GetDirectoryName(Profile.LogsDirectory)!, "startup-run-value.txt"), PhysicalFileSystem.Instance)
            : new RunKeyStartupRegistration(allowWrites: true);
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

    public ClipboardDestination Clipboard { get; private set; } = null!;

    /// <summary>The thread that owns the clipboard (its own window and message loop; V1.md 2.5).</summary>
    public ClipboardThread ClipboardThread { get; private set; } = null!;

    public CapturePipeline Pipeline { get; private set; } = null!;

    public ICaptureBackend CaptureBackend { get; private set; } = null!;

    /// <summary>The one renderer (screen and export) and the encoder, shared by the pipeline and the harness.</summary>
    public SkiaImageRenderer Renderer { get; private set; } = null!;

    public PngEncoder Encoder { get; private set; } = null!;

    /// <summary>Spool and move for the folder destination (V1.md 1.5).</summary>
    public Spooler Spool { get; private set; } = null!;

    /// <summary>The switchable fake target (test runs: --fake-target, --selftest-output, --selftest-settings); null otherwise.</summary>
    public FakeTargetFileSystem? FakeTarget { get; private set; }

    public IStartupRegistration StartupRegistration { get; }

    public ToastHost Toasts { get; } = new();

    public string TrayToolTip => _tray?.ToolTipText ?? "";

    public bool TrayOpenSpoolVisible => _openSpoolItem?.IsVisible == true;

    public event Action? SettingsChanged;

    public event Action? HotkeyStatusChanged;

    public event Action<SpoolEvent>? SpoolChanged;

    public void Start()
    {
        Log.Info($"Avalonia up at +{Timing.SinceMainMs:F1} ms since Main");
        ApplyForcedTheme();
        LoadSettings();
        CurrentMonitors = Monitors.Enumerate();
        foreach (var m in CurrentMonitors) Log.Info("monitor " + m);

        CreateTray();

        _hotkeys = new HotkeyWindow();
        _hotkeys.HotkeyPressed += OnHotkey;
        _displayWatcher = new DisplayChangeWatcher();
        _displayWatcher.DisplayChanged += OnDisplayChanged;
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

        if (_app.PlatformSettings is { } ps)
        {
            Accent = ps.GetColorValues().AccentColor1;
            ps.ColorValuesChanged += (_, v) => Accent = v.AccentColor1;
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
            await Toasts.PrewarmAsync();
            _warm = true;
            foreach (var t in _startupToasts) Toasts.Show(t);
            _startupToasts.Clear();
            await Task.Delay(250); // let the warm-up windows finish hiding before any measured work
            LogMemory("warm-up done");

            if (Options.IdleMeasureSeconds is { } idle) _ = IdleMeasure.RunAsync(this, idle);
            else if (Options.SelfTest) _ = SelfTest.RunAsync(this);
            else if (Options.SelfTestDpi) _ = DpiSelfTest.RunAsync(this);
            else if (Options.SelfTestWysiwyg) _ = WysiwygSelfTest.RunAsync(this);
            else if (Options.SelfTestOutput) _ = OutputSelfTest.RunAsync(this);
            else if (Options.SelfTestSettings) _ = SettingsSelfTest.RunAsync(this);
            else if (Options.SelfTestCapture) _ = CaptureSelfTest.RunAsync(this);
            else if (Options.SelfTestSpoolRecovery) _ = SpoolRecoveryCheck.RunAsync(this);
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
        // V1.md 2.4: gdi = BitBlt everywhere; dxgi / auto = per output (DXGI for HDR outputs, the measured faster
        // backend for SDR outputs), falling back to GDI per output.
        ICaptureBackend backend = Options.CaptureBackend == CaptureBackendRequest.Gdi
            ? new GdiCaptureBackend()
            : new DxgiCaptureBackend(Options.CaptureBackend);
        if (Options.SyntheticFrame) backend = new SyntheticCaptureBackend();
        CaptureBackend = backend;
        Log.Info($"capture backend: {backend.Name} (requested {CaptureBackendSelection.ToFlag(Options.CaptureBackend)}{(Options.SyntheticFrame ? ", --synthetic-frame" : "")}" +
                 (backend is DxgiCaptureBackend d ? $"; SDR outputs prefer {d.SdrPreference}, DXGI keeps {d.Keep}, first-frame timeout {d.FirstFrameTimeoutMs} ms)" : ")"));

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

        // Output destinations (seam 3), clipboard before folder.
        ClipboardThread = new ClipboardThread();
        Clipboard = new ClipboardDestination(ClipboardThread, () => Settings);
        Folder = new FolderDestination(() => Settings, Profile, Spool, TakeCounter);
        var outputs = new OutputStage([Clipboard, Folder]);

        Editor = new EditorHost(() => CurrentMonitors, renderer, encoder, tools, text, () => Accent,
            () => (Settings.Editor.DefaultColor, Settings.Editor.DefaultStroke), SaveEditorStyle, Options.IsAutomated);
        Pipeline = new CapturePipeline(CaptureSource, renderer, encoder, outputs, Editor);
        Pipeline.SessionStarted += s => s.Delivered += (selection, report) => OnDelivered(s, selection, report);
    }

    /// <summary>Remembers the editor's colour and stroke size across sessions (V1.md 1.4).</summary>
    private void SaveEditorStyle(string color, StrokeSize stroke) =>
        UpdateSettings(s => s with { Editor = s.Editor with { DefaultColor = color, DefaultStroke = stroke } }, $"editor style {color} {stroke}");

    /// <summary>The next <c>{counter}</c> value; advances and persists it.</summary>
    private int TakeCounter()
    {
        int n = Settings.Output.NextCounter;
        UpdateSettings(s => s with { Output = s.Output with { NextCounter = n + 1 } }, $"file name counter {n + 1}");
        return n;
    }

    /// <summary>Memory diagnostics: commit (private bytes), resident private memory, and the GC's share of commit.</summary>
    public static void LogMemory(string when)
    {
        var (pb, pws) = ProcessMemory.Query();
        var gc = GC.GetGCMemoryInfo();
        Log.Info($"memory {when}: private bytes {pb / 1048576.0:F1} MB, private working set {pws / 1048576.0:F1} MB, GC committed {gc.TotalCommittedBytes / 1048576.0:F1} MB, GC heap {gc.HeapSizeBytes / 1048576.0:F1} MB");
    }

    // ------------------------------------------------------------------ settings: load, change, persist

    private void LoadSettings()
    {
        var result = SettingsStore.Load();
        Settings = result.Settings;
        Log.Info($"settings: {result.Status} from {SettingsStore.Path}");
        if (result.Status == SettingsLoadStatus.Corrupt)
        {
            ShowStartupToast(new ToastContent(ToastKind.Warning, "Settings were reset",
                $"settings.json could not be read and was renamed to {Path.GetFileName(result.QuarantinedPath ?? "settings.json.bad")}.",
                "Shotgun is using the defaults.", null, [], TimeSpan.FromSeconds(8), IsOutput: false));
        }
        if (Options.ForceTheme == null) SetThemeVariant(Settings.General.Theme);
    }

    /// <summary>Applies a change now and persists it: atomic write (temp + rename), coalesced, on a worker.</summary>
    public void UpdateSettings(Func<AppSettings, AppSettings> change, string what)
    {
        ArgumentNullException.ThrowIfNull(change);
        var before = Settings;
        var after = change(before);
        if (after == before) return;
        Settings = after;
        Log.Info($"settings: {what}");
        QueueSave(after);
        SettingsChanged?.Invoke();
    }

    private readonly object _saveLock = new();
    private AppSettings? _pendingSave;
    private bool _saveRunning;
    private Task _settingsSave = Task.CompletedTask;

    /// <summary>One writer at a time; a burst of changes (typing a pattern) becomes one write of the latest state.</summary>
    private void QueueSave(AppSettings snapshot)
    {
        lock (_saveLock)
        {
            _pendingSave = snapshot;
            if (_saveRunning) return;
            _saveRunning = true;
            _settingsSave = Task.Run(SaveLoop);
        }
    }

    private void SaveLoop()
    {
        while (true)
        {
            AppSettings? s;
            lock (_saveLock)
            {
                s = _pendingSave;
                _pendingSave = null;
                if (s == null)
                {
                    _saveRunning = false;
                    return;
                }
            }
            try
            {
                SettingsStore.Save(s);
            }
            catch (Exception ex)
            {
                Log.Warn("settings: could not save", ex);
            }
        }
    }

    /// <summary>Completes when every settings write queued so far has finished (tests).</summary>
    public Task SettingsSaved
    {
        get
        {
            lock (_saveLock) return _settingsSave;
        }
    }

    private void ApplyForcedTheme()
    {
        if (Options.ForceTheme is not { } ft) return;
        _app.RequestedThemeVariant = ft == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
        Log.Info($"--force-theme {ft}: RequestedThemeVariant = {_app.RequestedThemeVariant}");
    }

    private void SetThemeVariant(ThemePreference p) => _app.RequestedThemeVariant = p switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default, // follows the system live
    };

    /// <summary>Settings' theme choice: applies at once (in-app only, no system setting) and persists.</summary>
    public void ApplyTheme(ThemePreference theme)
    {
        SetThemeVariant(theme);
        UpdateSettings(s => s with { General = s.General with { Theme = theme } }, $"theme {theme}");
    }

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
        var settings = new NativeMenuItem("Settings");
        settings.Click += (_, _) => ShowSettings();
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
        _tray.Clicked += (_, _) => _ = StartCaptureAsync("tray click", automated: false);
        TrayIcon.SetIcons(_app, [_tray]);
        TrayRegisteredTimestamp = Timing.Now;
        Log.Info($"tray icon registered: {Timing.SinceProcessStartMs(TrayRegisteredTimestamp):F1} ms after process start");
    }

    /// <summary>Tooltip: the hotkey (or "hotkey unavailable") and the number of images waiting in the spool.</summary>
    private void UpdateTray()
    {
        if (_tray == null) return;
        int pending = Spool?.PendingCount ?? 0;
        var hk = HotkeyStatus;
        var head = hk == null ? "Shotgun" : hk.Success ? $"Shotgun ({hk.Chord})" : "Shotgun (hotkey unavailable)";
        _tray.ToolTipText = pending == 0 ? head : $"{head}\n{pending} image{(pending == 1 ? "" : "s")} waiting to be saved";
        if (_openSpoolItem != null) _openSpoolItem.IsVisible = pending > 0;
    }

    private void RegisterCaptureHotkey()
    {
        var reg = Hotkeys.Register(CaptureHotkeyId, Settings.Capture.Hotkey);
        HotkeyStatus = reg;
        UpdateTray();
        if (reg.Success)
        {
            Log.Info($"RegisterHotKey: {reg.Describe()}");
            return;
        }
        Log.Warn($"RegisterHotKey FAILED: {reg.Describe()} (error {reg.Win32Error})");
        ShowStartupToast(new ToastContent(ToastKind.Warning, "Shortcut unavailable",
            $"{reg.Describe()}, so Shotgun could not register it.",
            "Use Capture region in the tray menu, or pick another shortcut in Settings.", null,
            [new ToastAction("Open Settings", () => ShowSettings())], TimeSpan.FromSeconds(8), IsOutput: false));
    }

    /// <summary>
    /// Settings' recorder: registers <paramref name="chord"/> as the capture hotkey now (RegisterHotKey is always
    /// checked). On success it is saved; on failure the previous chord is registered again and settings stay.
    /// </summary>
    public HotkeyRegistration ApplyHotkey(HotkeyChord chord)
    {
        var previous = Settings.Capture.Hotkey;
        bool hadPrevious = HotkeyStatus is { Success: true };
        _hotkeySuspended = false;
        var reg = Hotkeys.Register(CaptureHotkeyId, chord);
        Log.Info($"settings: hotkey {chord}: {reg.Describe()}{(reg.Success ? "" : $" (error {reg.Win32Error})")}");
        if (reg.Success)
        {
            HotkeyStatus = reg;
            UpdateSettings(s => s with { Capture = s.Capture with { Hotkey = chord } }, $"hotkey {chord}");
        }
        else if (hadPrevious)
        {
            HotkeyStatus = Hotkeys.Register(CaptureHotkeyId, previous);
        }
        UpdateTray();
        HotkeyStatusChanged?.Invoke();
        return reg;
    }

    public void SuspendHotkey()
    {
        if (_hotkeySuspended || HotkeyStatus is not { Success: true }) return;
        Hotkeys.Unregister(CaptureHotkeyId);
        _hotkeySuspended = true;
        Log.Info("hotkey released while the shortcut recorder listens");
    }

    public void ResumeHotkey()
    {
        if (!_hotkeySuspended) return;
        _hotkeySuspended = false;
        HotkeyStatus = Hotkeys.Register(CaptureHotkeyId, Settings.Capture.Hotkey);
        Log.Info($"hotkey re-registered after recording: {HotkeyStatus.Describe()}");
        UpdateTray();
        HotkeyStatusChanged?.Invoke();
    }

    /// <summary>Releases the capture hotkey (harness clean-up after it registered probe chords).</summary>
    public void UnregisterCaptureHotkey()
    {
        Hotkeys.Unregister(CaptureHotkeyId);
        HotkeyStatus = null;
        UpdateTray();
        HotkeyStatusChanged?.Invoke();
    }

    private void OnHotkey(int id)
    {
        if (id == CaptureHotkeyId) _ = StartCaptureAsync("hotkey", automated: false);
        else if (id == EscapeHotkeyId) Overlays.Active?.Cancel();
    }

    // ------------------------------------------------------------------ capture

    /// <summary>
    /// Runs the pipeline once. Ignored while the overlay is up; a capture requested while the editor is open
    /// closes that editor first. With "open editor after capture" off, the selection goes straight to the outputs.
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

    // ------------------------------------------------------------------ output feedback: toasts and tray

    /// <summary>Raised with the delivery report and the toast it produced (harness).</summary>
    public event Action<OutputReport, ToastContent>? DeliveryToastShown;

    /// <summary>
    /// The last step of the output pipeline (V1.md 1.5): after Done (or a capture without the editor) a toast shows
    /// the thumbnail, the status and the path. Copy / Save from inside the editor show the editor's own note.
    /// </summary>
    private void OnDelivered(EditorSession session, OutputSelection selection, OutputReport report)
    {
        if (!ReferenceEquals(selection, OutputSelection.AllEnabled)) return;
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
        _ = ShowDeliveryToastAsync(report, thumb);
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
                    (final.Error ?? "The folder is not reachable") + ". Shotgun keeps trying." + (clipNote != null ? " " + clipNote + "." : ""),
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

    // ------------------------------------------------------------------ ISettingsHost: output

    public string SaveFolder => Folder.TargetFolder;

    public string DefaultSaveFolder => Profile.DefaultSaveFolder;

    public SanitizedName PreviewFileName(string pattern) => Folder.PreviewName(pattern, DateTimeOffset.Now, 1);

    public IReadOnlyList<SpoolItemInfo> PendingItems => Spool.Snapshot();

    public Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync() => Spool.RetryNowAsync();

    /// <summary>
    /// Is the folder there? On a worker, at most 5 s (it may be a share; never the UI thread). A missing folder on a
    /// reachable drive or share is created at the first save.
    /// </summary>
    public async Task<FolderStatus> CheckFolderAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return FolderStatus.Invalid;
        var check = Task.Run(() =>
        {
            if (Directory.Exists(folder)) return FolderStatus.Reachable;
            var root = Path.GetPathRoot(folder);
            return !string.IsNullOrEmpty(root) && Directory.Exists(root) ? FolderStatus.WillBeCreated : FolderStatus.Unreachable;
        });
        try
        {
            return await check.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            return FolderStatus.Unreachable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return FolderStatus.Unreachable;
        }
    }

    // ------------------------------------------------------------------ ISettingsHost: launch at sign-in

    public string StartupLocation => StartupRegistration.Location;

    public Task<StartupState> QueryStartupAsync()
    {
        var exe = Environment.ProcessPath ?? "Shotgun.exe";
        return Task.Run(() => StartupRegistration.Query(exe));
    }

    public async Task<StartupState> SetLaunchAtSignInAsync(bool enabled)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var state = await Task.Run(() =>
        {
            StartupRegistration.SetEnabled(enabled, exe);
            return StartupRegistration.Query(exe);
        });
        Log.Info($"launch at sign-in {(enabled ? "on" : "off")} ({StartupRegistration.Location}): registered {state.Registered}, for this exe {state.ForThisExe}");
        UpdateSettings(s => s with { General = s.General with { LaunchAtSignIn = state.ForThisExe } }, $"launch at sign-in {state.ForThisExe}");
        return state;
    }

    // ------------------------------------------------------------------ windows and folders

    public SettingsWindow ShowSettings(bool activate = true, MonitorInfo? onMonitor = null)
    {
        onMonitor ??= ResolveMonitorOption();
        if (_settingsWindow != null)
        {
            if (activate && !Options.IsAutomated) _settingsWindow.Activate();
            return _settingsWindow;
        }
        // Harness processes never activate windows; topmost keeps their Settings above the user's foreground window.
        var w = new SettingsWindow(this) { ShowActivated = activate && !Options.IsAutomated, Topmost = Options.IsAutomated };
        if (onMonitor != null)
        {
            // Centre on the requested monitor. Position is physical; Width/Height are DIPs of that monitor.
            var m = onMonitor;
            int pw = (int)Math.Round(w.Width * m.Scale), ph = (int)Math.Round(w.Height * m.Scale);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = new PixelPoint(m.WorkArea.X + (m.WorkArea.Width - pw) / 2, m.WorkArea.Y + Math.Max(0, (m.WorkArea.Height - ph) / 2));
        }
        w.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = w;
        w.Show();
        SettingsShown?.Invoke();
        return w;
    }

    /// <summary>Raised when the Settings window opens (harness).</summary>
    public event Action? SettingsShown;

    public SettingsWindow? OpenSettingsWindow => _settingsWindow;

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
    public void OpenSaveFolder() => OpenInExplorer(Folder.TargetFolder, null);

    /// <summary>Opens the spool folder (local), optionally with one spooled image selected.</summary>
    public void OpenSpoolFolder() => OpenSpoolFolder(null);

    public void OpenSpoolFolder(string? select) => OpenInExplorer(Profile.SpoolDirectory, select);

    public void OpenLogsFolder() => OpenInExplorer(Profile.LogsDirectory, null);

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

    public void Quit(int exitCode)
    {
        if (_quitting) return;
        _quitting = true;
        Program.ExitCode = exitCode;
        Log.Info($"quit requested (exit code {exitCode}); {Spool?.PendingCount ?? 0} images left in the spool");
        try
        {
            Overlays.Active?.Cancel();
            Pipeline?.CancelCurrent();
            Editor?.CloseForReal();
            _settingsWindow?.Close();
            Toasts.CloseForReal();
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

    /// <summary>
    /// WM_DISPLAYCHANGE (layout, resolution, rotation, HDR on or off): the HDR detection is re-run on the next capture
    /// and every DXGI duplication is recreated (they are lost anyway). Not done per capture: the cached description
    /// costs nothing on the hotkey path.
    /// </summary>
    private void OnDisplayChanged()
    {
        DisplayOutputCache.Invalidate("WM_DISPLAYCHANGE");
        if (CaptureBackend is DxgiCaptureBackend dxgi)
        {
            // Off the UI thread: releasing duplications can wait for a capture in progress.
            _ = Task.Run(dxgi.OnDisplayChanged);
        }
    }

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
        if (_tray != null)
        {
            _tray.IsVisible = false;
            _tray.Dispose();
            _tray = null;
        }
    }
}
