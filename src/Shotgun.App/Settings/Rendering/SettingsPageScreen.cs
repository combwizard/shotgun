using Avalonia.Controls;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Shell;

namespace Shotgun.App.Settings.Rendering;

/// <summary>
/// Every settings page as a screen (docs/SETTINGS.md 2.3), implemented once over a <see cref="SettingsPage"/>
/// descriptor. The page is built (plain data) when the screen is created; its rows only on the first visit. Its
/// attention (the rail's dot) is the hub's state for the page's id and its sections, and, once the rows are built, the
/// worst of their status providers: every "On this page" dot then has its rail dot too (docs/SETTINGS.md 2.5).
/// </summary>
internal sealed class SettingsPageScreen : ISettingsScreen
{
    private readonly AttentionHub _hub;
    private PageView? _view;

    public SettingsPageScreen(SettingsPage page, AttentionHub hub)
    {
        Page = page ?? throw new ArgumentNullException(nameof(page));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _hub.Changed += OnHubChanged;
    }

    public SettingsPage Page { get; }

    public string Id => Page.Id;

    public string Title => Page.Title;

    public string Glyph => Page.Glyph;

    public Attention Attention => _view == null ? _hub.ForScreen(Page.Id) : Attention.Worst(_hub.ForScreen(Page.Id), _view.RowsAttention);

    public event Action? AttentionChanged;

    /// <summary>The view, once built (harness).</summary>
    public PageView? View => _view;

    public Control CreateView(ScreenContext context)
    {
        if (_view != null) throw new InvalidOperationException($"the view of '{Id}' was already created");
        _view = new PageView(Page, context, _hub.Get);
        _view.RowsAttentionChanged += OnRowsAttentionChanged;
        if (!_view.RowsAttention.IsNone) AttentionChanged?.Invoke();
        return _view;
    }

    public void OnActivated() => _view?.OnActivated();

    public void OnDeactivated() => _view?.OnDeactivated();

    public bool Contains(string anchorOrKey) =>
        Page.Sections.Any(s => s.Id == anchorOrKey || s.Rows.Any(r => r.Id == anchorOrKey));

    public bool Reveal(string anchorOrKey, bool focus, bool flash) => _view?.Reveal(anchorOrKey, focus, flash) ?? false;

    /// <summary>An undo or redo of a row on this page was refused: the reason goes under the row.</summary>
    public void ShowRefusal(string key, string error)
    {
        if (_view?.Rows.TryGetValue(key, out var row) == true && row is IRefusable r) r.ShowRefusal(error);
    }

    public void Dispose()
    {
        _hub.Changed -= OnHubChanged;
        if (_view != null)
        {
            _view.RowsAttentionChanged -= OnRowsAttentionChanged;
            _view.Dispose();
        }
        _view = null;
    }

    private void OnHubChanged(string key)
    {
        if (AttentionHub.ScreenOf(key) == Page.Id) AttentionChanged?.Invoke();
    }

    private void OnRowsAttentionChanged() => AttentionChanged?.Invoke();
}

/// <summary>A row that can show the refusal of an undo or redo.</summary>
internal interface IRefusable
{
    void ShowRefusal(string error);
}
