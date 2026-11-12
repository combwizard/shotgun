using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Shotgun.App.Editor;
using Shotgun.App.Theme;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;

namespace Shotgun.App.Harness;

/// <summary>
/// The hidden window the accent sample sheets are built in (--selftest-theme): ours, cloaked and off every monitor,
/// never activated, so its controls get the application's styles and theme without anything appearing on screen. The
/// sheet sits in a canvas, so it is laid out at its full size however small the window is (Avalonia caps a
/// size-to-content window at the screen), inside its own layer manager, whose adorner layer holds the focus ring. The
/// sheets are rendered from that layer manager with <see cref="RenderTargetBitmap"/>: synthetic content only, never a
/// screen grab.
/// </summary>
internal sealed class SampleSheetWindow : Window
{
    private readonly VisualLayerManager _layers = new() { EnableAdornerLayer = true };

    public SampleSheetWindow()
    {
        Title = "Shotgun accent samples";
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Width = 400;
        Height = 300;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(-32000, -32000);
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        Content = new Canvas { Children = { _layers } };
    }

    public nint Hwnd => TryGetPlatformHandle()?.Handle ?? 0;

    /// <summary>What is rendered; points for pixel checks are relative to it.</summary>
    public Visual Surface => _layers;

    public Control? Sheet
    {
        get => (_layers.Child as Border)?.Child;
        set
        {
            if (value == null)
            {
                _layers.Child = null;
                return;
            }
            var page = new Border { Child = value };
            page.Bind(Border.BackgroundProperty, page.GetResourceObservable("Bg2"));
            _layers.Child = page;
        }
    }

    /// <summary>Shows the window cloaked at -32000 (like the parked toast), so its tree is laid out and styled.</summary>
    public void ShowParked()
    {
        Shell.ToolWindows.Pin(this);
        Show();
        Dwm.Cloak(Hwnd, true);
        Dwm.SetNoActivate(Hwnd);
    }

    /// <summary>The sheet at <paramref name="scale"/> device pixels per DIP, as a 96 DPI bitmap (adorners included).</summary>
    public WriteableBitmap Render(double scale)
    {
        UpdateLayout();
        return Snapshot(_layers, scale);
    }

    /// <summary>
    /// Renders <paramref name="visual"/> at <paramref name="scale"/> and returns it as a 96 DPI bitmap of that many
    /// pixels. An <see cref="Image"/> draws only the top-left part of a RenderTargetBitmap whose DPI is not 96
    /// (FRICTION P9-5), so sheets and the toolbar shot are copied into plain 96 DPI bitmaps and shown at 1/scale.
    /// </summary>
    public static unsafe WriteableBitmap Snapshot(Visual visual, double scale)
    {
        ArgumentNullException.ThrowIfNull(visual);
        var size = visual.Bounds.Size;
        var px = new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        using var rtb = new RenderTargetBitmap(px, new Vector(96 * scale, 96 * scale));
        rtb.Render(visual);
        var copy = new WriteableBitmap(px, new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var fb = copy.Lock())
        {
            rtb.CopyPixels(new PixelRect(px), fb.Address, fb.RowBytes * px.Height, fb.RowBytes);
        }
        return copy;
    }
}

/// <summary>One accent sample sheet (docs/SETTINGS.md 5.1, 9): the controls the theme self-test samples.</summary>
internal sealed class AccentSampleSheet
{
    public const double Width = 1160;

    private AccentSampleSheet(Control root, ToggleSwitch toggle, Slider slider, Button accentButton, Button focusButton, Image toolbar, SelectionSample selection)
    {
        Root = root;
        Switch = toggle;
        Slider = slider;
        AccentButton = accentButton;
        FocusButton = focusButton;
        Toolbar = toolbar;
        Selection = selection;
    }

    public Control Root { get; }

    public ToggleSwitch Switch { get; }

    public Slider Slider { get; }

    public Button AccentButton { get; }

    /// <summary>The control that gets the keyboard focus ring.</summary>
    public Button FocusButton { get; }

    public Image Toolbar { get; }

    public SelectionSample Selection { get; }

