using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Shell;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Rendering;

/// <summary>
/// The generic renderer's output for one settings page (docs/SETTINGS.md 2.1, 2.4, 4.2, 5): "On this page" (196 px,
/// 132 below a window width of 1180, hidden below 900), the page header above the scroll area (so anchors need no
/// offset and a focused row is never under it), and the cards with their rows. Tracks the highlighted section while
/// scrolling, pins it after a click until the user scrolls, and flashes a revealed card.
/// </summary>
internal sealed class PageView : Grid, IDisposable
{
    public const double ContentMaxWidth = 940;
    public const double FlashSeconds = 0.9;
    private static readonly double[] NarrowAt = [1180, 900];

    private readonly SettingsPage _page;
    private readonly ScreenContext _context;
    private readonly Func<string, Attention> _attention;
    private readonly List<SectionView> _sections = [];
    private readonly Dictionary<string, RowView> _rows = new(StringComparer.Ordinal);
    private readonly ListBox _anchors;
    private readonly Border _anchorsColumn;
    private readonly TextBlock _anchorsLabel;
    private readonly StackPanel _header;
    private readonly StackPanel _cards;
    private readonly LeftColumn _cardsColumn;
    private bool _syncingAnchors;
    private bool _userScrolling;
    private bool _clearPosted;
    private bool _pinned;
    private bool _revealing;
    private double _windowWidth = double.NaN;

