using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.App.Shell;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Controls;

/// <summary>A chord as key caps (docs/SETTINGS.md 5.3, 6): one cap per key, mono text, a 2 px bottom border.</summary>
internal sealed class KeyCaps : StackPanel
{
    public KeyCaps()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        VerticalAlignment = VerticalAlignment.Center;
    }

    /// <summary>The keys shown now ("Ctrl", "PrtScn").</summary>
    public IReadOnlyList<string> Parts { get; private set; } = [];

    /// <summary>"Ctrl+PrtScn" (harness).</summary>
    public string Text => string.Join("+", Parts);

    /// <summary>Shows <paramref name="parts"/>; <paramref name="held"/> marks modifiers held during a recording.</summary>
    public void Show(IReadOnlyList<string> parts, bool held)
    {
        ArgumentNullException.ThrowIfNull(parts);
        Parts = parts;
        Children.Clear();
        foreach (var p in parts)
        {
            var cap = new Border { Classes = { "keycap" }, Child = new TextBlock { Text = p, FontSize = 12 } };
            if (held) cap.Classes.Add("held");
            Children.Add(cap);
        }
        IsVisible = parts.Count > 0;
    }
}

/// <summary>
/// A shortcut field (docs/SETTINGS.md 6), reusable for any chord setting: the chord as key caps in a field, then
/// <b>Record</b> and <b>Clear</b> (back to the descriptor's default). A click on the field or on Record, or Enter or
/// Space on the field, starts recording: accent border and ring, "Press a key combination", the modifiers held so far
/// shown live, Record reading "Listening...". The logic is <see cref="HotkeyRecorder"/> over <see cref="KeyMap"/>: a
/// modifier is needed except for PrtScn and F1 to F24, PrtScn counts on key-up (Windows sends no key-down for it), Esc
/// alone, a click elsewhere, another screen or the window closing cancel. A refused key shows its reason under the row
/// and recording goes on; a refused chord (a gate: the shortcut is taken) shows its reason under the row and the field
/// shows the chord in use again. While it records it is an <see cref="IKeyRecorder"/>, so it takes every key before the
/// window's Alt+digit and Ctrl+Z, and the owner may pause a global hotkey meanwhile (<c>pauseWhileRecording</c>: the
/// capture hotkey's keys would never reach the window otherwise); the pause ends however the recording ends.
/// </summary>
internal sealed class HotkeyField : WrapPanel, IRowEditor<HotkeyChord>, IRowEditorLifetime, IKeyRecorder
{
    public const string PromptText = "Press a key combination";
    public const string ListeningText = "Listening...";

    private readonly IRowBinding<HotkeyChord> _binding;
    private readonly Func<IDisposable?>? _pauseWhileRecording;
    private readonly HotkeyRecorder _recorder = new();
    private readonly TextBlock _prompt;
    private IDisposable? _pause;
    private Window? _watchedWindow;
    private bool _disposed;

    public HotkeyField(IRowBinding<HotkeyChord> binding, Func<IDisposable?>? pauseWhileRecording = null)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _pauseWhileRecording = pauseWhileRecording;
        Orientation = Orientation.Horizontal;
        ItemsAlignment = WrapPanelItemsAlignment.End;
        ItemSpacing = 6;
        LineSpacing = 6;
        // The control column's widest (docs/SETTINGS.md 5.3): a long chord puts the buttons on a second line instead
        // of running past the column.
        MaxWidth = 300;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;

