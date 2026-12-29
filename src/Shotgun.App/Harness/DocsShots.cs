using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Shotgun.App.Editor;
using Shotgun.App.Overlay;
using Shotgun.App.Settings;
using Shotgun.App.Settings.Rendering;
using Shotgun.App.Shell;
using Shotgun.App.Theme;
using Shotgun.Core.Capture;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Editor;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;
using Shotgun.Platform.Windows;
using static Shotgun.App.Harness.Harness;

namespace Shotgun.App.Harness;

/// <summary>
/// <c>--docs-shots DIR</c>: the pictures of the website and the user docs, written to DIR (the file names are a contract:
/// the docs link them). Every pixel is the app's own rendering of its own views, controls and renderer, in the app's
/// light and dark themes, over a generated desktop (<see cref="DocsDesktop"/>): never a grab of the real screen.
/// <list type="bullet">
/// <item>Editor: the real <see cref="EditorView"/> on an <see cref="EditorSession"/> of the generated desktop, its
/// annotations drawn through the real tools and controller, rendered off screen (in no window); the real toolbar's
/// content beside it, rendered from its parked window.</item>
/// <item>Overlay and "on the screen": the real <see cref="OverlaySurface"/> (taken out of a never-shown overlay window,
/// so it renders for the synthetic monitor) on an <see cref="OverlaySession"/> of the generated frame, driven through
/// its own pointer entry points, with synthetic snap candidates in place of <c>EnumWindows</c>.</item>
/// <item>Toasts: a <see cref="ToastWindow"/> of our own, parked (cloaked, off every monitor), filled and rendered.</item>
/// <item>Settings: the real main window, opened as the app opens it but placed off every monitor, never activated,
/// out of Alt+Tab and the taskbar; the host presents a registered shortcut, a reachable synthetic share and a
/// synthetic settings path (<see cref="PresentedState"/>), so nothing is registered, checked or read for real.</item>
/// </list>
/// Window pictures sit on a flat stage with the rounded corners, border and shadow DWM would draw (<see cref="StageScene"/>).
/// Everything is rendered at <see cref="DocsDesktop.Scale"/> device pixels per DIP. Exit 0 when every file was written.
/// </summary>
internal static class DocsShots
{
    public const string SaveFolder = @"\\server\share\Screenshots";
    public const string FileName = "2026-03-14_10-32-07.png";
    public const string SettingsFile = @"C:\Users\you\AppData\Roaming\Shotgun\settings.json";
    public const string SpoolImage = @"C:\Users\you\AppData\Local\Shotgun\spool\2026-03-14_10-32-07.png";

    /// <summary>The stage the window pictures sit on, per app theme.</summary>
    public static readonly Color LightStage = Color.FromRgb(0xd9, 0xdd, 0xe4);
    public static readonly Color DarkStage = Color.FromRgb(0x1e, 0x1f, 0x23);

    /// <summary>Space around a window on the stage (DIP).</summary>
    public const double Margin = 40;

    /// <summary>The region the editor picture shows (DIP of the synthetic monitor): the document and the chart.</summary>
    public static readonly Rect EditorCapture = new(100, 124, 1220, 690);

    /// <summary>The region picked in the "on the screen" picture: the chart window and a little around it.</summary>
    public static readonly Rect OnScreenRegion = new(722, 172, 596, 498);

    private static readonly DateTimeOffset CapturedAt = new(2026, 3, 14, 10, 32, 7, TimeSpan.Zero);

    private const string Red = "#E81123";
    private const string Yellow = "#FFB900";

    /// <summary>Every file the mode writes, in order.</summary>
    public static IReadOnlyList<string> ExpectedFiles { get; } =
    [
        .. new[] { "light", "dark" }.SelectMany(t => new[]
        {
            $"editor-{t}.png", $"toolbar-{t}.png", $"onscreen-{t}.png", $"toast-saved-{t}.png", $"toast-retry-{t}.png",
            $"settings-capture-{t}.png", $"settings-output-{t}.png", $"settings-editor-{t}.png", $"settings-general-{t}.png", $"settings-status-{t}.png",
        }),
        "overlay.png", "overlay-snap.png",
    ];

