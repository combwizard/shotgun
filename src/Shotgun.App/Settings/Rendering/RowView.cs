using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Shotgun.App.Settings.Editors;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Shell;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Rendering;

/// <summary>
/// One row of a card (docs/SETTINGS.md 5.3): a text column (name 13/500, description 12 secondary) and a control
/// column 230 to 300 px wide, 20 px apart, centred vertically, 12 px above and below, a 1 px <c>Line</c> above every
/// row but the first, then the reset-to-default button and the message line under the row.
/// </summary>
internal abstract class RowView : IDisposable
{
    protected RowView(PageRow row, bool first)
    {
        Row = row;
        TextColumn = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        Message = Ui.Text(null, 12, FontWeight.Normal, "TextSecondary", wrap: true);
        Message.FontStyle = FontStyle.Italic;
        Message.Margin = new Thickness(0, 6, 0, 0);
        Message.IsVisible = false;
        Grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(20, GridUnitType.Pixel),
                new ColumnDefinition(GridLength.Auto) { MinWidth = 230, MaxWidth = 300 },
                // The reset button's column, on every row (info rows too), so all controls end at the same x.
                new ColumnDefinition(ResetColumnWidth, GridUnitType.Pixel),
            ],
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
        };
        Grid.Children.Add(TextColumn);
        Grid.SetRow(Message, 2);
        Grid.SetColumnSpan(Message, 3);
        Grid.Children.Add(Message);
        View = new Border
        {
            Classes = { "row" },
            Padding = new Thickness(0, 12),
            BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0),
            Child = Grid,
        };
        Ui.Bind(View, Border.BorderBrushProperty, "Line");
    }

    /// <summary>The reset button (26 px) and its 8 px gap.</summary>
    public const double ResetColumnWidth = 34;

    public PageRow Row { get; }

    public Border View { get; }

    protected Grid Grid { get; }

    protected StackPanel TextColumn { get; }

    protected TextBlock Message { get; }

    public abstract Control? FocusTarget { get; }

    /// <summary>The message under the row now (harness), or null.</summary>
    public string? MessageText => Message.IsVisible ? Message.Text : null;

    public Severity? MessageSeverity { get; private set; }

    /// <summary>The row's status provider's attention (it feeds the section's "On this page" dot and the rail), or none.</summary>
    public virtual Attention StatusAttention => Attention.None;

    /// <summary>Raised on the UI thread when <see cref="StatusAttention"/> may have changed.</summary>
    public event Action? StatusChanged;

    protected void RaiseStatusChanged() => StatusChanged?.Invoke();

    /// <summary>Settings changed: re-evaluate what depends on them (<c>EnabledWhen</c>).</summary>
    public virtual void OnSettingsChanged(AppSettings settings)
    {
    }

    /// <summary>Another screen is shown: an editor in use (a recording shortcut field) lets go.</summary>
    public virtual void OnScreenHidden()
    {
    }

    /// <summary>Shows a message under the row (an error from an undo, a refusal), or clears it.</summary>
    public void ShowMessage(Validation? message)
    {
        MessageSeverity = message?.Severity;
        Message.IsVisible = message != null;
        Message.Text = message?.Message;
        var brush = message?.Severity switch
        {
            Severity.Error => "ErrorText",
            Severity.Warning => "WarningText",
            _ => "TextSecondary",
        };
        if (brush == _messageBrush) return;
        _messageBrush = brush;
        Ui.Bind(Message, TextBlock.ForegroundProperty, brush);
    }

    private string _messageBrush = "TextSecondary";

    protected void SetText(string name, string description)
    {
        var n = Ui.Text(name, 13, FontWeight.Medium, "TextPrimary", wrap: true);
        var d = Ui.Text(description, 12, FontWeight.Normal, "TextSecondary", wrap: true);
        d.LineHeight = 12 * 1.4;
        d.IsVisible = !string.IsNullOrEmpty(description);
        TextColumn.Children.Add(n);
        TextColumn.Children.Add(d);
    }

    protected void PlaceControl(Control control, bool belowText)
    {
        if (belowText)
        {
            // Choice cards run across the row under its text; the control column then takes no width.
            Grid.ColumnDefinitions[2].MinWidth = 0;
            Grid.SetRow(control, 1);
            Grid.SetColumnSpan(control, 4);
        }
        else
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(control, 2);
        }
        Grid.Children.Add(control);
    }

    public virtual void Dispose()
    {
    }
}

