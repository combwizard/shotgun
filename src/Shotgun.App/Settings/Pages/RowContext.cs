using Avalonia.Controls;
using Shotgun.App.Shell;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Pages;

/// <summary>
/// The typed connection between a row's control and its setting (docs/SETTINGS.md 4.1, 4.4, 6). Every editor, generic
/// or bespoke, commits through it, so validation, the gates, undo recording and the message under the row are the
/// same for all of them.
/// </summary>
internal interface IRowBinding<T>
{
    SettingDescriptor<T> Descriptor { get; }

    /// <summary>Where the value is read and written (the lens over the settings, or the row's own source).</summary>
    IValueSource<T> Source { get; }

    /// <summary>The value source's current value.</summary>
    T Value { get; }

    /// <summary>Raised on the UI thread when <see cref="Value"/> changed (from this row or any other writer).</summary>
    event Action? ValueChanged;

    /// <summary>
    /// Validates and commits <paramref name="value"/> (through the gates) and records it for undo. An invalid value
    /// is not committed: its message shows under the row and the setting keeps its last valid value. A refusal shows
    /// its reason under the row; the editor then shows <see cref="Value"/> again. <paramref name="group"/>: one object
    /// per slider drag or per focus stay in a box (one undo entry); null otherwise.
    /// </summary>
    Task<CommitResult> CommitAsync(T value, object? group = null);

    /// <summary>An entry the control cannot turn into a value yet (shown under the row until the next commit).</summary>
    void ShowEntryMessage(Validation? message);
}

/// <summary>A row's control (docs/SETTINGS.md 6): what the row puts in its control column, and how it is focused.</summary>
internal interface IRowEditor
{
    Control View { get; }

    /// <summary>What gets the keyboard focus after a deep link, an undo or a redo.</summary>
    Control FocusTarget { get; }

    /// <summary>Drawn under the row's text across the row (choice cards), instead of in the control column.</summary>
    bool BelowText { get; }
}

/// <summary>
/// An editor that holds something while it is in use (a shortcut field pauses the capture hotkey while it records):
/// told when its screen is hidden, and disposed with its row (the window closing). It lets go of it in both.
/// </summary>
internal interface IRowEditorLifetime : IDisposable
{
    void OnScreenHidden();
}

/// <summary>A typed row control. <see cref="Drive"/> is the harness's entry point: it sets the value through the
/// control, exactly as input would (the control's own handler commits it).</summary>
internal interface IRowEditor<T> : IRowEditor
{
    /// <summary>Shows a value without committing it.</summary>
    void Show(T value);

    void Drive(T value);
}

/// <summary>What a custom editor or a status provider of a row gets (docs/SETTINGS.md 4.2).</summary>
internal sealed class RowContext
{
    private readonly object _binding;

    public RowContext(ScreenContext screen, SettingDescriptor descriptor, object binding)
    {
        Screen = screen ?? throw new ArgumentNullException(nameof(screen));
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
    }

    public ScreenContext Screen { get; }

    public SettingDescriptor Descriptor { get; }

    public SettingsService Settings => Screen.Settings;

    public AppServices Services => Screen.Services;

    /// <summary>The row's typed binding; T must be the descriptor's value type.</summary>
    public IRowBinding<T> Binding<T>() => _binding as IRowBinding<T>
        ?? throw new InvalidOperationException($"{Descriptor.Key} is not a setting of type {typeof(T).Name}");
}
