using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using Path = System.IO.Path;

namespace Shotgun.App.Settings;

/// <summary>
/// Settings (V1.md 1.6): Mica (falling back to acrylic, then solid), Windows 11 cards, follows the system theme live
/// (title bar included) unless Light or Dark is chosen. Sections Capture, Output, Editor, General. Every change
/// applies at once through <see cref="ISettingsHost"/>, which saves atomically off the UI thread; nothing here
/// touches the save folder (often a share) on the UI thread. The handlers are also the harness's entry points
/// (<c>--selftest-settings</c>): the harness sets control values and calls the same methods real input calls.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private readonly ISettingsHost? _host;
    private readonly HotkeyRecorder _recorder = new();
    private readonly List<(string Key, Button Button, Ellipse Ring)> _swatches = [];
    private readonly List<(StrokeSize Size, ToggleButton Button)> _strokes = [];
    private readonly DispatcherTimer _spoolTimer;
    private bool _loading;
    private bool _boxesLoaded;
    private bool _retrying;
    private string? _hotkeyError;
    private int _folderCheck;

    public SettingsWindow()
    {
        InitializeComponent(); // designer
        _spoolTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    }

    internal SettingsWindow(ISettingsHost host) : this()
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        Icon = TrayIconRenderer.AppIcon;
        AboutIcon.Source = TrayIconRenderer.AppIconBitmap;
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
        var avaloniaVersion = typeof(Window).Assembly.GetName().Version?.ToString(3) ?? "?";
        VersionText.Text = $"Shotgun {version}";
        StackText.Text = $"Avalonia {avaloniaVersion} · .NET {Environment.Version.ToString(3)}";

        BuildTokenChips();
        BuildSwatches();
        BuildStrokes();
        Wire();
        LoadFromSettings();
        RefreshHotkey();
        RefreshSpool();
        _spoolTimer.Tick += (_, _) => RefreshSpool();

        host.SettingsChanged += OnSettingsChanged;
        host.SpoolChanged += OnSpoolChanged;
        host.HotkeyStatusChanged += OnHotkeyStatusChanged;
        Closed += (_, _) =>
        {
            _spoolTimer.Stop();
            if (_recorder.IsRecording) StopRecording(resume: true);
            host.SettingsChanged -= OnSettingsChanged;
            host.SpoolChanged -= OnSpoolChanged;
            host.HotkeyStatusChanged -= OnHotkeyStatusChanged;
        };
        AddHandler(KeyDownEvent, OnRecorderKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnRecorderKeyUp, RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) => ApplyTitleBarTheme();
        Opened += (_, _) =>
        {
            ApplyTitleBarTheme();
            Log.Info($"settings opened: ActualTransparencyLevel={ActualTransparencyLevel}, theme={ActualThemeVariant}, RenderScaling={RenderScaling}");
            _ = RefreshStartupAsync();
            _ = CheckFolderAsync();
        };
    }

    private ISettingsHost Host => _host ?? throw new InvalidOperationException("designer instance");

    public nint Hwnd => TryGetPlatformHandle()?.Handle ?? 0;

    internal HotkeyRecorder Recorder => _recorder;

    /// <summary>Completes after the last folder reachability check (harness).</summary>
    internal Task FolderChecked { get; private set; } = Task.CompletedTask;

    /// <summary>Completes after the last launch-at-sign-in change or query (harness).</summary>
    internal Task StartupUpdated { get; private set; } = Task.CompletedTask;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty && IsVisible) Log.Info($"settings: ActualTransparencyLevel -> {ActualTransparencyLevel}");
    }

    private void ApplyTitleBarTheme()
    {
        if (Hwnd == 0) return;
        Dwm.SetImmersiveDarkMode(Hwnd, ActualThemeVariant == ThemeVariant.Dark);
    }

    // ------------------------------------------------------------------ building

    private void BuildTokenChips()
    {
        foreach (var t in FileNamePattern.Tokens)
        {
            var chip = new Button { Classes = { "chip" }, Content = t.Token };
            ToolTip.SetTip(chip, $"{t.Token}: {t.Description}");
            chip.Click += (_, _) => InsertToken(t.Token);
            TokenPanel.Children.Add(chip);
        }
    }

    private void BuildSwatches()
    {
        for (int i = 0; i < EditorPalette.Keys.Count; i++)
        {
            var key = EditorPalette.Keys[i];
            var ring = new Ellipse { Width = 30, Height = 30, StrokeThickness = 2, IsVisible = false };
            ring.Bind(Shape.StrokeProperty, this.GetResourceObservable("TextPrimary"));
            var fill = new Ellipse { Width = 22, Height = 22, StrokeThickness = 1 };
            fill.Bind(Shape.StrokeProperty, this.GetResourceObservable("SwatchStroke"));
            if (key == EditorPalette.AccentKey) fill.Fill = new SolidColorBrush(Host.Accent);
            else if (Argb.TryParse(key, out var c)) fill.Fill = new SolidColorBrush(Color.FromUInt32(c.Value));
            var b = new Button { Classes = { "swatch" }, Content = new Grid { Children = { ring, fill } } };
            ToolTip.SetTip(b, EditorPalette.Names[i]);
            b.Click += (_, _) => PickColor(key);
            _swatches.Add((key, b, ring));
            ColorPanel.Children.Add(b);
        }
    }

    private void BuildStrokes()
    {
        foreach (var (size, dot, name) in new[] { (StrokeSize.Small, 4.0, "Thin"), (StrokeSize.Medium, 7.0, "Medium"), (StrokeSize.Large, 11.0, "Thick") })
        {
            var e = new Ellipse { Width = dot, Height = dot, VerticalAlignment = VerticalAlignment.Center };
            e.Bind(Shape.FillProperty, this.GetResourceObservable("TextPrimary"));
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { new Border { Width = 12, Child = e }, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } },
            };
            var b = new ToggleButton { Classes = { "segment" }, Content = content };
            b.Click += (_, _) => PickStroke(size);
            _strokes.Add((size, b));
            StrokePanel.Children.Add(b);
        }
    }

    private void Wire()
    {
        HotkeyButton.Click += (_, _) =>
        {
            if (_recorder.IsRecording) StopRecording(resume: true);
            else StartRecording();
        };
        HotkeyButton.LostFocus += (_, _) =>
        {
            if (_recorder.IsRecording) StopRecording(resume: true);
        };
        HotkeyResetButton.Click += (_, _) => ApplyChord(HotkeyChord.Default);

        AnnotateBox.SelectionChanged += (_, _) =>
        {
            var mode = AnnotateModeAt(AnnotateBox.SelectedIndex);
            AnnotateCaption.Text = AnnotateCaptionFor(mode);
            if (_loading || Host.Settings.Capture.Annotate == mode) return;
            Host.UpdateSettings(s => s with { Capture = s.Capture with { Annotate = mode } }, $"annotate {mode}");
        };
        CopyToggle.IsCheckedChanged += (_, _) => Toggle(CopyToggle, CopyText, v => s => s with { Output = s.Output with { CopyToClipboard = v } }, "copy to clipboard");
        SaveToggle.IsCheckedChanged += (_, _) => Toggle(SaveToggle, SaveText, v => s => s with { Output = s.Output with { SaveToFolder = v } }, "save to folder");
        StartupToggle.IsCheckedChanged += (_, _) =>
        {
            OnOff(StartupToggle, StartupText);
            if (!_loading) StartupUpdated = SetLaunchAtSignInAsync(StartupToggle.IsChecked == true);
        };

        FolderBox.LostFocus += (_, _) => CommitFolder();
        FolderBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitFolder();
                e.Handled = true;
            }
        };
        BrowseButton.Click += async (_, _) => await BrowseAsync();
        OpenFolderButton.Click += (_, _) => Host.OpenSaveFolder();

        // Not TextChanged: in Avalonia 12 it is raised asynchronously, after the new text has rendered (FRICTION P3-4).
        PatternBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) OnPatternChanged();
        };

        RetryNowButton.Click += async (_, _) => await RetryNowAsync();
        OpenSpoolButton.Click += (_, _) => Host.OpenSpoolFolder();

        ThemeBox.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            Host.ApplyTheme(ThemeBox.SelectedIndex switch { 1 => ThemePreference.Light, 2 => ThemePreference.Dark, _ => ThemePreference.System });
        };
        OpenLogsButton.Click += (_, _) => Host.OpenLogsFolder();
    }

    // ------------------------------------------------------------------ state from settings

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = Host.Settings;
            AnnotateBox.SelectedIndex = s.Capture.Annotate switch { AnnotateMode.OnScreen => 1, AnnotateMode.Off => 2, _ => 0 };
            AnnotateCaption.Text = AnnotateCaptionFor(s.Capture.Annotate);
            CopyToggle.IsChecked = s.Output.CopyToClipboard;
            SaveToggle.IsChecked = s.Output.SaveToFolder;
            StartupToggle.IsChecked = s.General.LaunchAtSignIn;
            OnOff(CopyToggle, CopyText);
            OnOff(SaveToggle, SaveText);
            OnOff(StartupToggle, StartupText);
            // The two text boxes are loaded once; after that they hold what the user typed (an invalid entry stays
            // visible with its error instead of being reset by an unrelated change such as the file counter).
            if (!_boxesLoaded)
            {
                FolderBox.Text = s.Output.SaveFolder ?? "";
                PatternBox.Text = s.Output.FileNamePattern;
                _boxesLoaded = true;
            }
            FolderBox.PlaceholderText = Host.DefaultSaveFolder;
            ThemeBox.SelectedIndex = s.General.Theme switch { ThemePreference.Light => 1, ThemePreference.Dark => 2, _ => 0 };
            foreach (var (key, _, ring) in _swatches) ring.IsVisible = key == EditorPalette.Normalize(s.Editor.DefaultColor);
            foreach (var (size, b) in _strokes) b.IsChecked = size == s.Editor.DefaultStroke;
            BrowseButton.IsEnabled = FolderBox.IsEnabled = s.Output.SaveToFolder;
            PatternBox.IsEnabled = s.Output.SaveToFolder;
            UpdatePreview();
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnSettingsChanged() => LoadFromSettings();

    private static void OnOff(ToggleSwitch toggle, TextBlock text) => text.Text = toggle.IsChecked == true ? "On" : "Off";

    private void Toggle(ToggleSwitch toggle, TextBlock text, Func<bool, Func<AppSettings, AppSettings>> change, string what)
    {
        OnOff(toggle, text);
        if (_loading) return;
        bool v = toggle.IsChecked == true;
        Host.UpdateSettings(change(v), $"{what} {(v ? "on" : "off")}");
    }

    // ------------------------------------------------------------------ shortcut recorder

    /// <summary>Starts listening (the recorder button). The capture hotkey is released meanwhile so its keys reach us.</summary>
    internal void StartRecording()
    {
        Host.SuspendHotkey();
        _recorder.Start();
        _hotkeyError = null;
        HotkeyButton.Classes.Set("recording", true);
        HotkeyButton.Focus();
        ShowKeys(null, HotkeyModifiers.None);
        HotkeyCaption.Text = "Press the new shortcut, or Esc to cancel. Ctrl, Alt, Shift or Win is needed, except for PrtScn and F1 to F24";
        HotkeyCaption.Classes.Set("error", false);
        Log.Info("settings: recording a shortcut");
    }

    internal void StopRecording(bool resume)
    {
        _recorder.Stop();
        HotkeyButton.Classes.Set("recording", false);
        if (resume) Host.ResumeHotkey();
        RefreshHotkey();
    }

    /// <summary>The recorder's key handler (real key events and the harness). Returns what the recorder made of the key.</summary>
    internal HotkeyRecordResult HandleRecorderKey(Key key, KeyModifiers modifiers, bool isDown)
    {
        int vk = KeyMap.ToVirtualKey(key);
        var held = KeyMap.Held(key, modifiers, isDown);
        var r = isDown ? _recorder.KeyDown(vk, held) : _recorder.KeyUp(vk, held);
        switch (r.Status)
        {
            case HotkeyRecordStatus.Modifiers:
                ShowKeys(null, r.Held);
                break;
            case HotkeyRecordStatus.Rejected:
                ShowKeys(null, r.Held);
                HotkeyCaption.Text = r.Message;
                HotkeyCaption.Classes.Set("error", true);
                break;
            case HotkeyRecordStatus.Cancelled:
                StopRecording(resume: true);
                break;
            case HotkeyRecordStatus.Captured when r.Chord is { } chord:
                HotkeyButton.Classes.Set("recording", false);
                ApplyChord(chord);
                break;
        }
        return r;
    }

    private void OnRecorderKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_recorder.IsRecording) return;
        HandleRecorderKey(e.Key, e.KeyModifiers, isDown: true);
        e.Handled = true; // the button must not treat Space / Enter as a click while recording
    }

    private void OnRecorderKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_recorder.IsRecording) return;
        HandleRecorderKey(e.Key, e.KeyModifiers, isDown: false);
        e.Handled = true;
    }

    /// <summary>Registers the chord now; a conflict is shown next to the field and the old shortcut stays.</summary>
    internal HotkeyRegistration ApplyChord(HotkeyChord chord)
    {
        _recorder.Stop();
        HotkeyButton.Classes.Set("recording", false);
        var reg = Host.ApplyHotkey(chord);
        _hotkeyError = reg.Success ? null
            : reg.IsConflict ? $"{chord} is already used by another application (for example ShareX). Try another shortcut."
            : $"{chord} could not be registered (Windows error {reg.Win32Error}). Try another shortcut.";
        RefreshHotkey();
        return reg;
    }

    private void OnHotkeyStatusChanged()
    {
        if (!_recorder.IsRecording) RefreshHotkey();
    }

    private void RefreshHotkey()
    {
        var s = Host.Settings.Capture.Hotkey;
        ShowKeys(s, HotkeyModifiers.None);
        var st = Host.HotkeyStatus;
        string text;
        bool error;
        if (_hotkeyError != null)
        {
            text = _hotkeyError;
            error = true;
        }
        else if (st == null)
        {
            text = "Captures a region from anywhere (not registered in test runs)";
            error = false;
        }
        else if (st.Success)
        {
            text = "Captures a region from anywhere";
            error = false;
        }
        else
        {
            text = st.IsConflict ? $"{st.Chord} is already used by another application (for example ShareX). Pick another shortcut." : st.Describe();
            error = true;
        }
        HotkeyCaption.Text = text;
        HotkeyCaption.Classes.Set("error", error);
    }

    /// <summary>Key caps: the chord, or while recording the modifiers held so far.</summary>
    private void ShowKeys(HotkeyChord? chord, HotkeyModifiers held)
    {
        HotkeyKeys.Children.Clear();
        IReadOnlyList<string> parts = chord is { } c ? c.Parts() : new HotkeyChord(held, 0).Parts();
        bool recording = _recorder.IsRecording;
        foreach (var p in parts)
        {
            var cap = new Border { Classes = { "cap" }, Child = new TextBlock { Text = p } };
            if (recording) cap.Classes.Add("held");
            HotkeyKeys.Children.Add(cap);
        }
        HotkeyPrompt.IsVisible = recording && parts.Count == 0;
        HotkeyKeys.IsVisible = parts.Count > 0;
    }

    /// <summary>Text shown in the recorder (harness): the key caps joined with '+', or the prompt.</summary>
    internal string RecorderText => HotkeyPrompt.IsVisible ? HotkeyPrompt.Text ?? "" : string.Join("+", HotkeyKeys.Children.OfType<Border>().Select(b => (b.Child as TextBlock)?.Text));

    internal string HotkeyCaptionText => HotkeyCaption.Text ?? "";

    internal bool HotkeyCaptionIsError => HotkeyCaption.Classes.Contains("error");

    // ------------------------------------------------------------------ folder

    /// <summary>Takes the folder box's text (Enter or leaving the box). Syntax is checked here; reachability on a worker.</summary>
    internal void CommitFolder()
    {
        if (_loading) return;
        var text = FolderBox.Text?.Trim().Trim('"') ?? "";
        string? folder = text.Length == 0 ? null : text;
        if (folder != null && !IsUsablePath(folder))
        {
            SetFolderCaption("Enter a full path, like D:\\Screenshots or \\\\server\\share\\Screenshots", "error");
            return;
        }
        if (folder != null) folder = Path.TrimEndingDirectorySeparator(folder);
        if (folder != Host.Settings.Output.SaveFolder) Host.UpdateSettings(s => s with { Output = s.Output with { SaveFolder = folder } }, "save folder");
        FolderChecked = CheckFolderAsync();
    }

    private static bool IsUsablePath(string p)
    {
        if (p.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || p.Contains('*', StringComparison.Ordinal) || p.Contains('?', StringComparison.Ordinal)) return false;
        if (!Path.IsPathFullyQualified(p)) return false;
        // A colon is only allowed as the drive separator (no alternate data streams).
        return p.LastIndexOf(':') <= 1;
    }

    private async Task CheckFolderAsync()
    {
        var folder = Host.SaveFolder;
        int ticket = ++_folderCheck;
        bool network = folder.StartsWith(@"\\", StringComparison.Ordinal);
        SetFolderCaption(Host.Settings.Output.SaveFolder == null ? $"Default folder. Checking..." : "Checking...", null);
        var status = await Host.CheckFolderAsync(folder); // on a worker, bounded: the folder may be a share
        if (ticket != _folderCheck) return;
        string prefix = Host.Settings.Output.SaveFolder == null ? "Default folder. " : "";
        switch (status)
        {
            case FolderStatus.Reachable:
                SetFolderCaption(prefix + (network ? "Network folder, reachable. Images are saved on this PC first and then moved there." : "Images are saved here."), null);
                break;
            case FolderStatus.WillBeCreated:
                SetFolderCaption(prefix + "The folder does not exist yet; it is created at the first save.", null);
                break;
            case FolderStatus.Unreachable:
                SetFolderCaption(prefix + "Not reachable right now. Images wait in the spool on this PC and are moved when it is back.", "warning");
                break;
            default:
                SetFolderCaption("This is not a usable folder path.", "error");
                break;
        }
    }

    internal string FolderCaptionText => FolderCaption.Text ?? "";

    private void SetFolderCaption(string text, string? cls)
    {
        FolderCaption.Text = text;
        FolderCaption.Classes.Set("error", cls == "error");
        FolderCaption.Classes.Set("warning", cls == "warning");
    }

    /// <summary>
    /// The folder picker's start location: the current folder only when it is local (a fixed or removable drive,
    /// checked on a worker, bounded). A share, a mapped network drive or anything unknown gives null and the picker
    /// starts in Pictures: Windows would resolve the start folder on the UI thread (CLAUDE.md: never touch a network
    /// path there).
    /// </summary>
    internal static async Task<string?> SafePickerStartAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(folder)) return null;
        var check = Task.Run(() =>
        {
            var root = Path.GetPathRoot(folder);
            if (string.IsNullOrEmpty(root)) return null;
            var type = new DriveInfo(root).DriveType;
            if (type is not (DriveType.Fixed or DriveType.Removable)) return null;
            return Directory.Exists(folder) ? folder : null;
        });
        try
        {
            return await check.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private async Task BrowseAsync()
    {
        try
        {
            var startPath = await SafePickerStartAsync(Host.SaveFolder);
            IStorageFolder? start = startPath != null
                ? await StorageProvider.TryGetFolderFromPathAsync(startPath)
                : await StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Pictures);
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose the folder screenshots are saved to",
                AllowMultiple = false,
                SuggestedStartLocation = start,
            });
            if (picked.Count == 0) return;
            var path = picked[0].TryGetLocalPath();
            if (path == null)
            {
                SetFolderCaption("That location has no folder path Shotgun can save to.", "error");
                return;
            }
            ApplyPickedFolder(path);
        }
        catch (Exception ex)
        {
            Log.Warn("settings: folder picker failed", ex);
            SetFolderCaption("The folder picker could not be opened: " + ex.Message, "error");
        }
    }

    /// <summary>What Browse does with the picked folder (also the harness's entry point: the dialog itself needs a person).</summary>
    internal void ApplyPickedFolder(string path)
    {
        FolderBox.Text = path;
        CommitFolder();
    }

    // ------------------------------------------------------------------ file name pattern

    private void OnPatternChanged()
    {
        UpdatePreview();
        if (_loading) return;
        var text = PatternBox.Text ?? "";
        if (FileNamePattern.Validate(text).IsValid && text != Host.Settings.Output.FileNamePattern)
            Host.UpdateSettings(s => s with { Output = s.Output with { FileNamePattern = text } }, "file name pattern");
    }

    private void UpdatePreview()
    {
        var text = PatternBox.Text ?? "";
        var v = FileNamePattern.Validate(text);
        var name = Host.PreviewFileName(text);
        PatternPreview.Text = name.Name + ".png";
        if (!v.IsValid)
        {
            PatternNote.Text = v.Error + ". The last valid pattern stays in use.";
            PatternNote.Classes.Set("error", true);
            PatternNote.IsVisible = true;
            PatternPreview.Opacity = 0.5;
            return;
        }
        PatternPreview.Opacity = 1;
        PatternNote.Classes.Set("error", false);
        PatternNote.IsVisible = name.Changed;
        PatternNote.Text = name.Changed ? Capitalize(string.Join("; ", name.Changes)) + "." : "";
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A token chip: inserts the token at the caret.</summary>
    internal void InsertToken(string token)
    {
        var text = PatternBox.Text ?? "";
        int at = Math.Clamp(PatternBox.CaretIndex, 0, text.Length);
        PatternBox.Text = text.Insert(at, token);
        PatternBox.CaretIndex = at + token.Length;
    }

    internal string PreviewText => PatternPreview.Text ?? "";

    internal string PatternNoteText => PatternNote.IsVisible ? PatternNote.Text ?? "" : "";

    internal bool PatternNoteIsError => PatternNote.IsVisible && PatternNote.Classes.Contains("error");

    // ------------------------------------------------------------------ spool

    private void OnSpoolChanged(SpoolEvent e) => RefreshSpool();

    private void RefreshSpool()
    {
        var items = Host.PendingItems;
        int n = items.Count;
        RetryNowButton.IsEnabled = n > 0 && !_retrying;
        RetryNowButton.Content = _retrying ? "Retrying..." : "Retry now";
        RetryNowButton.IsVisible = n > 0 || _retrying;
        OpenSpoolButton.IsVisible = n > 0;
        if (n == 0)
        {
            SpoolIcon.Text = "";
            SpoolIcon.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
            SpoolTitle.Text = "Everything is saved";
            SpoolTarget.IsVisible = false;
            SpoolCaption.Text = "If the save folder cannot be reached, images wait on this PC and are moved when it is back";
            _spoolTimer.Stop();
            return;
        }
        SpoolIcon.Text = "";
        SpoolIcon.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("WarningText"));
        SpoolTitle.Text = n == 1 ? "1 image is waiting to be saved" : $"{n} images are waiting to be saved";
        var targets = items.Select(i => i.TargetFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SpoolTarget.Text = targets.Count == 1 ? "For " + targets[0] : $"For {targets.Count} folders";
        SpoolTarget.IsVisible = true;
        ToolTip.SetTip(SpoolTarget, string.Join(Environment.NewLine, targets));
        var next = items.Where(i => i.NextAttemptUtc != null).Select(i => i.NextAttemptUtc!.Value).DefaultIfEmpty().Min();
        string when = items.Any(i => i.State is SpoolItemState.Moving or SpoolItemState.MovingTimedOut) ? "Trying now"
            : next != default ? "Next try " + Until(next)
            : "Trying soon";
        var error = items.Select(i => i.LastError).LastOrDefault(e => e != null);
        SpoolCaption.Text = error != null ? $"{when} · {error.TrimEnd('.')}" : when;
        if (!_spoolTimer.IsEnabled) _spoolTimer.Start();
    }

    private static string Until(DateTimeOffset t)
    {
        var d = t - DateTimeOffset.UtcNow;
        if (d <= TimeSpan.Zero) return "now";
        return d.TotalSeconds < 60 ? $"in {Math.Ceiling(d.TotalSeconds):0} s" : $"in {(int)d.TotalMinutes} min {d.Seconds:00} s";
    }

    internal string SpoolTitleText => SpoolTitle.Text ?? "";

    internal string SpoolCaptionText => (SpoolTarget.IsVisible ? SpoolTarget.Text + " | " : "") + SpoolCaption.Text;

    internal bool RetryNowEnabled => RetryNowButton.IsEnabled;

    /// <summary>The Retry now button: every waiting image is tried at once.</summary>
    internal async Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync()
    {
        _retrying = true;
        RefreshSpool();
        try
        {
            return await Host.RetryNowAsync();
        }
        finally
        {
            _retrying = false;
            RefreshSpool();
        }
    }

    // ------------------------------------------------------------------ editor style

    internal void PickColor(string key) =>
        Host.UpdateSettings(s => s with { Editor = s.Editor with { DefaultColor = key } }, $"default colour {key}");

    internal void PickStroke(StrokeSize size)
    {
        Host.UpdateSettings(s => s with { Editor = s.Editor with { DefaultStroke = size } }, $"default stroke {size}");
        foreach (var (sz, b) in _strokes) b.IsChecked = sz == Host.Settings.Editor.DefaultStroke;
    }

    // ------------------------------------------------------------------ launch at sign-in

    private async Task RefreshStartupAsync()
    {
        try
        {
            ShowStartup(await Host.QueryStartupAsync());
        }
        catch (Exception ex)
        {
            Log.Warn("settings: could not read the launch-at-sign-in state", ex);
        }
    }

    private async Task SetLaunchAtSignInAsync(bool enabled)
    {
        try
        {
            ShowStartup(await Host.SetLaunchAtSignInAsync(enabled));
        }
        catch (Exception ex)
        {
            Log.Warn("settings: could not change launch at sign-in", ex);
            StartupCaption.Text = "Could not change it: " + ex.Message;
            StartupCaption.Classes.Set("error", true);
            await RefreshStartupAsync();
        }
    }

    private void ShowStartup(StartupState st)
    {
        _loading = true;
        try
        {
            StartupToggle.IsChecked = st.ForThisExe;
            OnOff(StartupToggle, StartupText);
        }
        finally
        {
            _loading = false;
        }
        StartupCaption.Classes.Set("error", false);
        StartupCaption.Classes.Set("warning", st.Registered && !st.Effective);
        StartupCaption.Text = st switch
        {
            { ForThisExe: true, DisabledInTaskManager: true } => "Turned off in Task Manager (Startup apps), so Windows will not start it",
            { ForThisExe: true } => "Shotgun starts in the tray when you sign in to Windows",
            { Registered: true } => "Registered for another copy of Shotgun; turn on to use this one",
            _ => "Start Shotgun in the tray when you sign in to Windows",
        };
    }

    internal bool StartupIsOn => StartupToggle.IsChecked == true;

    internal string StartupCaptionText => StartupCaption.Text ?? "";

    // ------------------------------------------------------------------ harness access to the controls

    internal ComboBox AnnotateCombo => AnnotateBox;

    internal string AnnotateCaptionText => AnnotateCaption.Text ?? "";

    internal static AnnotateMode AnnotateModeAt(int index) => index switch { 1 => AnnotateMode.OnScreen, 2 => AnnotateMode.Off, _ => AnnotateMode.Window };

    private static string AnnotateCaptionFor(AnnotateMode mode) => mode switch
    {
        AnnotateMode.OnScreen => "The tools are on the frozen screen from the shortcut on; the region you select is what is saved",
        AnnotateMode.Off => "A capture goes straight to the clipboard and the folder",
        _ => "Select a region, then annotate it in the editor window",
    };

    internal ToggleSwitch CopySwitch => CopyToggle;

    internal ToggleSwitch SaveSwitch => SaveToggle;

    internal ToggleSwitch StartupSwitch => StartupToggle;

    internal ComboBox ThemeCombo => ThemeBox;

    internal TextBox FolderTextBox => FolderBox;

    internal TextBox PatternTextBox => PatternBox;

    /// <summary>Scrolls the spool card into view (harness screenshot).</summary>
    internal void ShowSpoolCard() => RetryNowButton.BringIntoView();

    /// <summary>Scrolls the page (harness screenshots of the lower sections).</summary>
    internal void ScrollTo(double y) => Scroller.Offset = new Vector(0, y);

    internal double ScrollExtent => Scroller.Extent.Height - Scroller.Viewport.Height;

    internal bool IsSwatchSelected(string key) => _swatches.Any(s => s.Key == key && s.Ring.IsVisible);

    internal bool IsStrokeSelected(StrokeSize size) => _strokes.Any(s => s.Size == size && s.Button.IsChecked == true);
}