/// <summary>
/// A row that is not a setting (About, the spool), in the same style. A control that is also an
/// <see cref="IStatusProvider"/> (the spool's) puts its message under the row and its attention on the section's dot
/// and the rail. The control is disposed with the row when it is <see cref="IDisposable"/>.
/// </summary>
internal sealed class InfoRowView : RowView
{
    private readonly Control _control;
    private readonly IStatusProvider? _status;

    public InfoRowView(InfoRow row, ScreenContext context, bool first) : base(row, first)
    {
        ArgumentNullException.ThrowIfNull(row);
        SetText(row.Name, row.Description);
        _control = row.Create(context);
        PlaceControl(_control, belowText: false);
        _status = _control as IStatusProvider;
        if (_status != null)
        {
            _status.Changed += OnStatusChanged;
            ShowMessage(_status.Message);
        }
    }

    public Control Control => _control;

    /// <summary>
    /// What a deep link focuses: the control itself when it takes the focus; else its enabled accent button (the row's
    /// main action, Retry now), else its first enabled button; null when none is shown (the spool with nothing waiting).
    /// </summary>
    public override Control? FocusTarget
    {
        get
        {
            if (_control.Focusable) return _control;
            var buttons = _control.GetLogicalDescendants().OfType<Button>()
                .Where(b => b.IsVisible && b.IsEffectivelyEnabled && b.Focusable && b.GetLogicalAncestors().OfType<Control>().All(a => a.IsVisible))
                .ToList();
            return buttons.FirstOrDefault(b => b.Classes.Contains("accent")) ?? buttons.FirstOrDefault();
        }
    }

    public override Attention StatusAttention => _status?.Attention ?? Attention.None;

    public override void Dispose()
    {
        if (_status != null)
        {
            _status.Changed -= OnStatusChanged;
            _status.Dispose();
        }
        if (!ReferenceEquals(_control, _status) && _control is IDisposable d) d.Dispose();
        base.Dispose();
    }

    private void OnStatusChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnStatusChanged);
            return;
        }
        ShowMessage(_status?.Message);
        RaiseStatusChanged();
    }
}

/// <summary>
/// A setting's row: reads and writes through the row's value source, validates (an invalid value keeps the last valid
/// one), records each committed change into the window's history (docs/SETTINGS.md 4.4) and offers reset to default
/// when the value differs from it. It takes no input while <c>EnabledWhen</c> is false (45 % opacity), while its own
/// commit has not completed at once (a gate answering, a read of the Run key), and while an undo or redo that did not
/// complete at once runs. Commits of one row run one after another. A row that stops taking input keeps the keyboard
/// focus it had: the focused element is remembered and gets the focus back when the row takes input again, and a
/// control that hides itself (reset) hands the focus to the row's control first.
/// </summary>
internal sealed class SettingRowView<T> : RowView, IRowBinding<T>, IRefusable
{
    private readonly ScreenContext _context;
    private readonly SettingRow _row;
    private readonly IValueSource<T> _source;
    private readonly IRowEditor<T>? _typedEditor;
    private readonly IRowEditor _editor;
    private readonly Button _reset;
    private readonly IStatusProvider? _status;
    private Validation? _entryMessage;
    private Validation? _commitMessage;
    private int _awaiting;
    private bool _enabled = true;
    private IInputElement? _focusToRestore;
    private bool _focusWasVisible;
    private Task _pending = Task.CompletedTask;