    /// <summary>
    /// Builds a sheet: (a) a settings card in the geometry of docs/SETTINGS.md 5.3, (b) the editor toolbar as rendered
    /// by the real toolbar (<paramref name="toolbarImage"/>), (c) a selection frame and annotation strokes in the fixed
    /// accent over a generated pattern (<paramref name="annotated"/>). Labelled with the candidate and its values.
    /// </summary>
    public static AccentSampleSheet Build(AccentCandidate candidate, Palette palette, Bitmap toolbarImage, Size toolbarSize, Bitmap annotated, Size annotatedSize)
    {
        string theme = palette.Variant == Avalonia.Styling.ThemeVariant.Light ? "Light" : "Dark";
        var title = Text($"Accent sample: {candidate.Name}", 20, FontWeight.SemiBold, "TextPrimary");
        var subtitle = Text($"{theme} theme   ·   Accent {Palette.Hex(palette.Accent)}   ·   TextOnAccent {Palette.Hex(palette.TextOnAccent)} ({Palette.Contrast(palette.TextOnAccent, palette.Accent):F1}:1)   ·   " +
            $"dark {Palette.Hex(candidate.Dark)} / light {Palette.Hex(candidate.Light)}   ·   overlay and annotations always {Palette.Hex(candidate.Dark)}", 13, FontWeight.Normal, "TextSecondary");
        subtitle.Margin = new Thickness(0, 4, 0, 0);
        var header = new StackPanel { Children = { title, subtitle } };

        // (a) the settings card
        var toggle = new ToggleSwitch { IsChecked = true, OnContent = null, OffContent = null, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = 1, Maximum = 120, Value = 30, Width = 140, VerticalAlignment = VerticalAlignment.Center };
        var box = new TextBox
        {
            Text = "30",
            Width = 72,
            MinHeight = 34,
            Height = 34,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        Bind(box, TextBox.BackgroundProperty, "Bg1");
        Bind(box, TextBox.BorderBrushProperty, "Line");
        var unit = Text("s", 12, FontWeight.Normal, "TextSecondary");
        unit.Margin = new Thickness(8, 0, 0, 0);
        unit.VerticalAlignment = VerticalAlignment.Center;
        var sliderRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { slider, box, unit } };

        var neutral = TextButton("Open logs folder", accent: false);
        var accentButton = TextButton("Retry now", accent: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { neutral, accentButton } };

        var focus = TextButton("Record", accent: false);
        var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        foreach (var k in new[] { "Ctrl", "Shift", "S" }) caps.Children.Add(new Border { Classes = { "keycap" }, Child = new TextBlock { Text = k, FontSize = 12 } });
        var shortcut = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { caps, focus } };

