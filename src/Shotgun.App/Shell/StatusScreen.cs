using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Shotgun.App.Settings;
using Shotgun.App.Settings.Rendering;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;

namespace Shotgun.App.Shell;

/// <summary>
/// The Status screen (docs/SETTINGS.md 2.3), hand-built: cards for the capture shortcut (registered, or why not), the
/// save folder (reachable, will be created, unreachable), the spool (pending count, last error, Retry now, Open spool
/// folder) and the app (version, capture backend, Open logs folder). It listens to the existing events
/// (<c>HotkeyStatusChanged</c>, <c>SpoolChanged</c>, settings changes) only while it is the visible screen.
/// </summary>
internal sealed class StatusScreen : IScreen
{
    public const string Id = "status";

    /// <summary>The hub's key for the settings file: red while writes fail, amber while saving is off (pushed by the host).</summary>
    public const string SettingsAttentionKey = "status#settings";

    private readonly AttentionHub _hub;
    private ScreenContext? _context;
    private Card? _hotkey, _folder, _spool, _app, _settings;
    private Button? _retry;
    private Button? _openSpool;
    private bool _active;
    private bool _retrying;
    private int _folderTicket;

    public StatusScreen(AttentionHub hub)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _hub.Changed += OnHubChanged;
    }

    string IScreen.Id => Id;

    public string Title => "Status";

    public string Glyph => "";

    /// <summary>What the hub holds for this screen (the settings file's save state).</summary>
    public Attention Attention => _hub.ForScreen(Id);

    public event Action? AttentionChanged;

    public (string Value, string Detail) SettingsCard => _settings?.Read() ?? ("", "");

    /// <summary>How often the cards were refreshed (harness: never while the screen is not visible).</summary>
    public int Refreshes { get; private set; }

    /// <summary>Completes after the last folder check (harness).</summary>
    public Task FolderChecked { get; private set; } = Task.CompletedTask;

    public bool IsActive => _active;

    public (string Value, string Detail) HotkeyCard => _hotkey?.Read() ?? ("", "");

    public (string Value, string Detail) FolderCard => _folder?.Read() ?? ("", "");

    public (string Value, string Detail) SpoolCard => _spool?.Read() ?? ("", "");

    public (string Value, string Detail) AppCard => _app?.Read() ?? ("", "");

    public bool RetryEnabled => _retry?.IsEnabled == true && _retry.IsVisible;

    /// <summary>Retry now and Open spool folder are shown (only while images wait).</summary>
    public bool SpoolButtonsShown => _retry?.IsVisible == true && _openSpool?.IsVisible == true;

    /// <summary>The cards' grid (harness: the layout).</summary>
    public Grid? Layout { get; private set; }

    /// <summary>Each card's view by heading (harness: the layout).</summary>
    public IReadOnlyDictionary<string, Border> Cards => new[] { ("shortcut", _hotkey), ("folder", _folder), ("spool", _spool), ("app", _app), ("settings", _settings) }
        .Where(c => c.Item2 != null).ToDictionary(c => c.Item1, c => c.Item2!.View);

    public Control CreateView(ScreenContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        var s = context.Services;

        _hotkey = new Card("Capture shortcut", "Captures a region from anywhere");
        _folder = new Card("Save folder", "Where images go after the clipboard");
        var openFolder = TextButton("Open save folder", accent: false, () => s.OpenSaveFolder());
        _folder.Buttons.Children.Add(openFolder);
        _spool = new Card("Spool", "Images saved on this PC, waiting to be moved to the save folder");
        _openSpool = TextButton("Open spool folder", accent: false, () => s.OpenSpoolFolder());
        _retry = TextButton("Retry now", accent: true, () => _ = RetryNowAsync());
        _spool.Buttons.Children.Add(_openSpool);
        _spool.Buttons.Children.Add(_retry);
        _app = new Card("App", null);
        _app.Buttons.Children.Add(TextButton("Open logs folder", accent: false, () => s.OpenLogsFolder()));
        _settings = new Card("Settings file", "Where your settings are kept");

        var title = Ui.Text("Status", 20, FontWeight.SemiBold, "TextPrimary");
        var intro = Ui.Text("What Shotgun is doing right now. This screen updates while it is open.", 13, FontWeight.Normal, "TextSecondary", wrap: true);
        intro.MaxWidth = 620;
        intro.HorizontalAlignment = HorizontalAlignment.Left;
        intro.Margin = new Thickness(0, 6, 0, 0);
        var header = new StackPanel { Margin = new Thickness(28, 28, 28, 16), MaxWidth = PageView.ContentMaxWidth, HorizontalAlignment = HorizontalAlignment.Left, Children = { title, intro } };

        // Two columns: the shortcut and the save folder, then the spool across both (it has the longest text and the
        // actions), then the app and the settings file. Five cards then read as three full rows at any width, with no
        // card left alone on the last one; the cards of a row share its height.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), Margin = new Thickness(20, 0, 20, 64) };
        foreach (var (card, row, column, span) in new[] { (_hotkey, 0, 0, 1), (_folder, 0, 1, 1), (_spool, 1, 0, 2), (_app, 2, 0, 1), (_settings, 2, 1, 1) })
        {
            Grid.SetRow(card.View, row);
            Grid.SetColumn(card.View, column);
            Grid.SetColumnSpan(card.View, span);
            grid.Children.Add(card.View);
        }
        Layout = grid;
        var scroller = new ScrollViewer
        {
            Content = new LeftColumn { Child = grid, MaxChildWidth = PageView.ContentMaxWidth + 56 },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(header);
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);
        return root;
    }

    public void OnActivated()
    {
        if (_context == null || _active) return;
        _active = true;
        _context.Services.HotkeyStatusChanged += Refresh;
        _context.Services.SpoolChanged += OnSpoolChanged;
        _context.Services.SettingsSaveStatusChanged += Refresh;
        _context.Settings.Changed += OnSettingsChanged;
        Refresh();
        FolderChecked = CheckFolderAsync();
    }

    public void OnDeactivated()
    {
        if (_context == null || !_active) return;
        _active = false;
        _context.Services.HotkeyStatusChanged -= Refresh;
        _context.Services.SpoolChanged -= OnSpoolChanged;
        _context.Services.SettingsSaveStatusChanged -= Refresh;
        _context.Settings.Changed -= OnSettingsChanged;
    }

    public void Dispose()
    {
        OnDeactivated();
        _hub.Changed -= OnHubChanged;
    }

    private void OnHubChanged(string key)
    {
        if (AttentionHub.ScreenOf(key) == Id) AttentionChanged?.Invoke();
    }

    /// <summary>The Retry now button: every waiting image is tried at once.</summary>
    public async Task RetryNowAsync()
    {
        if (_context == null) return;
        _retrying = true;
        Refresh();
        try
        {
            await _context.Services.RetryNowAsync();
        }
        finally
        {
            _retrying = false;
            if (_active) Refresh();
        }
    }

    private void OnSpoolChanged(SpoolEvent e) => Refresh();

    private void OnSettingsChanged(SettingsChange c)
    {
        if (c.Before.Output.SaveFolder == c.After.Output.SaveFolder && c.Before.Capture.Hotkey == c.After.Capture.Hotkey) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_active) return;
            Refresh();
            FolderChecked = CheckFolderAsync();
        });
    }

    private void Refresh()
    {
        if (_context == null || !_active) return;
        Refreshes++;
        var s = _context.Services;

        var chord = _context.Settings.Current.Capture.Hotkey;
        var hk = s.HotkeyStatus;
        if (hk == null) _hotkey!.Set(chord.ToString(), "Not registered: test runs never take the global shortcut", "TextSecondary");
        else if (hk.Success) _hotkey!.Set(hk.Chord.ToString(), "Registered: captures a region from anywhere", "Success");
        else _hotkey!.Set(hk.Chord.ToString(), hk.IsConflict ? $"Not registered: {hk.Chord} is already used by another application" : "Not registered: " + hk.Describe(), "ErrorText");

        var spool = Output.SpoolSummary.Of(s.PendingItems);
        bool waiting = spool.Count > 0;
        _spool!.Set(spool.Value, waiting ? spool.Head + " " + spool.Detail : spool.Detail, waiting ? "WarningText" : "TextSecondary");
        // Buttons that can do nothing are not shown (a disabled Retry now with nothing waiting read as broken). A focused
        // one that is about to hide hands the focus on first.
        if (!waiting) Ui.HandOverFocusPast(_spool.Buttons, _retry!);
        _retry!.IsVisible = waiting;
        _openSpool!.IsVisible = waiting;
        _spool.Buttons.IsVisible = waiting;
        if (_retrying) Ui.HandOverFocus(_retry, _openSpool);
        _retry.IsEnabled = !_retrying;
        _retry.Content = _retrying ? "Retrying..." : "Retry now";

        _app!.Set($"Shotgun {s.Version}", $"Capture: {s.CaptureBackendDescription} · {s.Build} · {s.StackVersions}", "TextSecondary");

        if (s.SettingsSaveError is { } saveError) _settings!.Set("Not saved", $"The last change could not be written to {s.SettingsFile}: {saveError.TrimEnd('.')}. Changes still apply until you quit; the next change tries again.", "ErrorText");
        else if (s.SettingsSavingDisabledReason is { } reason) _settings!.Set("Not saved this session", $"{reason}. Shotgun leaves the file as it is; changes apply until you quit.", "WarningText");
        else _settings!.Set("Saved", s.SettingsFile, "TextSecondary");
    }

    private async Task CheckFolderAsync()
    {
        if (_context == null) return;
        var s = _context.Services;
        var folder = s.SaveFolder;
        int ticket = ++_folderTicket;
        bool isDefault = _context.Settings.Current.Output.SaveFolder == null;
        string where = (isDefault ? "Default folder: " : "") + folder;
        _folder!.Set("Checking...", where, "TextSecondary");
        FolderStatus status;
        try
        {
            status = await s.CheckFolderAsync(folder); // on a worker, bounded: the folder may be a share
        }
        catch (Exception ex)
        {
            Log.Warn("status: the folder check failed", ex);
            status = FolderStatus.Unreachable;
        }
        if (ticket != _folderTicket || !_active) return;
        switch (status)
        {
            case FolderStatus.Reachable:
                _folder.Set("Reachable", where, "TextSecondary");
                break;
            case FolderStatus.WillBeCreated:
                _folder.Set("Will be created", where + ". It is created at the first save.", "TextSecondary");
                break;
            case FolderStatus.Unreachable:
                _folder.Set("Unreachable", where + ". Images wait in the spool until it is back.", "WarningText");
                break;
            default:
                _folder.Set("Not usable", where + " is not a usable folder path.", "ErrorText");
                break;
        }
    }

    private static Button TextButton(string text, bool accent, Action click)
    {
        var b = new Button { Content = text, Classes = { "text" } };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>One status card: an upper-case heading, the value (18 / 600), a detail line and its buttons.</summary>
    private sealed class Card
    {
        private readonly TextBlock _value;
        private readonly TextBlock _detail;
        private string _detailBrush = "TextSecondary";

        public Card(string heading, string? caption)
        {
            var h = Ui.Label(heading, 11, FontWeight.Bold, 0.14, "TextSoft");
            var cap = Ui.Text(caption, 12, FontWeight.Normal, "TextSecondary", wrap: true);
            cap.IsVisible = caption != null;
            cap.Margin = new Thickness(0, 2, 0, 0);
            _value = Ui.Text("", 18, FontWeight.SemiBold, "TextPrimary", wrap: true);
            _value.Margin = new Thickness(0, 12, 0, 0);
            _detail = Ui.Text("", 12, FontWeight.Normal, "TextSecondary", wrap: true);
            _detail.LineHeight = 12 * 1.4;
            _detail.Margin = new Thickness(0, 4, 0, 0);
            Buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };
            View = new Border
            {
                Classes = { "card" },
                Padding = new Thickness(18),
                Margin = new Thickness(8, 0, 8, 16),
                Child = new StackPanel { Children = { h, cap, _value, _detail, Buttons } },
            };
        }

        public Border View { get; }

        public StackPanel Buttons { get; }

        public void Set(string value, string detail, string detailBrush)
        {
            _value.Text = value;
            _detail.Text = detail;
            if (detailBrush == _detailBrush) return;
            _detailBrush = detailBrush;
            Ui.Bind(_detail, TextBlock.ForegroundProperty, detailBrush);
        }

        public (string Value, string Detail) Read() => (_value.Text ?? "", _detail.Text ?? "");
    }
}