    public SettingRowView(SettingRow row, SettingDescriptor<T> descriptor, ScreenContext context, bool first) : base(row, first)
    {
        _row = row ?? throw new ArgumentNullException(nameof(row));
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        var rowContext = new RowContext(context, descriptor, this);
        _source = row.SourceFactory switch
        {
            null => descriptor.SourceIn(context.Settings),
            Func<RowContext, IValueSource<T>> f => f(rowContext),
            _ => throw new InvalidOperationException($"{descriptor.Key}: the row's source is not an IValueSource<{typeof(T).Name}>"),
        };
        SetText(descriptor.Name, descriptor.Description);
        _editor = CreateEditor(rowContext);
        _typedEditor = _editor as IRowEditor<T>;
        PlaceControl(_editor.View, _editor.BelowText);

        _reset = new Button
        {
            Classes = { "icon", "reset" },
            Content = Ui.Glyph("", 12, "TextSecondary"), // Refresh
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(_reset, $"Reset to default ({Describe(descriptor.Default)})");
        Avalonia.Automation.AutomationProperties.SetName(_reset, $"Reset {descriptor.Name} to default");
        _reset.Click += (_, _) => _ = CommitAsync(descriptor.Default);
        Grid.SetColumn(_reset, 3);
        Grid.Children.Add(_reset);

        if (row.Status is { } status)
        {
            _status = status(rowContext);
            _status.Changed += OnStatusChanged;
        }
        _source.Changed += OnSourceChanged;
        context.HistoryStepPending.Changed += OnHistoryStepChanged;
        UpdateReset();
        OnSettingsChanged(context.Settings.Current);
        UpdateMessage();
    }

    public SettingDescriptor<T> Descriptor { get; }

    public T Value => _source.Current;

    public IValueSource<T> Source => _source;

    public IRowEditor Editor => _editor;

    /// <summary>The typed editor, when it can be driven (every generic editor and the bespoke fields).</summary>
    public IRowEditor<T>? TypedEditor => _typedEditor;

    public Button ResetButton => _reset;

    /// <summary>The row's status provider (the folder's reachability, the shortcut's registration), or null.</summary>
    public IStatusProvider? Status => _status;

    /// <summary>Visible and usable: the value differs from the default (hidden without changing the layout otherwise).</summary>
    public bool ResetShown => _reset.IsHitTestVisible;

    /// <summary>The row takes input: <c>EnabledWhen</c> holds, no commit of its own is waiting, no undo or redo is waiting.</summary>
    public bool IsRowEnabled => _enabled && _awaiting == 0 && !_context.HistoryStepPending.IsSet;

    /// <summary>Completes when this row's last commit has finished (harness).</summary>
    public Task Pending => _pending;

    public event Action? ValueChanged;

    public override Control? FocusTarget => _editor.FocusTarget;

    public async Task<CommitResult> CommitAsync(T value, object? group = null)
    {
        var previous = _pending;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = done.Task;
        try
        {
            // One commit at a time: a second one (Enter, then the focus leaving a box) waits for the one before and
            // decides on what that one left. The row takes no input meanwhile, so a person cannot start one.
            if (!previous.IsCompleted) await previous;
            var validation = Descriptor.Validate?.Invoke(value);
            if (validation is { Severity: Severity.Error })
            {
                _entryMessage = validation;
                UpdateMessage();
                return CommitResult.Refused(validation.Message);
            }
            _entryMessage = null;
            var before = _source.Current;
            CommitResult result;
            try
            {
                var commit = _source.CommitAsync(value, ChangeOrigin.Ui);
                if (commit.IsCompleted)
                {
                    // Completed at once (no gate, or a gate that answered synchronously): the row never stopped taking
                    // input, so the focus stays where it is.
                    result = commit.Result;
                }
                else
                {
                    _awaiting++;
                    UpdateEnabled();
                    try
                    {
                        result = await commit;
                    }
                    finally
                    {
                        _awaiting--;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"settings: {Descriptor.Key} could not be changed", ex);
                result = CommitResult.Refused(ex.Message);
            }
            if (result.Applied)
            {
                _context.History.Record(Descriptor.Key, Descriptor.Name, _source, before, value, group);
                _commitMessage = validation;
            }
            else
            {
                _commitMessage = new Validation(Severity.Error, result.Error ?? "The change was refused.");
                _typedEditor?.Show(_source.Current);
            }
            UpdateMessage();
            UpdateReset();
            UpdateEnabled();
            return result;
        }
        finally
        {
            done.TrySetResult();
        }
    }

    public void ShowEntryMessage(Validation? message)
    {
        _entryMessage = message;
        UpdateMessage();
    }

    /// <summary>An undo or redo of this row was refused (a gate): its reason under the row.</summary>
    public void ShowRefusal(string error)
    {
        _commitMessage = new Validation(Severity.Error, error);
        UpdateMessage();
    }

    public override void OnSettingsChanged(AppSettings settings)
    {
        bool enabled = Descriptor.EnabledWhen?.Invoke(settings) ?? true;
        if (enabled == _enabled) return;
        _enabled = enabled;
        UpdateEnabled();
        // A row that is off raises no attention (an unreachable folder while saving to a folder is off).
        if (_status != null) RaiseStatusChanged();
    }

    public override void OnScreenHidden() => (_editor as IRowEditorLifetime)?.OnScreenHidden();

    public override void Dispose()
    {
        (_editor as IDisposable)?.Dispose();
        _source.Changed -= OnSourceChanged;
        _context.HistoryStepPending.Changed -= OnHistoryStepChanged;
        if (_status != null)
        {
            _status.Changed -= OnStatusChanged;
            _status.Dispose();
        }
        (_source as IDisposable)?.Dispose();
        base.Dispose();
    }

    /// <summary>"Medium", "10 s", "On", or what the descriptor's <c>Format</c> says ("the default folder").</summary>
    public string Describe(T value)
    {
        if (Descriptor.Format is { } format) return format(value);
        if (Descriptor.Choices?.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value)) is { } choice) return choice.Label;
        return value switch
        {
            null => "none",
            bool b => b ? "On" : "Off",
            int i => Descriptor.Range?.Unit is { } u ? $"{i.ToString(CultureInfo.CurrentCulture)} {u}" : i.ToString(CultureInfo.CurrentCulture),
            decimal d => Descriptor.Range?.Unit is { } u2 ? $"{d.ToString("0.##", CultureInfo.CurrentCulture)} {u2}" : d.ToString("0.##", CultureInfo.CurrentCulture),
            string s when s.Length == 0 => "empty",
            _ => value.ToString() ?? "",
        };
    }

