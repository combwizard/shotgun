using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;

namespace Shotgun.App.Harness;

/// <summary>
/// The generated desktop the documentation pictures show as "the captured screen" (<c>--docs-shots</c>): one 1920 x 1080
/// monitor, rendered at <see cref="Scale"/> device pixels per DIP. A wallpaper-like gradient, a plain taskbar and three
/// invented application windows (a document, a bar chart, a task list). Everything is generic, invented content drawn
/// here: no product names, logos, people, paths or hosts, and nothing read from this machine (CLAUDE.md: pictures come
/// from synthetic content). Coordinates are DIPs of the monitor; a frame pixel is a DIP times <see cref="Scale"/>.
/// The anchors (<see cref="StepAnchor"/>, <see cref="Bar"/>, ...) tell the pictures where to put their annotations.
/// </summary>
internal static class DocsDesktop
{
    /// <summary>Device pixels per DIP of the synthetic monitor (and of every picture).</summary>
    public const double Scale = 2;

    public const double ScreenWidth = 1920;
    public const double ScreenHeight = 1080;
    public const double TaskbarHeight = 48;
    public const double TitleBarHeight = 40;

    public static readonly Rect DocumentWindow = new(120, 150, 580, 640);
    public static readonly Rect ChartWindow = new(740, 190, 560, 460);
    public static readonly Rect TasksWindow = new(1350, 230, 460, 560);

    /// <summary>The monitor in physical pixels: 3840 x 2160 at 200 %, the taskbar outside the work area.</summary>
    public static MonitorInfo Monitor { get; } = new(@"\\.\DISPLAY1", ToPx(new Rect(0, 0, ScreenWidth, ScreenHeight)),
        ToPx(new Rect(0, 0, ScreenWidth, ScreenHeight - TaskbarHeight)), (int)(96 * Scale), IsPrimary: true);

    /// <summary>A DIP rectangle of the monitor in frame pixels.</summary>
    public static PxRect ToPx(Rect r) => new((int)Math.Round(r.X * Scale), (int)Math.Round(r.Y * Scale), (int)Math.Round(r.Width * Scale), (int)Math.Round(r.Height * Scale));

    public static PxPoint ToPx(Point p) => new((int)Math.Round(p.X * Scale), (int)Math.Round(p.Y * Scale));

    // ------------------------------------------------------------------ content and anchors (DIP)