        var choices = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Margin = new Thickness(0, 10, 0, 0) };
        var selected = ChoiceCard("In the editor window", "A window opens with the capture.", isSelected: true);
        var other = ChoiceCard("On the screen", "Annotate where you captured.", isSelected: false);
        Grid.SetColumn(other, 2);
        choices.Children.Add(selected);
        choices.Children.Add(other);

        var heading = Text("OUTPUT", 11, FontWeight.Bold, "TextSoft");
        heading.LetterSpacing = 11 * 0.14;
        heading.VerticalAlignment = VerticalAlignment.Center;
        var caption = Text("Where every capture goes", 12, FontWeight.Normal, "TextSecondary");
        caption.Margin = new Thickness(12, 0, 0, 0);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var cardHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4), Children = { heading, caption } };

        var rows = new StackPanel
        {
            Children =
            {
                cardHead,
                Row("Copy to the clipboard", "Every capture is copied as an image.", toggle, first: true),
                Row("Give up after", "How long a slow folder may take before the image waits in the spool.", sliderRow, first: false),
                Row("Where the tools are", "After you choose a region. Choice cards: selected and not.", choices, first: false, below: true),
                Row("Spool", "Neutral and accent buttons.", buttons, first: false),
                Row("Capture shortcut", "Key caps; the Record button has the keyboard focus ring.", shortcut, first: false),
            },
        };
        var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(18), Child = rows, Width = 600 };
        Bind(card, Border.BackgroundProperty, "Bg3");
        Bind(card, Border.BorderBrushProperty, "Line");

        // (c) the selection frame and annotations
        var selection = new SelectionSample(annotated, annotatedSize, candidate.Dark);
        var selectionBox = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Label("SELECTION AND ANNOTATIONS"),
                selection,
                Text($"Region frame, handles and the \"accent\" annotation colour ({Palette.Hex(candidate.Dark)}) over a generated test pattern.", 12, FontWeight.Normal, "TextSecondary"),
            },
        };
        ((TextBlock)selectionBox.Children[2]).TextWrapping = TextWrapping.Wrap;
        ((TextBlock)selectionBox.Children[2]).MaxWidth = annotatedSize.Width;

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,24,*") };
        var cardBox = new StackPanel { Spacing = 8, Children = { Label("SETTINGS CARD"), card } };
        top.Children.Add(cardBox);
        Grid.SetColumn(selectionBox, 2);
        top.Children.Add(selectionBox);

        // (b) the toolbar
        var toolbar = new Image { Source = toolbarImage, Width = toolbarSize.Width, Height = toolbarSize.Height, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapInterpolationMode(toolbar, BitmapInterpolationMode.HighQuality);
        var toolbarFrame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), ClipToBounds = true, Child = toolbar, HorizontalAlignment = HorizontalAlignment.Left };
        Bind(toolbarFrame, Border.BackgroundProperty, "Overlay");
        Bind(toolbarFrame, Border.BorderBrushProperty, "Line2");
        var toolbarBox = new StackPanel { Spacing = 8, Children = { Label("EDITOR TOOLBAR (Rectangle tool, medium stroke and the accent colour selected)"), toolbarFrame } };

        var root = new StackPanel { Width = Width, Margin = new Thickness(28, 24, 28, 28), Spacing = 22, Children = { header, top, toolbarBox } };
        return new AccentSampleSheet(root, toggle, slider, accentButton, focus, toolbar, selection);
    }

    private static Border Row(string name, string description, Control control, bool first, bool below = false)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Text(name, 13, FontWeight.Medium, "TextPrimary"));
        var d = Text(description, 12, FontWeight.Normal, "TextSecondary");
        d.TextWrapping = TextWrapping.Wrap;
        d.LineHeight = 12 * 1.4;
        text.Children.Add(d);
        Control content;
        if (below)
        {
            content = new StackPanel { Children = { text, control } };
        }
        else
        {
            var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(20, GridUnitType.Pixel), new ColumnDefinition(GridLength.Auto) { MinWidth = 230, MaxWidth = 300 }] };
            grid.Children.Add(text);
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 2);
            grid.Children.Add(control);
            content = grid;
        }
        var row = new Border { Padding = new Thickness(0, 12), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = content };
        Bind(row, Border.BorderBrushProperty, "Line");
        return row;
    }

    private static Border ChoiceCard(string title, string description, bool isSelected)
    {
        var t = Text(title, 13, FontWeight.SemiBold, "TextPrimary");
        var d = Text(description, 11.5, FontWeight.Normal, "TextSecondary");
        d.Margin = new Thickness(0, 2, 0, 0);
        var inner = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10), Child = new StackPanel { Children = { t, d } } };
        Bind(inner, Border.BackgroundProperty, isSelected ? "AccentChoiceFill" : "Bg2");
        Bind(inner, Border.BorderBrushProperty, isSelected ? "AccentChoiceBorder" : "Line");
        var outer = new Border { CornerRadius = new CornerRadius(8), Child = inner };
        Bind(outer, Border.BackgroundProperty, "Bg2");
        return outer;
    }

    private static Button TextButton(string text, bool accent)
    {
        var b = new Button
        {
            Content = text,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(14, 0),
            FontSize = 13,
            FontWeight = accent ? FontWeight.SemiBold : FontWeight.Medium,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (accent) b.Classes.Add("accent");
        return b;
    }

    private static TextBlock Label(string text)
    {
        var t = Text(text, 11, FontWeight.Bold, "TextSecondary");
        t.LetterSpacing = 11 * 0.14;
        return t;
    }

    private static TextBlock Text(string text, double size, FontWeight weight, string brush)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight };
        Bind(t, TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static void Bind(Control c, AvaloniaProperty property, string resource) => c.Bind(property, c.GetResourceObservable(resource));

    /// <summary>
    /// The annotations of the sample, drawn by the app's one renderer (the export path) in the fixed accent over a
    /// generated test pattern, at <paramref name="unitScale"/> device pixels per DIP. Caller owns the bitmap.
    /// </summary>
    public static WriteableBitmap RenderAnnotations(IImageRenderer renderer, PxSize size, Color accent, double unitScale)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        using var source = TestPattern.Create(new PxRect(0, 0, size.Width, size.Height));
        var color = EditorPalette.Resolve(EditorPalette.AccentKey, Argb.FromRgb(accent.R, accent.G, accent.B));
        var style = new AnnotationStyle(color, StrokeSize.Medium);
        double u = unitScale;
        Annotation[] annotations =
        [
            new RectangleAnnotation(1, style, new RectD(70 * u, 60 * u, 170 * u, 110 * u)),
            new EllipseAnnotation(2, style, new RectD(300 * u, 70 * u, 140 * u, 90 * u)),
            new ArrowAnnotation(3, style, new PointD(250 * u, 260 * u), new PointD(330 * u, 175 * u)),
            new StepAnnotation(4, style, new PointD(120 * u, 230 * u)),
        ];
        using var final = ImageComposer.RenderFinal(renderer, new RenderScene(source, annotations, u), new PxRect(0, 0, size.Width, size.Height));
        return Thumbnail.Create(final, final.Width, final.Height);
    }
}