    private IRowEditor CreateEditor(RowContext rowContext)
    {
        var d = Descriptor;
        switch (d.Hint)
        {
            case EditorHint.Custom:
                return _row.CustomEditor?.Invoke(rowContext) ?? throw new InvalidOperationException($"{d.Key} has the Custom hint but its row has no custom editor");
            case EditorHint.Toggle when this is IRowBinding<bool> b:
                return new ToggleEditor(b);
            case EditorHint.Choice:
                return _row.EffectiveLayout(d) == ChoiceLayout.Cards ? new ChoiceCards<T>(this) : new Segments<T>(this);
            case EditorHint.Number:
                return new SliderWithBox<T>(this);
            case EditorHint.Text when this is IRowBinding<string> s:
                return new TextEditor(s);
            default:
                throw new InvalidOperationException($"{d.Key}: no generic editor for the hint {d.Hint} and the type {typeof(T).Name}");
        }
    }

    private void OnSourceChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnSourceChanged);
            return;
        }
        var value = _source.Current;
        _typedEditor?.Show(value);
        // The value moved (an undo, another writer): an earlier refusal or invalid entry no longer applies.
        _entryMessage = null;
        _commitMessage = null;
        UpdateMessage();
        UpdateReset();
        ValueChanged?.Invoke();
    }

    private void OnHistoryStepChanged() => UpdateEnabled();

    private void OnStatusChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnStatusChanged);
            return;
        }
        UpdateMessage();
        RaiseStatusChanged();
    }

    public override Attention StatusAttention => _enabled ? _status?.Attention ?? Attention.None : Attention.None;

    private void UpdateEnabled()
    {
        bool on = IsRowEnabled;
        View.Opacity = _enabled ? 1 : 0.45;
        // A row that takes no input only for a moment (its commit, an undo) looks the same; one that is off is dimmed.
        View.Classes.Set("inert", !on);
        if (on == View.IsEnabled) return;
        if (!on && Ui.FocusedIn(View) is { } focused)
        {
            // Disabling the row takes the keyboard focus away from its control (Avalonia 12, FRICTION P13-15); it comes
            // back when the row takes input again, unless the person has moved it meanwhile.
            _focusToRestore = focused;
            _focusWasVisible = Ui.IsFocusVisible(focused);
        }
        View.IsEnabled = on;
        if (on && _focusToRestore is { } restore)
        {
            _focusToRestore = null;
            RestoreFocus(restore, _focusWasVisible);
        }
    }

    private void RestoreFocus(IInputElement element, bool visible)
    {
        var top = TopLevel.GetTopLevel(View);
        var now = top?.FocusManager?.GetFocusedElement();
        // Moved elsewhere meanwhile (a click on another row, Tab from the window): leave it there.
        if (now != null && !ReferenceEquals(now, element) && !ReferenceEquals(now, top)) return;
        var method = visible ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        if (element is Control c && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Focusable && c.IsAttachedToVisualTree() && c.GetVisualAncestors().Contains(View))
        {
            c.Focus(method);
            return;
        }
        if (FocusTarget is { } target) Ui.FocusControl(target, method);
    }

    private void UpdateReset()
    {
        bool show = !EqualityComparer<T>.Default.Equals(_source.Current, Descriptor.Default);
        if (!show)
        {
            // Reset pressed with the keyboard: the focus goes to the row's control before the button hides itself.
            if (_editor.FocusTarget is { } target) Ui.HandOverFocus(_reset, target);
            if (ReferenceEquals(_focusToRestore, _reset)) _focusToRestore = _editor.FocusTarget;
        }
        // Hidden without changing the layout: the column keeps its width.
        _reset.Opacity = show ? 1 : 0;
        _reset.IsHitTestVisible = show;
        _reset.Focusable = show;
        _reset.IsTabStop = show;
    }

    private void UpdateMessage() => ShowMessage(_entryMessage ?? _commitMessage ?? _status?.Message);
}