    internal static readonly Typeface Ui = new("Segoe UI Variable Text, Segoe UI");
    internal static readonly Typeface UiSemibold = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyle.Normal, FontWeight.SemiBold);
    internal static readonly Typeface Mono = new("Cascadia Mono, Consolas");

    private static double DocX => DocumentWindow.X + 32;

    private static double DocTop => DocumentWindow.Y + TitleBarHeight;

    private static readonly string[] Steps =
    [
        "Freeze the feature list and update the help pages",
        "Run the beta with the pilot group for two weeks",
        "Publish the release notes and switch the download",
    ];

    private static readonly string[] Dates =
    [
        "The beta opens on Monday, 16 March.",
        "The public release is planned for Thursday, 2 April.",
        "Support starts on the same morning.",
    ];

    public const string LicenceKey = "K7Q2-M9XD-44PL-T3RW";

    private static double StepY(int i) => DocTop + 230 + i * 40;

    private static double DateY(int i) => DocTop + 386 + i * 24;

    /// <summary>The centre of the gutter left of step <paramref name="i"/> of the document's list (0-based).</summary>
    public static Point StepAnchor(int i) => new(DocX + 15, StepY(i) + 10);

    /// <summary>The second "key dates" line: what the highlighter marks.</summary>
    public static Rect HighlightLine => TextRect(Dates[1], DocX, DateY(1), 14, Ui);

    /// <summary>The licence key's characters: what the pixelate tool hides.</summary>
    public static Rect LicenceValue => TextRect(LicenceKey, DocX + 16, DocTop + 506, 16, Mono);

    private static readonly double[] Visits = [1.6, 2.1, 1.9, 3.2, 2.4, 1.2, 0.9];
    private static readonly string[] Days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    public const int PeakDay = 3;

    private static Rect Plot => new(ChartWindow.X + 64, ChartWindow.Y + TitleBarHeight + 96, ChartWindow.Width - 96, 220);

    private const double PlotMax = 3.5;

    /// <summary>The bar of day <paramref name="i"/> (0 = Monday).</summary>
    public static Rect Bar(int i)
    {
        var p = Plot;
        double slot = p.Width / Visits.Length, w = 36;
        double h = Visits[i] / PlotMax * p.Height;
        return new Rect(p.X + i * slot + (slot - w) / 2, p.Bottom - h, w, h);
    }

    private static readonly (string Task, string Status)[] Tasks =
    [
        ("Update the help pages", "Done"),
        ("Beta feedback form", "Done"),
        ("Release notes", "In progress"),
        ("Download page", "In progress"),
        ("Pilot group invitations", "Planned"),
        ("Translations", "Planned"),
        ("Support replies", "Planned"),
        ("Launch checklist", "Planned"),
    ];

    /// <summary>The status chip of row <paramref name="i"/> of the task list.</summary>
    public static Rect StatusChip(int i) => new(TasksWindow.Right - 140, TaskRow(i).Y + 12, Format(Tasks[i].Status, 11.5, UiSemibold, Brushes.Black).Width + 20, 24);

    /// <summary>Row <paramref name="i"/> of the task list.</summary>
    public static Rect TaskRow(int i) => new(TasksWindow.X + 16, TasksWindow.Y + TitleBarHeight + 92 + i * 48, TasksWindow.Width - 32, 48);

    private static Rect TextRect(string text, double x, double y, double size, Typeface face)
    {
        var ft = Format(text, size, face, Brushes.Black);
        return new Rect(x, y, ft.WidthIncludingTrailingWhitespace, ft.Height);
    }

    private static FormattedText Format(string text, double size, Typeface face, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);

    // ------------------------------------------------------------------ the frame

    /// <summary>Renders the desktop into a new opaque frame of the monitor's pixel size (caller owns it).</summary>
    public static PixelBuffer RenderFrame() => DocsRender.Rasterize(new Scene(), new Size(ScreenWidth, ScreenHeight), Scale);

    /// <summary>The desktop as a control: drawn in DIPs, rendered off screen at any scale.</summary>
    private sealed class Scene : Control
    {
        private static readonly ImmutableSolidColorBrush Ink = Solid(0x1F, 0x23, 0x28);
        private static readonly ImmutableSolidColorBrush Body = Solid(0x37, 0x41, 0x51);
        private static readonly ImmutableSolidColorBrush Muted = Solid(0x6B, 0x72, 0x80);
        private static readonly ImmutableSolidColorBrush Rule = Solid(0xE5, 0xE7, 0xEB);
        private static readonly ImmutableSolidColorBrush Paper = Solid(0xFF, 0xFF, 0xFF);
        private static readonly ImmutableSolidColorBrush TitleFill = Solid(0xF5, 0xF6, 0xF8);
        private static readonly ImmutableSolidColorBrush BarFill = Solid(0x4C, 0x7B, 0xF4);

        public override void Render(DrawingContext ctx)
        {
            DrawWallpaper(ctx);
            DrawWindow(ctx, DocumentWindow, "Launch plan - Notes", Solid(0x3B, 0x82, 0xF6));
            DrawDocument(ctx);
            DrawWindow(ctx, ChartWindow, "Visits - Dashboard", Solid(0x10, 0xB9, 0x81));
            DrawChart(ctx);
            DrawWindow(ctx, TasksWindow, "Tasks", Solid(0xF5, 0x9E, 0x0B));
            DrawTasks(ctx);
            DrawTaskbar(ctx);
        }

        private static ImmutableSolidColorBrush Solid(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

        private static void Text(DrawingContext ctx, string text, double x, double y, double size, Typeface face, IBrush brush) =>
            ctx.DrawText(Format(text, size, face, brush), new Point(x, y));

        private static void DrawWallpaper(DrawingContext ctx)
        {
            var all = new Rect(0, 0, ScreenWidth, ScreenHeight);
            var gradient = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromRgb(0x1C, 0x3A, 0x5E), 0),
                    new GradientStop(Color.FromRgb(0x35, 0x5C, 0x9A), 0.42),
                    new GradientStop(Color.FromRgb(0x7D, 0x5F, 0xA8), 0.78),
                    new GradientStop(Color.FromRgb(0xC9, 0x80, 0x95), 1),
                },
            };
            ctx.DrawRectangle(gradient, null, all);
            Glow(ctx, all, 0.84, 0.16, 0.6, Color.FromArgb(0x70, 0xA8, 0xDC, 0xF2));
            Glow(ctx, all, 0.10, 0.95, 0.55, Color.FromArgb(0x55, 0xFF, 0xC4, 0xA6));
            Glow(ctx, all, 0.45, 0.62, 0.45, Color.FromArgb(0x30, 0xE6, 0xE0, 0xFF));
        }

        private static void Glow(DrawingContext ctx, Rect all, double cx, double cy, double radius, Color color)
        {
            var brush = new RadialGradientBrush
            {
                Center = new RelativePoint(cx, cy, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(cx, cy, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(radius * ScreenHeight / ScreenWidth, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(radius, RelativeUnit.Relative),
                GradientStops = { new GradientStop(color, 0), new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1) },
            };
            ctx.DrawRectangle(brush, null, all);
        }

        /// <summary>A plain, light application window: soft shadow, rounded corners, a title bar with a coloured square,
        /// a title and three caption marks.</summary>
        private static void DrawWindow(DrawingContext ctx, Rect r, string title, IBrush icon)
        {
            var shape = new RoundedRect(r, 8);
            ctx.DrawRectangle(Paper, null, shape, new BoxShadows(new BoxShadow { OffsetY = 10, Blur = 34, Color = Color.FromArgb(0x55, 0x10, 0x14, 0x28) },
                [new BoxShadow { OffsetY = 1, Blur = 4, Color = Color.FromArgb(0x30, 0x10, 0x14, 0x28) }]));
            using (ctx.PushClip(shape))
            {
                ctx.DrawRectangle(TitleFill, null, new Rect(r.X, r.Y, r.Width, TitleBarHeight));
                ctx.DrawRectangle(Rule, null, new Rect(r.X, r.Y + TitleBarHeight - 1, r.Width, 1));
            }
            ctx.DrawRectangle(icon, null, new RoundedRect(new Rect(r.X + 14, r.Y + 13, 14, 14), 3));
            Text(ctx, title, r.X + 38, r.Y + 11, 12.5, Ui, Ink);
            var mark = new ImmutablePen(Solid(0x4B, 0x55, 0x63), 1);
            double cx = r.Right - 24, cy = r.Y + TitleBarHeight / 2;
            ctx.DrawLine(mark, new Point(cx - 5, cy - 5), new Point(cx + 5, cy + 5)); // close
            ctx.DrawLine(mark, new Point(cx - 5, cy + 5), new Point(cx + 5, cy - 5));
            ctx.DrawRectangle(null, mark, new Rect(cx - 46 - 5, cy - 5, 10, 10)); // maximise
            ctx.DrawLine(mark, new Point(cx - 92 - 5, cy + 0.5), new Point(cx - 92 + 5, cy + 0.5)); // minimise
            ctx.DrawRectangle(null, new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x24, 0, 0, 0)), 0.5), new RoundedRect(r.Deflate(0.25), 7.75));
        }

        private static void DrawDocument(DrawingContext ctx)
        {
            double x = DocX, top = DocTop;
            Text(ctx, "Spring launch plan", x, top + 26, 26, UiSemibold, Ink);
            Text(ctx, "Draft  ·  edited 14 March", x, top + 66, 12, Ui, Muted);
            string[] intro =
            [
                "The new release ships in three small steps. Each one can be",
                "tested on its own, and the team signs it off before the next",
                "one starts. Dates move only if a step is not ready.",
            ];
            for (int i = 0; i < intro.Length; i++) Text(ctx, intro[i], x, top + 104 + i * 24, 14, Ui, Body);
            Text(ctx, "Steps", x, top + 196, 16, UiSemibold, Ink);
            for (int i = 0; i < Steps.Length; i++)
            {
                ctx.DrawEllipse(Solid(0xC5, 0xCA, 0xD3), null, new Point(x + 15, StepY(i) + 10), 3, 3);
                Text(ctx, Steps[i], x + 40, StepY(i), 14, Ui, Body);
            }
            Text(ctx, "Key dates", x, top + 354, 16, UiSemibold, Ink);
            for (int i = 0; i < Dates.Length; i++) Text(ctx, Dates[i], x, DateY(i), 14, Ui, Body);

            // The pilot licence key: a box with a label and the key, the kind of thing a screenshot pixelates.
            var box = new Rect(x, top + 470, DocumentWindow.Width - 64, 70);
            ctx.DrawRectangle(Solid(0xF3, 0xF4, 0xF6), new ImmutablePen(Rule, 1), new RoundedRect(box, 6));
            Text(ctx, "Licence key for the pilot group", x + 16, top + 482, 12, Ui, Muted);
            Text(ctx, LicenceKey, x + 16, top + 506, 16, Mono, Ink);
            Text(ctx, "Questions go to the release channel.", x, top + 560, 14, Ui, Muted);
        }

        private static void DrawChart(DrawingContext ctx)
        {
            var w = ChartWindow;
            double x = w.X + 32, top = w.Y + TitleBarHeight;
            Text(ctx, "Visits this week", x, top + 24, 18, UiSemibold, Ink);
            Text(ctx, "Unique visitors per day", x, top + 52, 12, Ui, Muted);
            var total = Format("13.3k total", 13, UiSemibold, Body);
            ctx.DrawText(total, new Point(w.Right - 32 - total.Width, top + 28));

            var p = Plot;
            for (int k = 0; k <= 3; k++)
            {
                double y = Math.Round(p.Bottom - k / PlotMax * p.Height) + 0.5;
                ctx.DrawLine(new ImmutablePen(k == 0 ? Solid(0xC9, 0xCD, 0xD4) : Rule, 1), new Point(p.X, y), new Point(p.Right, y));
                var label = Format(k == 0 ? "0" : $"{k}k", 11, Ui, Muted);
                ctx.DrawText(label, new Point(p.X - 12 - label.Width, y - label.Height / 2));
            }
            for (int i = 0; i < Visits.Length; i++)
            {
                var b = Bar(i);
                ctx.DrawRectangle(BarFill, null, new RoundedRect(b, 4, 4, 0, 0));
                var day = Format(Days[i], 11, Ui, Muted);
                ctx.DrawText(day, new Point(b.X + (b.Width - day.Width) / 2, p.Bottom + 8));
            }
            Text(ctx, "Compared with last week: up 12 %", x, w.Bottom - 40, 12, Ui, Muted);
        }

        private static void DrawTasks(DrawingContext ctx)
        {
            var w = TasksWindow;
            double x = w.X + 28, top = w.Y + TitleBarHeight;
            Text(ctx, "Release tasks", x, top + 22, 18, UiSemibold, Ink);
            Text(ctx, "2 of 8 done", x, top + 50, 12, Ui, Muted);
            Text(ctx, "TASK", x, top + 76, 10.5, UiSemibold, Muted);
            Text(ctx, "STATUS", w.Right - 140, top + 76, 10.5, UiSemibold, Muted);
            for (int i = 0; i < Tasks.Length; i++)
            {
                var row = TaskRow(i);
                ctx.DrawRectangle(Rule, null, new Rect(row.X, row.Y, row.Width, 1));
                var (task, status) = Tasks[i];
                Text(ctx, task, x, row.Y + 14, 13.5, Ui, Body);
                var (fill, ink) = status switch
                {
                    "Done" => (Solid(0xDC, 0xF5, 0xE3), Solid(0x1E, 0x7B, 0x3A)),
                    "In progress" => (Solid(0xFF, 0xF0, 0xD2), Solid(0x8A, 0x5A, 0x00)),
                    _ => (Solid(0xEC, 0xEE, 0xF1), Solid(0x4B, 0x55, 0x63)),
                };
                var chip = Format(status, 11.5, UiSemibold, ink);
                var chipRect = StatusChip(i);
                ctx.DrawRectangle(fill, null, new RoundedRect(chipRect, 12));
                ctx.DrawText(chip, new Point(chipRect.X + 10, chipRect.Y + (24 - chip.Height) / 2));
            }
        }

        private static void DrawTaskbar(DrawingContext ctx)
        {
            var bar = new Rect(0, ScreenHeight - TaskbarHeight, ScreenWidth, TaskbarHeight);
            ctx.DrawRectangle(new ImmutableSolidColorBrush(Color.FromArgb(0xD8, 0xEE, 0xF0, 0xF4)), null, bar);
            ctx.DrawRectangle(new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), null, new Rect(0, bar.Y, ScreenWidth, 1));
            Color[] icons = [Color.FromRgb(0x33, 0x41, 0x55), Color.FromRgb(0x3B, 0x82, 0xF6), Color.FromRgb(0x10, 0xB9, 0x81), Color.FromRgb(0xF5, 0x9E, 0x0B), Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0xEF, 0x44, 0x44)];
            double size = 26, gap = 18, start = (ScreenWidth - (icons.Length * size + (icons.Length - 1) * gap)) / 2;
            for (int i = 0; i < icons.Length; i++)
            {
                ctx.DrawRectangle(new ImmutableSolidColorBrush(icons[i]), null, new RoundedRect(new Rect(start + i * (size + gap), bar.Y + (TaskbarHeight - size) / 2, size, size), 6));
            }
            var time = Format("10:32", 12, Ui, Ink);
            ctx.DrawText(time, new Point(ScreenWidth - 24 - time.Width, bar.Y + (TaskbarHeight - time.Height) / 2));
        }
    }
}