    public PageView(SettingsPage page, ScreenContext context, Func<string, Attention> attention)
    {
        _page = page ?? throw new ArgumentNullException(nameof(page));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _attention = attention ?? throw new ArgumentNullException(nameof(attention));
        ColumnDefinitions = new ColumnDefinitions("196,*");
        RowDefinitions = new RowDefinitions("Auto,*");

        // ---- "On this page"
        _anchorsLabel = Ui.Label("On this page", 11, FontWeight.Bold, 0.14, "TextSecondary");
        _anchorsLabel.Margin = new Thickness(14, 0, 0, 8);
        _anchors = new ListBox { Classes = { "anchors" }, SelectionMode = SelectionMode.Single };
        Avalonia.Automation.AutomationProperties.SetName(_anchors, "On this page");
        _anchorsColumn = new Border
        {
            Padding = new Thickness(12, 30, 4, 0),
            Child = new StackPanel { Children = { _anchorsLabel, _anchors } },
        };
        Grid.SetRowSpan(_anchorsColumn, 2);
        Children.Add(_anchorsColumn);

        // ---- header (does not scroll)
        var title = new TextBlock { FontSize = 20, TextWrapping = TextWrapping.Wrap };
        var titleRun = new Run(page.Title) { FontSize = 20, FontWeight = FontWeight.SemiBold };
        titleRun.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("TextPrimary"));
        var gap = new InlineUIContainer(new Border { Width = 12 }); // 12 px between the title and the subtitle, on one baseline
        var subtitleRun = new Run(page.Subtitle) { FontSize = 13, FontWeight = FontWeight.Normal };
        subtitleRun.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("TextSecondary"));
        title.Inlines = [titleRun, gap, subtitleRun];
        var intro = Ui.Text(page.Intro, 13, FontWeight.Normal, "TextSecondary", wrap: true);
        intro.MaxWidth = 620;
        intro.LineHeight = 13 * 1.45;
        intro.HorizontalAlignment = HorizontalAlignment.Left;
        intro.Margin = new Thickness(0, 6, 0, 0);
        intro.IsVisible = !string.IsNullOrEmpty(page.Intro);
        _header = new StackPanel { MaxWidth = ContentMaxWidth, HorizontalAlignment = HorizontalAlignment.Left, Children = { title, intro } };
        Header = _header;
        Grid.SetColumn(_header, 1);
        Children.Add(_header);

        // ---- cards
        _cards = new StackPanel();
        _cardsColumn = new LeftColumn { Child = _cards, MaxChildWidth = ContentMaxWidth + 56 };
        Scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _cardsColumn,
        };
        Grid.SetColumn(Scroller, 1);
        Grid.SetRow(Scroller, 1);
        Children.Add(Scroller);

        foreach (var section in page.Sections) _sections.Add(BuildSection(section));

        // Tracking, pinning and the user's own scrolling (wheel, keys, the scroll bar). A pinned highlight lets go only
        // when the offset really moves because of the person: a key that goes to a control (Space on a switch, arrows in
        // a list) and moves nothing, or a page too short to scroll, keeps it.
        Scroller.ScrollChanged += (_, e) =>
        {
            if (_userScrolling && Math.Abs(e.OffsetDelta.Y) > 0.01) Unpin();
            Track();
        };
        Scroller.AddHandler(PointerWheelChangedEvent, (_, _) => MarkUserScrolling(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.PageDown or Key.PageUp or Key.Down or Key.Up or Key.Home or Key.End or Key.Space) MarkUserScrolling();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<ScrollBar>(includeSelf: true) != null) MarkUserScrolling();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(PointerMovedEvent, (_, e) =>
        {
            // Dragging the scroll bar's thumb: every move is the person's.
            if (e.Source is Visual v && v.FindAncestorOfType<ScrollBar>(includeSelf: true) != null && e.GetCurrentPoint(v).Properties.IsLeftButtonPressed) MarkUserScrolling();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _anchors.SelectionChanged += (_, _) =>
        {
            if (_syncingAnchors || _anchors.SelectedIndex < 0) return;
            // A click or an arrow key in the list: scroll the card to the top, flash it, pin the highlight.
            RevealSection(_sections[_anchors.SelectedIndex], flash: true);
            _pinned = true;
        };
        _context.Settings.Changed += OnSettingsChanged;
        _context.Services.Attention.Changed += OnAttentionChanged;
        RefreshDots();
    }

    public ScrollViewer Scroller { get; }

    public ListBox Anchors => _anchors;

    public Control Header { get; }

    public SettingsPage Page => _page;

    public bool IsPinned => _pinned;

    public bool AnchorsVisible => _anchorsColumn.IsVisible;

    public double AnchorsWidth => ColumnDefinitions[0].Width.Value;

    public IReadOnlyDictionary<string, RowView> Rows => _rows;

    public IReadOnlyList<string> SectionIds => _sections.Select(s => s.Section.Id).ToList();

    /// <summary>The card of a section (harness: positions and the flash).</summary>
    public Border CardOf(string sectionId) => Find(sectionId).Card;

    public double FlashOpacityOf(string sectionId) => Find(sectionId).Flash.Opacity;

    public bool DotShown(string sectionId) => Find(sectionId).Dot.IsVisible;

    /// <summary>The "On this page" entry's automation help text: its dot's reason, or null (harness).</summary>
    public string? EntryHelpText(string sectionId) => Avalonia.Automation.AutomationProperties.GetHelpText(Find(sectionId).Entry);

    /// <summary>The "On this page" entry of a section (harness).</summary>
    public ListBoxItem EntryOf(string sectionId) => Find(sectionId).Entry;

    public string? SectionMessage(string sectionId) => Find(sectionId).Message.IsVisible ? Find(sectionId).Message.Text : null;

    /// <summary>Each section's top in the scrolled content.</summary>
    public IReadOnlyList<double> SectionTops()
    {
        var tops = new List<double>(_sections.Count);
        foreach (var s in _sections) tops.Add(s.Host.TranslatePoint(default, _cards)?.Y ?? 0);
        return tops;
    }

    public bool Contains(string anchorOrKey) => _rows.ContainsKey(anchorOrKey) || _sections.Any(s => s.Section.Id == anchorOrKey);

    /// <summary>Scrolls to a section or a row, optionally flashes its card and focuses the row's control.</summary>
    public bool Reveal(string anchorOrKey, bool focus, bool flash)
    {
        var section = _sections.FirstOrDefault(s => s.Section.Id == anchorOrKey)
            ?? _sections.FirstOrDefault(s => s.Section.Rows.Any(r => r.Id == anchorOrKey));
        if (section == null) return false;
        RevealSection(section, flash);
        _pinned = true;
        SyncAnchors(_sections.IndexOf(section));
        if (focus && _rows.TryGetValue(anchorOrKey, out var row) && row.FocusTarget is { } target)
            Ui.FocusControl(target);
        return true;
    }

    /// <summary>The user scrolled (wheel, key, scroll bar): the highlight follows the scroll position again.</summary>
    public void Unpin()
    {
        if (!_pinned || _revealing) return;
        _pinned = false;
        Dispatcher.UIThread.Post(Track, DispatcherPriority.Background);
    }

    /// <summary>
    /// Input that may scroll (a wheel turn, a scrolling key, the scroll bar): a change of the offset until this input has
    /// been handled, its layout pass included, is the person's and unpins the highlight. Cleared at background priority,
    /// after the layout that a key's bring-into-view runs in.
    /// </summary>
    private void MarkUserScrolling()
    {
        _userScrolling = true;
        if (_clearPosted) return;
        _clearPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _userScrolling = false;
            _clearPosted = false;
        }, DispatcherPriority.Background);
    }

    /// <summary>The worst attention of the page's rows' status providers (a row that is off raises none): the screen
    /// folds it into the rail's dot, so a section's dot never shows without the rail's.</summary>
    public Attention RowsAttention => _rows.Values.Aggregate(Attention.None, (a, r) => Attention.Worst(a, r.StatusAttention));

    /// <summary>Raised when <see cref="RowsAttention"/> may have changed.</summary>
    public event Action? RowsAttentionChanged;

    /// <summary>The window's width decides the "On this page" column and the side padding (docs/SETTINGS.md 2.1).</summary>
    public void ApplyWindowWidth(double width)
    {
        if (width == _windowWidth) return;
        _windowWidth = width;
        bool narrow = width < NarrowAt[0];
        bool hidden = width < NarrowAt[1];
        double side = narrow ? 20 : 28;
        ColumnDefinitions[0].Width = new GridLength(hidden ? 0 : narrow ? 132 : 196);
        _anchorsColumn.IsVisible = !hidden;
        _anchors.Classes.Set("narrow", narrow);
        _header.Margin = new Thickness(side, 28, side, 16);
        _cards.Margin = new Thickness(side, 0, side, 64);
        _cardsColumn.MaxChildWidth = ContentMaxWidth + 2 * side;
    }

    public void OnActivated() => OnSettingsChanged(new SettingsChange(_context.Settings.Current, _context.Settings.Current, "", ChangeOrigin.Ui));

    /// <summary>Another screen is shown: editors in use let go (a recording shortcut field resumes the hotkey).</summary>
    public void OnDeactivated()
    {
        foreach (var r in _rows.Values) r.OnScreenHidden();
    }

    public void Dispose()
    {
        _context.Settings.Changed -= OnSettingsChanged;
        _context.Services.Attention.Changed -= OnAttentionChanged;
        foreach (var r in _rows.Values) r.Dispose();
    }

    // ------------------------------------------------------------------ building

    private SectionView BuildSection(SettingsSection section)
    {
        var heading = Ui.Label(section.Heading, 11, FontWeight.Bold, 0.14, "TextSoft");
        heading.VerticalAlignment = VerticalAlignment.Center;
        heading.Margin = new Thickness(0, 0, 12, 0);
        var head = new WrapPanel { Margin = new Thickness(0, 0, 0, 2), Children = { heading } };
        if (!string.IsNullOrEmpty(section.Caption))
        {
            var caption = Ui.Text(section.Caption, 12, FontWeight.Normal, "TextSecondary", wrap: true);
            caption.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(caption);
        }
        var body = new StackPanel { Children = { head } };
        bool first = true;
        foreach (var row in section.Rows)
        {
            RowView view = row switch
            {
                SettingRow s => s.Descriptor.Accept(new RowFactory(s, _context, first)),
                InfoRow i => new InfoRowView(i, _context, first),
                _ => throw new InvalidOperationException($"unknown row type {row.GetType().Name}"),
            };
            if (!_rows.TryAdd(row.Id, view)) throw new InvalidOperationException($"the row '{row.Id}' is on the page '{_page.Id}' twice");
            view.StatusChanged += OnRowStatusChanged;
            body.Children.Add(view.View);
            first = false;
        }
        var message = Ui.Text(null, 12, FontWeight.Normal, "WarningText", wrap: true);
        message.FontStyle = FontStyle.Italic;
        message.IsVisible = false;
        message.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(message);

        var card = new Border { Classes = { "card" }, Child = body };
        // The flash: an accent border and a ring that fade over 0.9 s (docs/SETTINGS.md 2.4). Drawn over the card,
        // never hit-tested.
        var flash = new Border
        {
            Classes = { "flash" },
            Margin = new Thickness(-3),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(11),
            IsHitTestVisible = false,
            Opacity = 0,
            Child = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) },
        };
        Ui.Bind(flash, Border.BorderBrushProperty, "AccentRing");
        Ui.Bind((Border)flash.Child, Border.BorderBrushProperty, "Accent");
        var host = new Panel { Margin = new Thickness(0, 0, 0, 16), Children = { card, flash } };
        _cards.Children.Add(host);

        // The "On this page" entry, with its attention dot (8 px, a 2 px ring in the column's colour).
        var entryText = new TextBlock { Text = section.Heading, Classes = { "anchorText" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var dot = new Ellipse { Width = 12, Height = 12, StrokeThickness = 2, IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        Ui.Bind(dot, Shape.StrokeProperty, "Bg2");
        var entry = new ListBoxItem { Content = new DockPanel { Children = { WithDock(dot, Dock.Right), entryText } } };
        Avalonia.Automation.AutomationProperties.SetName(entry, section.Heading);
        _anchors.Items.Add(entry);
        var view2 = new SectionView(section, host, card, flash, message, entry, dot);
        UpdateSectionMessage(view2, _context.Settings.Current);
        return view2;
    }

    private static Control WithDock(Control c, Dock dock)
    {
        DockPanel.SetDock(c, dock);
        return c;
    }

    private sealed class RowFactory(SettingRow row, ScreenContext context, bool first) : ISettingVisitor<RowView>
    {
        public RowView Visit<T>(SettingDescriptor<T> descriptor) => new SettingRowView<T>(row, descriptor, context, first);
    }

    private SectionView Find(string sectionId) => _sections.FirstOrDefault(s => s.Section.Id == sectionId)
        ?? throw new ArgumentException($"no section '{sectionId}' on the page '{_page.Id}'", nameof(sectionId));

    // ------------------------------------------------------------------ tracking, reveal, flash

    private void Track()
    {
        if (_pinned) return;
        var index = AnchorSelection.Select(SectionTops(), Scroller.Offset.Y, Scroller.Viewport.Height, Scroller.Extent.Height);
        SyncAnchors(index);
    }

    private void SyncAnchors(int index)
    {
        if (_anchors.SelectedIndex == index) return;
        _syncingAnchors = true;
        try
        {
            _anchors.SelectedIndex = index;
        }
        finally
        {
            _syncingAnchors = false;
        }
    }

    private void RevealSection(SectionView section, bool flash)
    {
        _revealing = true;
        try
        {
            UpdateLayout();
            double top = section.Host.TranslatePoint(default, _cards)?.Y ?? 0;
            // BringIntoView scrolls as little as it can; an anchor puts the card's top 20 px below the viewport's top.
            Scroller.Offset = new Vector(Scroller.Offset.X, AnchorSelection.RevealOffset(top, Scroller.Viewport.Height, Scroller.Extent.Height));
        }
        finally
        {
            _revealing = false;
        }
        if (flash) Flash(section);
    }

    private void Flash(SectionView section)
    {
        var f = section.Flash;
        f.Transitions = null;
        f.Opacity = 1;
        if (_context.Services.ReducedMotion)
        {
            // Reduced motion: the ring shows, then goes, without a fade.
            DispatcherTimer.RunOnce(() => f.Opacity = 0, TimeSpan.FromSeconds(FlashSeconds));
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            f.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromSeconds(FlashSeconds), Easing = new Avalonia.Animation.Easings.CubicEaseIn() }];
            f.Opacity = 0;
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ state

    private void OnSettingsChanged(SettingsChange change)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSettingsChanged(change));
            return;
        }
        var s = _context.Settings.Current;
        foreach (var r in _rows.Values) r.OnSettingsChanged(s);
        foreach (var sec in _sections) UpdateSectionMessage(sec, s);
    }

    private static void UpdateSectionMessage(SectionView view, AppSettings settings)
    {
        var problems = view.Section.Validate?.Invoke(settings) ?? [];
        view.Message.IsVisible = problems.Count > 0;
        view.Message.Text = string.Join(Environment.NewLine, problems.Select(p => p.Message));
    }

    private void OnAttentionChanged(string key)
    {
        if (AttentionHub.ScreenOf(key) == _page.Id) RefreshDots();
    }

    private void OnRowStatusChanged()
    {
        RefreshDots();
        RowsAttentionChanged?.Invoke();
    }

    private void RefreshDots()
    {
        foreach (var s in _sections)
        {
            // The hub's state for the section or one of its rows ("output#folder", "output#spool"), pushed by the
            // services, and the section's rows' own status providers.
            var a = _attention($"{_page.Id}#{s.Section.Id}");
            foreach (var row in s.Section.Rows)
            {
                a = Attention.Worst(a, _attention($"{_page.Id}#{row.Id}"));
                if (_rows.TryGetValue(row.Id, out var view)) a = Attention.Worst(a, view.StatusAttention);
            }
            s.Dot.IsVisible = !a.IsNone;
            Ui.Bind(s.Dot, Shape.FillProperty, a.Level == AttentionLevel.Error ? "Error" : "Warning");
            ToolTip.SetTip(s.Entry, a.IsNone ? null : $"{s.Section.Heading}: {a.Reason}");
            // Not by colour or a tooltip alone: a screen reader reads the reason with the entry.
            Avalonia.Automation.AutomationProperties.SetHelpText(s.Entry, a.Describe());
        }
    }

    private sealed record SectionView(SettingsSection Section, Panel Host, Border Card, Border Flash, TextBlock Message, ListBoxItem Entry, Ellipse Dot);
}
