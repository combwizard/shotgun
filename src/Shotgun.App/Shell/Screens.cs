using Avalonia.Controls;
using Shotgun.Core.Settings;

namespace Shotgun.App.Shell;

/// <summary>How urgent a screen's or a section's state is (docs/SETTINGS.md 2.5): amber "needs attention", red "broken".</summary>
internal enum AttentionLevel
{
    None,
    Warning,
    Error,
}

/// <summary>An attention state with its one-line reason (state is never shown by colour alone).</summary>
internal sealed record Attention(AttentionLevel Level, string? Reason)
{
    public static Attention None { get; } = new(AttentionLevel.None, null);

    public static Attention Warning(string reason) => new(AttentionLevel.Warning, reason);

    public static Attention Error(string reason) => new(AttentionLevel.Error, reason);

    public bool IsNone => Level == AttentionLevel.None;

    /// <summary>The state in words, for automation (the dot's colour is not the only cue): "Needs attention: ...",
    /// "Not working: ...", or null when there is nothing to say.</summary>
    public string? Describe() => Level switch
    {
        AttentionLevel.Warning => "Needs attention: " + Reason,
        AttentionLevel.Error => "Not working: " + Reason,
        _ => null,
    };

    /// <summary>The more urgent of two states (the first one on a tie).</summary>
    public static Attention Worst(Attention a, Attention b) => b.Level > a.Level ? b : a;
}

/// <summary>
/// One screen of the main window (docs/SETTINGS.md 2.3): a settings page or a hand-built screen. Created when the
/// window opens (the rail needs its title and glyph), its view only on the first visit; the view is kept while the
/// window is open and the screen is disposed with the window.
/// </summary>
internal interface IScreen : IDisposable
{
    /// <summary>Stable: deep links and state.json use it ("general", "status").</summary>
    string Id { get; }

    string Title { get; }

    /// <summary>A Segoe Fluent Icons code point.</summary>
    string Glyph { get; }

    /// <summary>Called once, on the first visit.</summary>
    Control CreateView(ScreenContext context);

    /// <summary>The screen became visible.</summary>
    void OnActivated();

    /// <summary>Another screen is shown; a heavy screen drops what it can.</summary>
    void OnDeactivated();

    Attention Attention { get; }

    event Action? AttentionChanged;
}

/// <summary>
/// A screen that holds settings rows (docs/SETTINGS.md 2.4, 4.4): deep links, undo and redo find a row through it.
/// </summary>
internal interface ISettingsScreen : IScreen
{
    /// <summary>The section ids and the setting keys on this screen.</summary>
    bool Contains(string anchorOrKey);

    /// <summary>
    /// Scrolls to a section or a row (by section id or setting key), flashes its card when <paramref name="flash"/>
    /// (deep links; not after an undo) and, for a row, focuses its control when <paramref name="focus"/>. False when
    /// the screen has no such anchor. The view must have been created.
    /// </summary>
    bool Reveal(string anchorOrKey, bool focus, bool flash);

    /// <summary>An undo or redo of a row on this screen was refused (a gate): the reason goes under the row.</summary>
    void ShowRefusal(string key, string error);
}

/// <summary>What a screen factory is registered with in <c>AppHost.Compose</c>.</summary>
/// <param name="Order">Rail order (lower first); screens <paramref name="AtBottom"/> are placed at the bottom of the rail.</param>
internal sealed record ScreenRegistration(string Id, int Order, bool AtBottom, Func<IScreen> Create);

/// <summary>What a screen gets when its view is built (docs/SETTINGS.md 2.3). Screens stop their work when they are
/// disposed (the window closing).</summary>
/// <param name="HistoryStepPending">Set while an undo or redo that did not complete at once is running: every row takes
/// no input meanwhile (docs/SETTINGS.md 4.4).</param>
internal sealed record ScreenContext(SettingsService Settings, SettingsHistory History, AppServices Services, PendingFlag HistoryStepPending);

/// <summary>A yes / no state with a change event, UI thread only.</summary>
internal sealed class PendingFlag
{
    public bool IsSet { get; private set; }

    /// <summary>Raised when <see cref="IsSet"/> changed.</summary>
    public event Action? Changed;

    public void Set(bool value)
    {
        if (value == IsSet) return;
        IsSet = value;
        Changed?.Invoke();
    }
}