        Caps = new KeyCaps();
        _prompt = Ui.Text(PromptText, 12, FontWeight.Normal, "TextSecondary");
        _prompt.VerticalAlignment = VerticalAlignment.Center;
        _prompt.Margin = new Thickness(4, 0);
        _prompt.IsVisible = false;
        Field = new Button
        {
            Classes = { "keyField" },
            Content = new Panel { Children = { Caps, _prompt } },
        };
        ToolTip.SetTip(Field, "Click, or press Enter or Space, then press the new shortcut. Esc cancels.");
        Avalonia.Automation.AutomationProperties.SetHelpText(Field, "Press Enter or Space, then the new shortcut. Esc cancels.");
        // Not a Tab stop and never takes the focus: the field is (Enter or Space there starts recording), and a click on
        // Record while recording must not first cancel it through the field's focus loss.
        RecordButton = new Button { Classes = { "text", "small" }, Content = "Record", Focusable = false, IsTabStop = false, MinWidth = 92, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(RecordButton, "Record a new shortcut");
        ClearButton = new Button { Classes = { "text", "small" }, Content = "Clear" };
        ToolTip.SetTip(ClearButton, $"Back to {binding.Descriptor.Default}");
        Avalonia.Automation.AutomationProperties.SetName(ClearButton, $"Clear: back to {binding.Descriptor.Default}");
        Children.Add(Field);
        Children.Add(RecordButton);
        Children.Add(ClearButton);

        Field.Click += (_, _) => Toggle();
        RecordButton.Click += (_, _) => Toggle();
        ClearButton.Click += (_, _) => Pending = ClearAsync();
        Field.LostFocus += (_, _) =>
        {
            if (_recorder.IsRecording) Cancel("focus left the field");
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => Cancel("the field left the window");
        Show(binding.Value);
    }

    public KeyCaps Caps { get; }

    public Button Field { get; }

    public Button RecordButton { get; }

    public Button ClearButton { get; }

    public Control View => this;

    public Control FocusTarget => Field;

    public bool BelowText => false;

    public bool IsRecordingKeys => _recorder.IsRecording;

    /// <summary>Whether this field holds a pause of the hotkey (harness: never after a recording ended).</summary>
    public bool HoldsPause => _pause != null;

    /// <summary>What the field shows: the key caps joined with '+', or the prompt (harness).</summary>
    public string Text => _prompt.IsVisible ? PromptText : Caps.Text;

    /// <summary>Completes when the last captured or cleared chord was committed or refused (harness).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public void Show(HotkeyChord value)
    {
        if (_recorder.IsRecording) return; // shown when the recording ends
        _prompt.IsVisible = false;
        Caps.Show(value.Parts(), held: false);
        bool clearable = value != _binding.Descriptor.Default;
        // Clear pressed with the keyboard: the focus goes to the field before the button disables itself, or Tab would
        // start again at the top of the window.
        if (!clearable) Ui.HandOverFocus(ClearButton, Field);
        ClearButton.IsEnabled = clearable;
        UpdateAutomationName();
    }

    /// <summary>What a screen reader reads for the field: the setting and the chord, or that it is listening (harness).</summary>
    public string AutomationName => Avalonia.Automation.AutomationProperties.GetName(Field) ?? "";

    private void UpdateAutomationName()
    {
        string name = _binding.Descriptor.Name;
        string text = !_recorder.IsRecording ? $"{name}: {Caps.Text}"
            : Caps.Parts.Count == 0 ? $"{name}: listening. {PromptText}"
            : $"{name}: listening, {string.Join(" and ", Caps.Parts)} held";
        Avalonia.Automation.AutomationProperties.SetName(Field, text);
    }

    /// <summary>The harness's entry point: records <paramref name="value"/> as if its keys had been pressed.</summary>
    public void Drive(HotkeyChord value)
    {
        StartRecording();
        _recorder.Stop();
        Pending = CommitAsync(value);
    }

    /// <summary>Starts listening (a click on the field or Record, Enter or Space on the field).</summary>
    public void StartRecording()
    {
        if (_recorder.IsRecording || _disposed) return;
        _recorder.Start();
        _pause ??= _pauseWhileRecording?.Invoke();
        _binding.ShowEntryMessage(null);
        Field.Classes.Set("recording", true);
        RecordButton.Content = ListeningText;
        ShowHeld(HotkeyModifiers.None);
        // Started from the keyboard (Enter or Space on the field), the field has the focus already and keeps its ring.
        if (!Field.IsFocused) Field.Focus(NavigationMethod.Pointer);
        if (TopLevel.GetTopLevel(this) is Window w && _watchedWindow == null)
        {
            _watchedWindow = w;
            w.Deactivated += OnWindowDeactivated;
        }
        Log.Info($"settings: recording a shortcut for {_binding.Descriptor.Key}");
    }

    /// <summary>Ends a recording without a change (Esc, a click elsewhere, another screen, the window closing).</summary>
    public void Cancel(string why)
    {
        if (!_recorder.IsRecording) return;
        _recorder.Stop();
        Log.Info($"settings: recording cancelled ({why})");
        EndRecording();
        _binding.ShowEntryMessage(null);
        Show(_binding.Value);
    }

    /// <summary>
    /// The recorder's key handler (real key events and the harness): a key-down or key-up while recording. Returns
    /// what the recorder made of it.
    /// </summary>
    public HotkeyRecordResult HandleKey(Key key, KeyModifiers modifiers, bool isDown)
    {
        int vk = KeyMap.ToVirtualKey(key);
        var held = KeyMap.Held(key, modifiers, isDown);
        var r = isDown ? _recorder.KeyDown(vk, held) : _recorder.KeyUp(vk, held);
        switch (r.Status)
        {
            case HotkeyRecordStatus.Modifiers:
                ShowHeld(r.Held);
                break;
            case HotkeyRecordStatus.Rejected:
                ShowHeld(r.Held);
                _binding.ShowEntryMessage(new Validation(Severity.Error, $"{r.Message}. Try another combination, or press Esc to cancel."));
                break;
            case HotkeyRecordStatus.Cancelled:
                // The recorder stopped itself.
                EndRecording();
                _binding.ShowEntryMessage(null);
                Show(_binding.Value);
                break;
            case HotkeyRecordStatus.Captured when r.Chord is { } chord:
                Pending = CommitAsync(chord);
                break;
        }
        return r;
    }

    public void OnScreenHidden() => Cancel("another screen was shown");

    public void Dispose()
    {
        if (_disposed) return;
        Cancel("the window closed");
        EndRecording();
        _disposed = true;
    }

    private void Toggle()
    {
        if (_recorder.IsRecording) Cancel("Record clicked again");
        else StartRecording();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_recorder.IsRecording) return;
        HandleKey(e.Key, e.KeyModifiers, isDown: true);
        e.Handled = true; // the field must not treat Space or Enter as a click while it records
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_recorder.IsRecording) return;
        HandleKey(e.Key, e.KeyModifiers, isDown: false);
        e.Handled = true;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => Cancel("the window lost the activation");