    public static async Task RunAsync(AppHost host)
    {
        var r = new HarnessResult();
        var written = new List<string>();
        int exit = Program.ExitFailure;
        var toolbar = host.Editor.Window.Toolbar;
        try
        {
            Require(host.Profile.IsIsolated, "--docs-shots runs only with an isolated profile");
            string dir = Path.GetFullPath(host.Options.DocsShotsDir!);
            Directory.CreateDirectory(dir);
            Present(host);
            using var frame = DocsDesktop.RenderFrame();
            Require(frame.Size == DocsDesktop.Monitor.Bounds.Size && frame.IsOpaque, $"the generated desktop is {frame.Size}, opaque {frame.IsOpaque}");

            void Write(PixelBuffer pixels, string name)
            {
                using (pixels)
                {
                    DocsRender.WritePng(pixels, dir, name);
                    written.Add($"{name} {pixels.Width}x{pixels.Height}");
                }
            }

            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                string tag = variant == ThemeVariant.Dark ? "dark" : "light";
                await SetThemeAsync(host, variant);
                var palette = App.Theme.For(variant);
                var stage = variant == ThemeVariant.Dark ? DarkStage : LightStage;

                using var edited = await EditorAsync(host, frame, palette, stage, tag, Write);
                await OnScreenAsync(host, frame, palette, tag, Write);
                await ToastsAsync(edited, palette, stage, tag, Write);
                await SettingsAsync(host, palette, stage, tag, Write);
            }
            OverlayPictures(frame, Write);

            var names = written.Select(w => w.Split(' ')[0]).ToList();
            Require(names.SequenceEqual(ExpectedFiles), $"wrote {string.Join(", ", names)}; expected {string.Join(", ", ExpectedFiles)}");
            r["files"] = written;
            r["ok"] = true;
            exit = Program.ExitOk;
            Log.Info($"DOCS SHOTS WRITTEN ({written.Count} files to {dir})");
        }
        catch (Exception ex)
        {
            r["files"] = written;
            r["ok"] = false;
            r["error"] = ex.ToString();
            Log.Error("DOCS SHOTS FAILED", ex);
        }
        finally
        {
            toolbar.SetOnScreen(false, null);
            host.BeforeMainWindowShown = null;
        }
        r.WriteTo(host.Options.ChildResult ?? Path.Combine(host.Profile.IsolatedRoot ?? ".", "docs-shots-result.json"));
        host.Quit(exit);
    }

    // ------------------------------------------------------------------ the presented state

    /// <summary>
    /// What the pictures show of the app's state, in the isolated profile and the host's presented values: the default
    /// shortcut as registered (nothing is registered), a share as the save folder that is "reachable" (nothing checks
    /// it), the spool empty, launch at sign-in off (the profile's fake), copy and save on.
    /// </summary>
    private static void Present(AppHost host)
    {
        host.Presented.HotkeyStatus = new HotkeyRegistration(host.Settings.Capture.Hotkey, Success: true, Win32Error: 0);
        // The synthetic share is "reachable"; any other folder is reported unreachable without being touched.
        host.Presented.FolderCheck = folder => string.Equals(folder, SaveFolder, StringComparison.OrdinalIgnoreCase) ? FolderStatus.Reachable : FolderStatus.Unreachable;
        host.Presented.SettingsFile = SettingsFile;
        // What a typical machine shows (SDR outputs read with GDI), not how this machine's outputs were read.
        host.Presented.CaptureBackend = AppServices.DescribeBackend("auto", "gdi");
        host.Presented.Now = CapturedAt;
        AppInfo.PresentBuild(FormattableString.Invariant($"Build {CapturedAt:yyyy-MM-dd HH:mm}"));
        host.UpdateSettings(s => s with
        {
            Output = s.Output with { SaveFolder = SaveFolder, CopyToClipboard = true, SaveToFolder = true },
            Capture = s.Capture with { Annotate = AnnotateMode.Window },
        }, "docs-shots: the pictures' settings");
        Require(host.PendingItems.Count == 0, "the spool of the isolated profile is not empty");
        Require(!host.Settings.General.LaunchAtSignIn, "launch at sign-in is on in the isolated profile");
    }

    private static async Task SetThemeAsync(AppHost host, ThemeVariant variant)
    {
        var pref = variant == ThemeVariant.Dark ? ThemePreference.Dark : ThemePreference.Light;
        host.UpdateSettings(s => s with { General = s.General with { Theme = pref } }, $"docs-shots: theme {pref}");
        await SettleAsync(150);
        Require(Application.Current!.ActualThemeVariant == variant, $"the app theme is {Application.Current.ActualThemeVariant}, expected {variant}");
    }

    private static async Task SettleAsync(int ms)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await Task.Delay(ms);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    /// <summary>The colour DWM gives the 1 px border of a window that does not set one (an approximation in the theme's
    /// own tokens: Line2 over the window background).</summary>
    private static Color WindowBorder(Palette p) => Palette.Over(p.Line2, p.Bg1);

    // ------------------------------------------------------------------ the editor and its toolbar

    /// <summary>A session on <paramref name="selection"/> (frame pixels) of the generated desktop (caller owns it).</summary>
    private static EditorSession Session(AppHost host, PixelBuffer frame, PxRect selection)
    {
        var mon = DocsDesktop.Monitor;
        var request = new CaptureRequest("docs-shots", Timing.Now, Automated: true);
        var capture = new CaptureResult(frame.Copy(selection), selection, mon, [mon], CapturedAt, "region", request) { ConfirmedTimestamp = Timing.Now };
        var session = new EditorSession(capture, host.Renderer, host.Encoder, new OutputStage([]), new CaptureContext(CapturedAt, selection, mon, 1, "region"));
        session.ShowState(session.Document);
        return session;
    }

    private static EditorController Controller(AppHost host, EditorSession session) =>
        new(session, host.Editor.Tools, host.Renderer.Text, () => Argb.FromRgb(AppHost.Accent.R, AppHost.Accent.G, AppHost.Accent.B), EditorPalette.AccentKey, StrokeSize.Medium);

    /// <summary>
    /// The hero picture: the editor window on a region of the desktop with a believable mix of annotations, drawn through
    /// the real tools, and the floating toolbar 8 DIP below it, centred, as the editor places it. Returns the exported
    /// image (the toasts' thumbnail; caller owns it).
    /// </summary>
    private static async Task<PixelBuffer> EditorAsync(AppHost host, PixelBuffer frame, Palette palette, Color stage, string tag, Action<PixelBuffer, string> write)
    {
        var selection = DocsDesktop.ToPx(EditorCapture);
        using var session = Session(host, frame, selection);
        var c = Controller(host, session);
        var d = new Draw(c, EditorCapture.TopLeft);

        d.Ink(Yellow);
        var line = DocsDesktop.HighlightLine;
        d.Drag("highlighter", new Point(line.X - 3, line.Y + 1), new Point(line.Right + 3, line.Bottom - 1));
        d.Drag("pixelate", DocsDesktop.LicenceValue.TopLeft + new Vector(-6, -4), DocsDesktop.LicenceValue.BottomRight + new Vector(6, 3));
        d.Ink(EditorPalette.AccentKey);
        for (int i = 0; i < 3; i++) d.Click("step", DocsDesktop.StepAnchor(i));
        d.Ink(Red);
        var peak = DocsDesktop.Bar(DocsDesktop.PeakDay);
        var box = new Rect(peak.X - 12, peak.Y - 12, peak.Width + 24, peak.Height + 18);
        d.Drag("rectangle", box.TopLeft, box.BottomRight);
        d.Text(new Point(peak.Right + 88, peak.Y + 30), "Busiest day");
        d.Drag("arrow", new Point(peak.Right + 82, peak.Y + 52), new Point(box.Right + 6, box.Y + 40));
        d.Done("arrow");
        var kinds = c.Document.Annotations.Select(a => a.Kind).ToList();
        foreach (var k in new[] { "highlighter", "pixelate", "step", "rectangle", "text", "arrow" }) Require(kinds.Contains(k), $"editor picture: no {k} ({string.Join(", ", kinds)})");
        Require(kinds.Count(k => k == "step") == 3, "editor picture: three steps expected");

        // The view, in no window: one DIP per device pixel, so the canvas is shown 1:1 (100 %), as on a 200 % monitor.
        var view = new EditorView { Accent = () => AppHost.Accent, Backdrop = new SolidColorBrush(palette.Bg0) };
        var viewSize = new Size(selection.Width, selection.Height);
        view.Measure(viewSize);
        view.Arrange(new Rect(viewSize));
        view.Attach(c);
        Require(view.IsOneToOne, $"editor view zoom {view.DevicePixelsPerImagePixel}");
        PixelBuffer editorPixels;
        try
        {
            editorPixels = DocsRender.Capture(view, viewSize, 1);
        }
        finally
        {
            view.Detach();
        }

        using var toolbarPixels = await ToolbarAsync(host, c, onScreen: false);
        using var editorImage = DocsRender.ToBitmap(editorPixels);
        using var toolbarImage = DocsRender.ToBitmap(toolbarPixels);
        double hair = 1 / DocsDesktop.Scale;
        var ed = new Size(editorPixels.Width / DocsDesktop.Scale, editorPixels.Height / DocsDesktop.Scale);
        var tb = new Size(toolbarPixels.Width / DocsDesktop.Scale, toolbarPixels.Height / DocsDesktop.Scale);
        double width = Math.Max(ed.Width, tb.Width) + 2 * Margin;
        var edRect = new Rect(Snap((width - ed.Width) / 2), Margin, ed.Width, ed.Height);
        // EditorWindow.PlaceToolbar: frames 8 DIP apart, the toolbar centred on the editor.
        var tbRect = new Rect(Snap(edRect.X + (ed.Width - tb.Width) / 2), edRect.Bottom + hair + 8 + hair, tb.Width, tb.Height);
        var size = new Size(width, tbRect.Bottom + Margin);
        write(StageScene.Render(stage, size, new StageLayer(editorImage, edRect, WindowBorder(palette)), new StageLayer(toolbarImage, tbRect, palette.OverlayBorder)), $"editor-{tag}.png");
        editorPixels.Dispose();

        write(StageScene.Render(stage, new Size(tb.Width + 2 * Margin, tb.Height + 2 * Margin), new StageLayer(toolbarImage, new Rect(Margin, Margin, tb.Width, tb.Height), palette.OverlayBorder)), $"toolbar-{tag}.png");

        // What Done would export: the canvas (the renderer's output) at the crop.
        return ImageComposer.RenderFinal(host.Renderer, new RenderScene(session.Capture.Pixels, c.Document.Annotations, session.UnitScale), new PxRect(PxPoint.Origin, session.ImageSize));
    }

    /// <summary>The real toolbar's content in the controller's state, one row, rendered from its parked window.</summary>
    private static async Task<PixelBuffer> ToolbarAsync(AppHost host, EditorController c, bool onScreen)
    {
        var tb = host.Editor.Window.Toolbar;
        tb.SetOnScreen(onScreen, onScreen ? host.OnScreen.RegionTool : null);
        tb.FitTo(DocsDesktop.ScreenWidth);
        Require(!tb.IsCompact, "the toolbar is in two rows on a 1920 DIP work area");
        tb.Refresh(c, 1, AppHost.Accent);
        tb.SetOutputs(new EditorOutputs(Copy: true, Save: true));
        if (onScreen) tb.SetOutputsEnabled(true);
        tb.UpdateLayout();
        await SettleAsync(120);
        tb.UpdateLayout();
        var root = tb.Root;
        Log.Info($"docs-shots: toolbar {root.Bounds.Size} DIP, window scaling {tb.RenderScaling}");
        return DocsRender.Capture(root, root.Bounds.Size, DocsDesktop.Scale);
    }

    private static double Snap(double dip) => Math.Round(dip * DocsDesktop.Scale) / DocsDesktop.Scale;

    // ------------------------------------------------------------------ annotating on the screen (V1.md 1.4.1)

    /// <summary>
    /// The whole synthetic monitor frozen, a region picked (outside it dimmed by the overlay's own painter, annotations
    /// included), annotations in and around it, and the toolbar at the top centre of the work area
    /// (<see cref="OnScreenToolbarPlacement"/>). The annotations are drawn through the real tools over the whole frame and
    /// shown by the overlay surface as its frozen slice: the same renderer output the on-screen editor's tiles copy.
    /// </summary>
    private static async Task OnScreenAsync(AppHost host, PixelBuffer frame, Palette palette, string tag, Action<PixelBuffer, string> write)
    {
        var mon = DocsDesktop.Monitor;
        using var session = Session(host, frame, mon.Bounds);
        var c = Controller(host, session);
        var d = new Draw(c, new Point(0, 0));
        d.Ink(Red);
        var peak = DocsDesktop.Bar(DocsDesktop.PeakDay);
        var box = new Rect(peak.X - 12, peak.Y - 12, peak.Width + 24, peak.Height + 18);
        d.Drag("rectangle", box.TopLeft, box.BottomRight);
        d.Text(new Point(peak.Right + 88, peak.Y + 30), "Busiest day");
        d.Drag("arrow", new Point(peak.Right + 82, peak.Y + 52), new Point(box.Right + 6, box.Y + 40));
        // Outside the region (dimmed with everything else there): a ring round a task and a step on the document.
        d.Ink(EditorPalette.AccentKey);
        var row = DocsDesktop.TaskRow(2);
        d.Drag("ellipse", new Point(row.X - 6, row.Y + 2), new Point(row.Right + 6, row.Bottom - 2));
        d.Click("step", DocsDesktop.StepAnchor(1));
        d.Ink(Red);
        d.Done("arrow");

        using var screen = Surface(frame: session.Canvas, region: DocsDesktop.ToPx(OnScreenRegion), drag: null, hover: null);
        using var toolbarPixels = await ToolbarAsync(host, c, onScreen: true);
        host.Editor.Window.Toolbar.SetOnScreen(false, null);
        using var screenImage = DocsRender.ToBitmap(screen);
        using var toolbarImage = DocsRender.ToBitmap(toolbarPixels);
        // The toolbar's frame (client + DWM's 1 px border) at the top centre of the work area, 12 DIP down.
        var framePx = new PxSize(toolbarPixels.Width + 2, toolbarPixels.Height + 2);
        var spot = OnScreenToolbarPlacement.RectFor(mon, ToolbarSpot.Top, framePx);
        var tbRect = new Rect((spot.X + 1) / DocsDesktop.Scale, (spot.Y + 1) / DocsDesktop.Scale, toolbarPixels.Width / DocsDesktop.Scale, toolbarPixels.Height / DocsDesktop.Scale);
        var all = new Rect(0, 0, DocsDesktop.ScreenWidth, DocsDesktop.ScreenHeight);
        write(StageScene.Render(Colors.Black, all.Size, new StageLayer(screenImage, all, null), new StageLayer(toolbarImage, tbRect, palette.OverlayBorder)), $"onscreen-{tag}.png");
    }

    // ------------------------------------------------------------------ picking a region

    /// <summary>overlay.png (a drag in progress over the chart) and overlay-snap.png (hovering the task list).</summary>
    private static void OverlayPictures(PixelBuffer frame, Action<PixelBuffer, string> write)
    {
        var from = new Point(DocsDesktop.ChartWindow.X - 16, DocsDesktop.ChartWindow.Y - 14);
        var to = new Point(DocsDesktop.ChartWindow.Right - 2, DocsDesktop.ChartWindow.Bottom - 2);
        write(Surface(frame, region: null, drag: (DocsDesktop.ToPx(from), DocsDesktop.ToPx(to)), hover: null), "overlay.png");
        var hover = DocsDesktop.StatusChip(2).TopLeft + new Vector(14, 10);
        write(Surface(frame, region: null, drag: null, hover: DocsDesktop.ToPx(hover)), "overlay-snap.png");
    }

    /// <summary>
    /// The overlay's own surface over <paramref name="frame"/> on the synthetic monitor, rendered off screen. The surface
    /// is taken out of a never-shown overlay window, so it converts with the monitor's 200 % (not the scaling of whatever
    /// real monitor a hidden window reports). Snap candidates are the generated windows (in place of EnumWindows).
    /// </summary>
    private static PixelBuffer Surface(PixelBuffer frame, PxRect? region, (PxPoint From, PxPoint To)? drag, PxPoint? hover)
    {
        var mon = DocsDesktop.Monitor;
        var frozen = new CapturedFrame(frame.Copy(mon.Bounds), mon.Bounds, [mon], "synthetic");
        SnapCandidate Window(int id, Rect r) => new(id, DocsDesktop.ToPx(r), SnapKind.Window, Maximized: false);
        IReadOnlyList<SnapCandidate> candidates = region is { } picked
            ? [new SnapCandidate(1, picked, SnapKind.Window, false)]
            : [Window(1, DocsDesktop.TasksWindow), Window(2, DocsDesktop.ChartWindow), Window(3, DocsDesktop.DocumentWindow), new SnapCandidate(4, mon.Bounds, SnapKind.Desktop, false)];
        var session = new OverlaySession(frozen, candidates, new CaptureRequest("docs-shots", Timing.Now, Automated: true));
        if (region is { } rg)
        {
            // The region as the on-screen editor shows it with a drawing tool: undimmed and framed, no cursor chrome.
            session.PointerMoved(rg.Center);
            session.PointerLeft();
            Require(session.Highlight == rg && !session.HasCursor, $"on-screen region {session.Highlight}");
        }
        if (drag is { } dg)
        {
            session.PointerMoved(dg.From);
            session.PointerPressed(dg.From);
            for (int i = 1; i <= 12; i++) session.PointerMoved(new PxPoint(dg.From.X + (dg.To.X - dg.From.X) * i / 12, dg.From.Y + (dg.To.Y - dg.From.Y) * i / 12));
            Require(session.IsDragging && session.Highlight == PxRect.FromCorners(dg.From, dg.To), $"drag {session.Highlight}");
        }
        if (hover is { } h)
        {
            session.PointerMoved(h);
            Require(session.SnapWindow?.Handle == 1 && session.Highlight == DocsDesktop.ToPx(DocsDesktop.TasksWindow), $"snap {session.Highlight}");
        }

        var window = new OverlayWindow(mon);
        try
        {
            var surface = window.Surface;
            window.Content = null;
            surface.Attach(session, DocsRender.ToBitmap(frozen.Pixels), AppHost.Accent);
            try
            {
                return DocsRender.Rasterize(surface, new Size(DocsDesktop.ScreenWidth, DocsDesktop.ScreenHeight), DocsDesktop.Scale);
            }
            finally
            {
                surface.Detach();
            }
        }
        finally
        {
            window.CloseForReal();
            frozen.Dispose();
        }
    }

    // ------------------------------------------------------------------ toasts

    /// <summary>
    /// The "Saved" toast and the "Saved locally, will retry" toast, with the thumbnail of the edited capture. Their text
    /// is the text AppHost's delivery toast writes for those outcomes, with the synthetic share and file name.
    /// </summary>
    private static async Task ToastsAsync(PixelBuffer edited, Palette palette, Color stage, string tag, Action<PixelBuffer, string> write)
    {
        using var thumb = Thumbnail.Create(edited, (int)(96 * DocsDesktop.Scale), (int)(64 * DocsDesktop.Scale));
        string saved = SaveFolder + @"\" + FileName;
        var toasts = new (string Name, ToastContent Content)[]
        {
            ($"toast-saved-{tag}.png", new ToastContent(ToastKind.Success, "Saved", saved, "Also copied to the clipboard", saved, [], ToastContent.DefaultDuration, IsOutput: true) { Thumbnail = thumb }),
            ($"toast-retry-{tag}.png", new ToastContent(ToastKind.Pending, "Saved locally, will retry", "Could not reach " + SaveFolder,
                "The folder did not respond within 10 s. Shotgun keeps trying. Also copied to the clipboard.", SpoolImage,
                [new ToastAction("Open spool folder", () => { })], ToastContent.DefaultDuration, IsOutput: true) { Thumbnail = thumb }),
        };
        var window = new ToastWindow();
        try
        {
            window.Park();
            foreach (var (name, content) in toasts)
            {
                window.Fill(content);
                window.UpdateLayout();
                await SettleAsync(150);
                window.UpdateLayout();
                var client = window.ClientSize;
                Log.Info($"docs-shots: toast {client} DIP, window scaling {window.RenderScaling}");
                using var pixels = DocsRender.Capture(window, client, DocsDesktop.Scale);
                using var image = DocsRender.ToBitmap(pixels);
                var rect = new Rect(Margin, Margin, pixels.Width / DocsDesktop.Scale, pixels.Height / DocsDesktop.Scale);
                write(StageScene.Render(stage, new Size(rect.Width + 2 * Margin, rect.Height + 2 * Margin), new StageLayer(image, rect, palette.OverlayBorder)), name);
            }
        }
        finally
        {
            window.AllowClose = true;
            window.Close();
        }
    }

    // ------------------------------------------------------------------ Settings

    private static readonly string[] SettingsScreens = ["capture", "output", "editor", "general", "status"];

    /// <summary>
    /// The main window at 1100 x 760 on each screen, in a publishable state: the registered screens only (no lab page),
    /// the presented shortcut, share and settings path. Opened by the host's own ShowSettings, then moved off every
    /// monitor before it is shown (it never appears on the desktop) and rendered from the window itself.
    /// </summary>
    private static async Task SettingsAsync(AppHost host, Palette palette, Color stage, string tag, Action<PixelBuffer, string> write)
    {
        host.BeforeMainWindowShown = w =>
        {
            w.Width = MainWindow.DefaultWidth;
            w.Height = MainWindow.DefaultHeight;
            w.Position = new PixelPoint(-32000, -32000);
            w.ShowInTaskbar = false;
            ToolWindows.Pin(w);
        };
        var w = await OpenSettingsAsync(host, SettingsScreens[0]);
        try
        {
            await WithTimeout(host.WindowOpenChecks, 8000, "the window's attention checks");
            var ids = w.ScreenList.Select(s => s.Id).ToList();
            Require(ids.SequenceEqual(SettingsScreens), $"the rail has {string.Join(", ", ids)}; expected {string.Join(", ", SettingsScreens)} (no lab page)");
            Require(host.HotkeyStatus is { Success: true }, "the shortcut is not presented as registered");
            Require(host.Settings.Output.SaveFolder == SaveFolder, $"save folder {host.Settings.Output.SaveFolder}");
            foreach (var id in SettingsScreens)
            {
                w.Navigate(id);
                if (w.ViewOf(id) is PageView pv)
                {
                    pv.Unpin();
                    pv.Scroller.Offset = default;
                }
                await SettleAsync(450);
                w.UpdateLayout();
                foreach (var other in SettingsScreens) Require(!w.IsRailDotShown(other), $"{tag} {id}: the rail shows an attention dot on {other}");
                var client = w.ClientSize;
                Require(Math.Abs(client.Width - MainWindow.DefaultWidth) < 0.5 && Math.Abs(client.Height - MainWindow.DefaultHeight) < 0.5, $"Settings is {client}");
                Log.Info($"docs-shots: settings {id} {client} DIP, window scaling {w.RenderScaling}");
                using var pixels = DocsRender.Capture(w, client, DocsDesktop.Scale);
                using var image = DocsRender.ToBitmap(pixels);
                var rect = new Rect(Margin, Margin, pixels.Width / DocsDesktop.Scale, pixels.Height / DocsDesktop.Scale);
                write(StageScene.Render(stage, new Size(rect.Width + 2 * Margin, rect.Height + 2 * Margin), new StageLayer(image, rect, WindowBorder(palette))), $"settings-{id}-{tag}.png");
            }
        }
        finally
        {
            await CloseSettingsAsync(w);
            host.BeforeMainWindowShown = null;
        }
    }

    // ------------------------------------------------------------------ drawing through the tools

    /// <summary>Drives the editor controller in image pixels, from DIP positions of the synthetic monitor.</summary>
    private sealed class Draw(EditorController c, Point origin)
    {
        private PointD Px(Point dip) => new((dip.X - origin.X) * DocsDesktop.Scale, (dip.Y - origin.Y) * DocsDesktop.Scale);

        /// <summary>Picks a colour for what comes next (nothing selected, so nothing drawn is restyled).</summary>
        public void Ink(string key)
        {
            c.ClearSelection();
            c.SetColor(key);
        }

        public void Drag(string tool, Point from, Point to)
        {
            Tool(tool);
            var a = Px(from);
            var b = Px(to);
            c.PointerDown(new ToolPointer(a.X, a.Y, ToolModifiers.None));
            for (int i = 1; i <= 10; i++) c.PointerMove(new ToolPointer(a.X + (b.X - a.X) * i / 10, a.Y + (b.Y - a.Y) * i / 10, ToolModifiers.None));
            c.PointerUp(new ToolPointer(b.X, b.Y, ToolModifiers.None));
            c.ClearSelection();
        }

        public void Click(string tool, Point at)
        {
            Tool(tool);
            var p = Px(at);
            c.PointerDown(new ToolPointer(p.X, p.Y, ToolModifiers.None));
            c.PointerUp(new ToolPointer(p.X, p.Y, ToolModifiers.None));
            c.ClearSelection();
        }

        public void Text(Point at, string text)
        {
            Tool("text");
            var p = Px(at);
            c.PointerDown(new ToolPointer(p.X, p.Y, ToolModifiers.None));
            c.PointerUp(new ToolPointer(p.X, p.Y, ToolModifiers.None));
            Require(c.TextEdit != null, "the text tool did not start a text");
            Require(c.TextInput(text), $"typing '{text}'");
            Require(c.KeyDown(EditorKey.Enter, ToolModifiers.None), "Enter did not commit the text");
            c.ClearSelection();
        }

        /// <summary>Leaves <paramref name="tool"/> active and nothing selected (what the toolbar shows).</summary>
        public void Done(string tool)
        {
            Tool(tool);
            c.ClearSelection();
        }

        private void Tool(string id) => Require(c.SelectTool(id), $"no tool '{id}'");
    }
}