/// <summary>A region on the frozen screen: the annotated pattern, the dim outside, the 1 px accent frame and the handles.</summary>
internal sealed class SelectionSample : Control
{
    private readonly Bitmap _image;
    private readonly Color _accent;

    public SelectionSample(Bitmap image, Size size, Color accent)
    {
        _image = image;
        _accent = accent;
        Width = size.Width;
        Height = size.Height;
        Region = new Rect(40, 36, size.Width - 80, size.Height - 72);
    }

    /// <summary>The selected region (DIP, in this control).</summary>
    public Rect Region { get; }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var all = new Rect(Bounds.Size);
        context.DrawImage(_image, new Rect(_image.Size), all);
        var dim = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
        var r = Region;
        context.DrawRectangle(dim, null, new Rect(0, 0, all.Width, r.Y));
        context.DrawRectangle(dim, null, new Rect(0, r.Bottom, all.Width, all.Height - r.Bottom));
        context.DrawRectangle(dim, null, new Rect(0, r.Y, r.X, r.Height));
        context.DrawRectangle(dim, null, new Rect(r.Right, r.Y, all.Width - r.Right, r.Height));
        var frame = new SolidColorBrush(_accent);
        context.DrawRectangle(frame, null, new Rect(r.X - 1, r.Y - 1, r.Width + 2, 1));
        context.DrawRectangle(frame, null, new Rect(r.X - 1, r.Bottom, r.Width + 2, 1));
        context.DrawRectangle(frame, null, new Rect(r.X - 1, r.Y, 1, r.Height));
        context.DrawRectangle(frame, null, new Rect(r.Right, r.Y, 1, r.Height));
        foreach (var p in new[] { r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight, new Point(r.Center.X, r.Y), new Point(r.Center.X, r.Bottom), new Point(r.X, r.Center.Y), new Point(r.Right, r.Center.Y) })
        {
            EditorChrome.DrawHandle(context, p, square: true, _accent);
        }
    }

    /// <summary>A point on the frame's top edge, between handles (for pixel checks; DIP in this control).</summary>
    public Point FramePoint => new(Region.X + Region.Width * 0.25, Region.Y - 0.5);

    /// <summary>Samples the window-space position of a point of <paramref name="visual"/>.</summary>
    public static Point In(Visual visual, Point p, Visual window) => visual.TranslatePoint(p, window) ?? throw new InvalidOperationException("not in the window");
}

internal static class VisualSearch
{
    public static T? Part<T>(Visual root, string name)
        where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);
}