    private async Task CommitAsync(HotkeyChord chord)
    {
        // The recorder has stopped; the pause is held until the gate has answered, so the old chord is not registered
        // again in between. A refusal shows under the row and the editor is shown the chord in use (the row does that).
        Field.Classes.Set("recording", false);
        RecordButton.Content = "Record";
        _prompt.IsVisible = false;
        Caps.Show(chord.Parts(), held: false);
        UpdateAutomationName();
        try
        {
            await _binding.CommitAsync(chord);
        }
        finally
        {
            EndRecording();
            Show(_binding.Value);
        }
    }

    private Task<CommitResult> ClearAsync()
    {
        Cancel("Clear");
        return _binding.CommitAsync(_binding.Descriptor.Default);
    }

    /// <summary>The recording's visuals go and the pause of the hotkey ends.</summary>
    private void EndRecording()
    {
        Field.Classes.Set("recording", false);
        RecordButton.Content = "Record";
        if (_watchedWindow != null)
        {
            _watchedWindow.Deactivated -= OnWindowDeactivated;
            _watchedWindow = null;
        }
        var pause = _pause;
        _pause = null;
        pause?.Dispose();
    }

    private void ShowHeld(HotkeyModifiers held)
    {
        var parts = new HotkeyChord(held, 0).Parts();
        Caps.Show(parts, held: true);
        _prompt.IsVisible = parts.Count == 0;
        UpdateAutomationName();
    }
}
